using System.Numerics;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace VJApp.Engine;

[StructLayout(LayoutKind.Sequential)]
struct FrameParams
{
    public float ResolutionX, ResolutionY;
    public float Time;
    public float Speed;
    public float Brightness;
    public float OutputMode;
    public float CompWidth, CompHeight;
    public float Beat;      // batidas desde o início (BPM)
    public float Bpm;
    public float Pad0, Pad1;
}

[StructLayout(LayoutKind.Sequential)]
struct LayerParams
{
    public float Opacity;
    public float Blend;
    public float SourceKind;
    public float VideoAspect;
    public float ColorMode;       // HapColor: 0 RGB, 1 RGBA, 2 YCoCg escalado (HAP Q), 3 letras, 4 NV12 (Y + UV)
    public float UvScaleX, UvScaleY; // parte útil da textura (HAP arredonda para múltiplos de 4)
    public float TransitionMix;   // 0..1
    public float TransitionKind;
    public float FitMode;         // 0 encaixar, 1 preencher, 2 esticar
    public float Zoom;            // 1 = tamanho normal
    public float OffsetX, OffsetY; // deslocamento (-1..1 = meia tela)
    public float ClipRotation, ClipScaleX, ClipScaleY; // giro (rad), largura e altura do clip
    public float ClipRadiusTL, ClipRadiusTR, ClipRadiusBR, ClipRadiusBL; // cantos (px)
    public float LayerX, LayerY, LayerScaleX, LayerScaleY;
    public float LayerRotation, ClipOpacity, ClipRotX, ClipRotY;
    public float LayerRadiusTL, LayerRadiusTR, LayerRadiusBR, LayerRadiusBL;
    public float ClipAnchorX, ClipAnchorY;
    public float YuvMatrix;       // NV12: bit 0 = BT.709 (senão BT.601), bit 1 = faixa completa
    public float Pad4;
}

/// <summary>Fundo gerado (antigo Plasma): tipo, cores, velocidade, intensidade, escala. Igual ao cbuffer GenParams.</summary>
struct GenParams
{
    public Vector4 Color1, Color2, Color3;
    public float Type, Speed, Intensity, Scale;
    public float Detail, Angle, Pad0, Pad1;

    public static GenParams Default => new()
    {
        Color1 = new(0.02f, 0.05f, 0.18f, 1), Color2 = new(0.10f, 0.25f, 0.60f, 1), Color3 = new(0.55f, 0.75f, 1f, 1),
        Type = 6, Speed = 1, Intensity = 1, Scale = 1, Detail = 0.5f,
    };
}

/// <summary>Textura que serve de alvo de render e de entrada de shader.</summary>
sealed class RenderTexture : IDisposable
{
    public int Width { get; }
    public int Height { get; }
    public readonly ID3D11Texture2D Texture;
    public readonly ID3D11RenderTargetView Rtv;
    public readonly ID3D11ShaderResourceView Srv;

    public RenderTexture(ID3D11Device device, int width, int height)
    {
        Width = width;
        Height = height;
        Texture = device.CreateTexture2D(new Texture2DDescription(
            Format.B8G8R8A8_UNorm, (uint)width, (uint)height, 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource));
        Rtv = device.CreateRenderTargetView(Texture);
        Srv = device.CreateShaderResourceView(Texture);
    }

    public void Dispose() { Srv.Dispose(); Rtv.Dispose(); Texture.Dispose(); }
}

/// <summary>
/// Motor de render Direct3D 11. Para cada layer: desenha a fonte (com transição entre o clip anterior
/// e o novo), aplica a cadeia de efeitos e mistura na composição; depois aplica os efeitos do master
/// e apresenta nas telas de saída. Roda numa thread própria.
/// </summary>
sealed partial class Renderer : IDisposable
{
    /// <summary>Tamanho lógico da composição: posições, letras, cantos arredondados e efeitos são medidos nele,
    /// qualquer que seja o tamanho real das texturas (<see cref="RenderWidth"/>×<see cref="RenderHeight"/>).</summary>
    public const int CompWidth = 1920, CompHeight = 1080;

    /// <summary>Resolução real da composição: "auto", "1080" ou "720".</summary>
    public volatile string CompMode = "auto";
    /// <summary>Modo computador fraco (no automático, compõe em 1280×720).</summary>
    public volatile bool LowEnd;
    int _rw = CompWidth, _rh = CompHeight;
    /// <summary>Tamanho real das texturas da composição neste momento.</summary>
    public int RenderWidth => _rw;
    public int RenderHeight => _rh;

    public event Action<double>? Stats;
    public event Action<Exception>? Error;
    public event Action<string>? EffectError;

    readonly Thread _thread;
    volatile bool _running = true;
    readonly Stopwatch _clock = Stopwatch.StartNew();

    // parâmetros globais controlados pela UI
    public volatile float Brightness = 1f;
    public volatile float Speed = 1f;
    public volatile bool ShowTestCard;
    /// <summary>Teste do edge blending no lugar da imagem: 0 = desligado, 1 = branco, 2 = cinza 50%, 3 = grade.</summary>
    public volatile int BlendTest;
    public volatile EffectRun[] MasterEffects = [];

    // BPM: batidas contadas a partir de uma origem (o tap tempo realinha a origem)
    volatile float _bpm = 120f;
    double _beatOrigin;
    double _beatAtOrigin;
    readonly object _beatLock = new();

