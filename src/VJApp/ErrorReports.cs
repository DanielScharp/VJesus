using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace VJApp;

/// <summary>Uma linha da pilha de chamadas (função, arquivo e linha do código do VJesus).</summary>
public sealed record ErrorFrame(string Function, string? File, int Line, bool InApp);

/// <summary>Uma exceção da cadeia (a de fora primeiro, depois as causas).</summary>
public sealed record ErrorException(string Type, string Message, List<ErrorFrame> Frames);

/// <summary>Uma ação da pessoa (ou de um controle externo) antes do erro. Ações iguais seguidas viram uma só, com a contagem.</summary>
public sealed record ErrorAction(DateTime Time, string Text, int Count = 1);

/// <summary>Um erro anotado: o motivo, onde aconteceu, o que a pessoa estava fazendo e o que estava no telão.</summary>
public sealed class ErrorEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime Time { get; set; } = DateTime.UtcNow;
    public string Version { get; set; } = "";
    /// <summary>Parte do programa: "tela", "fatal", "motor", "vídeo", "interface (tela)", "travou", "fechou sem aviso"…</summary>
    public string Where { get; set; } = "";
    /// <summary>fatal (o programa caiu), error (algo falhou e o programa continuou) ou warning (travou um tempo).</summary>
    public string Level { get; set; } = "error";
    /// <summary>Resumo de uma linha para listas.</summary>
    public string Title { get; set; } = "";
    public List<ErrorException> Exceptions { get; set; } = [];
    /// <summary>Texto completo (exceção com a pilha), já sem o nome do usuário do Windows.</summary>
    public string? Details { get; set; }
    /// <summary>Igual para o mesmo erro, mesmo com números ou arquivos diferentes na mensagem: junta os repetidos.</summary>
    public string Fingerprint { get; set; } = "";
    public List<ErrorAction> Actions { get; set; } = [];
    /// <summary>O que estava no ar (layers, letra, pânico, projeto).</summary>
    public string? Live { get; set; }
    /// <summary>Computador: Windows, memória, placa de vídeo, modo computador fraco…</summary>
    public string? Computer { get; set; }
    /// <summary>Quanto tempo o programa estava aberto.</summary>
    public double UptimeSeconds { get; set; }
}

/// <summary>Os erros iguais juntos, para ver o que se repete.</summary>
public sealed record ErrorGroup(string Fingerprint, string Title, string Where, string Level, int Count, DateTime First, DateTime Last, List<string> Versions, ErrorEntry Latest);

/// <summary>Configuração do envio a distância (fica neste PC).</summary>
public sealed class ErrorReportSettings
{
    /// <summary>Número aleatório deste computador: conta quantos PCs têm o mesmo erro, sem dizer de quem é.</summary>
    public string InstallId { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>null = ainda não perguntou; true = envia; false = não envia.</summary>
    public bool? Remote { get; set; }
    public string? SentDay { get; set; }
    public int SentToday { get; set; }
    public Dictionary<string, int> SentByFingerprint { get; set; } = [];
    public DateTime? LastSent { get; set; }
    public string? LastError { get; set; }
    /// <summary>Até quando a pessoa já viu a lista de erros (o menu mostra quantos são novos).</summary>
    public DateTime SeenUntil { get; set; }
}

/// <summary>
/// Registro de erros e quedas do VJesus, pensado para descobrir o motivo sem a pessoa precisar explicar:
/// - cada erro vai para %AppData%\VJesus\erros.jsonl (estruturado, para a tela "Erros e travamentos") e
///   erros.log (texto, como antes), com o motivo, a pilha, as últimas ações e o que estava no telão;
/// - percebe quando o programa fechou sem aviso (driver, Gerenciador de Tarefas, queda de energia) e quando a
///   janela de controle ficou muito tempo sem responder;
/// - com a permissão da pessoa, manda os erros para o painel do desenvolvedor (Sentry), que junta os repetidos
///   e avisa quando aparece um novo. Sem internet, guarda e manda depois.
/// Nada aqui pode derrubar o programa: toda falha do próprio registro é engolida.
/// </summary>
public static class ErrorReports
{
    /// <summary>
    /// Endereço (DSN) do projeto no Sentry. Não fica no código (o repositório é público): entra no .exe na hora
    /// de publicar, do segredo SENTRY_DSN do GitHub (VJApp.csproj → AssemblyMetadata "SentryDsn"). Compilado sem
    /// ele (no PC de quem desenvolve, nos testes), o envio a distância fica desligado. VJ_SENTRY_DSN troca (testes).
    /// </summary>
    static readonly string? BuiltInDsn = Assembly.GetEntryAssembly()?.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "SentryDsn")?.Value is { Length: > 0 } d ? d : null;

    public static string? Dsn => Environment.GetEnvironmentVariable("VJ_SENTRY_DSN") is { Length: > 0 } env ? env : BuiltInDsn;
    public static bool RemoteConfigured => ParseDsn(Dsn) != null;

