using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace VJApp;

/// <summary>
/// Menu → Erros e travamentos: o que deu errado neste computador (agrupado, com as ações antes de cada erro),
/// relatório para mandar ao desenvolvedor e a permissão para o envio automático. Também anota as ações da
/// pessoa (cliques, atalhos, OSC/MIDI, clips e letras no ar) para cada erro dizer o que estava sendo feito.
/// </summary>
sealed partial class MainForm
{
    /// <summary>Mensagens da interface que chegam várias vezes por segundo sozinhas (não são ações da pessoa).</summary>
    static readonly HashSet<string> QuietMessages =
    [
        "previewSize", "clipPreviewInfo", "libraryThumbs", "performanceGet", "kineticChunk", "kineticFrame", "kineticBegin",
        "kineticEnd", "outputPreview", "previewRender", "errorsGet", "uiError", "trashGet", "outGet", "holyricsGet", "libraryGet",
    ];
    /// <summary>Campos pequenos que ajudam a saber onde foi o clique (sem textos de letra nem caminhos).</summary>
    static readonly string[] ActionFields = ["layer", "column", "target", "index", "slide", "direction", "on", "mode", "enabled", "param", "value", "deckId"];

    /// <summary>Chamado quando a janela aparece: liga o vigia de travamento e manda os erros guardados.</summary>
    internal void StartDiagnostics()
    {
        try
        {
            ErrorReports.LiveState = DescribeLive;
            ErrorReports.SystemInfo = DescribeSystem;
            ErrorReports.Changed += () => BeginInvoke(SendErrorsBadge);
            ErrorReports.StartWatchdog(a => BeginInvoke(a));
            // manda o que ficou guardado (sem internet antes, ou a queda da última vez), sem pesar na abertura
            ErrorReports.SendSoon(30_000);
        }
        catch (Exception ex) { Program.LogError("diagnóstico", ex); }
    }

    void NoteUiMessage(string? type, JsonNode msg)
    {
        if (type == null || QuietMessages.Contains(type)) return;
        try
        {
            var parts = new List<string>();
            if (msg is JsonObject obj)
                foreach (var f in ActionFields)
                    if (obj[f] is JsonValue v && v.ToString() is { Length: > 0 and < 40 } s) parts.Add($"{f}={s}");
            // o mesmo controle sendo arrastado (fader, efeito) vira uma linha só
            string key = "tela:" + type + (msg["param"] ?? msg["index"])?.ToString() + msg["layer"]?.ToString();
            ErrorReports.Note("tela: " + type + (parts.Count > 0 ? " " + string.Join(" ", parts) : ""), key);
        }
        catch { }
    }

    void OnErrorsMessage(string type, JsonNode msg)
    {
        switch (type)
        {
            case "errorsGet": SendErrors(); break;
            case "errorsSeen": ErrorReports.MarkSeen(); SendErrorsBadge(); break;
            case "errorsClear": ErrorReports.Clear(); SendErrors(); break;
            case "errorsFolder":
                try
                {
                    var target = File.Exists(ErrorReports.LogPath) ? $"/select,\"{ErrorReports.LogPath}\"" : $"\"{AppInfo.DataDir}\"";
                    Process.Start("explorer.exe", target);
                }
                catch (Exception ex) { Send(new { type = "error", message = "Não consegui abrir a pasta: " + ex.Message }); }
                break;
            case "errorsExport":
                try
                {
                    var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                    var path = Path.Combine(Directory.Exists(desktop) ? desktop : AppInfo.DataDir, $"VJesus-erros-{DateTime.Now:yyyy-MM-dd-HHmm}.zip");
                    ErrorReports.ExportZip(path);
                    Process.Start("explorer.exe", $"/select,\"{path}\"");
                    Send(new { type = "notice", message = $"Relatório salvo na Área de Trabalho: {Path.GetFileName(path)}" });
                }
                catch (Exception ex) { Send(new { type = "error", message = "Não consegui salvar o relatório: " + ex.Message }); }
                break;
            case "errorsReport": Send(new { type = "errorsReport", text = ErrorReports.BuildReport() }); break;
            case "errorsRemote":
                ErrorReports.SetRemote((bool?)msg["on"] == true);
                SendErrors();
                break;
            case "errorsTest":
                // erro de verdade (com pilha), para conferir a lista e, com o envio ligado, se chega no painel
                try { throw new InvalidOperationException("Erro de teste gerado pelo botão em Erros e travamentos (pode ignorar)"); }
                catch (Exception ex) { ErrorReports.Record("teste", ex); }
                _ = Task.Run(async () => { await ErrorReports.FlushAsync(); BeginInvoke(SendErrors); });
                SendErrors();
                break;
            case "errorsSendNow":
                _ = Task.Run(async () => { await ErrorReports.FlushAsync(); BeginInvoke(SendErrors); });
                break;
        }
    }

