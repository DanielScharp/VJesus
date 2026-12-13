using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using VJApp.Engine;
using VJApp.Model;

namespace VJApp;

/// <summary>
/// Janela de controle: hospeda a UI React no WebView2 e faz a ponte entre a UI, o modelo
/// da composição e o motor de render.
/// </summary>
sealed partial class MainForm : Form
{
    const string UiHost = "app.vj";
    const string VideoFilter =
        "Vídeos, imagens e apresentações|*.mov;*.mp4;*.avi;*.mkv;*.webm;*.m4v;*.wmv;*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp;*.pptx;*.ppt;*.ppsx;*.pps;*.pdf|Todos os arquivos|*.*";

    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    WebView2 _web = new() { Dock = DockStyle.Fill };
    readonly System.Windows.Forms.Timer _playbackTimer = new() { Interval = 100 };
    Composition _comp = Composition.LoadOrDefault(Composition.DefaultPath);
    VideoPlayer?[] _players;
    readonly ConcurrentDictionary<string, string?> _thumbs = new();
    Renderer? _renderer;
    /// <summary>Uso geral de CPU, RAM e memória de vídeo, mostrado ao lado do FPS.</summary>
    readonly SystemMonitor _sysMon = new();

    // efeitos: biblioteca carregada da pasta Shaders/Effects (recarrega ao editar um .hlsl)
    readonly string _effectDir = EffectLibrary.FindDirectory();
    List<EffectDef> _effectDefs = [];
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<EffectInstance, EffectRun> _runs = [];
    readonly FileSystemWatcher? _effectWatcher;
    readonly System.Windows.Forms.Timer _effectReloadTimer = new() { Interval = 300 };
    readonly System.Windows.Forms.Timer _saveTimer = new() { Interval = 500 };

