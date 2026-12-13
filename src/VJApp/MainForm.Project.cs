using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VJApp.Engine;
using VJApp.Model;

namespace VJApp;

/// <summary>
/// Arquivo de projeto (.vjproj): grade de clips com efeitos, mapeamento do palco, letras (músicas,
/// cenas, estilo, transições e animações), tela de retorno e ataques. Os vídeos e imagens usados
/// são copiados para a pasta "&lt;projeto&gt; - mídia" ao lado do arquivo, então o projeto inteiro
/// pode ser levado para outro computador.
/// </summary>
sealed class ProjectFile
{
    public int Version { get; set; } = 2;
    public Composition Composition { get; set; } = Composition.CreateDefault();
    public MappingSetup Mapping { get; set; } = MappingSetup.CreateDefault();
    public LyricsLibrary? Lyrics { get; set; }
    public StageConfig? Stage { get; set; }
    public AttackLibrary? Attacks { get; set; }
    public ServiceLibrary? Service { get; set; }
}

/// <summary>Projetos (novo/abrir/salvar/salvamento automático) e presets de mapeamento.</summary>
sealed partial class MainForm
{
    const string ProjectFilter = "Projeto VJesus|*.vjproj|Todos os arquivos|*.*";
    static readonly JsonSerializerOptions ProjectJson = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    static string AppDataDir => Path.Combine(AppInfo.DataDir);
    static string PresetDir => Path.Combine(AppDataDir, "presets", "mapeamento");
    static string LastProjectFile => Path.Combine(AppDataDir, "ultimo-projeto.txt");

    string? _projectPath = File.Exists(LastProjectFile) ? File.ReadAllText(LastProjectFile).Trim() is { Length: > 0 } p && File.Exists(p) ? p : null : null;

    static string AutosaveDir => Path.Combine(AppDataDir, "autosave");

    /// <summary>Projeto passado na linha de comando, aberto quando a interface fica pronta.</summary>
    public string? StartupProject;

    readonly System.Windows.Forms.Timer _autosaveTimer = new() { Interval = 60_000 };
    string? _lastSavedHash;
    bool _saving;

    // ---- projeto numa pasta sincronizada (Google Drive, OneDrive, Dropbox) ----
    /// <summary>Conteúdo do arquivo do projeto que ESTE computador leu ou gravou por último (diferente = outro PC mexeu).</summary>
    string? _diskHash = File.Exists(ProjectSyncFile) ? File.ReadAllText(ProjectSyncFile).Trim() is { Length: > 0 } h ? h : null : null;
    (DateTime Time, long Size) _diskStamp;
    bool _startupSyncDone, _waitOffAirNoticed;
    static string ProjectSyncFile => Path.Combine(AppDataDir, "ultimo-projeto-sincronia.txt");
    const string FontsFolder = "_fontes";