    volatile LayerSlot[] _layers;
    /// <summary>Layers do motor (a UI pode trocar o arranjo: inserir, remover, mover).</summary>
    public LayerSlot[] Layers => _layers;
    readonly System.Collections.Concurrent.ConcurrentQueue<LayerSlot> _retired = new();

    /// <summary>
    /// Novo arranjo de layers (chamado pela UI). As layers que saíram têm as fontes liberadas no render thread.
    /// </summary>
    public void SetLayers(LayerSlot[] slots)
    {
        var old = _layers;
        _layers = slots;
        foreach (var s in old)
            if (Array.IndexOf(slots, s) < 0) _retired.Enqueue(s);
    }

    void DisposeRetired()
    {
        while (_retired.TryDequeue(out var s))
        {
            lock (s.Lock)
            {
                if (s.HasPending) s.PendingPlayer?.Dispose();
                s.HasPending = false;
                s.PendingPlayer = null;
            }
            s.Outgoing?.Dispose(); s.Outgoing = null;
            s.OutgoingUnder?.Dispose(); s.OutgoingUnder = null;
            s.Current?.Dispose(); s.Current = null;
        }
    }

    ID3D11Device? _device;
    ID3D11DeviceContext? _ctx;
    ID3D11VertexShader? _vs;
    ID3D11PixelShader? _psSource, _psBlend, _psBlendAlpha, _psTransition;
    ID3D11Buffer? _frameCb, _layerCb, _effectCb, _genCb;
    ID3D11SamplerState? _sampler;
    readonly RenderTexture?[] _comp = new RenderTexture?[2];  // composição (ping-pong)
    readonly RenderTexture?[] _work = new RenderTexture?[2];  // layer sendo processada (ping-pong)
    RenderTexture? _outgoing;                                 // clip que está saindo numa transição
    RenderTexture? _outgoingUnder, _outgoingMixed;            // troca no meio de outra: os dois que saem, misturados

    // efeitos: shaders compilados e histórico (feedback) por instância
    volatile List<EffectDef>? _pendingDefs;
    readonly Dictionary<string, (EffectDef Def, ID3D11PixelShader Ps)> _effects = [];
    readonly Dictionary<object, RenderTexture> _history = [];
    readonly HashSet<object> _usedThisFrame = [];

    public Renderer(int layerCount, List<EffectDef> effects)
    {
        _pendingDefs = effects;
        _layers = Enumerable.Range(0, layerCount).Select(_ => new LayerSlot()).ToArray();
        // o telão vem antes de tudo: o Windows dá a vez para esta thread quando o processador está disputado
        _thread = new Thread(Run) { IsBackground = true, Name = "Render", Priority = ThreadPriority.Highest };
        _thread.Start();
    }

    /// <summary>Pede para (re)compilar a biblioteca de efeitos no render thread.</summary>
    public void ReloadEffects(List<EffectDef> defs) => _pendingDefs = defs;

    /// <summary>Enquanto diferente de 0, as trocas pedidas entram no mesmo grupo (coluna inteira, carrossel).</summary>
    public volatile int TriggerGroup;

    /// <summary>Troca a fonte de uma layer (null = limpar). O clip anterior sai com a transição da layer.</summary>
    public void SetLayerSource(int layer, SourceKind? kind, VideoPlayer? player = null, string? spoutSender = null, LyricsFeed? lyrics = null, string? ndiSource = null, ILiveSource? live = null)
    {
        var slot = Layers[layer];
        lock (slot.Lock)
        {
            if (slot.HasPending) { slot.PendingPlayer?.Dispose(); slot.PendingLive?.Dispose(); }
            slot.PendingLive = live;
            slot.PendingKind = kind;
            slot.PendingPlayer = player;
            slot.PendingSpout = spoutSender;
            slot.PendingNdi = ndiSource;
            slot.PendingLyrics = lyrics;
            slot.PendingGroup = TriggerGroup;
            slot.HasPending = true;
        }
    }

    // ---------------- BPM ----------------

    public float Bpm => _bpm;

    /// <summary>Batida atual (conta contínua; a parte fracionária é a fase dentro da batida).</summary>
    public double Beat
    {
        get { lock (_beatLock) return _beatAtOrigin + (_clock.Elapsed.TotalSeconds - _beatOrigin) * _bpm / 60.0; }
    }

    /// <summary>Muda o BPM sem pular a fase atual.</summary>
    public void SetBpm(float bpm)
    {
        lock (_beatLock)
        {
            double now = _clock.Elapsed.TotalSeconds;
            _beatAtOrigin += (now - _beatOrigin) * _bpm / 60.0;
            _beatOrigin = now;
            _bpm = Math.Clamp(bpm, 20f, 300f);
        }
    }

    /// <summary>Faz a batida atual começar agora (usado pelo tap e pelo botão de ressincronizar).</summary>
    public void ResyncBeat()
    {
        lock (_beatLock)
        {
            double now = _clock.Elapsed.TotalSeconds;
            double beat = _beatAtOrigin + (now - _beatOrigin) * _bpm / 60.0;
            _beatAtOrigin = Math.Round(beat);
            _beatOrigin = now;
        }
    }

    // ---------------- inicialização ----------------

