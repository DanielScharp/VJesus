using System.Drawing;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace VJApp.Engine;

[StructLayout(LayoutKind.Sequential)]
struct SpriteParams
{
    public float DestX, DestY, DestW, DestH;
    public float SrcX, SrcY, SrcW, SrcH;
    public float TranslateX, TranslateY;
    public float Rotation;
    public float Scale;
    public float PivotX, PivotY;
    public float Opacity;
    public float Brightness;
    public float ClipX, ClipY, ClipW, ClipH;
    public float Fx, FxForce, FxTime, Aspect;
}

/// <summary>Um slide já na GPU: as três imagens (paradas, animadas, caixa) e quando entrou/saiu.</summary>
sealed class SlideGpu(LyricsFrame frame, double start) : IDisposable
{
    public readonly LyricsFrame Frame = frame;
    public readonly double Start = start;
    public double? OutStart;
    public ID3D11Texture2D? StaticTex, AnimTex, BoxTex;
    public ID3D11ShaderResourceView? StaticSrv, AnimSrv, BoxSrv;
    /// <summary>Aviso numa linha: os pedaços da tira, a faixa de fundo e quanto a tira já andou.</summary>
    public readonly List<(ID3D11Texture2D Tex, ID3D11ShaderResourceView Srv, int Width)> TickerChunks = [];
    public ID3D11Texture2D? BarTex;
    public ID3D11ShaderResourceView? BarSrv;
    public double TickerPos;
    public double? TickerLast;

    public void Dispose()
    {
        foreach (var c in TickerChunks) { c.Srv.Dispose(); c.Tex.Dispose(); }
        TickerChunks.Clear();
        BarSrv?.Dispose(); BarTex?.Dispose();
        StaticSrv?.Dispose(); StaticTex?.Dispose();
        AnimSrv?.Dispose(); AnimTex?.Dispose();
        BoxSrv?.Dispose(); BoxTex?.Dispose();
    }
}

/// <summary>Estado da letra numa layer: a imagem montada a cada quadro e os slides que estão entrando/saindo.</summary>
sealed class LyricsGpu : IDisposable
{
    public RenderTexture? Target;
    public SlideGpu? Current;
    public readonly List<SlideGpu> Leaving = [];
    public int Version = -1;
    public bool Drawn;

    public void Dispose()
    {
        Target?.Dispose();
        Current?.Dispose();
        foreach (var s in Leaving) s.Dispose();
    }
}

/// <summary>
/// Letras animadas na GPU: a entrada/saída do slide (fade, subir, zoom, palavra por palavra…) e as
/// palavras marcadas com &lt;anim&gt; (balançar, flutuar, ondular, óculos 3D…) são calculadas a cada quadro, sem
/// redesenhar o texto.
/// </summary>
partial class Renderer
{
    ID3D11VertexShader? _vsSprite;
    ID3D11PixelShader? _psSprite;
    ID3D11Buffer? _spriteCb;
    ID3D11BlendState? _alphaBlend;

    void InitLyrics(string src, string path)
    {
        _vsSprite = _device!.CreateVertexShader(ShaderCache.Compile(src, "VSSprite", path, _vsProfile).Span);
        _psSprite = _device.CreatePixelShader(ShaderCache.Compile(src, "PSSprite", path, _psProfile).Span);
        _spriteCb = CreateCb<SpriteParams>();
        // mistura "por cima" (resultado fica pré-multiplicado; o PSSource desfaz com ColorMode 3)
        var desc = new BlendDescription();
        desc.RenderTarget[0] = new RenderTargetBlendDescription
        {
            BlendEnable = true,
            SourceBlend = Blend.SourceAlpha, DestinationBlend = Blend.InverseSourceAlpha, BlendOperation = BlendOperation.Add,
            SourceBlendAlpha = Blend.One, DestinationBlendAlpha = Blend.InverseSourceAlpha, BlendOperationAlpha = BlendOperation.Add,
            RenderTargetWriteMask = ColorWriteEnable.All,
        };
        _alphaBlend = _device.CreateBlendState(desc);
    }

    void DisposeLyrics()
    {
        _overlayGpu.Dispose();
        _panicGpu.Dispose();
        _alphaBlend?.Dispose();
        _spriteCb?.Dispose();
        _psSprite?.Dispose();
        _vsSprite?.Dispose();
    }

    ID3D11Texture2D? Upload(byte[]? pixels, out ID3D11ShaderResourceView? srv) =>
        Upload(pixels, LyricsFeed.Width, LyricsFeed.Height, out srv);

