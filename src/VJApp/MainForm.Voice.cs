using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using VJApp.Engine;
using VJApp.Model;

namespace VJApp;

/// <summary>
/// Passar slides pela voz: o VJesus ouve uma entrada de áudio (microfone do ministro, saída da mesa),
/// entende o que está sendo cantado e passa os slides da música no telão sozinho, com a antecedência
/// escolhida. Reconhece também quando a pessoa volta ao refrão ou pula para outra parte.
/// Funciona sem internet (Vosk, modelo pequeno de português, baixado uma vez). Ajustes em voz.json.
/// O operador continua podendo passar na mão: o seguidor acompanha a partir do slide que ele escolher.
/// </summary>
sealed partial class MainForm
{
    sealed class VoiceSettings
    {
        public bool Enabled { get; set; }
        /// <summary>Id da entrada de áudio do Windows (null = a padrão).</summary>
        public string? DeviceId { get; set; }
        /// <summary>Segundos antes do fim do slide para já mostrar o próximo.</summary>
        public double Anticipation { get; set; } = 1.0;
    }

    const string VoiceModelUrl = "https://alphacephei.com/vosk/models/vosk-model-small-pt-0.3.zip";
    static string VoiceDir => Path.Combine(AppDataDir, "voz");
    static string VoiceModelDir => Path.Combine(VoiceDir, "modelo-pt");
    static string VoiceSettingsPath => Path.Combine(AppDataDir, "voz.json");
    static readonly HttpClient VoiceHttp = new() { Timeout = TimeSpan.FromMinutes(10) };

    VoiceSettings _voice = new();
    global::Vosk.Model? _voiceModel;
    SpeechListener? _voiceListener;
    VoiceFollower? _voiceFollower;
    string? _voiceSongId;          // música que o seguidor está acompanhando
    string? _voiceSongText;
    string _voiceStatus = "desligado";
    bool _voiceOk;
    bool _voiceStarting;
    int? _voiceDownload;           // % do download do modelo (null = não está baixando)
    string _voiceHeard = "";
    readonly Stopwatch _voiceClock = Stopwatch.StartNew();
    System.Windows.Forms.Timer? _voiceTimer;
    DateTime _voiceRetryAt = DateTime.MaxValue;

    static bool VoiceModelInstalled() =>
        File.Exists(Path.Combine(VoiceModelDir, "am", "final.mdl")) || File.Exists(Path.Combine(VoiceModelDir, "final.mdl"));

    void StartVoice()
    {
        _voice = SafeFile.Load(VoiceSettingsPath, t => JsonSerializer.Deserialize<VoiceSettings>(t), "ajustes de passar slides pela voz") ?? new();
        _voice.Anticipation = Math.Clamp(_voice.Anticipation, 0, 5);
        // medidor e nova tentativa (microfone desconectado volta sozinho quando religar)
        _voiceTimer = new System.Windows.Forms.Timer { Interval = 200 };
        _voiceTimer.Tick += (_, _) => VoiceTick();
        _voiceTimer.Start();
        ApplyVoice();
    }

    /// <summary>Programa fechando: para a captura (o modelo fica com o processo, que já vai terminar).</summary>
    void StopVoice()
    {
        _voiceTimer?.Stop();
        var l = _voiceListener;
        _voiceListener = null;
        try { l?.Dispose(); } catch { }
    }

    void OnVoiceMessage(string type, JsonNode msg)
    {
        switch (type)
        {
            case "voiceSet":
                if (msg["settings"].Deserialize<VoiceSettings>(JsonRead) is { } s)
                {
                    s.Anticipation = Math.Clamp(s.Anticipation, 0, 5);
                    bool restart = s.Enabled != _voice.Enabled || s.DeviceId != _voice.DeviceId;
                    _voice = s;
                    if (_voiceFollower != null) _voiceFollower.Anticipation = s.Anticipation;
                    try { SafeFile.WriteAllText(VoiceSettingsPath, JsonSerializer.Serialize(s)); } catch { }
                    if (restart) { StopVoiceListener(); ApplyVoice(); }
                }
                SendVoice();
                break;
            case "voiceModelDownload":
                _ = DownloadVoiceModelAsync();
                break;
            case "voiceModelImport":
                ImportVoiceModel();
                break;
            default:
                SendVoice();
                break;
        }
    }