    void Init()
    {
        CreateDevice();

        string path = Path.Combine(AppContext.BaseDirectory, "Shaders", "Engine.hlsl");
        string src = File.ReadAllText(path);
        _vs = _device.CreateVertexShader(ShaderCache.Compile(src, "VSMain", path, _vsProfile).Span);
        _psSource = _device.CreatePixelShader(ShaderCache.Compile(src, "PSSource", path, _psProfile).Span);
        _psBlend = _device.CreatePixelShader(ShaderCache.Compile(src, "PSBlend", path, _psProfile).Span);
        _psBlendAlpha = _device.CreatePixelShader(ShaderCache.Compile(src, "PSBlendAlpha", path, _psProfile).Span);
        _psTransition = _device.CreatePixelShader(ShaderCache.Compile(src, "PSTransition", path, _psProfile).Span);

        _frameCb = CreateCb<FrameParams>();
        _layerCb = CreateCb<LayerParams>();
        _genCb = CreateCb<GenParams>();
        _effectCb = _device.CreateBuffer(new BufferDescription(sizeof(float) * EffectDef.MaxParams, BindFlags.ConstantBuffer, ResourceUsage.Default));
        _sampler = _device.CreateSamplerState(SamplerDescription.LinearClamp);

        (_rw, _rh) = WantedCompSize();
        CreateCompTextures();
        InitOutputs(ShaderCache.Compile(src, "VSSlice", path, _vsProfile).ToArray(), src, path);
        InitAttacks(src, path);
        InitLyrics(src, path);
    }

    /// <summary>Perfil dos shaders: 5_0 nas placas DirectX 11; 4_0 nas DirectX 10/10.1 (Intel HD 2000/3000, por exemplo).</summary>
    string _vsProfile = "vs_5_0", _psProfile = "ps_5_0";
    /// <summary>Como o motor está desenhando, para a tela de desempenho (ex.: "DirectX 11.1").</summary>
    public volatile string DeviceLevel = "";
    /// <summary>Aviso para o operador quando a placa não é ideal (null = tudo certo).</summary>
    public volatile string? DeviceNotice;

    /// <summary>
    /// Placa de vídeo: a mais forte com DirectX 11; senão aceita DirectX 10.1/10 (placas de 2008 a 2012);
    /// sem nenhuma, desenha pelo processador (WARP), bem mais lento, mas o telão funciona.
    /// </summary>
    /// <summary>Testes automáticos: desenha com o WARP limitado a este nível (ex.: 10_0 para conferir os shaders 4_0).</summary>
    internal static FeatureLevel? ForceWarp;

