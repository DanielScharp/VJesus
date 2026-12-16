using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VJApp.Control;
using VJApp.Model;

namespace VJApp;

/// <summary>
/// Controle externo: OSC (UDP 7000), MIDI (com MIDI learn) e controle remoto pelo celular (http :8080).
/// Tudo passa por endereços no estilo do Resolume (veja ApplyControl), com valores 0..1.
/// </summary>
sealed partial class MainForm
{
    const int OscPort = 7000, RemotePort = 8080;

    OscServer? _osc;
    MidiInput? _midi;
    RemoteServer? _remote;
    string? _controlError;
    System.Windows.Forms.Timer? _syncTimer;

    // ---------------- Spout / NDI / link ----------------

    static string StreamSettingsPath => Path.Combine(AppDataDir, "streaming.json");
    List<StreamSend> _sends = [];
    string[] _sendsActive = [];

    void StartStreaming()
    {
        _sends = StreamSettings.Load(StreamSettingsPath).Sends ?? [];
        HookStreaming(_renderer!);
    }

    /// <summary>Liga os eventos dos envios e manda a lista atual para o motor (também quando o motor é recriado).</summary>
    void HookStreaming(Engine.Renderer r)
    {
        HookLinks(r);
        r.StreamState += ids => BeginInvoke(() => { _sendsActive = ids; SendStreaming(); });
        r.StreamError += (id, msg) => BeginInvoke(() =>
        {
            var send = _sends.Find(s => s.Id == id);
            if (send != null) send.Enabled = false;
            SaveStreamSettings();
            SendStreaming();
            UpdateLinks();
            Send(new { type = "error", message = $"{ProtocolLabel(send?.Protocol)} \"{send?.Name}\": {msg}" });
        });
        r.LinkIntervalMs = _perf.LowEnd ? 66 : 40;
        r.SetStreaming(StreamSpecs());
    }

    static string ProtocolLabel(string? protocol) => protocol switch { StreamSend.Ndi => "NDI", StreamSend.Link => "Link", _ => "Spout" };

    Engine.StreamSendSpec[] StreamSpecs() => [.. _sends.Where(s => s.Enabled).Select(s => new Engine.StreamSendSpec(
        s.Id, s.Protocol switch { StreamSend.Ndi => Engine.StreamProtocol.Ndi, StreamSend.Link => Engine.StreamProtocol.Link, _ => Engine.StreamProtocol.Spout }, s.Name,
        s.Source switch { StreamSend.SourceLyrics => Engine.StreamSource.Lyrics, StreamSend.SourceLayers => Engine.StreamSource.Layers, _ => Engine.StreamSource.All },
        [.. s.Layers], s.Transparent))];

    void SetStreaming(JsonNode? sends)
    {
        List<StreamSend>? list = null;
        try { list = sends.Deserialize<List<StreamSend>>(JsonRead); } catch { }
        _sends = StreamSettings.Normalize(list, _comp.Layers.Count);
        SaveStreamSettings();
        UpdateLinks();
        _renderer?.SetStreaming(StreamSpecs());
        SendStreaming();
    }

    void SaveStreamSettings()
    {
        SafeFile.WriteAllText(StreamSettingsPath, JsonSerializer.Serialize(new StreamSettings { Sends = _sends }));
    }

    /// <summary>Nomes dos nossos próprios envios Spout/NDI (para não aparecerem como entrada nas fontes ao vivo).</summary>
    IEnumerable<string> OwnSendNames(string protocol) =>
        _sends.Where(s => s.Protocol == protocol && _sendsActive.Contains(s.Id)).Select(s => s.Name);

    void SendStreaming() => Send(new
    {
        type = "streaming",
        sends = _sends.Select(s => new
        {
            id = s.Id, enabled = s.Enabled, protocol = s.Protocol, name = s.Name, source = s.Source,
            layers = s.Layers, transparent = s.Transparent, active = _sendsActive.Contains(s.Id),
            url = s.Protocol == StreamSend.Link ? _remote?.LinkUrl(s.Id) : null,
        }),
        // tamanho da imagem dos links (para a fonte Navegador do OBS ficar do mesmo tamanho)
        linkSize = LinkSizeForUi(),
        ndiAvailable = Engine.NdiSender.FindRuntime() != null,
    });