    unsafe ID3D11Texture2D? Upload(byte[]? pixels, int width, int height, out ID3D11ShaderResourceView? srv)
    {
        srv = null;
        if (pixels == null) return null;
        fixed (byte* p = pixels)
        {
            var tex = _device!.CreateTexture2D(new Texture2DDescription(
                Format.B8G8R8A8_UNorm, (uint)width, (uint)height, 1, 1, BindFlags.ShaderResource, ResourceUsage.Immutable),
                new SubresourceData((IntPtr)p, (uint)(width * 4)));
            srv = _device.CreateShaderResourceView(tex);
            return tex;
        }
    }

    /// <summary>Monta a imagem da letra desta layer no quadro atual (chamado uma vez por quadro).</summary>
    void UpdateLyrics(LayerSource source, double now, float time)
    {
        var gpu = source.LyricsGpu ??= new LyricsGpu();
        if (gpu.Target != null && (gpu.Target.Width != _rw || gpu.Target.Height != _rh)) { gpu.Target.Dispose(); gpu.Target = null; }
        gpu.Target ??= new RenderTexture(_device!, _rw, _rh); // no tamanho real da composição
        _ctx!.ClearRenderTargetView(gpu.Target.Rtv, new Color4(0, 0, 0, 0));
        DrawFeed(source.Lyrics!, gpu, gpu.Target, now, time);
        gpu.Drawn = true;
    }

    /// <summary>Contagem e avisos: por cima de tudo, direto na composição pronta (a letra e os vídeos ficam embaixo).</summary>
    public volatile LyricsFeed? Overlay;
    public volatile bool OverlayBackground;
    readonly LyricsGpu _overlayGpu = new();

    /// <summary>Em quais grupos (telões) a contagem e os avisos aparecem; null = em todos. A tela de pânico vale sempre em todos.</summary>
    public volatile HashSet<int>? OverlayGroups;

    void DrawOverlay(RenderTexture target, double now, float time, bool text = true)
    {
        if (text && Overlay is { } feed)
        {
            if (OverlayBackground) _ctx!.ClearRenderTargetView(target.Rtv, new Color4(0, 0, 0, 1));
            DrawFeed(feed, _overlayGpu, target, now, time);
        }
        // tela de pânico: por cima de absolutamente tudo (vídeos, letra, avisos e ataques)
        DrawPanicMedia(target);
        if (Panic is { } panic) DrawFeed(panic, _panicGpu, target, now, time);
    }

    /// <summary>Tela de pânico (logo ou cor) que cobre o telão inteiro na hora.</summary>
    public volatile LyricsFeed? Panic;
    readonly LyricsGpu _panicGpu = new();