    public MainForm()
    {
        Text = AppInfo.Name;
        Icon = AppInfo.Icon;
        ClientSize = new Size(1400, 900);
        Controls.Add(_web);
        _players = new VideoPlayer?[_comp.Layers.Count];
        _playbackTimer.Tick += (_, _) => { CheckClipEnds(); SendPlayback(); SaveLiveState(); PublishLive(); };
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); _comp.Save(Composition.DefaultPath); };
        _effectReloadTimer.Tick += (_, _) => { _effectReloadTimer.Stop(); LoadEffects(); };

        if (Directory.Exists(_effectDir))
        {
            _effectWatcher = new FileSystemWatcher(_effectDir, "*.hlsl") { EnableRaisingEvents = true };
            FileSystemEventHandler restart = (_, _) => BeginInvoke(() => { _effectReloadTimer.Stop(); _effectReloadTimer.Start(); });
            _effectWatcher.Changed += restart;
            _effectWatcher.Created += restart;
            _effectWatcher.Deleted += restart;
            _effectWatcher.Renamed += (s, e) => restart(s, e);
        }
        PlaceMainWindowOnPrimary();
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        BeginSession();
        KeepAwake(true);

        var errors = new List<string>();
        _effectDefs = EffectLibrary.Load(_effectDir, errors);

        CreateRenderer(_comp.Bpm);
        StartAudio();
        ApplyStageWindow();
        HookDisplayEvents();

        if (!await InitWebViewAsync()) return;
        LoadPerformance();
        LoadClicker();
        StartHolyrics();
        _playbackTimer.Start();
        StartAutosave();
        EnsureDesktopShortcut();
        RegisterProjectFileType();
        StartControl();
        StartOverlay();
        StartPanic();
        StartUpdateCheck();
        StartCarousels();
    }

    /// <summary>Liga a tela de controle (WebView2). Também usado para recriar a tela se ela cair, sem mexer no telão.</summary>
    async Task<bool> InitWebViewAsync()
    {
        try { await _web.EnsureCoreWebView2Async(await AppInfo.WebViewEnvironment()); }
        catch (Microsoft.Web.WebView2.Core.WebView2RuntimeNotFoundException)
        {
            // computador sem o WebView2 (Windows 10 antigo): explica e abre a página de download
            var r = MessageBox.Show(this,
                "Falta o componente \"Microsoft Edge WebView2\", que desenha as telas do VJesus.\n\n" +
                "Clique em OK para abrir a página da Microsoft, baixe o \"Evergreen Bootstrapper\", instale e abra o VJesus de novo.",
                AppInfo.Name, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning);
            if (r == DialogResult.OK)
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    "https://developer.microsoft.com/microsoft-edge/webview2/#download") { UseShellExecute = true });
            Close();
            return false;
        }
        var core = _web.CoreWebView2;
        core.WebMessageReceived += OnWebMessage;
        core.ProcessFailed += (_, ev) => BeginInvoke(() => OnWebProcessFailed(ev.ProcessFailedKind));
        SetupMediaPreviewServer(core);
        // links externos (ex.: endereço do controle remoto) abrem no navegador padrão
        core.NewWindowRequested += (_, ev) =>
        {
            ev.Handled = true;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ev.Uri) { UseShellExecute = true });
        };

        // VJ_UI_DEV=1 usa o servidor do Vite (hot reload); senão, a UI compilada em ui/
        if (Environment.GetEnvironmentVariable("VJ_UI_DEV") == "1")
        {
            core.Navigate("http://localhost:5173");
        }
        else
        {
            string dist = Path.Combine(AppContext.BaseDirectory, "ui");
            core.SetVirtualHostNameToFolderMapping(UiHost, dist, CoreWebView2HostResourceAccessKind.Allow);
            // fontes importadas (para a prévia das letras usar as mesmas fontes do telão)
            Directory.CreateDirectory(VJApp.Engine.FontStore.Dir);
            core.SetVirtualHostNameToFolderMapping("fonts.vj", VJApp.Engine.FontStore.Dir, CoreWebView2HostResourceAccessKind.Allow);
            // slides das apresentações (miniaturas na barra de apresentação)
            Directory.CreateDirectory(PresentationsDir);
            core.SetVirtualHostNameToFolderMapping("slides.vj", PresentationsDir, CoreWebView2HostResourceAccessKind.Allow);
            core.Navigate($"https://{UiHost}/index.html");
        }
        return true;
    }

    // ---------------- mensagens da UI ----------------

    void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        JsonNode? msg;
        try { msg = JsonNode.Parse(e.WebMessageAsJson); }
        catch (Exception ex) { Program.LogError("tela (mensagem inválida)", ex); return; }
        if (msg is null) return;
        var type = (string?)msg["type"];
        NoteUiMessage(type, msg); // cada erro diz o que a pessoa estava fazendo
        if (type == "uiError") { ErrorReports.RecordUiError(e.WebMessageAsJson); return; }
        if (_renderer is null) return;
        // um clique que dá erro é anotado (com qual ação foi) e o programa continua
        try { HandleWebMessage(msg, e); }
        catch (Exception ex) { Program.LogError($"tela ({type})", ex); }
    }

    void HandleWebMessage(JsonNode msg, CoreWebView2WebMessageReceivedEventArgs e)
    {

        int L() => (int)msg["layer"]!;
        int C() => (int)msg["column"]!;

        if (OnPhoneCamMessage((string?)msg["type"], msg)) return;
        switch ((string?)msg["type"])
        {
            case "hello":
                if (StartupProject is { } startup)
                {
                    StartupProject = null; // VJesus.exe "show.vjproj" (duplo clique no arquivo)
                    _startupSyncDone = true; // o projeto pedido é aberto do arquivo, então já vem atualizado
                    BeginInvoke(() => OpenProjectFile(startup));
                }
                else BeginInvoke(SyncProjectOnStartup); // o projeto foi salvo no outro computador (Drive)? abre a versão nova
                BeginInvoke(() => RemoveMissingClips(notify: true)); // clips sem arquivo saem do grid
                Send(new
                {
                    type = "displays",
                    list = Screen.AllScreens.Select((s, i) => new
                    {
                        index = i,
                        name = s.DeviceName.Replace(@"\\.\", ""),
                        width = s.Bounds.Width,
                        height = s.Bounds.Height,
                        primary = s.Primary,
                    }),
                });
                SendShortcuts();
                SendEffectLibrary();
                SendComposition();
                SendMapping();
                SendProjectInfo();
                SendPresets();
                SendControlInfo();
                SendMaster();
                SendStreaming();
                SendTempo();
                SendLyricsLibrary();
                SendLyricsState();
                SendFonts();
                WarmUpKinetic();
                // pastas do computador / Google Drive: escuta as mudanças e relê o que mudou com o programa fechado
                if (_library.Folders.Count > 0) BeginInvoke(() => { UpdateLibraryWatchers(); SyncLibrarySources(); });
                SendStage();
                SendAttacks();
                SendOverlay();
                SendService();
                SendUpdate();
                SendCarousels();
                Send(new { type = "ledTest", mode = _ledTest });
                SendPerformance();
                ApplyAppearance();
                SendPanic();
                SendHolyrics();
                RecoverLiveState();
                SendFileProblems();
                SendErrorsBadge(); // contagem de erros novos no menu e a pergunta sobre o envio
                if (_renderer?.DeviceNotice is { } gpuNotice) Send(new { type = "error", message = gpuNotice });
                break;

            case "tap": Tap(); break;
            case "clipPreviewInfo":
                SendClipPreviewInfo(msg);
                break;

            case "libraryDrop":
                // pastas ou arquivos arrastados do Explorer para a biblioteca
                LibraryDrop(e.AdditionalObjects?.OfType<CoreWebView2File>().Select(f => f.Path).ToArray() ?? [], (string?)msg["folder"]);
                break;

            case var lyricsType when lyricsType?.StartsWith("lyrics") == true: OnLyricsMessage(lyricsType, msg); break;
            case var stageType when stageType?.StartsWith("stage") == true: OnStageMessage(stageType, msg); break;
            case var bibleType when bibleType?.StartsWith("bible") == true: OnBibleMessage(bibleType, msg); break;
            case var fontType when fontType?.StartsWith("fonts") == true: OnFontMessage(fontType, msg); break;
            case var overlayType when overlayType?.StartsWith("overlay") == true: OnOverlayMessage(overlayType, msg); break;
            case var carouselType when carouselType?.StartsWith("carousel") == true: OnCarouselMessage(carouselType, msg); break;
            case var voiceType when voiceType?.StartsWith("voice") == true: OnVoiceMessage(voiceType, msg); break;
            case "ledTest": OnLedTestMessage(msg); break;
            case "outGet" or "outSettings" or "outTest" or "outLogClear": OnOutMessage((string)msg["type"]!, msg); break;
            case var hrType when hrType?.StartsWith("holyrics") == true: OnHolyricsMessage(hrType, msg); break;
            case var kinType when kinType?.StartsWith("kinetic") == true: OnKineticMessage(kinType, msg); break;
            case var checkType when checkType?.StartsWith("check") == true: OnCheckMessage(checkType, msg); break;
            case var libType when libType?.StartsWith("library") == true: OnLibraryMessage(libType, msg); break;
            case var panicType when panicType?.StartsWith("panic") == true: OnPanicMessage(panicType, msg); break;
            case var perfType when perfType?.StartsWith("performance") == true: OnPerformanceMessage(perfType, msg); break;
            case var errType when errType?.StartsWith("errors") == true: OnErrorsMessage(errType, msg); break;
            case "appearanceSet": OnAppearanceMessage(msg); break;
            case "undo": Undo(); break;
            case "trashGet" or "trashRestore" or "trashEmpty": OnTrashMessage((string)msg["type"]!, msg); break;
            case "clipCopy" or "clipPaste" or "clipDuplicate" or "clipClipboardGet": OnClipCopyMessage((string)msg["type"]!, msg); break;
            case "clipsRemove" or "clipsMove": OnClipsSelectionMessage((string)msg["type"]!, msg); break;
            case "outputPreview": SetOutputPreview((string?)msg["screenId"]); break;
            // teste do religamento do motor (só com VJ_TEST=1): simula a placa de vídeo caindo
            case "engineRestartTest" when Environment.GetEnvironmentVariable("VJ_TEST") == "1": RestartRenderer(new Exception("teste")); break;
            case "blendTest": if (_renderer != null) _renderer.BlendTest = Math.Clamp((int?)msg["mode"] ?? 0, 0, 3); break;
            case "previewSize": SetPreviewWidth((int?)msg["width"] ?? 960); break;
            case var presType when presType?.StartsWith("presentation") == true: OnPresentationMessage(presType, msg); break;
            case var serviceType when serviceType?.StartsWith("service") == true: OnServiceMessage(serviceType, msg); break;
            case var updateType when updateType?.StartsWith("update") == true: OnUpdateMessage(updateType, msg); break;
            case "previewRender": _ = RenderPreviewAsync(msg); break;
            case var scType when scType?.StartsWith("shortcuts") == true: OnShortcutsMessage(scType, msg); break;
            case var attackType when attackType?.StartsWith("attack") == true: OnAttackMessage(attackType, msg); break;
            case "setBpm": SetBpm((float)msg["bpm"]!); break;
            case "beatResync": _renderer.ResyncBeat(); break;
            case "setMasterVolume": SetMasterVolume((float)msg["volume"]!); break;

            case "learnStart": _midi?.StartLearn((string)msg["address"]!); break;
            case "learnCancel": _midi?.CancelLearn(); break;
            case "setStreaming": SetStreaming(msg["sends"]); break;
            case "midiUnbind": _midi?.RemoveBinding((string)msg["address"]!); break;
            case "midiClear": _midi?.ClearBindings(); break;

            case "setMapping":
                SetMapping(msg["mapping"]!);
                break;

            case "projectNew": NewProject(); break;
            case "projectOpen": OpenProject(); break;
            case "projectSave": SaveProject(saveAs: false); break;
            case "projectSaveAs": SaveProject(saveAs: true); break;
            case "presetSave": SaveMappingPreset((string?)msg["name"]); break;
            case "presetLoad": LoadMappingPreset((string?)msg["name"]); break;
            case "presetDelete": DeleteMappingPreset((string?)msg["name"]); break;

            case "effectAdd":
            {
                var def = _effectDefs.FirstOrDefault(d => d.Id == (string?)msg["effect"]);
                if (def == null) break;
                Chain((int)msg["target"]!).Add(new EffectInstance
                {
                    Effect = def.Id,
                    Values = def.Params.ToDictionary(p => p.Id, p => p.Default),
                });
                EffectsChanged();
                break;
            }

            case "effectRemove":
            {
                var chain = Chain((int)msg["target"]!);
                int i = (int)msg["index"]!;
                if (i >= 0 && i < chain.Count) chain.RemoveAt(i);
                EffectsChanged();
                break;
            }

            case "effectMove":
            {
                var chain = Chain((int)msg["target"]!);
                int i = (int)msg["index"]!, j = i + (int)msg["direction"]!;
                if (i < 0 || j < 0 || i >= chain.Count || j >= chain.Count) break;
                (chain[i], chain[j]) = (chain[j], chain[i]);
                EffectsChanged();
                break;
            }

            case "effectToggle":
            {
                var inst = Chain((int)msg["target"]!)[(int)msg["index"]!];
                inst.Enabled = (bool)msg["enabled"]!;
                GetRun(inst).Enabled = inst.Enabled;
                ScheduleSave();
                break;
            }

            case "effectParam":
            {
                // atualiza só o valor (sem reconstruir a cadeia) para o slider ficar fluido
                var inst = Chain((int)msg["target"]!)[(int)msg["index"]!];
                string param = (string)msg["param"]!;
                float value = (float)msg["value"]!;
                inst.Values[param] = value;
                var def = _effectDefs.FirstOrDefault(d => d.Id == inst.Effect);
                int pi = def?.Params.ToList().FindIndex(p => p.Id == param) ?? -1;
                if (pi >= 0) GetRun(inst).Values[pi] = value;
                ScheduleSave();
                break;
            }

            case "setMaster":
                if (msg["brightness"] is JsonNode b) _renderer.Brightness = (float)b;
                if (msg["speed"] is JsonNode s) _renderer.Speed = (float)s;
                if (msg["testCard"] is JsonNode t) _renderer.ShowTestCard = (bool)t;
                break;

            case "browseClip":
                using (var dlg = new OpenFileDialog { Filter = VideoFilter, Title = "Escolher vídeo(s)", Multiselect = true })
                {
                    if (dlg.ShowDialog(this) == DialogResult.OK) PlaceFiles(L(), C(), dlg.FileNames);
                }
                break;

            case "dropFiles":
                // arquivos arrastados do Explorer chegam como objetos adicionais (CoreWebView2File)
                var paths = e.AdditionalObjects?.OfType<CoreWebView2File>().Select(f => f.Path).ToArray() ?? [];
                PlaceFiles(L(), C(), paths);
                break;

            case "listLiveSources":
            {
                // nossos próprios envios não aparecem como entrada (lidos aqui, na thread da tela)
                var ownSpout = OwnSendNames("spout").ToHashSet();
                var ownNdi = OwnSendNames("ndi").ToList();
                Task.Run(() =>
                {
                    var cameras = VideoPlayer.ListCameras();
                    var spout = SpoutReceiver.ListSenders().Where(n => !ownSpout.Contains(n)).ToList();
                    var phones = _phones.List().Select(p => p.Name).ToList();
                    var windows = ListWindows();
                    Send(new { type = "liveSources", cameras, spout, ndi = new List<string>(), ndiAvailable = NdiReceiver.Available, phones, windows });
                    // NDI demora um pouco para achar as fontes da rede: manda de novo quando chegar
                    if (NdiReceiver.Available)
                    {
                        var ndi = NdiReceiver.ListSources().Where(n => !ownNdi.Contains(n.Split('(').Last().TrimEnd(')'))).ToList();
                        Send(new { type = "liveSources", cameras, spout, ndi, ndiAvailable = true, phones, windows });
                    }
                });
                break;
            }

            case "setLiveClip":
                if ((string?)msg["kind"] == "phone")
                {
                    // celular conectado pela página /camera: o clip guarda o nome dele e reabre sozinho quando ele volta
                    string phonePath = NetCamera.PhonePrefix + NetCamera.CleanPhoneName((string?)msg["name"]);
                    _comp.Layers[L()].Clips[C()] = new Clip { Kind = ClipKind.Camera, Path = phonePath, Name = NetCamera.DisplayName(phonePath) };
                }
                else
                    _comp.Layers[L()].Clips[C()] = Clip.Live((string?)msg["kind"] switch { "spout" => ClipKind.Spout, "ndi" => ClipKind.Ndi, _ => ClipKind.Camera }, (string)msg["name"]!);
                if (_comp.ActiveHere(_comp.Layers[L()]) == C()) ClearLayer(L());
                CompositionChanged();
                break;

            case "setNetCamera":
            {
                // câmera IP ou app de celular que transmite (DroidCam, IP Webcam, Larix): RTSP, SRT, RTMP, HTTP...
                var url = NetCamera.NormalizeUrl((string?)msg["url"]);
                if (url == null)
                {
                    Send(new { type = "error", message = "Endereço de câmera inválido. Exemplos: rtsp://192.168.0.20:8554/live, http://192.168.0.20:4747/video, srt://192.168.0.20:9000" });
                    break;
                }
                _comp.Layers[L()].Clips[C()] = new Clip { Kind = ClipKind.Camera, Path = url, Name = NetCamera.DisplayName(url) };
                if (_comp.ActiveHere(_comp.Layers[L()]) == C()) ClearLayer(L());
                CompositionChanged();
                break;
            }

            case "setClipProps":
                SetClipProps(L(), C(), msg["props"]);
                break;

            case "setGeneratorParams":
                SetGeneratorParams(L(), C(), msg["gen"]);
                break;

            case "setCapture":
            {
                // resolução/fps de uma câmera ou placa de captura (reabre se estiver tocando)
                var cl = _comp.Layers[L()].Clips[C()];
                if (cl?.Kind != ClipKind.Camera || NetCamera.IsNetwork(cl.Path)) break;
                cl.CaptureSize = string.IsNullOrEmpty((string?)msg["size"]) ? null : (string?)msg["size"];
                cl.CaptureFps = (int?)msg["fps"] is > 0 and var f ? f : null;
                if (_comp.ActiveHere(_comp.Layers[L()]) == C()) Retrigger(L(), C());
                CompositionChanged();
                break;
            }

            case "pickScreenColor":
            {
                // conta-gotas de tela inteira (o do navegador só pega cor dentro da própria janela)
                string? pickId = (string?)msg["id"];
                BeginInvoke(() =>
                {
                    var picked = ScreenColorPicker.Pick();
                    Send(new { type = "screenColor", id = pickId, color = picked is { } pc ? $"#{pc.R:x2}{pc.G:x2}{pc.B:x2}" : null });
                });
                break;
            }
            case "setWeb":
            {
                // página da internet: o link vira o caminho do clip
                var url = ((string?)msg["url"])?.Trim();
                if (string.IsNullOrEmpty(url)) break;
                if (!url.Contains("://")) url = "https://" + url;
                string name = (string?)msg["name"] is { Length: > 0 } n ? n : Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host.Replace("www.", "") : "Página";
                _comp.Layers[L()].Clips[C()] = new Clip { Kind = ClipKind.Web, Path = url, Name = name };
                if (_comp.ActiveHere(_comp.Layers[L()]) == C()) Retrigger(L(), C());
                CompositionChanged();
                break;
            }
            case "setScreen":
            {
                int display = (int?)msg["display"] ?? 0;
                var screens = Screen.AllScreens;
                string name = display < screens.Length ? $"Tela {display + 1}{(screens[display].Primary ? " (principal)" : "")}" : $"Tela {display + 1}";
                _comp.Layers[L()].Clips[C()] = new Clip { Kind = ClipKind.Screen, Path = display.ToString(), Name = name };
                if (_comp.ActiveHere(_comp.Layers[L()]) == C()) Retrigger(L(), C());
                CompositionChanged();
                break;
            }
            case "setWindow":
            {
                // janela de outro programa (Meet no navegador, PowerPoint...): guarda programa e título para achar de novo
                string id = (string?)msg["id"] ?? "";
                if (id.Length == 0) break;
                string title = (string?)msg["title"] ?? WindowMatch.ParseId(id).Title;
                _comp.Layers[L()].Clips[C()] = new Clip { Kind = ClipKind.Window, Path = id, Name = WindowMatch.ClipName(title) };
                if (_comp.ActiveHere(_comp.Layers[L()]) == C()) Retrigger(L(), C());
                CompositionChanged();
                break;
            }

            case "setQrCode":
                SetQrCode(L(), C(), msg);
                break;
            case "webShow":
                if (_webPages.TryGetValue(L(), out var page)) page.Show();
                break;

            case "setGenerator":
                _comp.Layers[L()].Clips[C()] = (string?)msg["kind"] switch
                {
                    "testCard" => Clip.Generator(ClipKind.TestCard),
                    "lyrics" => new Clip { Kind = ClipKind.Lyrics, Name = "Letras" },
                    _ => new Clip { Kind = ClipKind.Plasma, Name = "Fundo animado", Gen = msg["gen"].Deserialize<GeneratorSettings>(JsonRead) ?? new GeneratorSettings() },
                };
                CompositionChanged();
                break;

            case "moveClip":
            {
                int fl = (int)msg["fromLayer"]!, fc = (int)msg["fromColumn"]!, tl = L(), tc = C();
                if (fl == tl && fc == tc) break;
                var a = _comp.Layers[fl].Clips[fc];
                _comp.Layers[fl].Clips[fc] = _comp.Layers[tl].Clips[tc];
                _comp.Layers[tl].Clips[tc] = a;
                if (_comp.ActiveHere(_comp.Layers[fl]) == fc) ClearLayer(fl);
                if (_comp.ActiveHere(_comp.Layers[tl]) == tc) ClearLayer(tl);
                CompositionChanged();
                break;
            }

            case "removeClip":
                if (_comp.Layers[L()].Clips[C()] is { } removedClip)
                {
                    var (deckId, rl, rc) = (_comp.Current.Id, L(), C());
                    PushUndo($"Remover o clip \"{removedClip.Name}\"", () =>
                    {
                        _comp.StoreDeck();
                        var deck = _comp.Decks.FirstOrDefault(d => d.Id == deckId) ?? throw new InvalidOperationException("a aba não existe mais");
                        if (rl >= deck.Clips.Count || rc >= deck.Clips[rl].Length) throw new InvalidOperationException("a grade mudou de tamanho");
                        if (deck.Clips[rl][rc] != null) throw new InvalidOperationException("já há outro clip nesse lugar");
                        deck.Clips[rl][rc] = removedClip;
                        _comp.LoadDeck(_comp.CurrentDeck);
                        CompositionChanged();
                    });
                }
                if (_comp.ActiveHere(_comp.Layers[L()]) == C()) ClearLayer(L());
                _comp.Layers[L()].Clips[C()] = null;
                CompositionChanged();
                break;

            case "trigger":
                Trigger(L(), C());
                SendComposition();
                break;

            case "triggerColumn":
                BeginTriggerGroup();
                for (int i = 0; i < _comp.Layers.Count; i++)
                {
                    if (_comp.Layers[i].Clips[C()] != null) Trigger(i, C());
                    else ClearLayer(i);
                }
                EndTriggerGroup();
                SendComposition();
                break;

            case "clearLayer":
                ClearLayer(L());
                SendComposition();
                break;

            case "clearAll":
                for (int i = 0; i < _comp.Layers.Count; i++) ClearLayer(i);
                SendComposition();
                break;

            case var layerType when layerType is "layerAdd" or "layerRemove" or "layerMove" or "layerDuplicate":
                OnLayerMessage(layerType, msg);
                break;
            case var gridType when gridType is "columnAdd" or "columnRemove" or "columnRename" or "deckAdd" or "deckSelect" or "deckRename" or "deckRemove" or "deckMove":
                OnGridMessage(gridType, msg);
                break;

            case "layerParams":
            {
                var layer = _comp.Layers[L()];
                if (msg["opacity"] is JsonNode o) layer.Opacity = (float)o;
                if (msg["name"] is JsonNode nm && ((string?)nm)?.Trim() is { Length: > 0 } newName) { layer.Name = newName; SendComposition(withThumbs: false); }
                if (msg["blend"] is JsonNode bl && Enum.TryParse<BlendMode>((string?)bl, true, out var mode)) layer.Blend = mode;
                if (msg["transition"] is JsonNode tr && Enum.TryParse<TransitionType>((string?)tr, true, out var tt)) layer.Transition = tt;
                if (msg["transitionSeconds"] is JsonNode ts) layer.TransitionSeconds = Math.Clamp((float)ts, 0, 10);
                if (msg["transitionIn"] is JsonNode ti) layer.TransitionIn = (bool)ti;
                if (msg["transitionBetween"] is JsonNode tb) layer.TransitionBetween = (bool)tb;
                if (msg["transitionOut"] is JsonNode to) layer.TransitionOut = (bool)to;
                if (msg["volume"] is JsonNode vo) layer.Volume = Math.Clamp((float)vo, 0, 1.5f);
                if (msg["muted"] is JsonNode mu) layer.Muted = (bool)mu;
                if (msg["sendToStage"] is JsonNode st) { layer.SendToStage = (bool)st; SendStage(); }
                if (msg["transform"] is JsonNode tf && tf.Deserialize<LayerTransform>(JsonRead) is { } transform) layer.Transform = transform;
                ApplyLayerParams(L());
                ScheduleSave();
                BroadcastRemoteState();
                break;
            }

            case "transport":
                var player = _players[L()];
                switch ((string?)msg["action"])
                {
                    case "play": player?.Play(); break;
                    case "pause": player?.Pause(); break;
                    case "toggle": if (player?.Playing == true) player.Pause(); else player?.Play(); break;
                    case "stop": player?.Stop(); break;
                    case "restart": player?.Seek(player.InPoint); player?.Play(); break;
                }
                SendPlayback();
                break;

            case "seek":
                _players[L()]?.Seek((double)(msg["position"] ?? 0));
                break;
        }
    }

    // ---------------- ações ----------------

    /// <summary>Coloca um ou mais arquivos na grade a partir da célula indicada (seguindo pela linha).</summary>
    void PlaceFiles(int layer, int column, IEnumerable<string> paths)
    {
        int c = column;
        var list = paths.ToList();
        EnsureColumns(column + list.Count); // mais arquivos que colunas: cria as que faltam
        foreach (var path in list)
        {
            if (c >= _comp.Columns) break;
            if (IsPresentationFile(path)) { _ = ImportPresentationAsync(layer, c++, path); continue; }
            _comp.Layers[layer].Clips[c] = Clip.FromFile(path);
            if (_comp.Layers[layer].Active == c) ClearLayer(layer);
            c++;
        }
        CompositionChanged();
    }

    /// <summary>Toca um clip numa layer. Sem <paramref name="clip"/>, toca o da aba aberta; com ele, o de outra aba (carrossel).</summary>
    void Trigger(int layer, int column, Clip? clip = null, string? deckId = null)
    {
        clip ??= _comp.Layers[layer].Clips[column];
        if (clip == null) return;
        ErrorReports.Note($"no ar: layer {layer + 1} ← {clip.Kind.ToString().ToLowerInvariant()} \"{(clip.Kind == ClipKind.Video && clip.Path != null ? Path.GetFileName(clip.Path) : clip.Name)}\"");
        FireActions(clip.Props?.Actions, $"Clip {clip.Name}");
        deckId ??= _comp.Current.Id;
        _endFired.Remove(layer);
        _webPages.Remove(layer);
        _captures.Remove(layer);

        switch (clip.Kind)
        {
            case ClipKind.Presentation:
                // apresentação: começa no primeiro slide (◀ ▶, teclado e roteiro passam os slides)
                if (!ShowPresentationSlide(layer, clip, 0)) return;
                break;
            case ClipKind.Video:
                VideoPlayer player;
                try
                {
                    // mesmo arquivo (com o mesmo trecho e velocidade) em várias layers da coluna: um player só,
                    // as layers mostram exatamente o mesmo quadro e o vídeo é decodificado uma vez
                    string shareKey = $"{clip.Path}|{clip.Props?.Speed ?? 1}|{clip.Props?.InPoint ?? 0}|{clip.Props?.OutPoint ?? 0}|{clip.Props?.End}";
                    if (_renderer!.TriggerGroup != 0 && _groupShare.TryGetValue(shareKey, out var same)) player = same;
                    else
                    {
                        player = TakePreloaded(clip) ?? new VideoPlayer(clip.Path!);
                        if (_renderer.TriggerGroup != 0) _groupShare[shareKey] = player;
                    }
                }
                catch (Exception ex)
                {
                    Send(new { type = "error", message = $"Não consegui abrir {clip.Name}: {ex.Message}" });
                    return;
                }
                _players[layer] = player;
                _renderer!.SetLayerSource(layer, SourceKind.Video, player); // o player anterior é liberado pelo motor
                break;
            case ClipKind.Camera:
                // abrir a câmera pode levar um segundo: abre fora da thread da UI
                string device = clip.Path!;
                _comp.Layers[layer].Active = column;
                _comp.Layers[layer].ActiveDeck = deckId;
                _comp.Layers[layer].PlayingClip = clip;
                ApplyClipProps(layer, clip);
                bool network = NetCamera.IsNetwork(device);
                string label = network ? NetCamera.DisplayName(device) : device;
                Task.Run(async () =>
                {
                    // tenta de novo a cada 2 s enquanto o clip estiver ativo
                    // (ex.: a Câmera Virtual do OBS só entrega imagem depois de "Iniciar câmera virtual")
                    // câmera da rede (celular, RTSP...): se a conexão cair, o último quadro fica na tela e ela é reaberta
                    bool warned = false;
                    while (true)
                    {
                        // pergunta à tela sem travar esta thread; programa fechando ou layer removida = para
                        if (!await OnUi(() => layer < _comp.Layers.Count && _comp.Layers[layer].PlayingClip == clip)) return;
                        try
                        {
                            VideoPlayer cam;
                            if (network)
                            {
                                string url = await OnUi(() => NetCameraUrl(device)) ?? throw new InvalidOperationException("o servidor da câmera do celular não abriu");
                                cam = new VideoPlayer(url, liveDevice: true);
                            }
                            else
                            {
                                try { cam = new VideoPlayer(device, liveDevice: true, clip.CaptureSize, clip.CaptureFps); }
                                catch when (clip.CaptureSize != null || clip.CaptureFps != null)
                                {
                                    // o aparelho não aceita a resolução/fps pedida: abre no padrão dele
                                    cam = new VideoPlayer(device, liveDevice: true);
                                    Send(new { type = "error", message = $"{device} não aceita {clip.CaptureSize ?? ""} {(clip.CaptureFps is { } fps ? fps + " fps" : "")}; abri na resolução padrão do aparelho." });
                                }
                            }
                            var queued = BeginInvoke(() =>
                            {
                                if (layer >= _comp.Layers.Count || _comp.Layers[layer].PlayingClip != clip) { cam.Dispose(); return; } // trocou de clip no meio
                                _players[layer] = cam;
                                _renderer!.SetLayerSource(layer, SourceKind.Video, cam);
                            });
                            if (queued == null) { cam.Dispose(); return; } // a janela já fechou
                            if (!network) return;
                            if (warned) Send(new { type = "notice", message = $"{label}: imagem de volta." });
                            warned = false;
                            // vigia a conexão: caiu = reabre (o motor libera o player antigo quando o novo entra)
                            while (!cam.Ended)
                            {
                                await Task.Delay(500);
                                if (!await OnUi(() => layer < _comp.Layers.Count && _comp.Layers[layer].PlayingClip == clip && layer < _players.Length && _players[layer] == cam)) return;
                            }
                            Send(new { type = "error", message = $"{label}: a conexão caiu. A última imagem fica no telão enquanto tento reconectar." });
                            warned = true;
                        }
                        catch (Exception ex)
                        {
                            if (!warned)
                            {
                                string hint = network ? NetCameraHint(device)
                                    : device.Contains("OBS", StringComparison.OrdinalIgnoreCase)
                                    ? " No OBS, clique em \"Iniciar câmera virtual\"; a imagem aparece sozinha."
                                    : " Confira se a câmera não está em uso por outro programa; vou continuar tentando.";
                                Send(new { type = "error", message = $"Câmera {label} ainda não está entregando imagem.{hint} ({ex.Message})" });
                                warned = true;
                            }
                            await Task.Delay(2000);
                        }
                    }
                });
                return;
            case ClipKind.Lyrics:
                _players[layer] = null;
                _renderer!.SetLayerSource(layer, SourceKind.Video, null, null, _lyricsFeed);
                break;
            case ClipKind.Ndi:
                if (!NdiReceiver.Available)
                {
                    Send(new { type = "error", message = "Para receber NDI, instale o NDI Tools ou o NDI Runtime (gratuito, ndi.video/tools) e reabra o VJesus." });
                    return;
                }
                _players[layer] = null;
                _renderer!.SetLayerSource(layer, SourceKind.Video, ndiSource: clip.Path);
                break;
            case ClipKind.Spout:
                _players[layer] = null;
                _renderer!.SetLayerSource(layer, SourceKind.Video, null, clip.Path);
                break;
            case ClipKind.Plasma:
                _players[layer] = null;
                _renderer!.Layers[layer].Gen = ToGenParams(clip.Gen);
                _renderer.SetLayerSource(layer, SourceKind.Plasma);
                break;
            case ClipKind.TestCard:
                _players[layer] = null;
                _renderer!.SetLayerSource(layer, SourceKind.TestCard);
                break;
            case ClipKind.Web:
            {
                _players[layer] = null;
                if (_web.CoreWebView2?.Environment is not { } env) return;
                var page = new WebPageSource(clip.Path!, env);
                _webPages[layer] = page;
                _renderer!.SetLayerSource(layer, SourceKind.Video, live: page);
                break;
            }
            case ClipKind.Screen:
            {
                _players[layer] = null;
                var screen = new ScreenSource(int.TryParse(clip.Path, out var d) ? d : 0);
                _captures[layer] = screen;
                _renderer!.SetLayerSource(layer, SourceKind.Video, live: screen);
                break;
            }
            case ClipKind.Window:
            {
                _players[layer] = null;
                var win = new WindowSource(clip.Path ?? "");
                _captures[layer] = win;
                _renderer!.SetLayerSource(layer, SourceKind.Video, live: win);
                WatchWindow(layer, clip, win);
                break;
            }
        }
        _comp.Layers[layer].Active = column;
        _comp.Layers[layer].ActiveDeck = deckId;
        _comp.Layers[layer].PlayingClip = clip;
        ApplyClipProps(layer, clip);
    }

    int _triggerGroupSeq;

    /// <summary>As trocas até EndTriggerGroup começam a transição juntas (quando todos os clips novos tiverem imagem).</summary>
    /// <summary>Páginas da internet tocando, por layer (para o "Mostrar para mexer").</summary>
    readonly Dictionary<int, WebPageSource> _webPages = [];

    /// <summary>Telas espelhadas e janelas capturadas tocando, por layer (o recorte muda nelas sem reabrir).</summary>
    readonly Dictionary<int, FrameFeedSource> _captures = [];

    /// <summary>Janelas abertas para o menu "Capturar uma janela" (as mais usadas primeiro: navegadores, PowerPoint, OBS...).</summary>
    static List<object> ListWindows()
    {
        try
        {
            return [.. WindowList.Enumerate()
                .OrderBy(w => w.App.Equals("explorer", StringComparison.OrdinalIgnoreCase))
                .ThenBy(w => w.App, StringComparer.OrdinalIgnoreCase).ThenBy(w => w.Title, StringComparer.OrdinalIgnoreCase)
                .Take(60)
                .Select(w => (object)new { id = w.Id, app = w.App, title = w.Title })];
        }
        catch (Exception ex) { Program.LogError("listar janelas", ex); return []; }
    }

    /// <summary>Avisa quando a janela capturada some ou é minimizada (e quando volta, segue sem aviso).</summary>
    void WatchWindow(int layer, Clip clip, WindowSource win)
    {
        _ = Task.Run(async () =>
        {
            string? told = null;
            await Task.Delay(2500); // dá tempo de achar a janela antes de reclamar
            while (await OnUi(() => layer < _comp.Layers.Count && _comp.Layers[layer].PlayingClip == clip && _captures.GetValueOrDefault(layer) == win))
            {
                string? problem = win.Problem;
                if (problem != null && problem != told) Send(new { type = "error", message = $"Janela \"{clip.Name}\": {problem}." });
                told = problem;
                await Task.Delay(1000);
            }
        });
    }

    void BeginTriggerGroup() { _groupShare.Clear(); if (_renderer != null) _renderer.TriggerGroup = ++_triggerGroupSeq; }

    /// <summary>Vídeos abertos nesta troca em grupo (coluna, carrossel), para layers com o mesmo arquivo usarem o mesmo.</summary>
    readonly Dictionary<string, VideoPlayer> _groupShare = [];
    void EndTriggerGroup() { _groupShare.Clear(); if (_renderer != null) _renderer.TriggerGroup = 0; }

    void ClearLayer(int layer)
    {
        _presSlide.Remove(layer);
        _webPages.Remove(layer);
        _captures.Remove(layer);
        _players[layer] = null;
        _renderer?.SetLayerSource(layer, null);
        _comp.Layers[layer].Active = -1;
        _comp.Layers[layer].ActiveDeck = null;
        _comp.Layers[layer].PlayingClip = null;
    }

    void ApplyLayerParams(int layer)
    {
        var slot = _renderer!.Layers[layer];
        slot.Opacity = _presBlack.Contains(layer) ? 0 : _comp.Layers[layer].Opacity;
        slot.Blend = (int)_comp.Layers[layer].Blend;
        slot.Transition = (int)_comp.Layers[layer].Transition;
        slot.TransitionSeconds = _comp.Layers[layer].TransitionSeconds;
        slot.TransitionIn = _comp.Layers[layer].TransitionIn;
        slot.TransitionBetween = _comp.Layers[layer].TransitionBetween;
        slot.TransitionOut = _comp.Layers[layer].TransitionOut;
        slot.Volume = _comp.Layers[layer].Muted ? 0 : _comp.Layers[layer].Volume;
        slot.ToStage = _comp.Layers[layer].SendToStage;
        var t = _comp.Layers[layer].Transform ??= new LayerTransform();
        slot.LayerShape = new Engine.Shape(Math.Clamp(t.X, -4, 4), Math.Clamp(t.Y, -4, 4),
            Math.Clamp(t.Scale * t.Width, 0.01f, 10), Math.Clamp(t.Scale * t.Height, 0.01f, 10), t.Rotation,
            Corner(t.Radius, 0), Corner(t.Radius, 1), Corner(t.Radius, 2), Corner(t.Radius, 3));
    }

    void CompositionChanged()
    {
        // a última coluna ganhou um clip: já cria uma vazia no fim (a próxima imagem tem lugar sem clicar no "+")
        GridOps.KeepEmptyLastColumn(_comp);
        _comp.Save(Composition.DefaultPath);
        SendComposition();
    }

    // ---------------- efeitos ----------------

    /// <summary>Cadeia de efeitos de uma layer, ou do master quando target &lt; 0.</summary>
    List<EffectInstance> Chain(int target) => target >= ClipTargetBase ? ClipChain(target) : target < 0 ? _comp.MasterEffects : _comp.Layers[target].Effects;

    void LoadEffects()
    {
        var errors = new List<string>();
        _effectDefs = EffectLibrary.Load(_effectDir, errors);
        foreach (var err in errors) Send(new { type = "error", message = "Efeito " + err });
        _renderer?.ReloadEffects(_effectDefs);
        RebuildEffectChains(resync: true);
        SendEffectLibrary();
    }

    /// <summary>Instância do motor ligada a uma instância do modelo (criada na primeira vez).</summary>
    EffectRun GetRun(EffectInstance inst) => _runs.GetValue(inst, i =>
    {
        var run = new EffectRun(i.Effect, i);
        SyncRun(i, run);
        return run;
    });

    /// <summary>Copia os valores do modelo para a instância do motor, na ordem dos parâmetros.</summary>
    void SyncRun(EffectInstance inst, EffectRun run)
    {
        run.Enabled = inst.Enabled;
        var def = _effectDefs.FirstOrDefault(d => d.Id == inst.Effect);
        if (def == null) return;
        for (int i = 0; i < def.Params.Count; i++)
            run.Values[i] = inst.Values.TryGetValue(def.Params[i].Id, out var v) ? v : def.Params[i].Default;
    }

    void RebuildEffectChains(bool resync = false)
    {
        if (_renderer == null) return;
        EffectRun[] Build(List<EffectInstance> chain) => chain.Select(inst =>
        {
            var run = GetRun(inst);
            if (resync) SyncRun(inst, run);
            return run;
        }).ToArray();

        for (int i = 0; i < _comp.Layers.Count; i++) _renderer.Layers[i].Effects = Build(_comp.Layers[i].Effects);
        _renderer.MasterEffects = Build(_comp.MasterEffects);
        for (int i = 0; i < _comp.Layers.Count; i++)
            _renderer.Layers[i].ClipEffects = _comp.Layers[i].PlayingClip?.Props is { } cp ? Build(cp.Effects) : [];
    }

    void EffectsChanged()
    {
        RebuildEffectChains();
        CompositionChanged();
    }

    void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    void SendEffectLibrary()
    {
        Send(new
        {
            type = "effects",
            list = _effectDefs.Select(d => new
            {
                id = d.Id,
                name = d.Name,
                feedback = d.Feedback,
                @params = d.Params.Select(p => new { id = p.Id, label = p.Label, min = p.Min, max = p.Max, @default = p.Default, step = p.Step }),
            }),
        });
    }

    // ---------------- envio para a UI ----------------

    void SendComposition(bool withThumbs = true)
    {
        _comp.StoreDeck(); // o roteiro lista os clips de todas as abas
        Send(new
        {
            type = "composition",
            columns = _comp.Columns,
            columnNames = _comp.ColumnNames.Take(_comp.Columns),
            layers = _comp.Layers.Select(l => new
            {
                name = l.Name,
                opacity = l.Opacity,
                blend = l.Blend,
                active = _comp.ActiveHere(l),
                playing = l.PlayingClip,
                playingDeck = l.ActiveDeck,
                clips = l.Clips,
                effects = l.Effects,
                transition = l.Transition,
                transitionSeconds = l.TransitionSeconds,
                transitionIn = l.TransitionIn,
                transitionBetween = l.TransitionBetween,
                transitionOut = l.TransitionOut,
                volume = l.Volume,
                muted = l.Muted,
                sendToStage = l.SendToStage,
                transform = l.Transform,
                hasAudio = _players[_comp.Layers.IndexOf(l)]?.HasAudio ?? false,
            }),
            masterEffects = _comp.MasterEffects,
            decks = _comp.Decks.Select(d => new
            {
                id = d.Id, name = d.Name, columns = d.Columns, columnNames = d.ColumnNames, carousel = d.Carousel,
                clips = d.Clips.Select(row => row.Select(c => c == null ? null : new { kind = c.Kind, name = c.Name, path = c.Path })),
            }),
            currentDeck = _comp.CurrentDeck,
        });
        BroadcastRemoteState();
        SendStage(); // a imagem do retorno depende do que está tocando
        SendPresentations();

        // miniaturas que ainda não foram geradas (em segundo plano)
        foreach (var clipPath in _comp.Decks.SelectMany(d => d.Clips).SelectMany(r => r)
            .Where(c => c?.Kind is ClipKind.Video or ClipKind.Presentation).Select(c => c!.Path!).Distinct())
        {
            // apresentação: a miniatura é o primeiro slide, guardada com o caminho da pasta
            string path = clipPath;
            string source = Directory.Exists(clipPath) ? PresentationSlides(clipPath).FirstOrDefault() ?? clipPath : clipPath;
            if (_thumbs.TryGetValue(path, out var cached))
            {
                if (cached != null && withThumbs) Send(new { type = "thumb", path, data = cached });
                continue;
            }
            _thumbs[path] = null;
            Task.Run(() =>
            {
                var data = Thumbnailer.Create(source);
                _thumbs[path] = data;
                if (data != null) Send(new { type = "thumb", path, data });
            });
        }
    }

    int _idlePlaybackTicks;

    void SendPlayback()
    {
        // nada tocando com linha do tempo: manda bem menos (só para o ritmo do BPM seguir certo na tela)
        if (_players.All(p => p == null || p.IsStill) && ++_idlePlaybackTicks % 10 != 0) return;
        Send(new
        {
            type = "playback",
            beat = _renderer?.Beat ?? 0,
            bpm = _renderer?.Bpm ?? 120,
            // imagem parada não tem linha do tempo (nada anda; a barra só confundia)
            layers = _players.Select(p => p == null || p.IsStill ? null : new { position = p.Position, duration = p.Duration, playing = p.Playing, inPoint = p.InPoint, outPoint = p.OutPoint }),
        });
    }

    /// <summary>Arquivo recuperado da cópia de segurança ou separado por estar danificado: o operador fica sabendo.</summary>
    void SendFileProblems()
    {
        var list = new List<string>();
        while (SafeFile.Problems.TryDequeue(out var p)) list.Add(p);
        if (list.Count > 0) Send(new { type = "error", message = string.Join("  •  ", list) });
    }

    void Send(object payload)
    {
        if (IsDisposed) return;
        if (InvokeRequired) { BeginInvoke(() => Send(payload)); return; }
        // a interface ainda carregando (ou recarregando depois de cair): a mensagem se perde, o programa segue
        try { _web.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(payload, Json)); }
        catch (System.Runtime.InteropServices.COMException) { }
    }

    /// <summary>
    /// Roda <paramref name="f"/> na thread da tela e devolve o resultado sem bloquear quem chamou.
    /// Janela fechando ou erro: devolve default (o laço que perguntou entende como "parar").
    /// </summary>
    Task<T?> OnUi<T>(Func<T> f)
    {
        var tcs = new TaskCompletionSource<T?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queued = BeginInvoke(() =>
        {
            try { tcs.TrySetResult(f()); }
            catch { tcs.TrySetResult(default); }
        });
        if (queued == null) tcs.TrySetResult(default);
        return tcs.Task;
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        SaveLyricsNow(wait: true); // a última edição de letra não pode ficar só na memória
        SaveProjectOnClose();      // e a do projeto também (o outro computador recebe pelo Drive)
        _playbackTimer.Stop();
        KeepAwake(false);
        EndSession();
        StopControl();
        _audio?.Dispose();
        _renderer?.Dispose();
        CloseOutputWindows();
        CloseStageWindow();
        base.OnFormClosed(e);
    }
}