    /// <summary>Liga ou desliga a escuta conforme os ajustes. Carregar o modelo fica fora da thread da tela.</summary>
    void ApplyVoice()
    {
        _voiceRetryAt = DateTime.MaxValue;
        if (!_voice.Enabled) { StopVoiceListener(); SetVoiceStatus("desligado", false); return; }
        if (!VoiceModelInstalled()) { SetVoiceStatus("falta baixar o modelo de voz (uma vez só, 31 MB)", false); return; }
        if (_voiceListener != null || _voiceStarting) return;
        _voiceStarting = true;
        SetVoiceStatus(_voiceModel == null ? "carregando o reconhecimento de voz…" : "ligando a entrada de áudio…", false);
        var model = _voiceModel;
        string? deviceId = _voice.DeviceId;
        var vocabulary = VoiceVocabulary();
        Task.Run(() =>
        {
            model ??= SpeechListener.LoadModel(VoiceModelDir);
            var listener = new SpeechListener(model, deviceId, null);
            listener.SetVocabulary(vocabulary);
            return (model, listener);
        }).ContinueWith(t => BeginInvokeSafe(() =>
        {
            _voiceStarting = false;
            if (t.IsFaulted)
            {
                var ex = t.Exception!.GetBaseException();
                Program.LogError("voz", ex);
                SetVoiceStatus("não consegui ligar: " + VoiceErrorText(ex), false);
                _voiceRetryAt = DateTime.Now.AddSeconds(5);
                return;
            }
            var (loaded, listener) = t.Result;
            _voiceModel = loaded;
            if (!_voice.Enabled || _voice.DeviceId != deviceId) { listener.Dispose(); ApplyVoice(); return; }
            _voiceListener = listener;
            listener.Heard += (text, final) => BeginInvokeSafe(() => OnVoiceHeard(listener, text, final));
            listener.Failed += error => BeginInvokeSafe(() =>
            {
                if (_voiceListener != listener) return;
                StopVoiceListener();
                SetVoiceStatus(error + " — tentando de novo…", false);
                _voiceRetryAt = DateTime.Now.AddSeconds(5);
            });
            VoiceSyncLive();
            SetVoiceStatus("ouvindo: " + listener.DeviceName, true);
        }));
    }

    static string VoiceErrorText(Exception ex) => ex switch
    {
        DllNotFoundException or BadImageFormatException => "faltam arquivos do reconhecimento de voz (reinstale o VJesus)",
        _ when ex.Message.Contains("model", StringComparison.OrdinalIgnoreCase) => "o modelo de voz está danificado; baixe de novo",
        _ => ex.Message,
    };

    void BeginInvokeSafe(Action a)
    {
        if (IsDisposed || Disposing) return;
        try { BeginInvoke(a); } catch (InvalidOperationException) { }
    }

    void StopVoiceListener()
    {
        var l = _voiceListener;
        _voiceListener = null;
        _voiceHeard = "";
        if (l != null) Task.Run(() => l.Dispose()); // parar a captura pode demorar: não trava a tela
    }

    void SetVoiceStatus(string status, bool ok)
    {
        _voiceStatus = status;
        _voiceOk = ok;
        SendVoice();
    }

    void VoiceTick()
    {
        if (_voice.Enabled && _voiceListener == null && !_voiceStarting && DateTime.Now >= _voiceRetryAt) ApplyVoice();
        if (_voiceListener is { } l)
        {
            float level = l.Level;
            if (Math.Abs(level - _voiceLastLevel) > 0.02f || _voiceHeard != _voiceLastHeard)
            {
                _voiceLastLevel = level;
                _voiceLastHeard = _voiceHeard;
                Send(new { type = "voiceLevel", level, heard = _voiceHeard });
            }
        }
    }
    float _voiceLastLevel = -1;
    string _voiceLastHeard = "";

    /// <summary>Palavras da música no telão, para o reconhecedor procurar só elas.</summary>
    List<string>? VoiceVocabulary() =>
        _liveSongId != null && _lyrics.Songs.FirstOrDefault(s => s.Id == _liveSongId) is { } song
            ? VoiceWords.Vocabulary(song.Text) : null;

    /// <summary>
    /// O que está no telão mudou (operador, controle remoto, a própria voz): acompanha a partir daí.
    /// Chamado a cada atualização da letra.
    /// </summary>
    void VoiceSyncLive()
    {
        if (_voiceListener == null) { _voiceFollower = null; _voiceSongId = null; return; }
        var song = _liveSongId != null ? _lyrics.Songs.FirstOrDefault(s => s.Id == _liveSongId) : null;
        if (song == null)
        {
            if (_voiceSongId != null) { _voiceFollower = null; _voiceSongId = null; _voiceSongText = null; _voiceListener.SetVocabulary(null); }
            return;
        }
        double now = _voiceClock.Elapsed.TotalSeconds;
        if (song.Id != _voiceSongId || song.Text != _voiceSongText)
        {
            _voiceSongId = song.Id;
            _voiceSongText = song.Text;
            // só os slides com letra: o vazio do fim não é cantado (a antecedência não pode tirar a letra antes da hora)
            _voiceFollower = new VoiceFollower(Lyrics.Slides(song.Text).Select(s => s.Text), Math.Max(0, _liveSlide))
            { Anticipation = _voice.Anticipation };
            _voiceListener.SetVocabulary(VoiceWords.Vocabulary(song.Text));
        }
        else if (_voiceFollower != null && _liveSlide >= 0 && _liveSlide < _voiceFollower.SlideCount)
            _voiceFollower.SetCurrent(_liveSlide, now);
    }