    void DrawFeed(LyricsFeed feed, LyricsGpu gpu, RenderTexture targetTex, double now, float time)
    {
        // slide novo: o atual começa a sair e o novo a entrar
        var (version, frame) = feed.Snapshot();
        if (version != gpu.Version)
        {
            gpu.Version = version;
            if (gpu.Current != null)
            {
                gpu.Current.OutStart = now;
                gpu.Leaving.Add(gpu.Current);
            }
            var slide = new SlideGpu(frame, now);
            slide.StaticTex = Upload(frame.Static, out slide.StaticSrv);
            slide.AnimTex = Upload(frame.Animated, out slide.AnimSrv);
            slide.BoxTex = Upload(frame.Box, out slide.BoxSrv);
            if (frame.Ticker is { } tk)
            {
                foreach (var (px, w) in tk.Chunks)
                    if (Upload(px, w, tk.Height, out var csrv) is { } ctex && csrv != null) slide.TickerChunks.Add((ctex, csrv, w));
                slide.BarTex = Upload(tk.Bar, 4, 4, out slide.BarSrv);
            }
            gpu.Current = slide;
        }

        var ctx = _ctx!;
        var target = targetTex.Rtv;
        if (feed.Kinetic is { } kinetic)
        {
            // animação de letra ao vivo: a imagem inteira vem da página que desenha a animação
            foreach (var old in gpu.Leaving) old.Dispose();
            gpu.Leaving.Clear();
            kinetic.Update(_device!, ctx);
            if (kinetic.Srv == null) return;
            ctx.PSSetShaderResource(0, null!);
            ctx.OMSetRenderTargets(target);
            ctx.RSSetViewport(new Viewport(targetTex.Width, targetTex.Height)); // posições em 1920×1080, alvo no tamanho real
            ctx.OMSetBlendState(_alphaBlend);
            SetFrameParams(LyricsFeed.Width, LyricsFeed.Height, time);
            ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            ctx.VSSetShader(_vsSprite);
            ctx.PSSetShader(_psSprite);
            ctx.VSSetConstantBuffer(0, _frameCb);
            ctx.VSSetConstantBuffer(4, _spriteCb);
            ctx.PSSetConstantBuffer(4, _spriteCb);
            ctx.PSSetSampler(0, _sampler);
            DrawSprite(kinetic.Srv, new RectangleF(0, 0, LyricsFeed.Width, LyricsFeed.Height), 0, 0, 0, 1, 1, 1);
            ctx.OMSetBlendState(null);
            ctx.PSSetShaderResource(0, null!);
            return;
        }
        if (gpu.Current is not { Frame.Empty: false } && gpu.Leaving.Count == 0) return; // nada para desenhar
        ctx.PSSetShaderResource(0, null!);
        ctx.OMSetRenderTargets(target);
        ctx.RSSetViewport(new Viewport(targetTex.Width, targetTex.Height));
        ctx.OMSetBlendState(_alphaBlend);
        SetFrameParams(LyricsFeed.Width, LyricsFeed.Height, time);
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.VSSetShader(_vsSprite);
        ctx.PSSetShader(_psSprite);
        ctx.VSSetConstantBuffer(0, _frameCb);
        ctx.VSSetConstantBuffer(4, _spriteCb);
        ctx.PSSetConstantBuffer(4, _spriteCb);
        ctx.PSSetSampler(0, _sampler);

        // quem está saindo: some (ou sai pelo lado) no mesmo tempo da transição do slide novo
        foreach (var old in gpu.Leaving.ToList())
        {
            float dur = Math.Max(0.001f, (gpu.Current?.Frame.TransitionSeconds ?? old.Frame.TransitionSeconds) * 0.7f);
            float q = (float)((now - old.OutStart!.Value) / dur);
            string type = gpu.Current?.Frame.Transition ?? old.Frame.Transition;
            if (q >= 1 || type == "corte")
            {
                old.Dispose();
                gpu.Leaving.Remove(old);
                continue;
            }
            DrawSlide(old, Ease(1 - q), type, leaving: true, now);
        }
        if (gpu.Current is { } cur && !cur.Frame.Empty)
        {
            float dur = cur.Frame.TransitionSeconds;
            float p = dur <= 0 || cur.Frame.Transition == "corte" ? 1 : (float)Math.Clamp((now - cur.Start) / dur, 0, 1);
            DrawSlide(cur, p, cur.Frame.Transition, leaving: false, now);
        }

        ctx.OMSetBlendState(null);
        ctx.PSSetShaderResource(0, null!);
    }

    static float Ease(float t) => t * t * (3 - 2 * t);

    void DrawSlide(SlideGpu slide, float p, string type, bool leaving, double now)
    {
        var f = slide.Frame;
        float e = Ease(Math.Clamp(p, 0, 1));
        if (f.Ticker is { } ticker)
        {
            DrawTicker(slide, ticker, SlideTransform(type, e, leaving, perPiece: false), now);
            return;
        }
        int words = Math.Max(1, f.WordCount), lines = Math.Max(1, f.LineCount);

        // caixa de fundo: acompanha o slide inteiro
        if (slide.BoxSrv != null)
        {
            var t = SlideTransform(type, e, leaving, perPiece: false);
            DrawSprite(slide.BoxSrv, new RectangleF(0, 0, LyricsFeed.Width, LyricsFeed.Height), t.Dx, t.Dy, 0, t.Scale, t.Opacity, 1);
        }

        foreach (var s in f.Sprites)
        {
            var srv = s.FromAnimLayer ? slide.AnimSrv : slide.StaticSrv;
            if (srv == null) continue;

            // palavra por palavra / linha por linha: cada pedaço tem seu próprio tempo
            float pe = e;
            if (type is "palavra" or "maquina")
            {
                float overlap = type == "maquina" ? 1 : 3;
                pe = Math.Clamp(p * (words + overlap) - s.Index, 0, overlap) / overlap;
                if (type == "maquina") pe = pe > 0 ? 1 : 0;
                pe = Ease(pe);
            }
            else if (type == "linha")
            {
                pe = Ease(Math.Clamp(p * (lines + 1.5f) - s.Line, 0, 1.5f) / 1.5f);
            }
            if (leaving) pe = e; // na saída tudo some junto

            var t = SlideTransform(type, pe, leaving, perPiece: type is "palavra" or "linha");
            float rot = 0, scale = t.Scale, dx = t.Dx, dy = t.Dy, opacity = t.Opacity, bright = 1;
            if (s.Anim is { } a) Animate(a, now, s.Index, ref dx, ref dy, ref rot, ref scale, ref opacity, ref bright);
            // ondular e óculos 3D deformam a própria imagem da palavra, no shader
            float fx = s.Anim?.Type switch { "ondular" => 1, "oculos3d" => 2, _ => 0 };
            float fxTime = s.Anim is { } fa ? (float)((now * fa.Speed + s.Index * 0.37) % 3600) : 0;
            DrawSprite(srv, s.Rect, dx, dy, rot, scale, opacity, bright, fx, s.Anim?.Intensity ?? 0, fxTime);
        }
    }