    int[]? LinkSizeForUi()
    {
        if (_renderer is not { } r) return null;
        var (w, h) = Engine.Renderer.LinkSize(r.RenderWidth, r.RenderHeight);
        return [w, h];
    }

    async void StartControl()
    {
        StartStreaming();
        try { StartOut(); }
        catch (Exception ex) { Program.LogError("saídas", ex); }
        try { StartVoice(); }
        catch (Exception ex) { Program.LogError("voz", ex); }
        var problems = new List<string>();
        try { _osc = new OscServer(OscPort, (a, v) => BeginInvoke(() => { NoteOsc(a, v); ApplyControl(a, v); })); }
        catch (Exception ex) { problems.Add($"OSC na porta {OscPort}: {ex.Message}"); }

        try
        {
            _midi = new MidiInput((a, v) => BeginInvoke(() => { NoteOsc(a, v); ApplyControl(a, v); }));
            _midi.Changed += () => BeginInvoke(SendControlInfo);
        }
        catch (Exception ex) { problems.Add($"MIDI: {ex.Message}"); }

        try
        {
            _remote = await RemoteServer.StartAsync(RemotePort,
                json => BeginInvoke(() => OnRemoteMessage(json)),
                RemoteSnapshot);
        }
        catch (Exception ex) { problems.Add($"Controle remoto na porta {RemotePort}: {ex.Message}"); }
        await StartPhoneCameras();

        UpdateLinks();
        SendStreaming(); // os links só têm endereço depois que o servidor web liga
        if (_midi != null) _midi.IgnoreDevice = _outSettings.MidiDevice;
        _remoteState = RemoteState();
        _controlError = problems.Count > 0 ? string.Join(" · ", problems) : null;
        SendControlInfo();
    }

    void StopControl()
    {
        _osc?.Dispose();
        _midi?.Dispose();
        StopOut();
        StopVoice();
        if (_remote != null) _ = _remote.DisposeAsync().AsTask();
        StopPhoneCameras();
    }

    // ---------------- endereços ----------------

    static readonly Regex RxClip = new(@"^/composition/layers/(\d+)/clips/(\d+)/connect$");
    static readonly Regex RxColumn = new(@"^/composition/columns/(\d+)/connect$");
    static readonly Regex RxLayerClear = new(@"^/composition/layers/(\d+)/clear$");
    static readonly Regex RxOpacity = new(@"^/composition/layers/(\d+)/video/opacity$");
    static readonly Regex RxAttack = new(@"^/attack/(\d+)$");
    static readonly Regex RxVolume = new(@"^/composition/layers/(\d+)/audio/volume$");
    static readonly Regex RxLayerFx = new(@"^/composition/layers/(\d+)/effects/(\d+)/(\w+)$");
    static readonly Regex RxMasterFx = new(@"^/composition/effects/(\d+)/(\w+)$");

