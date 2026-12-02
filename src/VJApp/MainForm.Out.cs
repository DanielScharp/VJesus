using System.Text.Json;
using System.Text.Json.Nodes;
using VJApp.Control;
using VJApp.Model;

namespace VJApp;

/// <summary>
/// Saídas para outros sistemas: um slide de letra ou um clip do grid entrando no ar manda os comandos dele
/// para a grandMA2 (Telnet), por OSC ou por MIDI. Ex.: slide "Refrão" → <c>ma2: Goto Executor 1.1 Cue 3</c>;
/// próximo slide → <c>ma2: Go Executor 1.1</c>. Ajustes em Conexões; arquivo saidas.json.
/// </summary>
sealed partial class MainForm
{
    static string OutSettingsPath => Path.Combine(AppDataDir, "saidas.json");

    OutSettings _outSettings = new();
    ExternalOut? _ext;
    readonly List<object> _outLog = [];
    System.Windows.Forms.Timer? _outInfoTimer;

    /// <summary>Maior que 0: Trigger/ShowSlide não mandam comandos (recolocar o que estava no ar, reabrir um clip ao mudar ajuste).</summary>
    int _actionsMuted;

    void StartOut()
    {
        _outSettings = SafeFile.Load(OutSettingsPath, t => JsonSerializer.Deserialize<OutSettings>(t), "ajustes das saídas (grandMA2, OSC, MIDI)") ?? new();
        _ext = new ExternalOut();
        _ext.Log += (text, error) => BeginInvoke(() => AddOutLog(text, error));
        _ext.StatusChanged += () => BeginInvoke(ScheduleOutInfo);
        _ext.Apply(_outSettings);
    }

    void StopOut() => _ext?.Dispose();

    /// <summary>Manda os comandos de um slide ou clip que acabou de entrar no ar.</summary>
    void FireActions(IReadOnlyList<string>? actions, string origin)
    {
        if (_actionsMuted > 0 || actions == null || actions.Count == 0 || _ext == null) return;
        foreach (var a in actions) _ext.Fire(a, origin);
    }

    /// <summary>Reabre o clip que já está no ar (mudou um ajuste dele): não repete os comandos de luz.</summary>
    void Retrigger(int layer, int column)
    {
        _actionsMuted++;
        try { Trigger(layer, column); }
        finally { _actionsMuted--; }
    }

    void AddOutLog(string text, bool error)
    {
        _outLog.Add(new { time = DateTime.Now.ToString("HH:mm:ss"), text, error });
        if (_outLog.Count > 60) _outLog.RemoveRange(0, _outLog.Count - 60);
        ScheduleOutInfo();
    }

    /// <summary>Junta várias linhas de log numa atualização da tela.</summary>
    void ScheduleOutInfo()
    {
        if (_outInfoTimer == null)
        {
            _outInfoTimer = new System.Windows.Forms.Timer { Interval = 150 };
            _outInfoTimer.Tick += (_, _) => { _outInfoTimer.Stop(); SendOutInfo(); };
        }
        if (!_outInfoTimer.Enabled) _outInfoTimer.Start();
    }

    void SendOutInfo() => Send(new
    {
        type = "outInfo",
        settings = _outSettings,
        ma2Status = _ext?.Ma2Status ?? "desligado",
        midiOutputs = ExternalOut.MidiOutputs(),
        log = _outLog,
    });

    void OnOutMessage(string type, JsonNode msg)
    {
        switch (type)
        {
            case "outGet": SendOutInfo(); break;
            case "outSettings":
            {
                if (msg["settings"].Deserialize<OutSettings>(JsonRead) is not { } s) return;
                s.Ma2Host = s.Ma2Host?.Trim() is { Length: > 0 } h ? h : null;
                s.OscHost = s.OscHost?.Trim() is { Length: > 0 } o ? o : null;
                s.MidiDevice = string.IsNullOrWhiteSpace(s.MidiDevice) ? null : s.MidiDevice;
                if (s.Ma2Port is <= 0 or > 65535) s.Ma2Port = 30000;
                if (s.OscPort is <= 0 or > 65535) s.OscPort = 8000;
                _outSettings = s;
                SafeFile.WriteAllText(OutSettingsPath, JsonSerializer.Serialize(s));
                _ext?.Apply(s);
                if (_midi != null) _midi.IgnoreDevice = s.MidiDevice;
                SendOutInfo();
                break;
            }
            case "outTest":
                // botão "Testar" ao lado de um comando: manda agora, mesmo com os envios pausados
                if ((string?)msg["action"] is { } action)
                {
                    if (OutActions.Problem(action) is { } problem) AddOutLog($"Teste: {problem}", true);
                    else _ext?.Fire(action, "Teste", evenIfPaused: true);
                }
                break;
            case "outLogClear": _outLog.Clear(); SendOutInfo(); break;
        }
    }
}