    /// <summary>Movimento da transição de slide. e: 0 = começo, 1 = no lugar.</summary>
    static (float Dx, float Dy, float Scale, float Opacity) SlideTransform(string type, float e, bool leaving, bool perPiece)
    {
        float k = 1 - e; // quanto falta
        float dir = leaving ? -1 : 1; // na saída, continua o movimento para o outro lado
        return type switch
        {
            "subir" => (0, dir * k * 90, 1, e),
            "descer" => (0, -dir * k * 90, 1, e),
            "esquerda" => (dir * k * 160, 0, 1, e),
            "direita" => (-dir * k * 160, 0, 1, e),
            "zoom" => (0, 0, leaving ? 1 + k * 0.1f : 0.85f + 0.15f * e, e),
            "aproximar" => (0, 0, leaving ? 1 - k * 0.1f : 1.25f - 0.25f * e, e),
            "palavra" or "linha" when perPiece => (0, k * 30, 1, e),
            "maquina" => (0, 0, 1, e),
            _ => (0, 0, 1, e), // fade
        };
    }

    /// <summary>Animação contínua de um trecho (&lt;anim&gt;).</summary>
    static void Animate(WordAnim a, double now, int seed, ref float dx, ref float dy, ref float rot, ref float scale, ref float opacity, ref float bright)
    {
        double t = now * a.Speed + seed * 0.37;
        float w = (float)Math.Sin(t * Math.PI * 2);
        switch (a.Type)
        {
            case "balancar": rot += w * 0.10f * a.Intensity; break;
            case "flutuar": dy += w * 12 * a.Intensity; break;
            case "pulsar": scale *= 1 + 0.08f * a.Intensity * (0.5f + 0.5f * w); break;
            case "tremer":
            {
                double k = Math.Floor(now * 30 * a.Speed);
                dx += (float)((Hash(k, seed) - 0.5) * 8 * a.Intensity);
                dy += (float)((Hash(k + 17, seed) - 0.5) * 8 * a.Intensity);
                break;
            }
            case "brilhar": bright *= 1 + 0.6f * a.Intensity * (0.5f + 0.5f * w); break;
            case "piscar": opacity *= w > -0.3f ? 1 : Math.Max(0, 1 - a.Intensity); break;
            case "girar": rot += (float)(t * Math.PI * 2 * 0.25 * a.Intensity % (Math.PI * 2)); break;
            case "oculos3d":
            {
                double k = Math.Floor(now * 14 * a.Speed);
                dx += (float)((Hash(k, seed) - 0.5) * 5 * a.Intensity);
                dy += (float)((Hash(k + 17, seed) - 0.5) * 3 * a.Intensity);
                break;
            }
            case "onda": dy += w * 10 * a.Intensity; rot += (float)Math.Cos(t * Math.PI * 2) * 0.05f * a.Intensity; break;
        }
    }

    static double Hash(double a, int b) { double v = Math.Sin(a * 12.9898 + b * 78.233) * 43758.5453; return v - Math.Floor(v); }