    static string MediaDirFor(string projectPath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(projectPath))!, Path.GetFileNameWithoutExtension(projectPath) + " - mídia");

    // ---------------- projetos ----------------

    void NewProject()
    {
        // projeto novo: grade vazia, mantém o mapeamento do palco, as letras e o retorno atuais
        LoadState(Composition.CreateDefault(), _mapping);
        SetProjectPath(null);
        _lastSavedHash = null;
    }

    void OpenProject()
    {
        using var dlg = new OpenFileDialog { Filter = ProjectFilter, Title = "Abrir projeto" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        OpenProjectFile(dlg.FileName);
    }

    /// <param name="fromOtherPc">Aberto de novo porque outro computador mudou o arquivo (pasta do Drive/OneDrive).</param>
    void OpenProjectFile(string file, bool fromOtherPc = false)
    {
        try
        {
            var text = File.ReadAllText(file);
            var proj = JsonSerializer.Deserialize<ProjectFile>(text, ProjectJson)
                ?? throw new InvalidDataException("arquivo vazio");
            ResolveMediaPaths(proj.Composition, file);
            ImportProjectFonts(file);

            // as músicas, cenas, cultos e ataques do projeto se JUNTAM aos do computador (nada daqui é apagado);
            // projetos antigos (versão 1) não têm letras/retorno/ataques: mantém os atuais
            Dictionary<string, string> songMap = [];
            int songsAdded = 0, songsUpdated = 0, scenesAdded = 0, plansAdded = 0, attacksAdded = 0;
            if (proj.Lyrics != null)
            {
                // fundos-arquivo das letras: o caminho relativo (ou de outro computador) vira o deste, na pasta de mídia
                var projDir = Path.GetDirectoryName(Path.GetFullPath(file))!;
                var projMedia = MediaDirFor(file);
                foreach (var song in proj.Lyrics.Songs)
                    LyricsMedia.Rewrite(song, f => LyricsMedia.Locate(f, projDir, projMedia) ?? (Path.IsPathRooted(f) ? null : Path.GetFullPath(Path.Combine(projDir, f))));
                songMap = ProjectMerge.MergeLyrics(_lyrics, proj.Lyrics, out songsAdded, out songsUpdated, out scenesAdded);
                if (songsAdded + songsUpdated + scenesAdded > 0) { ScheduleLyricsSave(); SaveLyricsNow(wait: false); }
            }
            if (proj.Stage != null)
            {
                // o retorno é a aparência do projeto (um layout só, não uma lista): vem do projeto; o anterior fica no .bak
                foreach (var (k, v) in StageConfig.DefaultElements()) proj.Stage.Elements.TryAdd(k, v);
                _stage = proj.Stage;
                _stage.Save(StageConfig.DefaultPath);
            }
            if (proj.Attacks != null && (attacksAdded = ProjectMerge.MergeAttacks(_attackLib, proj.Attacks)) > 0)
                _attackLib.Save(AttackLibrary.DefaultPath);
            if (proj.Service != null)
            {
                plansAdded = ProjectMerge.MergeServices(_service, proj.Service, songMap);
                SaveService();
            }
            var merged = new ProjectMerge.Summary(songsAdded, songsUpdated, scenesAdded, plansAdded, attacksAdded);
            // as telas (projetores, recortes, LED) são de cada computador: o mapeamento de casa não pode
            // desmontar o da igreja. O do projeto só entra num computador que ainda não tem mapeamento.
            bool keepMapping = File.Exists(MappingSetup.DefaultPath) && _mapping.Screens.Count > 0;
            LoadState(proj.Composition.Normalize(), keepMapping ? _mapping : proj.Mapping.Screens.Count > 0 ? proj.Mapping : MappingSetup.CreateDefault());
            SetProjectPath(file);
            _lastSavedHash = Hash(BuildProjectJson(file));
            RememberDisk(file, Hash(text));
            _waitOffAirNoticed = false;
            SendLyricsLibrary();
            SendLyricsState();
            ApplyStageWindow();
            SendStage();
            SendAttacks();
            SendOverlay();
            _serviceCurrent = null;
            SendService();
            BroadcastRemoteState();

            int gone = RemoveMissingClips(notify: false);
            // os que sobraram sem arquivo estão numa unidade desligada (HD externo, Drive): ficam, e voltam quando ela for ligada
            var missing = AllClips(_comp)
                .Where(c => c?.Kind == ClipKind.Video && !File.Exists(c.Path)).Select(c => c!.Name).Distinct().ToList();
            if (missing.Count > 0)
                Send(new { type = "error", message = $"{missing.Count} vídeo(s)/imagem(ns) do projeto estão numa unidade desligada (HD externo, pendrive ou Drive): {string.Join(", ", missing.Take(5))}{(missing.Count > 5 ? "…" : "")}" });
            else
                Send(new { type = "notice", message = $"{(fromOtherPc ? "Projeto atualizado com o que foi feito em outro computador" : "Projeto aberto")}: {Path.GetFileNameWithoutExtension(file)}{(gone > 0 ? $" ({gone} clip(s) sem arquivo saíram do grid)" : "")}{(merged.Any ? $" · entraram {merged}" : "")}" });
        }
        catch (Exception ex)
        {
            Send(new { type = "error", message = $"Não consegui abrir o projeto: {ex.Message}" });
        }
    }

    void SaveProject(bool saveAs)
    {
        string? path = _projectPath;
        if (saveAs || path == null)
        {
            using var dlg = new SaveFileDialog
            {
                Filter = ProjectFilter, Title = "Salvar projeto", DefaultExt = "vjproj",
                FileName = path != null ? Path.GetFileName(path) : "Meu show.vjproj",
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            path = dlg.FileName;
        }
        _ = WriteProjectAsync(path, silent: false);
    }

    /// <summary>
    /// Copia para a pasta do projeto a mídia que ainda não está lá (em segundo plano: vídeos podem ser
    /// grandes) e grava o .vjproj com os caminhos relativos a essa pasta.
    /// </summary>
    async Task WriteProjectAsync(string path, bool silent)
    {
        if (_saving) return;
        // outro computador mudou o arquivo (Drive/OneDrive)? então não grava por cima sem olhar
        if (!SyncWithDisk(path)) return;
        _saving = true;
        try
        {
            var copy = PrepareMediaCopy(path);
            if (copy.Files.Count(x => !File.Exists(x.Dest)) is var n && n > 0)
                Send(new { type = "notice", message = $"Copiando {n} vídeo(s)/imagem(ns) para a pasta do projeto…" });
            await Task.Run(() => CopyMedia(copy));
            PointClipsToCopies(copy);

            var json = BuildProjectJson(path);
            await SafeFile.WriteAllTextAsync(path, json); // troca atômica e o anterior fica como .vjproj.bak
            _lastSavedHash = Hash(json);
            RememberDisk(path, Hash(json));
            if (_projectPath != path) SetProjectPath(path);
            Send(new { type = "notice", message = silent ? $"Salvo automaticamente às {DateTime.Now:HH:mm}" : $"Projeto salvo: {Path.GetFileName(path)}" });
        }
        catch (Exception ex)
        {
            Send(new { type = "error", message = $"Não consegui salvar: {ex.Message}" });
        }
        finally { _saving = false; }
    }

    /// <summary>Projeto em JSON, com os caminhos de mídia apontando para a pasta "- mídia" do projeto.</summary>
    string BuildProjectJson(string path)
    {
        var mediaName = Path.GetFileName(MediaDirFor(path));
        var names = MediaNames(path);
        var comp = JsonSerializer.Deserialize<Composition>(JsonSerializer.Serialize(_comp, ProjectJson), ProjectJson)!;
        foreach (var c in AllClips(comp))
            if (c?.Kind is ClipKind.Video or ClipKind.Presentation && !string.IsNullOrEmpty(c.Path))
            {
                var name = c.Kind == ClipKind.Video && names.TryGetValue(SafeFullPath(c.Path), out var n) ? n : Path.GetFileName(c.Path);
                c.Path = Path.Combine(mediaName, name); // relativo ao .vjproj
            }
        // fundos da letra que são arquivos (imagem/vídeo escolhidos no slide ou na música): relativos, como os do grid
        LyricsLibrary? lyrics = null;
        if (_lyrics.Songs.Any(s => LyricsMedia.Files(s).Any()))
        {
            lyrics = JsonSerializer.Deserialize<LyricsLibrary>(JsonSerializer.Serialize(_lyrics, ProjectJson), ProjectJson)!;
            foreach (var song in lyrics.Songs)
                LyricsMedia.Rewrite(song, f => Path.IsPathRooted(f) && names.TryGetValue(SafeFullPath(f), out var n) ? Path.Combine(mediaName, n) : null);
        }
        return SerializeProject(comp, lyrics);
    }

    string SerializeProject(Composition comp, LyricsLibrary? lyrics = null) => JsonSerializer.Serialize(new ProjectFile
    {
        Composition = comp, Mapping = _mapping, Lyrics = lyrics ?? _lyrics, Stage = _stage, Attacks = _attackLib, Service = _service,
    }, ProjectJson);

    /// <summary>Caminhos relativos viram absolutos; um vídeo que sumiu do lugar é procurado na pasta de mídia do projeto.</summary>
    static void ResolveMediaPaths(Composition comp, string projectFile)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(projectFile))!;
        var media = MediaDirFor(projectFile);
        foreach (var c in AllClips(comp))
        {
            if (c?.Kind == ClipKind.Presentation && !string.IsNullOrEmpty(c.Path))
            {
                // os slides ficam na pasta de apresentações do VJesus (é de lá que a interface mostra as miniaturas)
                var src = Path.IsPathRooted(c.Path) ? c.Path : Path.GetFullPath(Path.Combine(dir, c.Path));
                if (!Directory.Exists(src)) src = Path.Combine(media, Path.GetFileName(c.Path));
                var dest = Path.Combine(PresentationsDir, Path.GetFileName(c.Path));
                if (!Directory.Exists(dest) && Directory.Exists(src))
                {
                    Directory.CreateDirectory(dest);
                    foreach (var s in Directory.GetFiles(src)) File.Copy(s, Path.Combine(dest, Path.GetFileName(s)), overwrite: true);
                }
                c.Path = dest;
                continue;
            }
            if (c?.Kind != ClipKind.Video || string.IsNullOrEmpty(c.Path)) continue;
            if (!Path.IsPathRooted(c.Path)) c.Path = Path.GetFullPath(Path.Combine(dir, c.Path));
            var local = Path.Combine(media, Path.GetFileName(c.Path));
            if (!File.Exists(c.Path) && File.Exists(local)) c.Path = local;
        }
    }

    /// <summary>Clips de todas as abas (a aba aberta também está nas layers).</summary>
    static IEnumerable<Clip?> AllClips(Composition c)
    {
        c.StoreDeck();
        return c.Layers.SelectMany(l => l.Clips).Concat(c.Decks.SelectMany(d => d.Clips).SelectMany(r => r)).Distinct();
    }

    static bool IsInside(string file, string dir) =>
        Path.GetFullPath(file).StartsWith(Path.GetFullPath(dir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    static string Hash(string s) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(s)));

    /// <summary>
    /// A cada minuto, se algo mudou, grava no projeto aberto. Sem projeto aberto, guarda uma cópia de
    /// segurança em %AppData%\VJesus\autosave (com os caminhos originais dos vídeos).
    /// </summary>
    void StartAutosave()
    {
        if (_projectPath != null) try { _lastSavedHash = Hash(BuildProjectJson(_projectPath)); } catch { }
        _autosaveTimer.Tick += (_, _) =>
        {
            if (_saving) return;
            try
            {
                if (_projectPath != null)
                {
                    if (Hash(BuildProjectJson(_projectPath)) != _lastSavedHash) _ = WriteProjectAsync(_projectPath, silent: true);
                    else SyncWithDisk(_projectPath); // nada mudou aqui: só confere se outro computador mudou o arquivo
                    return;
                }
                var json = SerializeProject(_comp);
                var h = Hash(json);
                if (h == _lastSavedHash) return;
                SafeFile.WriteAllText(Path.Combine(AutosaveDir, "Sem título (automático).vjproj"), json);
                _lastSavedHash = h;
            }
            catch { /* tenta de novo no próximo minuto */ }
        };
        _autosaveTimer.Start();
    }

    /// <summary>Troca a composição e o mapeamento em uso (para tudo, recarrega o motor e a UI).</summary>
    void LoadState(Composition comp, MappingSetup mapping)
    {
        for (int i = 0; i < _comp.Layers.Count; i++) ClearLayer(i);
        _comp = comp;
        _undo.Clear(); // o que dava para desfazer era da grade anterior
        SendUndo();
        _mapping = mapping;
        ResizeEngineLayers(); // o projeto pode ter outro número de layers
        for (int i = 0; i < _comp.Layers.Count; i++) ApplyLayerParams(i);
        _renderer?.SetBpm(_comp.Bpm);
        if (_audio != null) _audio.MasterVolume = _comp.MasterVolume;
        RebuildEffectChains(resync: true);
        ApplyMapping();
        _comp.Save(Composition.DefaultPath);
        _mapping.Save(MappingSetup.DefaultPath);
        SendComposition();
        SendMapping();
        SendTempo();
    }

    void SetProjectPath(string? path)
    {
        _projectPath = path;
        Directory.CreateDirectory(AppDataDir);
        File.WriteAllText(LastProjectFile, path ?? "");
        SendProjectInfo();
    }

    void SendProjectInfo() => Send(new
    {
        type = "project",
        name = _projectPath != null ? Path.GetFileNameWithoutExtension(_projectPath) : null,
        path = _projectPath,
    });

    // ---------------- mídia e fontes do projeto ----------------

    sealed record MediaCopy(string Media, List<(string Src, string Dest)> Files, List<string> Decks, List<string> Fonts);

    static string SafeFullPath(string p) { try { return Path.GetFullPath(p); } catch { return p; } }

    /// <summary>Nome de cada vídeo/imagem do grid dentro da pasta de mídia (nomes repetidos ganham " (2)").</summary>
    Dictionary<string, string> MediaNames(string path) => ProjectMedia.AssignNames(
        AllClips(_comp).Where(c => c?.Kind == ClipKind.Video && !string.IsNullOrEmpty(c.Path) && File.Exists(c.Path)).Select(c => c!.Path!)
            .Concat(LyricsBackgroundFiles()),
        MediaDirFor(path));

    /// <summary>Imagens e vídeos escolhidos como fundo direto na letra (vão para a pasta de mídia junto com os do grid).</summary>
    IEnumerable<string> LyricsBackgroundFiles() =>
        _lyrics.Songs.SelectMany(LyricsMedia.Files).Where(f => Path.IsPathRooted(f) && File.Exists(f));

    /// <summary>O que falta copiar para a pasta do projeto (vídeos, imagens, apresentações e as fontes importadas).</summary>
    MediaCopy PrepareMediaCopy(string path)
    {
        var media = MediaDirFor(path);
        var files = MediaNames(path)
            .Where(kv => !IsInside(kv.Key, media))
            .Select(kv => (Src: kv.Key, Dest: Path.Combine(media, kv.Value)))
            .ToList(); // se o destino já existe, é o mesmo conteúdo (AssignNames nunca escolhe um diferente)
        var decks = AllClips(_comp).Where(c => c?.Kind == ClipKind.Presentation && Directory.Exists(c.Path)).Select(c => c!.Path!).Distinct().ToList();
        // as fontes importadas vão junto: sem elas a letra aparece com outra fonte no outro computador
        var fonts = Directory.Exists(FontStore.Dir)
            ? Directory.EnumerateFiles(FontStore.Dir, "*.*", SearchOption.AllDirectories).Where(IsFontFile).ToList()
            : [];
        return new MediaCopy(media, files, decks, fonts);
    }

    static bool IsFontFile(string f) =>
        f.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".otf", StringComparison.OrdinalIgnoreCase);

    static void CopyMedia(MediaCopy copy)
    {
        if (copy.Files.Count > 0 || copy.Decks.Count > 0 || copy.Fonts.Count > 0) Directory.CreateDirectory(copy.Media);
        foreach (var (src, dest) in copy.Files)
            if (!File.Exists(dest)) File.Copy(src, dest); // nunca troca um arquivo que já está lá
        // apresentações: a pasta com os slides (só se ainda não estiver lá)
        foreach (var d in copy.Decks)
        {
            var dest = Path.Combine(copy.Media, Path.GetFileName(d));
            if (Directory.Exists(dest)) continue;
            Directory.CreateDirectory(dest);
            foreach (var s in Directory.GetFiles(d)) File.Copy(s, Path.Combine(dest, Path.GetFileName(s)), overwrite: true);
        }
        if (copy.Fonts.Count > 0)
        {
            var dir = Path.Combine(copy.Media, FontsFolder);
            Directory.CreateDirectory(dir);
            foreach (var f in copy.Fonts)
            {
                var dest = Path.Combine(dir, Path.GetFileName(f));
                if (!ProjectMedia.SameContent(f, dest)) File.Copy(f, dest, overwrite: true);
            }
        }
    }

    /// <summary>
    /// Depois de copiar, os clips passam a usar a cópia da pasta do projeto: o nome escolhido para ela
    /// ("aviso-1 (2).png") fica fixo e o arquivo de lá não é copiado de novo.
    /// </summary>
    void PointClipsToCopies(MediaCopy copy)
    {
        if (copy.Files.Count == 0) return;
        var map = copy.Files.Where(x => File.Exists(x.Dest)).ToDictionary(x => x.Src, x => x.Dest, StringComparer.OrdinalIgnoreCase);
        foreach (var c in AllClips(_comp))
            if (c?.Kind == ClipKind.Video && !string.IsNullOrEmpty(c.Path) && map.TryGetValue(SafeFullPath(c.Path), out var dest))
                c.Path = dest;
        _comp.Save(Composition.DefaultPath);
        SendComposition();
        // fundos da letra também passam a usar a cópia (a data da música não muda: é o mesmo fundo)
        bool songs = false;
        foreach (var song in _lyrics.Songs)
            songs |= LyricsMedia.Rewrite(song, f => Path.IsPathRooted(f) && map.TryGetValue(SafeFullPath(f), out var d) ? d : null);
        if (songs) { ScheduleLyricsSave(); SendLyricsLibrary(); }
    }

    /// <summary>Fontes que vieram na pasta do projeto e este computador ainda não tem entram no VJesus.</summary>
    void ImportProjectFonts(string projectFile)
    {
        try
        {
            var dir = Path.Combine(MediaDirFor(projectFile), FontsFolder);
            if (!Directory.Exists(dir)) return;
            var have = Directory.Exists(FontStore.Dir)
                ? Directory.EnumerateFiles(FontStore.Dir, "*.*", SearchOption.AllDirectories).Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase)
                : new HashSet<string?>(StringComparer.OrdinalIgnoreCase);
            var missing = Directory.GetFiles(dir).Where(f => IsFontFile(f) && !have.Contains(Path.GetFileName(f))).ToList();
            if (missing.Count == 0) return;
            FontStore.Import(missing);
            FontsChanged();
        }
        catch (Exception ex) { Program.LogError("fontes do projeto", ex); }
    }

    // ---------------- projeto numa pasta sincronizada (Drive, OneDrive, Dropbox) ----------------

    /// <summary>Tem algo no telão (clip tocando ou letra no ar)? Então não troca o projeto agora.</summary>
    bool OnAir() => _comp.Layers.Any(l => l.Active >= 0) || _liveSongId != null || _liveText != null;

    /// <summary>Guarda o que este computador leu/gravou no arquivo (sobrevive a fechar o VJesus).</summary>
    void RememberDisk(string path, string hash)
    {
        _diskHash = hash;
        try { var i = new FileInfo(path); _diskStamp = (i.LastWriteTimeUtc, i.Length); } catch { }
        try { Directory.CreateDirectory(AppDataDir); File.WriteAllText(ProjectSyncFile, hash); } catch { }
    }

    /// <summary>
    /// Antes de gravar o projeto aberto: se outro computador mudou o arquivo (pasta do Drive/OneDrive),
    /// abre a versão dele (se aqui nada mudou e nada está no ar) ou junta as músicas e cultos dele e guarda
    /// a versão dele como cópia (se os dois mudaram). Retorna false quando não é para gravar agora.
    /// </summary>
    bool SyncWithDisk(string path)
    {
        if (!string.Equals(path, _projectPath, StringComparison.OrdinalIgnoreCase) || _diskHash == null || !File.Exists(path)) return true;
        FileInfo info;
        try { info = new FileInfo(path); } catch { return true; }
        if ((info.LastWriteTimeUtc, info.Length) == _diskStamp) return true; // ninguém mexeu desde a última olhada
        string text;
        try { text = File.ReadAllText(path); }
        catch { return false; } // o Drive está gravando o arquivo agora: tenta no próximo minuto
        var disk = Hash(text);
        bool localChanged = Hash(BuildProjectJson(path)) != _lastSavedHash;
        switch (ProjectMedia.OnExternalChange(disk, _diskHash, localChanged, OnAir()))
        {
            case ProjectMedia.ExternalAction.Reload:
                OpenProjectFile(path, fromOtherPc: true);
                return false;
            case ProjectMedia.ExternalAction.WaitOffAir:
                if (!_waitOffAirNoticed)
                    Send(new { type = "notice", message = "O projeto foi mudado em outro computador. As mudanças entram quando nada estiver no telão." });
                _waitOffAirNoticed = true;
                return false;
            case ProjectMedia.ExternalAction.Conflict:
                MergeFromOtherPc(path, text, disk);
                return true;
            default:
                _diskStamp = (info.LastWriteTimeUtc, info.Length);
                return true;
        }
    }

    /// <summary>Os dois computadores mudaram o projeto: fica a grade daqui, entram as músicas/cultos/ataques de lá e a versão de lá vira uma cópia.</summary>
    void MergeFromOtherPc(string path, string text, string diskHash)
    {
        try
        {
            var other = JsonSerializer.Deserialize<ProjectFile>(text, ProjectJson) ?? throw new InvalidDataException("arquivo vazio");
            var copy = ProjectMedia.ConflictCopyPath(path, DateTime.Now);
            SafeFile.WriteAllText(copy, text);
            Dictionary<string, string> songMap = [];
            if (other.Lyrics != null)
            {
                songMap = ProjectMerge.MergeLyrics(_lyrics, other.Lyrics, out var a, out var u, out var sc);
                if (a + u + sc > 0) { ScheduleLyricsSave(); SaveLyricsNow(wait: false); SendLyricsLibrary(); }
            }
            if (other.Attacks != null && ProjectMerge.MergeAttacks(_attackLib, other.Attacks) > 0) { _attackLib.Save(AttackLibrary.DefaultPath); SendAttacks(); }
            if (other.Service != null && ProjectMerge.MergeServices(_service, other.Service, songMap) > 0) { SaveService(); SendService(); }
            _diskHash = diskHash;
            Send(new { type = "notice", message = $"O projeto também foi mudado em outro computador. Ficou a grade deste PC, as músicas e cultos de lá foram juntados, e a versão de lá está em \"{Path.GetFileName(copy)}\" (Projeto → Abrir)." });
        }
        catch (Exception ex)
        {
            Program.LogError("juntar projeto de outro computador", ex);
            Send(new { type = "error", message = $"O projeto foi mudado em outro computador e não consegui juntar: {ex.Message}" });
        }
    }

    /// <summary>
    /// Quando a tela abre: se o arquivo do projeto mudou desde a última vez que este computador o viu
    /// (foi salvo no outro PC e o Drive trouxe), abre essa versão em vez da grade que tinha ficado aqui.
    /// </summary>
    void SyncProjectOnStartup()
    {
        if (_startupSyncDone) return;
        _startupSyncDone = true;
        var path = _projectPath;
        if (path == null || !File.Exists(path)) return;
        try
        {
            var disk = Hash(File.ReadAllText(path));
            if (_diskHash != null && disk != _diskHash) OpenProjectFile(path, fromOtherPc: true);
            else RememberDisk(path, disk);
        }
        catch (Exception ex) { Program.LogError("conferir projeto ao abrir", ex); }
    }

    /// <summary>Fechando: grava o que mudou no último minuto, para o outro computador receber tudo.</summary>
    void SaveProjectOnClose()
    {
        var path = _projectPath;
        if (path == null || _saving) return;
        try
        {
            if (Hash(BuildProjectJson(path)) == _lastSavedHash) return;
            if (!SyncWithDisk(path)) return;
            var copy = PrepareMediaCopy(path);
            CopyMedia(copy);
            PointClipsToCopies(copy);
            var json = BuildProjectJson(path);
            SafeFile.WriteAllText(path, json);
            _lastSavedHash = Hash(json);
            RememberDisk(path, _lastSavedHash);
        }
        catch (Exception ex) { Program.LogError("salvar projeto ao fechar", ex); }
    }

    // ---------------- presets de mapeamento ----------------

    static string PresetPath(string name) =>
        Path.Combine(PresetDir, string.Concat(name.Split(Path.GetInvalidFileNameChars())).Trim() + ".json");

    void SaveMappingPreset(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        Directory.CreateDirectory(PresetDir);
        _mapping.Save(PresetPath(name));
        SendPresets();
        Send(new { type = "notice", message = $"Preset \"{name.Trim()}\" salvo" });
    }

    void LoadMappingPreset(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || !File.Exists(PresetPath(name))) return;
        _mapping = MappingSetup.LoadOrDefault(PresetPath(name));
        ApplyMapping();
        _mapping.Save(MappingSetup.DefaultPath);
        SendMapping();
    }

    void DeleteMappingPreset(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        if (File.Exists(PresetPath(name))) File.Delete(PresetPath(name));
        SendPresets();
    }

    void SendPresets() => Send(new
    {
        type = "presets",
        list = Directory.Exists(PresetDir)
            ? Directory.GetFiles(PresetDir, "*.json").Select(Path.GetFileNameWithoutExtension).Order().ToArray()
            : [],
    });
}