    void SendErrorsBadge()
    {
        var seen = ErrorReports.LoadSettings().SeenUntil;
        var entries = ErrorReports.ReadAll();
        Send(new { type = "errorsBadge", unseen = entries.Count(e => e.Time > seen), total = entries.Count, ask = ErrorReports.RemoteConfigured && ErrorReports.LoadSettings().Remote == null });
    }

    void SendErrors()
    {
        var entries = ErrorReports.ReadAll();
        var s = ErrorReports.LoadSettings();
        Send(new
        {
            type = "errors",
            groups = ErrorReports.Groups(entries).Take(100).Select(g => new
            {
                g.Fingerprint, g.Title, g.Where, g.Level, g.Count, g.First, g.Last, g.Versions,
                latest = new
                {
                    g.Latest.Time, g.Latest.Version, g.Latest.Details, g.Latest.Live, system = g.Latest.Computer, g.Latest.UptimeSeconds,
                    actions = g.Latest.Actions.Select(a => new { a.Time, a.Text, a.Count }),
                },
            }),
            total = entries.Count,
            folder = AppInfo.DataDir,
            remote = new
            {
                configured = ErrorReports.RemoteConfigured,
                on = s.Remote,
                pending = ErrorReports.PendingCount(),
                lastSent = s.LastSent,
                lastError = s.LastError,
                id = s.InstallId[..8],
            },
            seenUntil = s.SeenUntil,
        });
    }

    /// <summary>O que está no ar, em uma linha (para cada erro). Pode ser chamado de qualquer thread.</summary>
    string? DescribeLive()
    {
        var parts = new List<string>();
        try
        {
            var layers = _comp.Layers;
            for (int i = 0; i < layers.Count; i++)
                if (layers[i].PlayingClip is { } c)
                    parts.Add($"layer {i + 1}: {c.Kind.ToString().ToLowerInvariant()} \"{(c.Path != null && c.Kind == Model.ClipKind.Video ? Path.GetFileName(c.Path) : c.Name)}\"");
        }
        catch { }
        try
        {
            if (_liveSongId is { } id && _lyrics.Songs.FirstOrDefault(s => s.Id == id) is { } song) parts.Add($"letra \"{song.Title}\" slide {_liveSlide + 1}");
            else if (_liveBible != null) parts.Add("Bíblia no ar");
            else if (_liveText != null) parts.Add("texto rápido no ar");
            if (_panicOn) parts.Add("tela de pânico ligada");
            if (_projectPath != null) parts.Add($"projeto \"{Path.GetFileNameWithoutExtension(_projectPath)}\"");
        }
        catch { }
        return parts.Count > 0 ? string.Join(" · ", parts) : "nada no ar";
    }

    /// <summary>O computador, em uma linha. Pode ser chamado de qualquer thread.</summary>
    string? DescribeSystem()
    {
        var parts = new List<string> { RuntimeInformation.OSDescription.Trim() };
        try
        {
            parts.Add($"{Environment.ProcessorCount} núcleos");
            var mem = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
            if (mem > 0) parts.Add($"{mem / 1073741824.0:0.#} GB de RAM");
            if (_sysMon.Cpu >= 0) parts.Add($"processador {_sysMon.Cpu:0}%");
            if (_sysMon.Ram >= 0) parts.Add($"RAM em uso {_sysMon.Ram:0}%");
            parts.Add($"VJesus usando {Environment.WorkingSet / 1048576} MB");
            if (_renderer?.DeviceLevel is { Length: > 0 } dl) parts.Add(dl);
            if (_sysMon.VramInfo is { Length: > 0 } vi) parts.Add(vi);
            if (_perf.LowEnd) parts.Add("modo computador fraco");
            parts.Add($"{Screen.AllScreens.Length} tela(s)");
            parts.Add(IsInstalled ? "instalado" : "portátil");
        }
        catch { }
        return string.Join(" · ", parts);
    }
}