    public static string Version { get; set; } = (Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0").Split('+')[0];
    /// <summary>O que está no ar agora (chamado de qualquer thread; erros dentro são ignorados).</summary>
    public static Func<string?>? LiveState { get; set; }
    /// <summary>Descrição do computador (chamado de qualquer thread).</summary>
    public static Func<string?>? SystemInfo { get; set; }
    /// <summary>Um erro novo foi anotado (para a tela atualizar a contagem). Pode vir de qualquer thread.</summary>
    public static event Action? Changed;

    public const int MaxActions = 30, MaxEntries = 400, MaxPending = 40, MaxSentPerDay = 30, MaxSentPerFingerprintPerDay = 3;
    const long MaxJsonBytes = 1_500_000, MaxLogBytes = 2_000_000;

    static string Dir => AppInfo.DataDir;
    public static string JsonPath => Path.Combine(Dir, "erros.jsonl");
    public static string LogPath => Path.Combine(Dir, "erros.log");
    static string PendingPath => Path.Combine(Dir, "erros-envio.jsonl");
    static string SettingsPath => Path.Combine(Dir, "diagnostico.json");
    static string SessionPath => Path.Combine(Dir, "sessao-diagnostico.json");

    static readonly object Gate = new();
    static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    static readonly DateTime Started = DateTime.UtcNow;

    // ---------------- últimas ações ----------------

    static readonly List<(ErrorAction Action, string Key)> _actions = [];
    static volatile bool _actionsDirty;

    /// <summary>
    /// Anota uma ação (clique, atalho, OSC, MIDI, clip no ar…). Com a mesma <paramref name="key"/> da anterior
    /// (ex.: arrastando um fader), só atualiza o texto e conta mais uma, em vez de encher a lista.
    /// </summary>
    public static void Note(string text, string? key = null)
    {
        try
        {
            key ??= text;
            lock (_actions)
            {
                if (_actions.Count > 0 && _actions[^1].Key == key)
                {
                    var last = _actions[^1].Action;
                    _actions[^1] = (new ErrorAction(DateTime.UtcNow, text, last.Count + 1), key);
                }
                else
                {
                    _actions.Add((new ErrorAction(DateTime.UtcNow, text), key));
                    if (_actions.Count > MaxActions) _actions.RemoveRange(0, _actions.Count - MaxActions);
                }
            }
            _actionsDirty = true;
        }
        catch { }
    }

    public static List<ErrorAction> RecentActions()
    {
        lock (_actions) return _actions.Select(a => a.Action).ToList();
    }

    // ---------------- anotar ----------------

    static readonly Dictionary<string, (DateTime Since, int Count)> _burst = [];

    /// <summary>Anota uma exceção. Nunca lança.</summary>
    public static ErrorEntry? Record(string where, Exception? ex, string level = "error")
    {
        try
        {
            ex ??= new Exception("erro desconhecido");
            var chain = Chain(ex);
            var e = NewEntry(where, level);
            e.Exceptions = chain.Select(x => new ErrorException(x.GetType().FullName ?? x.GetType().Name, Scrub(x.Message), Frames(x))).ToList();
            var main = e.Exceptions[0];
            e.Title = OneLine($"{ShortType(main.Type)}: {main.Message}");
            e.Details = Scrub(ex.ToString());
            e.Fingerprint = Fingerprint(where, e.Exceptions);
            return Save(e);
        }
        catch { return null; }
    }

    /// <summary>Anota um problema que não é uma exceção (travamento, queda sem aviso, erro da interface).</summary>
    public static ErrorEntry? RecordMessage(string where, string message, string? details = null, string level = "error", string? fingerprintKey = null, List<ErrorAction>? actions = null, string? live = null, string? version = null)
    {
        try
        {
            var e = NewEntry(where, level);
            if (version != null) e.Version = version;
            e.Title = OneLine(Scrub(message));
            e.Details = details == null ? null : Scrub(details);
            if (actions != null) e.Actions = actions.Select(a => a with { Text = Scrub(a.Text) }).ToList();
            if (live != null) e.Live = Scrub(live);
            e.Fingerprint = Hash("msg|" + NormalizeForFingerprint(where) + "|" + NormalizeForFingerprint(fingerprintKey ?? message));
            return Save(e);
        }
        catch { return null; }
    }

    /// <summary>Erro de JavaScript que uma página da interface mandou ({type:"uiError", message, stack, where}).</summary>
    public static ErrorEntry? RecordUiError(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var t) || t.GetString() != "uiError") return null;
            string? Str(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var message = Str("message") ?? "erro na interface";
            var stack = Str("stack");
            // a pilha do JavaScript sem as posições (mudam a cada versão) junta os repetidos
            var frames = (stack ?? "").Split('\n').Skip(1).Take(3).Select(l => Regex.Replace(l, @"\(.*\)|@.*$|https?://\S+", "").Trim());
            return RecordMessage(Str("where") ?? "interface (tela)", message, stack is { Length: > 0 } ? message + "\n" + stack : null, "error",
                fingerprintKey: message + "|" + string.Join("|", frames));
        }
        catch { return null; }
    }

    static ErrorEntry NewEntry(string where, string level)
    {
        var e = new ErrorEntry
        {
            Version = Version,
            Where = Scrub(where),
            Level = level,
            Actions = RecentActions().Select(a => a with { Text = Scrub(a.Text) }).ToList(),
            UptimeSeconds = Math.Round((DateTime.UtcNow - Started).TotalSeconds),
        };
        try { e.Live = LiveState?.Invoke() is { } l ? Scrub(l) : null; } catch { }
        try { e.Computer = SystemInfo?.Invoke() is { } s ? Scrub(s) : null; } catch { }
        return e;
    }

    static ErrorEntry? Save(ErrorEntry e)
    {
        lock (Gate)
        {
            // o mesmo erro em laço (ex.: a cada quadro): anota 10 em 10 minutos e para, sem encher o disco
            var now = DateTime.UtcNow;
            if (!_burst.TryGetValue(e.Fingerprint, out var b) || now - b.Since > TimeSpan.FromMinutes(10)) b = (now, 0);
            _burst[e.Fingerprint] = (b.Since, b.Count + 1);
            if (b.Count >= 10 && e.Level != "fatal")
            {
                if (b.Count == 10) AppendLog($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] ({e.Where}) este erro está se repetindo muito: parei de anotar por 10 minutos\n\n");
                return null;
            }

            Directory.CreateDirectory(Dir);
            string line = JsonSerializer.Serialize(e, Json);
            TrimFile(JsonPath, MaxJsonBytes);
            File.AppendAllText(JsonPath, line + "\n");
            AppendLog(TextOf(e));

            var s = LoadSettingsLocked();
            if (s.Remote != false && RemoteConfigured)
            {
                // ainda não perguntou: guarda os últimos para mandar se a pessoa deixar
                var pending = ReadLines(PendingPath).ToList();
                pending.Add(line);
                if (pending.Count > MaxPending) pending.RemoveRange(0, pending.Count - MaxPending);
                File.WriteAllLines(PendingPath, pending);
            }
        }
        try { Changed?.Invoke(); } catch { }
        SendSoon(); // caindo de vez, a tarefa morre junto e o erro vai na próxima abertura
        return e;
    }

    static void AppendLog(string text)
    {
        try
        {
            // o arquivo não cresce sem fim: passando de 2 MB, guarda só a metade mais nova
            if (File.Exists(LogPath) && new FileInfo(LogPath).Length > MaxLogBytes) { var t = File.ReadAllText(LogPath); File.WriteAllText(LogPath, t[(t.Length / 2)..]); }
            File.AppendAllText(LogPath, text);
        }
        catch { }
    }

    static void TrimFile(string path, long max)
    {
        if (!File.Exists(path) || new FileInfo(path).Length <= max) return;
        var lines = File.ReadAllLines(path);
        File.WriteAllLines(path, lines[(lines.Length / 2)..]);
    }

    /// <summary>O erro em texto, para o erros.log e o relatório.</summary>
    public static string TextOf(ErrorEntry e)
    {
        var sb = new StringBuilder();
        sb.Append($"[{e.Time.ToLocalTime():yyyy-MM-dd HH:mm:ss}] ({e.Where}) {LevelName(e.Level)} · versão {e.Version} · aberto há {Duration(e.UptimeSeconds)}\n");
        sb.Append(e.Details ?? e.Title).Append('\n');
        if (e.Live is { Length: > 0 }) sb.Append("No ar: ").Append(e.Live).Append('\n');
        if (e.Actions.Count > 0)
        {
            sb.Append("Últimas ações (a mais recente por último):\n");
            foreach (var a in e.Actions) sb.Append($"  {a.Time.ToLocalTime():HH:mm:ss} {a.Text}{(a.Count > 1 ? $" (×{a.Count})" : "")}\n");
        }
        if (e.Computer is { Length: > 0 }) sb.Append("Computador: ").Append(e.Computer).Append('\n');
        return sb.Append('\n').ToString();
    }

    static string LevelName(string level) => level switch { "fatal" => "QUEDA", "warning" => "AVISO", _ => "ERRO" };

    static string Duration(double seconds) =>
        seconds < 60 ? $"{seconds:0} s" : seconds < 3600 ? $"{seconds / 60:0} min" : $"{seconds / 3600:0.#} h";

    // ---------------- ler ----------------

    public static List<ErrorEntry> ReadAll()
    {
        var list = new List<ErrorEntry>();
        try
        {
            lock (Gate)
                foreach (var line in ReadLines(JsonPath))
                {
                    try { if (JsonSerializer.Deserialize<ErrorEntry>(line, Json) is { } e) list.Add(e); }
                    catch { /* linha cortada (queda no meio da gravação) */ }
                }
        }
        catch { }
        return list.Count > MaxEntries ? list[^MaxEntries..] : list;
    }

    public static List<ErrorGroup> Groups(IEnumerable<ErrorEntry> entries) =>
        entries.GroupBy(e => e.Fingerprint)
            .Select(g =>
            {
                var latest = g.MaxBy(e => e.Time)!;
                return new ErrorGroup(g.Key, latest.Title, latest.Where, g.Any(e => e.Level == "fatal") ? "fatal" : latest.Level, g.Count(),
                    g.Min(e => e.Time), latest.Time, g.Select(e => e.Version).Distinct().ToList(), latest);
            })
            .OrderByDescending(g => g.Last)
            .ToList();

    public static void Clear()
    {
        lock (Gate)
        {
            try { File.Delete(JsonPath); } catch { }
            try { File.Delete(LogPath); } catch { }
            _burst.Clear();
        }
        try { Changed?.Invoke(); } catch { }
    }

    static IEnumerable<string> ReadLines(string path) =>
        File.Exists(path) ? File.ReadAllLines(path).Where(l => l.Length > 0) : [];

    // ---------------- relatório para mandar ----------------

    /// <summary>Relatório em texto: o computador, os erros agrupados (mais recentes primeiro) e cada ocorrência.</summary>
    public static string BuildReport()
    {
        var entries = ReadAll();
        var sb = new StringBuilder();
        sb.Append($"Relatório de erros do VJesus {Version} · gerado em {DateTime.Now:dd/MM/yyyy HH:mm}\n");
        try { if (SystemInfo?.Invoke() is { } s) sb.Append("Computador: ").Append(Scrub(s)).Append('\n'); } catch { }
        var settings = LoadSettings();
        sb.Append($"Código deste PC: {settings.InstallId[..8]} · envio automático: {(settings.Remote == true ? "ligado" : settings.Remote == false ? "desligado" : "não respondido")}\n\n");
        var groups = Groups(entries);
        if (groups.Count == 0) sb.Append("Nenhum erro anotado.\n");
        else
        {
            sb.Append($"{entries.Count} ocorrências de {groups.Count} problemas diferentes:\n");
            foreach (var g in groups) sb.Append($"  {g.Count}× {g.Where}: {g.Title} (última em {g.Last.ToLocalTime():dd/MM HH:mm})\n");
            sb.Append("\n===== Ocorrências (a mais recente primeiro) =====\n\n");
            foreach (var e in entries.AsEnumerable().Reverse()) sb.Append(TextOf(e));
        }
        return sb.ToString();
    }

    /// <summary>Um .zip com o relatório e os arquivos de erro, para a pessoa mandar por WhatsApp ou e-mail.</summary>
    public static void ExportZip(string zipPath)
    {
        var tmp = zipPath + ".tmp";
        try { File.Delete(tmp); } catch { }
        using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
        {
            var report = zip.CreateEntry("relatorio.txt");
            using (var w = new StreamWriter(report.Open(), new UTF8Encoding(true))) w.Write(BuildReport());
            lock (Gate)
                foreach (var f in new[] { JsonPath, LogPath })
                    if (File.Exists(f)) zip.CreateEntryFromFile(f, Path.GetFileName(f));
        }
        File.Move(tmp, zipPath, overwrite: true);
    }

    // ---------------- sessão: percebe quando fechou sem aviso ----------------

    public sealed record SessionMark(DateTime Started, string Version, int Pid, List<ErrorAction> Actions, string? Live, bool Hung);

    static System.Threading.Timer? _sessionTimer;
    static volatile bool _hung, _stopped;

    /// <summary>
    /// Ao abrir: se a última vez não fechou direito (nem anotou uma queda), anota "fechou sem aviso" com as
    /// últimas ações que ficaram salvas. Depois guarda as ações a cada 3 s (só quando mudaram).
    /// <paramref name="crashDetails"/> procura no Windows o motivo da queda (ex.: o driver que falhou).
    /// </summary>
    public static Task StartSession(Func<DateTime, string?>? crashDetails = null)
    {
        var task = Task.CompletedTask;
        try
        {
            _stopped = false;
            SessionMark? previous = null;
            lock (Gate)
            {
                if (File.Exists(SessionPath))
                    try { previous = JsonSerializer.Deserialize<SessionMark>(File.ReadAllText(SessionPath), Json); } catch { }
            }
            if (previous != null)
            {
                // a procura no registro do Windows pode demorar: não segura a abertura do programa
                task = Task.Run(() =>
                {
                    string? windows = null;
                    try { windows = crashDetails?.Invoke(previous.Started); } catch { }
                    RecordUnclean(previous, windows);
                });
            }
            WriteSession();
            _sessionTimer = new System.Threading.Timer(_ => { if (_actionsDirty) WriteSession(); }, null, 3000, 3000);
        }
        catch { }
        return task;
    }

    static void RecordUnclean(SessionMark previous, string? windows)
    {
        var msg = previous.Hung
            ? "O VJesus estava travado e foi fechado (provavelmente pelo Gerenciador de Tarefas)"
            : "O VJesus fechou sem aviso";
        var details = $"{msg} na sessão aberta em {previous.Started.ToLocalTime():dd/MM/yyyy HH:mm} (versão {previous.Version}).\n" +
            (windows is { Length: > 0 }
                ? "O Windows anotou:\n" + windows
                : "O Windows não anotou o motivo: pode ter sido o computador desligado de repente (queda de energia, botão), " +
                  "o programa fechado pelo Gerenciador de Tarefas ou uma falha dentro de um driver.");
        RecordMessage("fechou sem aviso", msg, details, "fatal",
            fingerprintKey: previous.Hung ? "travado" : windows is { Length: > 0 } ? FirstLine(windows) : "sem motivo",
            actions: previous.Actions, live: previous.Live, version: previous.Version);
    }

    static string FirstLine(string s) => s.Split('\n')[0];

    static void WriteSession()
    {
        try
        {
            _actionsDirty = false;
            string? live = null;
            try { live = LiveState?.Invoke(); } catch { }
            var mark = new SessionMark(Started, Version, Environment.ProcessId, RecentActions(), live is null ? null : Scrub(live), _hung);
            lock (Gate)
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllText(SessionPath, JsonSerializer.Serialize(mark, Json));
            }
        }
        catch { }
    }

    /// <summary>Fechou direito (pelo X, ou o Windows desligando): da próxima vez não anota nada.</summary>
    public static void EndSession()
    {
        try
        {
            _stopped = true;
            _sessionTimer?.Dispose();
            _sessionTimer = null;
            lock (Gate) File.Delete(SessionPath);
        }
        catch { }
    }

    /// <summary>A queda já foi anotada (erro fatal): a próxima abertura não anota de novo como "fechou sem aviso".</summary>
    public static void CrashRecorded() => EndSession();

    // ---------------- janela de controle sem responder ----------------

    public static TimeSpan HangThreshold { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Vigia a janela de controle: pede para ela responder a cada 2 s; passando de 20 s sem resposta, anota que
    /// travou (com as últimas ações) e, quando volta, anota quanto tempo ficou parada.
    /// </summary>
    public static void StartWatchdog(Action<Action> postToUi)
    {
        var thread = new Thread(() =>
        {
            long beat = Stopwatch.GetTimestamp();
            var hungSince = DateTime.MinValue;
            var loop = Stopwatch.StartNew();
            while (!_stopped)
            {
                Thread.Sleep(2000);
                // o computador dormiu/hibernou (o laço demorou demais): não é travamento
                if (loop.Elapsed > TimeSpan.FromSeconds(10)) Interlocked.Exchange(ref beat, Stopwatch.GetTimestamp());
                loop.Restart();
                try { postToUi(() => Interlocked.Exchange(ref beat, Stopwatch.GetTimestamp())); } catch { }
                var silent = Stopwatch.GetElapsedTime(Interlocked.Read(ref beat));
                if (silent > HangThreshold && !_hung)
                {
                    _hung = true;
                    hungSince = DateTime.UtcNow - silent;
                    RecordMessage("travou", $"A janela de controle ficou mais de {HangThreshold.TotalSeconds:0} s sem responder",
                        "A tela de controle parou de responder (o telão pode ter continuado). As últimas ações mostram o que estava sendo feito.",
                        "warning", fingerprintKey: RecentActions().LastOrDefault()?.Text is { } last ? "depois de " + ActionKind(last) : null);
                    WriteSession();
                }
                else if (silent < TimeSpan.FromSeconds(3) && _hung)
                {
                    _hung = false;
                    Note($"a janela de controle voltou a responder depois de {(DateTime.UtcNow - hungSince).TotalSeconds:0} s");
                    WriteSession();
                }
            }
        }) { IsBackground = true, Name = "Vigia de travamento", Priority = ThreadPriority.BelowNormal };
        thread.Start();
    }

    /// <summary>"tela: clipTrigger layer=1" → "tela: clipTrigger" (agrupa travamentos pelo tipo da ação).</summary>
    static string ActionKind(string text) => string.Join(' ', text.Split(' ').Take(2));

    // ---------------- envio a distância (Sentry) ----------------

    public static ErrorReportSettings LoadSettings() { lock (Gate) return LoadSettingsLocked(); }

    static ErrorReportSettings? _settings;
    static ErrorReportSettings LoadSettingsLocked()
    {
        if (_settings != null) return _settings;
        try { if (File.Exists(SettingsPath)) _settings = JsonSerializer.Deserialize<ErrorReportSettings>(File.ReadAllText(SettingsPath), Json); } catch { }
        if (_settings == null) { _settings = new(); SaveSettingsLocked(); }
        return _settings;
    }

    static void SaveSettingsLocked()
    {
        try { Directory.CreateDirectory(Dir); File.WriteAllText(SettingsPath, JsonSerializer.Serialize(_settings, Json)); } catch { }
    }

    /// <summary>Para os testes: esquece a configuração lida (a pasta de dados mudou).</summary>
    public static void ResetForTests()
    {
        lock (Gate) { _settings = null; _burst.Clear(); }
        lock (_actions) _actions.Clear();
        _hung = false;
        _stopped = false;
    }

    public static void SetRemote(bool on)
    {
        lock (Gate)
        {
            var s = LoadSettingsLocked();
            s.Remote = on;
            SaveSettingsLocked();
            if (!on) try { File.Delete(PendingPath); } catch { }
        }
        if (on) SendSoon(0);
    }

    public static void MarkSeen()
    {
        lock (Gate) { LoadSettingsLocked().SeenUntil = DateTime.UtcNow; SaveSettingsLocked(); }
    }

    public static int PendingCount() { lock (Gate) return ReadLines(PendingPath).Count(); }

    /// <summary>Manda o pedido HTTP (url, cabeçalho de autorização, corpo) e diz o código de resposta. Troca nos testes.</summary>
    public static Func<string, string, string, Task<int>> Post { get; set; } = PostHttp;

    static readonly Lazy<HttpClient> Http = new(() =>
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd($"VJesus/{Version}");
        return h;
    });

    static async Task<int> PostHttp(string url, string auth, string body)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(body, Encoding.UTF8, "application/x-sentry-envelope") };
        req.Headers.TryAddWithoutValidation("X-Sentry-Auth", auth);
        using var res = await Http.Value.SendAsync(req);
        return (int)res.StatusCode;
    }

    /// <summary>Desligado nos testes, que chamam FlushAsync na hora certa.</summary>
    public static bool AutoSend { get; set; } = true;

    static int _sendScheduled;
    static readonly SemaphoreSlim SendLock = new(1, 1);

    /// <summary>Manda daqui a pouco (junta vários erros seguidos num envio só e não pesa no meio de uma ação).</summary>
    public static void SendSoon(int delayMs = 5000)
    {
        if (!AutoSend || !RemoteConfigured || Interlocked.Exchange(ref _sendScheduled, 1) == 1) return;
        Task.Run(async () =>
        {
            try { await Task.Delay(delayMs); } catch { }
            Interlocked.Exchange(ref _sendScheduled, 0);
            await FlushAsync();
        });
    }

    /// <summary>Manda os erros guardados. Sem internet, ficam para a próxima. Respeita o limite por dia.</summary>
    public static async Task<int> FlushAsync()
    {
        var target = ParseDsn(Dsn);
        if (target == null || !await SendLock.WaitAsync(0)) return 0;
        int sent = 0;
        try
        {
            List<string> pending;
            ErrorReportSettings s;
            lock (Gate)
            {
                s = LoadSettingsLocked();
                if (s.Remote != true) return 0;
                pending = ReadLines(PendingPath).ToList();
            }
            var done = new HashSet<string>();
            foreach (var line in pending)
            {
                ErrorEntry? e = null;
                try { e = JsonSerializer.Deserialize<ErrorEntry>(line, Json); } catch { }
                if (e == null) { done.Add(line); continue; }

                lock (Gate)
                {
                    var today = DateTime.UtcNow.ToString("yyyy-MM-dd");
                    if (s.SentDay != today) { s.SentDay = today; s.SentToday = 0; s.SentByFingerprint.Clear(); }
                    if (s.SentToday >= MaxSentPerDay) break; // o resto vai amanhã
                    if (s.SentByFingerprint.GetValueOrDefault(e.Fingerprint) >= MaxSentPerFingerprintPerDay) { done.Add(line); continue; } // o painel já sabe deste hoje
                }

                int status;
                try { status = await Post(target.Value.Url, target.Value.Auth, BuildEnvelope(e, Dsn!, s.InstallId)); }
                catch (Exception ex) { lock (Gate) { s.LastError = "sem conexão: " + ex.Message; SaveSettingsLocked(); } break; }

                if (status is >= 200 and < 300)
                {
                    sent++;
                    done.Add(line);
                    lock (Gate)
                    {
                        s.SentToday++;
                        s.SentByFingerprint[e.Fingerprint] = s.SentByFingerprint.GetValueOrDefault(e.Fingerprint) + 1;
                        s.LastSent = DateTime.UtcNow;
                        s.LastError = null;
                    }
                }
                else if (status == 429 || status >= 500) { lock (Gate) s.LastError = $"o painel pediu para esperar ({status})"; break; }
                else { done.Add(line); lock (Gate) s.LastError = $"o painel recusou um erro ({status})"; } // não adianta repetir
            }
            lock (Gate)
            {
                // relê: erros novos podem ter chegado durante o envio
                var now = ReadLines(PendingPath).Where(l => !done.Contains(l)).ToList();
                if (now.Count == 0) File.Delete(PendingPath); else File.WriteAllLines(PendingPath, now);
                SaveSettingsLocked();
            }
        }
        catch { }
        finally { SendLock.Release(); }
        try { Changed?.Invoke(); } catch { }
        return sent;
    }

    /// <summary>https://CHAVE@o123.ingest.sentry.io/456 → endereço de envio e cabeçalho de autorização.</summary>
    public static (string Url, string Auth)? ParseDsn(string? dsn)
    {
        if (string.IsNullOrWhiteSpace(dsn) || !Uri.TryCreate(dsn.Trim(), UriKind.Absolute, out var u) || u.Scheme != "https" || u.UserInfo.Length == 0) return null;
        var key = u.UserInfo.Split(':')[0];
        var project = u.AbsolutePath.Trim('/');
        if (key.Length == 0 || project.Length == 0) return null;
        var basePath = project.Contains('/') ? project[..project.LastIndexOf('/')] + "/" : "";
        var id = project[(project.LastIndexOf('/') + 1)..];
        var url = $"https://{u.Authority[(u.Authority.IndexOf('@') + 1)..]}/{basePath}api/{id}/envelope/";
        return (url, $"Sentry sentry_version=7, sentry_client=vjesus/{Version}, sentry_key={key}");
    }

    /// <summary>O erro no formato de "envelope" do Sentry (cabeçalho, tipo e o evento, uma linha cada).</summary>
    public static string BuildEnvelope(ErrorEntry e, string dsn, string installId)
    {
        var ev = new Dictionary<string, object?>
        {
            ["event_id"] = e.Id,
            ["timestamp"] = e.Time.ToString("o"),
            ["platform"] = "csharp",
            ["level"] = e.Level,
            ["logger"] = e.Where,
            ["release"] = "vjesus@" + e.Version,
            ["environment"] = "producao",
            ["fingerprint"] = new[] { e.Fingerprint },
            ["user"] = new { id = installId },
            ["tags"] = new Dictionary<string, string> { ["onde"] = e.Where, ["versao"] = e.Version },
            ["breadcrumbs"] = new { values = e.Actions.Select(a => new { timestamp = a.Time.ToString("o"), category = "ação", message = a.Count > 1 ? $"{a.Text} (×{a.Count})" : a.Text }) },
            ["extra"] = new Dictionary<string, object?> { ["no_ar"] = e.Live, ["computador"] = e.Computer, ["detalhes"] = e.Details, ["aberto_ha_segundos"] = e.UptimeSeconds },
            ["contexts"] = new { os = new { name = "Windows", version = Environment.OSVersion.Version.ToString() }, app = new { app_version = e.Version } },
        };
        if (e.Exceptions.Count > 0)
            // o Sentry quer a causa mais funda primeiro e a pilha da chamada mais antiga para a mais recente
            ev["exception"] = new
            {
                values = e.Exceptions.AsEnumerable().Reverse().Select(x => new
                {
                    type = ShortType(x.Type),
                    value = x.Message,
                    module = x.Type.Contains('.') ? x.Type[..x.Type.LastIndexOf('.')] : null,
                    stacktrace = x.Frames.Count == 0 ? null : new { frames = x.Frames.AsEnumerable().Reverse().Select(f => new { function = f.Function, filename = f.File, lineno = f.Line > 0 ? f.Line : (int?)null, in_app = f.InApp }) },
                }),
            };
        else ev["message"] = new { formatted = e.Title + (e.Details is { } d ? "\n\n" + d : "") };

        var header = JsonSerializer.Serialize(new { event_id = e.Id, sent_at = DateTime.UtcNow.ToString("o"), dsn }, Json);
        return header + "\n" + "{\"type\":\"event\"}\n" + JsonSerializer.Serialize(ev, Json) + "\n";
    }

    // ---------------- detalhes ----------------

    /// <summary>A exceção e as causas, sem os embrulhos que não dizem nada (TargetInvocation, Aggregate com uma só).</summary>
    static List<Exception> Chain(Exception ex)
    {
        var list = new List<Exception>();
        for (var x = ex; x != null && list.Count < 6; x = x.InnerException)
        {
            if (x is TargetInvocationException { InnerException: not null }) continue;
            if (x is AggregateException { InnerExceptions.Count: 1 } ag) { list.Add(ag.InnerExceptions[0]); x = ag.InnerExceptions[0]; continue; }
            list.Add(x);
        }
        if (list.Count == 0) list.Add(ex);
        return list;
    }

    static List<ErrorFrame> Frames(Exception ex)
    {
        var frames = new List<ErrorFrame>();
        try
        {
            foreach (var f in new StackTrace(ex, true).GetFrames())
            {
                var m = f.GetMethod();
                if (m == null) continue;
                var type = m.DeclaringType;
                // métodos async/lambda: "<Metodo>d__12.MoveNext" → "Classe.Metodo"
                string typeName = type?.FullName ?? "?";
                string name = m.Name;
                var gen = Regex.Match(typeName, @"^(.*)\+<(\w+)>");
                if (gen.Success) { typeName = gen.Groups[1].Value; name = gen.Groups[2].Value; }
                typeName = typeName.Replace('+', '.');
                var file = f.GetFileName() is { } fn ? Path.GetFileName(fn) : null;
                bool inApp = typeName.StartsWith("VJApp", StringComparison.Ordinal);
                frames.Add(new ErrorFrame($"{typeName}.{name}", file, f.GetFileLineNumber(), inApp));
                if (frames.Count >= 40) break;
            }
        }
        catch { }
        return frames;
    }

    /// <summary>
    /// Mesmo erro = mesmo tipo de exceção nas mesmas funções do VJesus (sem olhar números de linha nem a
    /// mensagem, que muda com o arquivo ou o valor). Sem pilha, usa a mensagem sem números nem caminhos.
    /// </summary>
    public static string Fingerprint(string where, List<ErrorException> chain)
    {
        var main = chain[0];
        var frames = main.Frames.Where(f => f.InApp).Take(4).Select(f => f.Function).ToList();
        if (frames.Count == 0) frames = main.Frames.Take(4).Select(f => f.Function).ToList();
        var key = frames.Count > 0
            ? main.Type + "|" + string.Join("|", frames)
            : main.Type + "|" + NormalizeForFingerprint(where) + "|" + NormalizeForFingerprint(main.Message);
        return Hash(key);
    }

    static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..16].ToLowerInvariant();

    static readonly Regex RxPath = new(@"([A-Za-z]:\\|\\\\)[^""'<>|\r\n]*", RegexOptions.Compiled);
    static readonly Regex RxQuoted = new(@"[""'“][^""'”]*[""'”]", RegexOptions.Compiled);
    static readonly Regex RxNumber = new(@"\d+", RegexOptions.Compiled);
    static readonly Regex RxHex = new(@"\b0x[0-9A-Fa-f]+\b", RegexOptions.Compiled);

    public static string NormalizeForFingerprint(string s)
    {
        s = RxPath.Replace(s, "<arquivo>");
        s = RxQuoted.Replace(s, "<texto>");
        s = RxHex.Replace(s, "#");
        s = RxNumber.Replace(s, "#");
        return s.Trim().ToLowerInvariant();
    }

    static readonly Regex RxUrlSecret = new(@"(https?://[^\s""'<>?#]+)[?#][^\s""'<>]*", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex RxUrlUser = new(@"(https?://)[^/\s@""'<>]+@", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    // "senha=...", "ma2Password":"...", "youVersionKey: ..." (o nome do campo termina com a palavra)
    static readonly Regex RxKeyValue = new(@"\b(\w*?(?:senha|password|passwd|pwd|token|apikey|api_key|key|secret|chave))([""']?\s*[=:]\s*)(""[^""]*""|'[^']*'|[^\s;,&""'}]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex RxBearer = new(@"\b(Bearer|Basic)\s+[A-Za-z0-9._~+/=-]{8,}", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex RxEmail = new(@"[\w.+-]+@[\w-]+\.[\w.-]+", RegexOptions.Compiled);
    // "Version=10.0.0.0" (nome de biblioteca na pilha) não é IP
    static readonly Regex RxIpv4 = new(@"(?<![\d.]|Version=)(?:\d{1,3}\.){3}\d{1,3}(?![\d.])", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// Tira dos textos o que identifica a pessoa ou abre alguma porta: nome do usuário do Windows e do computador
    /// (vão em caminhos como C:\Users\joao\...), e-mails, endereços IP (mesa de luz, celular), senhas, chaves e
    /// tokens (em "senha=...", cabeçalhos e no "?..." de endereços da internet).
    /// </summary>
    public static string Scrub(string s)
    {
        try
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (profile.Length > 3) s = s.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
            s = Regex.Replace(s, @"([A-Za-z]:\\Users\\)[^\\/""'\r\n]+", "$1<usuário>", RegexOptions.IgnoreCase);
            var user = Environment.UserName;
            if (user.Length >= 3) s = Regex.Replace(s, $@"\b{Regex.Escape(user)}\b", "<usuário>", RegexOptions.IgnoreCase);
            var machine = Environment.MachineName;
            if (machine.Length >= 3) s = Regex.Replace(s, $@"\b{Regex.Escape(machine)}\b", "<computador>", RegexOptions.IgnoreCase);
            s = RxUrlUser.Replace(s, "$1");
            s = RxUrlSecret.Replace(s, "$1?<removido>");
            s = RxKeyValue.Replace(s, "$1$2<removido>");
            s = RxBearer.Replace(s, "$1 <removido>");
            s = RxEmail.Replace(s, "<e-mail>");
            s = RxIpv4.Replace(s, m => m.Value.Split('.').All(p => int.Parse(p) <= 255) ? "<ip>" : m.Value);
        }
        catch { }
        return s;
    }

    static string ShortType(string fullName) => fullName.Contains('.') ? fullName[(fullName.LastIndexOf('.') + 1)..] : fullName;

    static string OneLine(string s)
    {
        s = s.Replace("\r", " ").Replace("\n", " ").Trim();
        return s.Length > 200 ? s[..200] + "…" : s;
    }
}