    void OnVoiceHeard(SpeechListener from, string text, bool final)
    {
        if (from != _voiceListener) return;
        try
        {
            var f = _voiceFollower;
            // tela em branco ou no slide vazio do fim: a voz não traz a letra de volta
            if (f == null || _liveSongId != _voiceSongId || _blank || _liveSlide >= f.SlideCount) { _voiceHeard = text; return; }
            int? target = f.Hear(text, final, _voiceClock.Elapsed.TotalSeconds);
            _voiceHeard = f.Heard;
            if (target is { } slide && slide != _liveSlide && _voiceSongId != null)
                ShowSlide(_voiceSongId, slide);
        }
        catch (Exception ex) { Program.LogError("voz", ex); } // nunca derruba a projeção
    }

    void SendVoice() => Send(new
    {
        type = "voice",
        settings = _voice,
        devices = SpeechListener.Devices().Select(d => new { id = d.Id, name = d.Name }),
        model = _voiceDownload != null ? "baixando" : VoiceModelInstalled() ? "ok" : "falta",
        progress = _voiceDownload,
        status = _voiceStatus,
        ok = _voiceOk,
    });

    // ---------------- modelo de voz ----------------

    async Task DownloadVoiceModelAsync()
    {
        if (_voiceDownload != null) return;
        _voiceDownload = 0;
        SendVoice();
        string zip = Path.Combine(VoiceDir, "modelo.zip.part");
        try
        {
            Directory.CreateDirectory(VoiceDir);
            using (var resp = await VoiceHttp.GetAsync(VoiceModelUrl, HttpCompletionOption.ResponseHeadersRead))
            {
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? 33_000_000;
                await using var src = await resp.Content.ReadAsStreamAsync();
                await using var dst = File.Create(zip);
                var buf = new byte[81920];
                long done = 0;
                int read, lastPct = -1;
                while ((read = await src.ReadAsync(buf)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, read));
                    done += read;
                    int pct = (int)Math.Min(99, done * 100 / Math.Max(1, total));
                    if (pct != lastPct) { lastPct = pct; _voiceDownload = pct; SendVoice(); }
                }
            }
            await Task.Run(() => InstallVoiceModel(zip));
            Send(new { type = "notice", message = "Modelo de voz instalado." });
        }
        catch (Exception ex)
        {
            Send(new { type = "error", message = "Não consegui baixar o modelo de voz: " + ex.Message + ". Sem internet aqui? Baixe o arquivo em outro PC e use \"Importar modelo\"." });
        }
        finally
        {
            try { File.Delete(zip); } catch { }
            _voiceDownload = null;
        }
        ApplyVoice();
        SendVoice();
    }

    void ImportVoiceModel()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Modelo de voz (vosk-model-small-pt-0.3.zip)",
            Filter = "Modelo Vosk (.zip)|*.zip|Todos os arquivos|*.*",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        string file = dlg.FileName;
        _voiceDownload = 0;
        SendVoice();
        Task.Run(() => InstallVoiceModel(file)).ContinueWith(t => BeginInvokeSafe(() =>
        {
            _voiceDownload = null;
            if (t.IsFaulted) Send(new { type = "error", message = "Não consegui importar o modelo de voz: " + t.Exception!.GetBaseException().Message });
            else Send(new { type = "notice", message = "Modelo de voz instalado." });
            ApplyVoice();
            SendVoice();
        }));
    }

    /// <summary>Extrai o .zip numa pasta temporária e só troca o modelo se ele estiver completo.</summary>
    void InstallVoiceModel(string zip)
    {
        string tmp = Path.Combine(VoiceDir, "extraindo");
        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        ZipFile.ExtractToDirectory(zip, tmp);
        // o zip traz uma pasta (vosk-model-small-pt-0.3) com am/, conf/, graph/...
        string? root = Directory.EnumerateFiles(tmp, "final.mdl", SearchOption.AllDirectories).FirstOrDefault() is { } mdl
            ? Path.GetFileName(Path.GetDirectoryName(mdl)) == "am" ? Path.GetDirectoryName(Path.GetDirectoryName(mdl)) : Path.GetDirectoryName(mdl)
            : null;
        if (root == null) { Directory.Delete(tmp, true); throw new InvalidDataException("o arquivo não é um modelo de voz do Vosk"); }
        // o modelo antigo pode estar em uso: para a escuta (esperando o reconhecedor terminar) antes de trocar
        SpeechListener? old = null;
        global::Vosk.Model? oldModel = null;
        Invoke(() => { old = _voiceListener; _voiceListener = null; oldModel = _voiceModel; _voiceModel = null; });
        bool stopped = true;
        if (old != null) stopped = old.DisposeAndWait();
        if (stopped) oldModel?.Dispose();
        if (Directory.Exists(VoiceModelDir)) Directory.Delete(VoiceModelDir, true);
        Directory.Move(root, VoiceModelDir);
        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
    }
}