    /// <summary>
    /// Aplica um comando de controle. Índices começam em 1, como no Resolume. Valores 0..1;
    /// botões disparam com valor ≥ 0.5.
    /// </summary>
    void ApplyControl(string address, float value)
    {
        if (_renderer == null) return;
        ErrorReports.Note($"controle: {address} = {value:0.##}", "controle:" + address); // fader arrastando: uma linha só
        bool press = value >= 0.5f;
        Match m;

        if ((m = RxClip.Match(address)).Success)
        {
            int l = I(m, 1), c = I(m, 2);
            if (press && l < _comp.Layers.Count && c < _comp.Columns) Trigger(l, c);
        }
        else if ((m = RxColumn.Match(address)).Success)
        {
            int c = I(m, 1);
            if (press && c < _comp.Columns)
                for (int i = 0; i < _comp.Layers.Count; i++)
                    if (_comp.Layers[i].Clips[c] != null) Trigger(i, c); else ClearLayer(i);
        }
        else if ((m = RxLayerClear.Match(address)).Success)
        {
            if (press && I(m, 1) < _comp.Layers.Count) ClearLayer(I(m, 1));
        }
        else if ((m = RxOpacity.Match(address)).Success)
        {
            int l = I(m, 1);
            if (l >= _comp.Layers.Count) return;
            _comp.Layers[l].Opacity = Math.Clamp(value, 0, 1);
            ApplyLayerParams(l);
            ScheduleSave();
        }
        else if ((m = RxAttack.Match(address)).Success)
        {
            AttackByIndex(I(m, 1), press);
            return;
        }
        else if ((m = RxVolume.Match(address)).Success)
        {
            int l = I(m, 1);
            if (l >= _comp.Layers.Count) return;
            _comp.Layers[l].Volume = Math.Clamp(value, 0, 1.5f);
            ApplyLayerParams(l);
            ScheduleSave();
        }
        else if ((m = RxLayerFx.Match(address)).Success)
        {
            int l = I(m, 1);
            if (l < _comp.Layers.Count) SetEffectParamNormalized(_comp.Layers[l].Effects, I(m, 2), m.Groups[3].Value, value);
        }
        else if ((m = RxMasterFx.Match(address)).Success)
        {
            SetEffectParamNormalized(_comp.MasterEffects, I(m, 1), m.Groups[2].Value, value);
        }
        else switch (address)
        {
            case "/composition/video/brightness": _renderer.Brightness = Math.Max(0, value); break;
            case "/composition/speed": _renderer.Speed = Math.Max(0, value) * 4; break;
            case "/composition/testcard": _renderer.ShowTestCard = press; break;
            case "/stage/timer/start": if (press) StageTimerAction("start", null, null); break;
            case "/stage/timer/pause": if (press) StageTimerAction("pause", null, null); break;
            case "/stage/timer/toggle": if (press) StageTimerAction("toggle", null, null); break;
            case "/stage/timer/reset": if (press) StageTimerAction("reset", null, null); break;
            case "/stage/mirror": SetStageMirror(press); break;
            case "/stage/alert/clear": if (press) { _stageAlert = null; SendStage(); } break;
            case "/lyrics/clear": if (press) ClearLyrics(); break;
            case "/lyrics/next": if (press) StepSlide(1); break;
            case "/lyrics/prev": if (press) StepSlide(-1); break;
            case "/culto/next": if (press) ServiceStep(1); break;
            case "/apresentacao/next": if (press) PresentationStep(-1, 1); break;
            case "/apresentacao/prev": if (press) PresentationStep(-1, -1); break;
            case "/culto/prev": if (press) ServiceStep(-1); break;
            case "/lyrics/blank": _blank = press; UpdateLyricsOutput(); break;
            case "/composition/tempocontroller/tempotap": if (press) Tap(); break;
            case "/composition/tempocontroller/resync": if (press) _renderer.ResyncBeat(); break;
            case "/composition/tempocontroller/tempo": SetBpm(value > 1 ? value : 20 + value * 280); break; // 0..1 → 20..300, ou BPM direto
            case "/composition/audio/volume": SetMasterVolume(value); break;
            case "/composition/clear": for (int i = 0; i < _comp.Layers.Count; i++) ClearLayer(i); break;
            default: return; // endereço desconhecido
        }
        ScheduleSync();
    }

    // último comando OSC recebido: a tela de Conexões mostra, para conferir se o Stream Deck/Companion está chegando
    long _lastOscSent;
    void NoteOsc(string address, float value)
    {
        long now = Environment.TickCount64;
        if (now - _lastOscSent < 150) return; // um knob girando manda muitos: a tela não precisa de todos
        _lastOscSent = now;
        Send(new { type = "oscIn", address, value, known = KnownOsc(address) });
    }

    bool KnownOsc(string a) => RxClip.IsMatch(a) || RxColumn.IsMatch(a) || RxLayerClear.IsMatch(a) || RxOpacity.IsMatch(a) || RxAttack.IsMatch(a)
        || RxVolume.IsMatch(a) || RxLayerFx.IsMatch(a) || RxMasterFx.IsMatch(a) || FixedOsc.Contains(a);

    static readonly HashSet<string> FixedOsc = [
        "/composition/video/brightness", "/composition/speed", "/composition/testcard", "/stage/timer/start", "/stage/timer/pause",
        "/stage/timer/toggle", "/stage/timer/reset", "/stage/mirror", "/stage/alert/clear", "/lyrics/clear", "/lyrics/next", "/lyrics/prev",
        "/culto/next", "/culto/prev", "/apresentacao/next", "/apresentacao/prev", "/lyrics/blank", "/composition/tempocontroller/tempotap",
        "/composition/tempocontroller/resync", "/composition/tempocontroller/tempo", "/composition/audio/volume", "/composition/clear"];

    static string? SafeLocalIp() { try { return RemoteServer.LocalIp(); } catch { return null; } }