    /// <summary>
    /// Aviso numa linha: a faixa de fundo e a tira de texto. Parada quando cabe; senão entra pela direita e
    /// vai passando, voltando de novo depois de um espaço. Só muda a posição a cada quadro (nada é redesenhado).
    /// </summary>
    void DrawTicker(SlideGpu slide, TickerStrip tk, (float Dx, float Dy, float Scale, float Opacity) t, double now)
    {
        if (t.Opacity <= 0.001f) return;
        if (slide.BarSrv != null) DrawTexRect(slide.BarSrv, tk.BarRect, t.Dx, t.Dy, t.Opacity);
        if (slide.TickerChunks.Count == 0) return;
        if (!tk.Scrolls)
        {
            DrawStrip(slide, tk.X + t.Dx, tk.Y + t.Dy, tk.Height, t.Opacity);
            return;
        }
        // começa já à vista, no começo do texto, e fica parado um instante para dar tempo de ler o início
        double W = LyricsFeed.Width, period = tk.Width + tk.Gap;
        if (slide.TickerLast is null) slide.TickerPos = W - tk.X;
        // anda pelo tempo que passou (o aviso pode ser desenhado em mais de um telão no mesmo quadro)
        if (slide.TickerLast is { } last && now > last && now - slide.Start > TickerHoldSeconds)
        {
            float speed = Math.Clamp(Overlay?.TickerSpeed ?? 150, 10, 2000);
            slide.TickerPos += Math.Min(now - last, 0.25) * speed; // um engasgo não faz o texto pular
        }
        if (slide.TickerLast is null || now > slide.TickerLast) slide.TickerLast = now;
        double pos = slide.TickerPos;
        // cópias k = 0, 1, 2…, cada uma um período depois da outra; as que já saíram pela esquerda contam como voltas
        int passes = pos < W + tk.Width ? 0 : (int)Math.Floor((pos - W - tk.Width) / period) + 1;
        Volatile.Write(ref slide.Frame.TickerPasses, passes);
        for (int k = passes; ; k++)
        {
            double x = W - pos + k * period;
            if (x >= W) break;
            DrawStrip(slide, (float)x + t.Dx, tk.Y + t.Dy, tk.Height, t.Opacity);
        }
    }

    const double TickerHoldSeconds = 1.5;

    void DrawStrip(SlideGpu slide, float x, float y, int height, float opacity)
    {
        foreach (var (_, srv, w) in slide.TickerChunks)
        {
            if (x + w > 0 && x < LyricsFeed.Width) DrawTexRect(srv, new RectangleF(x, y, w, height), 0, 0, opacity);
            x += w;
        }
    }

    /// <summary>Desenha uma textura inteira num retângulo da composição.</summary>
    void DrawTexRect(ID3D11ShaderResourceView srv, RectangleF r, float dx, float dy, float opacity)
    {
        var p = new SpriteParams
        {
            ClipX = 0, ClipY = 0, ClipW = 1, ClipH = 1, Aspect = LyricsFeed.Width / (float)LyricsFeed.Height,
            DestX = r.X, DestY = r.Y, DestW = r.Width, DestH = r.Height,
            SrcX = 0, SrcY = 0, SrcW = 1, SrcH = 1,
            TranslateX = dx, TranslateY = dy, Rotation = 0, Scale = 1,
            PivotX = r.X + r.Width / 2, PivotY = r.Y + r.Height / 2,
            Opacity = Math.Clamp(opacity, 0, 1), Brightness = 1,
        };
        _ctx!.UpdateSubresource(in p, _spriteCb!);
        _ctx.PSSetShaderResource(0, srv);
        _ctx.Draw(6, 0);
    }

    void DrawSprite(ID3D11ShaderResourceView srv, RectangleF r, float dx, float dy, float rot, float scale, float opacity, float bright, float fx = 0, float fxForce = 0, float fxTime = 0)
    {
        if (opacity <= 0.001f) return;
        float W = LyricsFeed.Width, H = LyricsFeed.Height;
        var clip = r;
        // o efeito empurra a palavra para fora do retângulo: desenha numa área maior
        if (fx > 0) { float m = r.Height * 0.2f * fxForce; r = RectangleF.Inflate(r, m, m); }
        var p = new SpriteParams
        {
            ClipX = clip.X / W, ClipY = clip.Y / H, ClipW = clip.Width / W, ClipH = clip.Height / H,
            Fx = fx, FxForce = fxForce, FxTime = fxTime, Aspect = W / H,
            DestX = r.X, DestY = r.Y, DestW = r.Width, DestH = r.Height,
            SrcX = r.X / W, SrcY = r.Y / H, SrcW = r.Width / W, SrcH = r.Height / H,
            TranslateX = dx, TranslateY = dy, Rotation = rot, Scale = scale,
            PivotX = r.X + r.Width / 2, PivotY = r.Y + r.Height / 2,
            Opacity = Math.Clamp(opacity, 0, 1), Brightness = bright,
        };
        _ctx!.UpdateSubresource(in p, _spriteCb!);
        _ctx.PSSetShaderResource(0, srv);
        _ctx.Draw(6, 0);
    }
}