/// <summary>Atalho do VJesus na área de trabalho (criado uma vez; se a pessoa apagar, não volta).</summary>
sealed partial class MainForm
{
    static void EnsureDesktopShortcut()
    {
        try
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var flag = Path.Combine(AppDataDir, "atalho-criado.txt");
            var lnk = Path.Combine(desktop, $"{AppInfo.Name}.lnk");
            var exe = Environment.ProcessPath;
            if (exe == null) return;
            // o programa se chamava VJApp: troca o atalho antigo pelo novo (o antigo aponta para VJApp.exe)
            var oldLnk = Path.Combine(desktop, "VJApp.lnk");
            bool renamed = File.Exists(oldLnk);
            if (renamed) File.Delete(oldLnk);
            if (File.Exists(lnk) || (File.Exists(flag) && !renamed)) return;
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic sc = shell.CreateShortcut(lnk);
            sc.TargetPath = exe;
            sc.WorkingDirectory = Path.GetDirectoryName(exe);
            sc.IconLocation = exe + ",0";
            sc.Description = "VJesus: VJ, projection mapping, letras e Bíblia";
            sc.Save();
            Directory.CreateDirectory(AppDataDir);
            File.WriteAllText(flag, lnk);
        }
        catch { /* sem atalho não impede o programa */ }
    }
}

sealed partial class MainForm
{
    /// <summary>Duplo clique num .vjproj abre no VJesus (registro só do usuário, aponta para este .exe).</summary>
    static void RegisterProjectFileType()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (exe == null) return;
            using var ext = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Classes\.vjproj");
            ext.SetValue("", "VJesus.Projeto");
            using var type = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Classes\VJesus.Projeto");
            type.SetValue("", "Projeto VJesus");
            using var icon = type.CreateSubKey("DefaultIcon");
            icon.SetValue("", $"\"{exe}\",0");
            using var cmd = type.CreateSubKey(@"shell\open\command");
            cmd.SetValue("", $"\"{exe}\" \"%1\"");
        }
        catch { /* sem associação, o Abrir… continua funcionando */ }
    }
}