    void CreateDevice()
    {
        FeatureLevel[] levels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0];
        bool software = false;
        if (ForceWarp is { } forced)
        {
            D3D11.D3D11CreateDevice(null, DriverType.Warp, DeviceCreationFlags.BgraSupport, [forced], out _device, out _ctx).CheckError();
            software = true;
            goto created;
        }
        // notebooks com duas placas: usa a mais forte (a dedicada); sem ela, a que o Windows indicar
        var adapter = StrongestAdapter();
        if (adapter == null || D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport, levels, out _device, out _ctx).Failure)
        {
            if (D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport, levels, out _device, out _ctx).Failure)
            {
                D3D11.D3D11CreateDevice(null, DriverType.Warp, DeviceCreationFlags.BgraSupport, levels, out _device, out _ctx).CheckError();
                software = true;
            }
        }
        adapter?.Dispose();

    created:
        var level = _device!.FeatureLevel;
        bool dx11 = level >= FeatureLevel.Level_11_0;
        _vsProfile = dx11 ? "vs_5_0" : "vs_4_0";
        _psProfile = dx11 ? "ps_5_0" : "ps_4_0";
        HapFrame.Bc7 = dx11; // HAP R (BC7) só existe no DirectX 11; nas outras vai pelo processador (FFmpeg)
        DeviceLevel = level switch
        {
            FeatureLevel.Level_11_1 => "DirectX 11.1",
            FeatureLevel.Level_11_0 => "DirectX 11",
            FeatureLevel.Level_10_1 => "DirectX 10.1",
            _ => "DirectX 10",
        } + (software ? " por software (WARP)" : "");
        DeviceNotice = software
            ? "Nenhuma placa de vídeo compatível foi encontrada (ou o driver está faltando): o telão está sendo desenhado pelo processador e vai ficar lento. Instale o driver de vídeo do fabricante."
            : !dx11
                ? "Placa de vídeo antiga (DirectX 10): o programa funciona em modo compatível. Ligue o Modo computador fraco em Menu → Desempenho do vídeo e prefira vídeos 720p."
                : null;
    }

    void CreateCompTextures()
    {
        for (int i = 0; i < 2; i++)
        {
            _comp[i] = new RenderTexture(_device!, _rw, _rh);
            _work[i] = new RenderTexture(_device!, _rw, _rh);
        }
        _outgoing = new RenderTexture(_device!, _rw, _rh);
        _outgoingUnder = new RenderTexture(_device!, _rw, _rh);
        _outgoingMixed = new RenderTexture(_device!, _rw, _rh);
    }

    /// <summary>
    /// 1280×720 quando pedido, ou no automático com o modo computador fraco ligado ou quando todas as telas
    /// de saída têm até 1280×720 (projetor 1024×768, TV 720p) e não há Spout/NDI: nesses casos compor em
    /// 1080p só gasta a placa de vídeo à toa. Com 1280×720 são 2,25 vezes menos pixels em cada passada.
    /// </summary>
    (int, int) WantedCompSize()
    {
        bool small = CompMode switch
        {
            "720" => true,
            "1080" => false,
            _ => LowEnd || (_outputs.Count > 0 && _wantSends.Length == 0
                            && _outputs.All(o => o.Width <= 1280 && o.Height <= 720)),
        };
        return small ? (1280, 720) : (CompWidth, CompHeight);
    }

    /// <summary>Trocou a resolução: refaz as texturas da composição (as transições em andamento recomeçam do zero).</summary>
    void ApplyCompSize()
    {
        var (w, h) = WantedCompSize();
        if (w == _rw && h == _rh) return;
        _rw = w; _rh = h;
        for (int i = 0; i < 2; i++) { _comp[i]?.Dispose(); _work[i]?.Dispose(); }
        _outgoing?.Dispose();
        _outgoingUnder?.Dispose();
        _outgoingMixed?.Dispose();
        CreateCompTextures();
        foreach (var t in _history.Values) t.Dispose();
        _history.Clear();
        DisposeGroups();
        for (int i = 0; i < 2; i++) { _stageComp[i]?.Dispose(); _stageComp[i] = null; }
        _panicTex?.Dispose(); _panicTex = null;
        RestartStreams();
    }

    /// <summary>A placa de vídeo de alto desempenho (o Windows sabe qual é) ou, sem essa informação, a com mais memória própria.</summary>
    static IDXGIAdapter1? StrongestAdapter()
    {
        try
        {
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory6>();
            if (factory.EnumAdapterByGpuPreference(0, GpuPreference.HighPerformance, out IDXGIAdapter1? best).Success && best != null)
            {
                if ((best.Description1.Flags & AdapterFlags.Software) == 0) return best;
                best.Dispose();
            }
        }
        catch { }
        try
        {
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            IDXGIAdapter1? pick = null;
            for (uint i = 0; factory.EnumAdapters1(i, out var a).Success; i++)
            {
                if ((a.Description1.Flags & AdapterFlags.Software) != 0 || (pick != null && (ulong)a.Description1.DedicatedVideoMemory <= (ulong)pick.Description1.DedicatedVideoMemory)) { a.Dispose(); continue; }
                pick?.Dispose();
                pick = a;
            }
            return pick;
        }
        catch { return null; }
    }

    ID3D11Buffer CreateCb<T>() where T : unmanaged =>
        _device!.CreateBuffer(new BufferDescription((uint)Marshal.SizeOf<T>(), BindFlags.ConstantBuffer, ResourceUsage.Default));

    /// <summary>Compila os efeitos pendentes. Um efeito com erro mantém a versão anterior.</summary>
    void CompilePendingEffects()
    {
        var defs = Interlocked.Exchange(ref _pendingDefs, null);
        if (defs == null) return;
        // compila (ou lê do cache) todos ao mesmo tempo, um por núcleo; só criar o shader fica neste thread
        var codes = new (ReadOnlyMemory<byte> Code, Exception? Error)[defs.Count];
        string profile = _psProfile;
        Parallel.For(0, defs.Count, i =>
        {
            try { codes[i] = (ShaderCache.Compile(defs[i].BuildSource(), "PSMain", defs[i].FilePath, profile), null); }
            catch (Exception ex) { codes[i] = (default, ex); }
        });
        for (int i = 0; i < defs.Count; i++)
        {
            var def = defs[i];
            try
            {
                if (codes[i].Error is { } compileError) throw compileError;
                var ps = _device!.CreatePixelShader(codes[i].Code.Span);
                if (_effects.TryGetValue(def.Id, out var old)) old.Ps.Dispose();
                _effects[def.Id] = (def, ps);
            }
            catch (Exception ex)
            {
                EffectError?.Invoke($"Efeito {def.Name}: {ex.Message.Trim()}");
            }
        }
    }

    // ---------------- fontes e transições ----------------

    void AdoptPendingSources(double now)
    {
        foreach (var slot in Layers)
        {
            LayerSource? incoming;
            lock (slot.Lock)
            {
                if (!slot.HasPending) continue;
                slot.HasPending = false;
                incoming = slot.PendingKind is { } kind ? new LayerSource(kind, slot.PendingPlayer, slot.PendingSpout, slot.PendingLyrics, slot.PendingNdi, slot.PendingLive) : null;
                slot.PendingPlayer = null;
                slot.PendingLive = null;
                slot.TransitionGroup = slot.PendingGroup;
            }
            incoming?.CreateGpu(_device!);

            var old = slot.Current;
            var previous = slot.Outgoing;
            var under = slot.OutgoingUnder;
            bool oldReady = old is { Ready: true };
            // o que sai é exatamente o que está na tela: se outra transição estava no meio, os dois clips
            // dela saem juntos, misturados na mesma proporção (nada some de repente)
            LayerSource? leaving = null, leavingUnder = null;
            float mix = 1;
            if (slot.TransitionActive)
            {
                // o que está na tela agora: até três imagens (as duas que já saíam e a que estava entrando);
                // as duas mais visíveis saem juntas, na mesma proporção, e a menos visível é liberada
                float p = slot.TransitionProgress, e = p * p * (3 - 2 * p), m = slot.OutgoingMix;
                var parts = new List<(LayerSource? Src, float W, int Age)>
                {
                    (under, (1 - e) * (1 - m), 0),
                    (previous, (1 - e) * m, 1),
                    (oldReady ? old : null, e, 2),
                };
                var keep = parts.OrderByDescending(x => x.W).Take(2).OrderBy(x => x.Age).ToList();
                leavingUnder = keep[0].Src;
                leaving = keep[1].Src;
                float sum = keep[0].W + keep[1].W;
                mix = sum > 0.0001f ? keep[1].W / sum : 1;
                foreach (var x in parts)
                    if (x.Src != null && x.Src != leaving && x.Src != leavingUnder) x.Src.Dispose();
                if (!oldReady && old != leaving && old != leavingUnder) old?.Dispose();
            }
            else
            {
                if (oldReady) leaving = old; else old?.Dispose();
            }
            bool hasOld = leaving != null || leavingUnder != null, hasNew = incoming != null;
            // entrada (vazio → clip), troca (clip → clip) e saída (clip → vazio) podem ter ou não transição
            bool wanted = hasOld && hasNew ? slot.TransitionBetween : hasNew ? slot.TransitionIn : hasOld && slot.TransitionOut;
            bool animate = slot.Transition != (int)TransitionKind.Cut && slot.TransitionSeconds > 0.01f && wanted;
            if (!animate)
            {
                leaving?.Dispose();
                leavingUnder?.Dispose();
                if (previous != leaving && previous != leavingUnder) previous?.Dispose();
                slot.Outgoing = null;
                slot.OutgoingUnder = null;
                slot.TransitionProgress = 1;
                slot.TransitionActive = false;
            }
            else
            {
                if (previous != leaving && previous != leavingUnder) previous?.Dispose();
                slot.Outgoing = leaving; // na entrada, o que "sai" é a layer vazia (null)
                slot.OutgoingUnder = leavingUnder;
                slot.OutgoingMix = mix;
                slot.TransitionFrom = 0;
                slot.TransitionStart = now;
                slot.TransitionLength = slot.TransitionSeconds;
                slot.TransitionProgress = 0;
                // só começa quando o clip novo aparecer; uma saída disparada junto com a entrada de outra layer
                // (fim do vídeo indo para outra layer) espera essa entrada, para não abrir um buraco preto
                slot.TransitionWaiting = hasNew || slot.TransitionGroup != 0;
                slot.TransitionWaitSince = now;
                slot.TransitionActive = true;
            }
            slot.Current = incoming;
        }
    }

    // ---------------- desenho ----------------

    /// <summary>Desenha um triângulo de tela cheia em <paramref name="target"/> lendo as texturas dadas.</summary>
    void Pass(ID3D11PixelShader ps, ID3D11RenderTargetView target, ID3D11ShaderResourceView? t0, ID3D11ShaderResourceView? t1 = null)
    {
        var ctx = _ctx!;
        ctx.PSSetShaderResource(0, null!); // solta entradas antes de trocar o alvo
        ctx.PSSetShaderResource(1, null!);
        ctx.OMSetRenderTargets(target);
        if (t0 != null) ctx.PSSetShaderResource(0, t0);
        if (t1 != null) ctx.PSSetShaderResource(1, t1);
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.VSSetShader(_vs);
        ctx.PSSetShader(ps);
        ctx.PSSetConstantBuffer(0, _frameCb);
        ctx.PSSetConstantBuffer(1, _layerCb);
        ctx.PSSetConstantBuffer(2, _effectCb);
        ctx.PSSetConstantBuffer(5, _genCb);
        ctx.PSSetSampler(0, _sampler);
        ctx.Draw(3, 0);
    }

    void SetFrameParams(int width, int height, float time)
    {
        var f = new FrameParams
        {
            ResolutionX = width,
            ResolutionY = height,
            Time = time,
            Speed = Speed,
            Brightness = Brightness,
            OutputMode = 0,
            CompWidth = CompWidth,
            CompHeight = CompHeight,
            Beat = (float)Beat,
            Bpm = _bpm,
        };
        _ctx!.UpdateSubresource(in f, _frameCb!);
    }

    /// <summary>Desenha uma fonte (vídeo encaixado, HAP, Spout ou gerador) numa textura 1920×1080.</summary>
    void DrawSource(LayerSlot slot, LayerSource? source, RenderTexture target)
    {
        if (source == null || !source.Ready)
        {
            _ctx!.ClearRenderTargetView(target.Rtv, new Color4(0, 0, 0, 0)); // transparente
            return;
        }
        var p = source.Player;
        bool fromPlayer = p != null && source.Spout == null && source.Ndi == null;
        // o clip tocando usa o ajuste atual da layer (e guarda); o que está saindo usa o último dele
        var look = source == slot.Current || source.Look == null
            ? source.Look = new ClipLook(slot.ClipFit, slot.ClipZoom, slot.ClipOffsetX, slot.ClipOffsetY, slot.ClipShape, slot.ClipExtra)
            : source.Look;
        var lp = new LayerParams
        {
            Opacity = slot.Opacity,
            Blend = slot.ClipBlend >= 0 ? slot.ClipBlend : slot.Blend,
            SourceKind = (float)source.Kind,
            VideoAspect = source.Lyrics != null ? (float)LyricsFeed.Width / LyricsFeed.Height : source.Aspect,
            ColorMode = source.Lyrics != null ? 3 : fromPlayer ? (float)p!.Color : 0,
            UvScaleX = fromPlayer ? (float)p!.Width / p.TextureWidth : 1,
            UvScaleY = fromPlayer ? (float)p!.Height / p.TextureHeight : 1,
            YuvMatrix = fromPlayer && p!.IsNv12 ? p.YuvMatrix : 0,
            // ajuste do clip (cada clip Letras do grid pode ter posição, escala e giro próprios) // padrão)
            FitMode = look.Fit,
            Zoom = look.Zoom,
            OffsetX = look.OffsetX,
            OffsetY = look.OffsetY,
        };
        var cs = look.Shape;
        lp.ClipRotation = cs.Rotation * MathF.PI / 180;
        lp.ClipScaleX = cs.ScaleX;
        lp.ClipScaleY = cs.ScaleY;
        var ex = look.Extra;
        lp.ClipOpacity = Math.Clamp(ex.Opacity, 0, 1);
        lp.ClipRotX = ex.RotationX * MathF.PI / 180;
        lp.ClipRotY = ex.RotationY * MathF.PI / 180;
        lp.ClipAnchorX = ex.AnchorX;
        lp.ClipAnchorY = ex.AnchorY;
        (lp.ClipRadiusTL, lp.ClipRadiusTR, lp.ClipRadiusBR, lp.ClipRadiusBL) = (cs.TopLeft, cs.TopRight, cs.BottomRight, cs.BottomLeft);
        _ctx!.UpdateSubresource(in lp, _layerCb!);
        if (source.Kind == SourceKind.Plasma)
        {
            // o fundo tocando usa os ajustes atuais (e guarda); o que está saindo continua com as cores dele
            var g = source == slot.Current || source.Gen == null ? (source.Gen = slot.Gen).Value : source.Gen.Value;
            _ctx.UpdateSubresource(in g, _genCb!);
        }
        // NV12: a luminância vai em t0 e a cor (UV) em t1; o shader junta e converte para RGB
        Pass(_psSource!, target.Rtv, source.InputSrv, fromPlayer && p!.IsNv12 && source.Lyrics == null ? source.UvSrv : null);
    }

    /// <summary>Aplica a cadeia de efeitos alternando entre as duas texturas; retorna onde ficou o resultado.</summary>
    unsafe int ApplyEffects(EffectRun[] chain, RenderTexture?[] pair, int cur, bool updateHistory = true)
    {
        foreach (var run in chain)
        {
            if (!run.Enabled || !_effects.TryGetValue(run.EffectId, out var fx)) continue;

            fixed (float* v = run.Values)
                _ctx!.UpdateSubresource(_effectCb!, 0, null, (IntPtr)v, 0, 0);

            RenderTexture? history = null;
            if (fx.Def.Feedback)
            {
                if (updateHistory)
                {
                    _usedThisFrame.Add(run.Key);
                    if (!_history.TryGetValue(run.Key, out history))
                        _history[run.Key] = history = new RenderTexture(_device!, _rw, _rh);
                }
                else _history.TryGetValue(run.Key, out history); // só lê o rastro da passada principal
            }

            int next = 1 - cur;
            Pass(fx.Ps, pair[next]!.Rtv, pair[cur]!.Srv, history?.Srv);
            if (history != null && updateHistory)
            {
                _ctx!.PSSetShaderResource(1, null!);
                _ctx.CopyResource(history.Texture, pair[next]!.Texture);
            }
            cur = next;
        }
        return cur;
    }

    /// <summary>Sobe os quadros novos de cada layer e avança as transições (uma vez por quadro).</summary>
    void UpdateSources(double now)
    {
        // grupos (coluna inteira, carrossel) em que alguma layer ainda espera o primeiro quadro do clip novo
        var waitingGroups = new HashSet<int>();
        foreach (var s in Layers)
            if (s.TransitionWaiting && s.TransitionGroup != 0 && s.Current is { Ready: false } && now - s.TransitionWaitSince < 3)
                waitingGroups.Add(s.TransitionGroup);

        foreach (var slot in Layers)
        {
            slot.Current?.Update(_device!, _ctx!);
            slot.Outgoing?.Update(_device!, _ctx!);
            slot.OutgoingUnder?.Update(_device!, _ctx!);
            if (slot.OutgoingUnder?.Lyrics != null) UpdateLyrics(slot.OutgoingUnder, now, (float)now);
            if (slot.Current?.Lyrics != null) UpdateLyrics(slot.Current, now, (float)now);
            if (slot.Outgoing?.Lyrics != null) UpdateLyrics(slot.Outgoing, now, (float)now);

            if (slot.TransitionActive)
            {
                // abrir um vídeo leva alguns quadros: enquanto o novo não aparece, o anterior fica inteiro
                // (no máximo 3 s, para um arquivo com problema não prender a layer)
                if (slot.TransitionWaiting)
                {
                    bool self = slot.Current is { Ready: false };
                    bool group = slot.TransitionGroup != 0 && waitingGroups.Contains(slot.TransitionGroup);
                    if ((self || group) && now - slot.TransitionWaitSince < 3) slot.TransitionStart = now;
                    else slot.TransitionWaiting = false;
                }
                float progress = (float)Math.Clamp(slot.TransitionFrom + (now - slot.TransitionStart) / Math.Max(0.001, slot.TransitionLength), 0, 1);
                slot.TransitionProgress = progress;
                // fim da transição: o clip anterior é liberado
                if (progress >= 1)
                {
                    slot.Outgoing?.Dispose();
                    slot.Outgoing = null;
                    slot.OutgoingUnder?.Dispose();
                    slot.OutgoingUnder = null;
                    slot.OutgoingMix = 1;
                    slot.TransitionActive = false;
                }
            }
        }
    }

    /// <summary>
    /// Monta uma composição em <paramref name="pair"/>; retorna o índice da textura com o resultado.
    /// A principal (main) tem todas as layers, efeitos do master e test card; a do retorno só as layers marcadas.
    /// Com <paramref name="transparent"/> o fundo fica transparente e o resultado leva o canal alfa (envio só da letra para o OBS).
    /// </summary>
    int Compose(float time, RenderTexture?[] pair, Func<LayerSlot, bool> include, bool main, bool transparent = false)
    {
        var ctx = _ctx!;
        int cur = 0;
        if (main) _usedThisFrame.Clear();
        ctx.ClearRenderTargetView(pair[cur]!.Rtv, new Color4(0, 0, 0, transparent ? 0 : 1));
        SetFrameParams(CompWidth, CompHeight, time);
        ctx.RSSetViewport(new Viewport(_rw, _rh));

        foreach (var slot in Layers)
        {
            if (!include(slot)) continue;
            bool hasCurrent = slot.Current is { Ready: true };
            if ((!hasCurrent && !slot.TransitionActive) || slot.Opacity <= 0) continue;

            // 1) fonte -> work[0] (com transição: o novo em work[0], o anterior em _outgoing, mistura em work[1])
            DrawSource(slot, slot.Current, _work[0]!);
            // efeitos só deste clip (antes da transição e dos efeitos da layer)
            int w = slot.ClipEffects.Length > 0 && hasCurrent ? ApplyEffects(slot.ClipEffects, _work, 0, updateHistory: main) : 0;
            if (slot.TransitionActive)
            {
                DrawSource(slot, slot.Outgoing, _outgoing!); // sem clip anterior: fica transparente
                var leavingTex = _outgoing!;
                if (slot.OutgoingUnder != null || slot.OutgoingMix < 0.999f)
                {
                    // o que saía de uma transição interrompida: os dois clips na proporção em que estavam
                    DrawSource(slot, slot.OutgoingUnder, _outgoingUnder!);
                    var mixLp = new LayerParams { TransitionMix = slot.OutgoingMix, TransitionKind = 7 };
                    ctx.UpdateSubresource(in mixLp, _layerCb!);
                    Pass(_psTransition!, _outgoingMixed!.Rtv, _outgoing!.Srv, _outgoingUnder!.Srv);
                    leavingTex = _outgoingMixed!;
                }
                var lp = new LayerParams { TransitionMix = slot.TransitionProgress, TransitionKind = slot.Transition };
                ctx.UpdateSubresource(in lp, _layerCb!);
                Pass(_psTransition!, _work[1 - w]!.Rtv, _work[w]!.Srv, leavingTex.Srv);
                w = 1 - w;
            }

            // 2) efeitos da layer   3) mistura na composição
            w = ApplyEffects(slot.Effects, _work, w, updateHistory: main);
            var ls = slot.LayerShape;
            var blend = new LayerParams
            {
                Opacity = slot.Opacity, Blend = slot.ClipBlend >= 0 ? slot.ClipBlend : slot.Blend,
                LayerX = ls.X, LayerY = ls.Y, LayerScaleX = ls.ScaleX, LayerScaleY = ls.ScaleY,
                LayerRotation = ls.Rotation * MathF.PI / 180,
                LayerRadiusTL = ls.TopLeft, LayerRadiusTR = ls.TopRight, LayerRadiusBR = ls.BottomRight, LayerRadiusBL = ls.BottomLeft,
            };
            ctx.UpdateSubresource(in blend, _layerCb!);
            int next = 1 - cur;
            Pass(transparent ? _psBlendAlpha! : _psBlend!, pair[next]!.Rtv, pair[cur]!.Srv, _work[w]!.Srv);
            cur = next;
        }
        if (!main) return cur;

        cur = ApplyEffects(MasterEffects, pair, cur);

        // test card no lugar da composição, para alinhar os slices nos projetores
        if (ShowTestCard || BlendTest > 0)
        {
            var lp = new LayerParams { Opacity = 1, SourceKind = BlendTest > 0 ? 2 + BlendTest : (float)SourceKind.TestCard };
            ctx.UpdateSubresource(in lp, _layerCb!);
            cur = 1 - cur;
            Pass(_psSource!, pair[cur]!.Rtv, null);
        }

        // libera o histórico de efeitos de feedback que saíram de uso
        if (_history.Count > _usedThisFrame.Count)
            foreach (var key in _history.Keys.Where(k => !_usedThisFrame.Contains(k)).ToList())
            {
                _history[key].Dispose();
                _history.Remove(key);
            }
        return cur;
    }

    /// <summary>VJ_PERF=caminho: grava, a cada segundo, quanto tempo cada etapa do quadro levou (diagnóstico).</summary>
    static readonly string? PerfLog = Environment.GetEnvironmentVariable("VJ_PERF");
    readonly long[] _perf = new long[4];

    void Run()
    {
        try { Init(); }
        catch (Exception ex) { Error?.Invoke(ex); return; }

        var fpsClock = Stopwatch.StartNew();
        int failures = 0;

        while (_running)
        {
            // um quadro com problema não pode derrubar o programa: anota, espera um instante e tenta o próximo.
            // Placa de vídeo reiniciada pelo Windows (driver travou, computador fraco): avisa para o VJesus se reabrir sozinho.
            try
            {
                RenderFrame(fpsClock);
                failures = 0;
            }
            catch (Exception ex)
            {
                failures++;
                bool lost = false;
                try { lost = _device != null && _device.DeviceRemovedReason.Failure; } catch { lost = true; }
                VJApp.Program.LogError(lost ? "placa de vídeo" : "motor", ex);
                if (lost || failures >= 50) { DeviceLost?.Invoke(ex); return; }
                if (failures == 1) Error?.Invoke(ex);
                Thread.Sleep(20);
            }
        }
    }

    /// <summary>Placa de vídeo perdida (o Windows reiniciou o driver) ou falhas seguidas: o motor parou.</summary>
    public event Action<Exception>? DeviceLost;

    int _fpsFrames;

    /// <summary>Quadros por segundo: "60", "30" ou "auto" (60 enquanto o computador aguenta; cai para 30 se não der).</summary>
    public volatile string FrameMode = "auto";
    /// <summary>1 = um quadro a cada atualização do monitor (60 fps num monitor de 60 Hz); 2 = um a cada duas (30 fps).</summary>
    volatile int _interval = 1;
    public int FrameInterval => _interval;
    long _presentTicks, _workTicks;
    int _slowSeconds, _easySeconds;
    string _lastMode = "auto";

    /// <summary>Modo automático: com 60 fps faltando por 3 s seguidos, passa a 30; com folga de sobra por 15 s, volta a 60.</summary>
    void AdaptFrameRate(int frames, double seconds)
    {
        double fps = frames / Math.Max(0.001, seconds);
        double workMs = frames > 0 ? _workTicks * 1000.0 / Stopwatch.Frequency / frames : 0;
        _workTicks = 0;
        string mode = FrameMode;
        // trocou o modo (ex.: desligou o modo computador fraco): começa do jeito escolhido, sem esperar
        if (mode != _lastMode) { _lastMode = mode; _interval = mode == "30" ? 2 : 1; _slowSeconds = 0; _easySeconds = 0; return; }
        if (mode == "30") { _interval = 2; return; }
        if (mode == "60") { _interval = 1; return; }
        if (_interval == 1)
        {
            _slowSeconds = fps < 50 ? _slowSeconds + 1 : 0;
            if (_slowSeconds >= 3) { _interval = 2; _slowSeconds = 0; _easySeconds = 0; }
        }
        else
        {
            _easySeconds = workMs < 9 ? _easySeconds + 1 : 0;
            if (_easySeconds >= 15) { _interval = 1; _easySeconds = 0; _slowSeconds = 0; }
        }
    }

    void RenderFrame(Stopwatch fpsClock)
    {
        int frames = _fpsFrames;
        try
        {
            double now = _clock.Elapsed.TotalSeconds;
            ApplyPendingOutputs();
            DisposeRetired();
            ApplyStreaming();
            ApplyCompSize();
            CompilePendingEffects();
            AdoptPendingSources(now);

            float time = (float)now;
            long p0 = Stopwatch.GetTimestamp();
            SharedVideo.Frame++;
            UpdateSources(now);
            long p1 = Stopwatch.GetTimestamp();
            int result = Compose(time, _comp, _ => true, main: true);
            result = ApplyAttacks(_comp, result, time);
            UpdatePanicMedia(now);
            DrawOverlay(_comp[result]!, now, time);

            SendStreams(_comp[result]!, time);
            long p2 = Stopwatch.GetTimestamp();
            UpdatePreview(_comp[result]!, time);
            UpdateStageFeed(_comp[result]!, time);
            long p3 = Stopwatch.GetTimestamp();
            RenderOutputs(_comp[result]!, ComposeGroups(time, now), time);
            long p4 = Stopwatch.GetTimestamp();
            _workTicks += p4 - p0 - Interlocked.Exchange(ref _presentTicks, 0); // trabalho do quadro, sem a espera do monitor
            if (PerfLog != null) { _perf[0] += p1 - p0; _perf[1] += p2 - p1; _perf[2] += p3 - p2; _perf[3] += p4 - p3; }

            frames++;
            if (fpsClock.ElapsedMilliseconds >= 1000)
            {
                if (PerfLog != null && frames > 0)
                {
                    double ms(long t) => t * 1000.0 / Stopwatch.Frequency / frames;
                    File.AppendAllText(PerfLog, $"{DateTime.Now:HH:mm:ss} fps {frames} | por quadro (ms): videos {ms(_perf[0]):0.0}  composicao {ms(_perf[1]):0.0}  previa {ms(_perf[2]):0.0}  saidas {ms(_perf[3]):0.0}  | faltas de audio {Interlocked.Exchange(ref VideoPlayer.AudioUnderruns, 0)} {VideoPlayer.LastUnderrun}\n");
                    Array.Clear(_perf);
                }
                Stats?.Invoke(frames * 1000.0 / fpsClock.ElapsedMilliseconds);
                AdaptFrameRate(frames, fpsClock.ElapsedMilliseconds / 1000.0);
                frames = 0;
                fpsClock.Restart();
            }
        }
        finally { _fpsFrames = frames; }
    }

    public void Dispose()
    {
        _running = false;
        _thread.Join(2000);
        foreach (var slot in Layers)
        {
            slot.Current?.Dispose();
            slot.Outgoing?.Dispose();
            slot.OutgoingUnder?.Dispose();
            lock (slot.Lock) slot.PendingPlayer?.Dispose();
        }
        DisposePanicMedia();
        foreach (var h in _history.Values) h.Dispose();
        foreach (var fx in _effects.Values) fx.Ps.Dispose();
        for (int i = 0; i < 2; i++) { _comp[i]?.Dispose(); _work[i]?.Dispose(); }
        _outgoing?.Dispose();
        _outgoingUnder?.Dispose();
        _outgoingMixed?.Dispose();
        _sampler?.Dispose();
        _frameCb?.Dispose();
        _layerCb?.Dispose();
        _genCb?.Dispose();
        _effectCb?.Dispose();
        _psSource?.Dispose();
        _psBlend?.Dispose();
        _psBlendAlpha?.Dispose();
        _psTransition?.Dispose();
        DisposeStreams();
        DisposeGroups();
        DisposeOutputs();
        DisposeAttacks();
        DisposeLyrics();
        _vs?.Dispose();
        _ctx?.Dispose();
        _device?.Dispose();
    }
}