    static int I(Match m, int group) => int.Parse(m.Groups[group].Value, CultureInfo.InvariantCulture) - 1;

    /// <summary>Muda um parâmetro de efeito a partir de um valor 0..1 (convertido para mín..máx do parâmetro).</summary>
    void SetEffectParamNormalized(List<EffectInstance> chain, int index, string param, float value)
    {
        if (index < 0 || index >= chain.Count) return;
        var inst = chain[index];
        if (param == "bypassed") { inst.Enabled = value < 0.5f; GetRun(inst).Enabled = inst.Enabled; ScheduleSave(); return; }

        var def = _effectDefs.FirstOrDefault(d => d.Id == inst.Effect);
        int pi = def?.Params.ToList().FindIndex(p => p.Id == param) ?? -1;
        if (pi < 0) return;
        var p = def!.Params[pi];
        float v = p.Min + Math.Clamp(value, 0, 1) * (p.Max - p.Min);
        if (p.Step > 0) v = MathF.Round((v - p.Min) / p.Step) * p.Step + p.Min;
        inst.Values[param] = v;
        GetRun(inst).Values[pi] = v;
        ScheduleSave();
    }

    // ---------------- sincronização com a UI e os remotos ----------------

    /// <summary>Junta várias mudanças (ex.: girar um knob MIDI) numa atualização a cada 50 ms.</summary>
    void ScheduleSync()
    {
        if (_syncTimer == null)
        {
            _syncTimer = new System.Windows.Forms.Timer { Interval = 50 };
            _syncTimer.Tick += (_, _) =>
            {
                _syncTimer.Stop();
                SendComposition(withThumbs: false);
                SendMaster();
            };
        }
        if (!_syncTimer.Enabled) _syncTimer.Start();
    }

    void SendMaster()
    {
        if (_renderer == null) return;
        Send(new { type = "master", brightness = _renderer.Brightness, speed = _renderer.Speed, testCard = _renderer.ShowTestCard });
    }

    void SendControlInfo()
    {
        Send(new
        {
            type = "control",
            oscPort = _osc?.Port,
            oscHost = SafeLocalIp(),
            remoteUrl = _remote?.Url,
            midiDevices = _midi?.DeviceNames ?? [],
            midiBindings = _midi?.Bindings.Select(b => new { address = b.Address, label = b.Label, device = b.Device }) ?? [],
            learning = _midi?.Learning,
            error = _controlError,
        });
    }

    /// <summary>Estado resumido para o controle remoto.</summary>
    string RemoteState() => JsonSerializer.Serialize(new
    {
        type = "state",
        columns = _comp.Columns,
        brightness = _renderer?.Brightness ?? 1,
        attacks = _attackLib.Attacks.Select(a => a.Name),
        layers = _comp.Layers.Select(l => new
        {
            name = l.Name,
            active = _comp.ActiveHere(l), // o que toca de outra aba (ou o fundo da letra) não acende uma célula daqui
            opacity = l.Opacity,
            clips = l.Clips.Select(c => c?.Name),
        }),
    });

    /// <summary>Último estado mandado aos celulares. A thread do servidor só lê este texto, nunca espera a tela.</summary>
    volatile string? _remoteState;

    void BroadcastRemoteState()
    {
        _remoteState = RemoteState();
        _remote?.Broadcast(_remoteState);
    }

    /// <summary>
    /// Chamado pela thread do servidor quando um celular conecta. Antes esperava a tela (Invoke): com a tela
    /// ocupada o celular ficava parado, e ao fechar o programa dava erro. Agora entrega o último estado na hora
    /// e pede à tela para conferir; se algo mudou desde então, todos recebem o estado novo logo em seguida.
    /// </summary>
    string RemoteSnapshot()
    {
        BeginInvoke(() =>
        {
            var now = RemoteState();
            if (now != _remoteState) { _remoteState = now; _remote?.Broadcast(now); }
        });
        return _remoteState ?? "{\"type\":\"state\",\"columns\":0,\"brightness\":1,\"attacks\":[],\"layers\":[]}";
    }

    void OnRemoteMessage(string json)
    {
        try
        {
            var msg = JsonNode.Parse(json);
            if ((string?)msg?["address"] is { } address)
                ApplyControl(address, (float?)msg["value"] ?? 1f);
        }
        catch { /* mensagem inválida */ }
    }
}
