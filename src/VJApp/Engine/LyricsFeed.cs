using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Text.RegularExpressions;
using VJApp.Model;

namespace VJApp.Engine;

/// <summary>Animação contínua de um trecho (&lt;anim tipo intensidade velocidade&gt;).</summary>
sealed record WordAnim(string Type, float Intensity, float Speed);

/// <summary>
/// Um pedaço da imagem do slide que a GPU desenha e movimenta sozinho: uma palavra, uma linha,
/// um grupo animado ou o slide inteiro. Coordenadas em pixels da composição (1920×1080).
/// </summary>
sealed record LyricSprite(RectangleF Rect, bool FromAnimLayer, int Index, int Line, WordAnim? Anim);

/// <summary>
/// Um slide pronto para a GPU: as palavras paradas, as palavras animadas e a caixa de fundo em
/// imagens separadas (fundo transparente), mais a lista de pedaços e a transição de entrada.
/// </summary>
sealed class LyricsFrame
{
    public required byte[]? Static { get; init; }
    public required byte[]? Animated { get; init; }
    public required byte[]? Box { get; init; }
    public required List<LyricSprite> Sprites { get; init; }
    public required RectangleF BoxRect { get; init; }
    public required string Transition { get; init; }
    public required float TransitionSeconds { get; init; }
    public int WordCount { get; init; }
    public int LineCount { get; init; }
    /// <summary>Aviso numa linha só (faixa em cima ou embaixo); null nos slides comuns.</summary>
    public TickerStrip? Ticker { get; init; }
    /// <summary>Quantas vezes o aviso rolante já passou inteiro pela tela (o motor conta; a sequência de avisos espera).</summary>
    public int TickerPasses;
    public bool Empty => Sprites.Count == 0 && Box == null && Ticker == null;
}

/// <summary>
/// Aviso numa linha só: o texto é desenhado uma vez numa tira comprida (em pedaços de até
/// <see cref="LyricsFeed.TickerChunk"/> pixels, que qualquer placa aceita) e a GPU só desliza a tira.
/// </summary>
sealed class TickerStrip
{
    /// <summary>Pedaços da tira, da esquerda para a direita (BGRA, altura <see cref="Height"/>).</summary>
    public required List<(byte[] Pixels, int Width)> Chunks { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    /// <summary>Onde a tira fica: X quando cabe parada (ou onde começa na prévia), Y sempre.</summary>
    public required float X { get; init; }
    public required float Y { get; init; }
    /// <summary>Não cabe na largura: vai passando da direita para a esquerda.</summary>
    public required bool Scrolls { get; init; }
    /// <summary>Espaço entre o fim do texto e a próxima volta (pixels da composição).</summary>
    public required float Gap { get; init; }
    /// <summary>Faixa de fundo de ponta a ponta (cor numa imagem 4×4 esticada), ou null sem caixa.</summary>
    public byte[]? Bar { get; init; }
    public RectangleF BarRect { get; init; }
}

/// <summary>
/// A letra que está no telão. Desenha o slide (contorno, sombra, caixa, trechos formatados) em
/// imagens separadas e entrega para o motor, que anima a entrada/saída do slide e as palavras
/// marcadas com &lt;anim&gt; direto na GPU a cada quadro.
/// </summary>
sealed class LyricsFeed
{
    public const int Width = Renderer.CompWidth, Height = Renderer.CompHeight;
    const int Bytes = Width * Height * 4;

    readonly object _lock = new();

    /// <summary>Animação de letra ao vivo (tipografia cinética): enquanto estiver ligada, a layer mostra ela no lugar dos slides.</summary>
    public volatile ILiveSource? Kinetic;
    LyricsFrame _frame = EmptyFrame("fade", 0.3f);
    int _version;
    int _renderSeq;

    static LyricsFrame EmptyFrame(string transition, float seconds) => new()
    {
        Static = null, Animated = null, Box = null, Sprites = [], BoxRect = RectangleF.Empty,
        Transition = transition, TransitionSeconds = seconds,
    };

    /// <summary>
    /// Mostra uma imagem pronta do tamanho da composição (BGRA, 1920×1080), ou nada (null), entrando e
    /// saindo com um esmaecer do tempo dado. Usado pela tela de pânico.
    /// </summary>
    public void ShowImage(byte[]? bgra, float seconds)
    {
        Interlocked.Increment(ref _renderSeq); // um texto que ainda estava sendo desenhado não substitui a imagem
        var frame = bgra == null ? EmptyFrame("fade", seconds) : new LyricsFrame
        {
            Static = bgra, Animated = null, Box = null, BoxRect = RectangleF.Empty,
            Sprites = [new LyricSprite(new RectangleF(0, 0, Width, Height), false, 0, 0, null)],
            Transition = seconds <= 0.01f ? "corte" : "fade", TransitionSeconds = seconds,
        };
        lock (_lock) { _frame = frame; _version++; }
    }
    /// <summary>Muda o texto (null ou vazio = telão sem letra). O desenho acontece fora da thread da UI.</summary>
    public void Show(string? text, LyricStyle style) => Show(text, style, Render);

    /// <summary>Mostra o texto como aviso numa linha só, rolando se não couber (ver <see cref="RenderTicker"/>).</summary>
    public void ShowTicker(string? text, LyricStyle style) => Show(text, style, RenderTicker);

    /// <summary>Velocidade do aviso rolante, em pixels da composição (1920×1080) por segundo. Muda na hora, sem recomeçar.</summary>
    public volatile float TickerSpeed = 150;

    void Show(string? text, LyricStyle style, Func<string?, LyricStyle, LyricsFrame> render)
    {
        int seq = Interlocked.Increment(ref _renderSeq);
        var s = style.Clone();
        Task.Run(() =>
        {
            var frame = render(text, s);
            lock (_lock)
            {
                if (seq != _renderSeq) return; // já pediram outro texto
                _frame = frame;
                _version++;
            }
        });
    }

    /// <summary>Slide atual e uma versão que muda a cada slide novo. Render thread.</summary>
    public (int Version, LyricsFrame Frame) Snapshot()
    {
        lock (_lock) return (_version, _frame);
    }

    // ---------------- texto com formatação por trecho ----------------

    /// <summary>Um trecho de texto com a mesma formatação.</summary>
    sealed record Run(string Text, bool Bold, bool Italic, bool Underline, Color? Color, float Scale, WordAnim? Anim, string? Font = null);

    static readonly Regex Tag = new(@"<(/?)(b|i|u|cor|tam|anim|fonte)(?:\s+([^>]*))?>", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Lê as marcações de trecho: &lt;b&gt; negrito, &lt;i&gt; itálico, &lt;u&gt; sublinhado, &lt;cor #RRGGBB&gt; cor,
    /// &lt;tam 130%&gt; tamanho e &lt;anim balançar 1 1&gt; animação. Retorna as linhas, cada uma com seus trechos.
    /// </summary>
    static List<List<Run>> Parse(string text, LyricStyle style)
    {
        var lines = new List<List<Run>> { new() };
        bool bold = style.Bold, italic = style.Italic, underline = false;
        var colors = new Stack<Color?>();
        var scales = new Stack<float>();
        var anims = new Stack<WordAnim?>();
        var fonts = new Stack<string?>();
        string? font = null;
        Color? color = null;
        float scale = 1;
        WordAnim? anim = null;

        void Emit(string s)
        {
            if (style.Uppercase) s = s.ToUpperInvariant();
            var parts = s.Split('\n');
            for (int i = 0; i < parts.Length; i++)
            {
                if (i > 0) lines.Add([]);
                if (parts[i].Length > 0) lines[^1].Add(new Run(parts[i], bold, italic, underline, color, scale, anim, font));
            }
        }

        int pos = 0;
        foreach (Match m in Tag.Matches(text))
        {
            Emit(text[pos..m.Index]);
            pos = m.Index + m.Length;
            bool close = m.Groups[1].Value == "/";
            string arg = m.Groups[3].Value.Trim();
            switch (m.Groups[2].Value.ToLowerInvariant())
            {
                case "b": bold = close ? style.Bold : true; break;
                case "i": italic = close ? style.Italic : true; break;
                case "u": underline = !close; break;
                case "cor":
                    if (close) color = colors.Count > 0 ? colors.Pop() : null;
                    else { colors.Push(color); color = ParseColor(arg, 1); }
                    break;
                case "tam":
                    if (close) scale = scales.Count > 0 ? scales.Pop() : 1;
                    else
                    {
                        scales.Push(scale);
                        if (float.TryParse(arg.TrimEnd('%').Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var pct))
                            scale = Math.Clamp(arg.EndsWith('%') ? pct / 100 : pct, 0.2f, 4f);
                    }
                    break;
                case "anim":
                    if (close) anim = anims.Count > 0 ? anims.Pop() : null;
                    else { anims.Push(anim); anim = ParseAnim(arg); }
                    break;
                case "fonte":
                    if (close) font = fonts.Count > 0 ? fonts.Pop() : null;
                    else { fonts.Push(font); font = arg.Trim().Trim('"') is { Length: > 0 } fname ? fname : null; }
                    break;
            }
        }
        Emit(text[pos..]);
        return lines;
    }

    /// <summary>"balançar 1.2 0.8" → tipo, intensidade (padrão 1) e velocidade (padrão 1).</summary>
    static WordAnim ParseAnim(string arg)
    {
        var parts = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        float F(int i, float def) => parts.Length > i && float.TryParse(parts[i].Replace(',', '.'), NumberStyles.Float,
            CultureInfo.InvariantCulture, out var v) ? Math.Clamp(v, 0.05f, 5f) : def;
        string type = parts.Length > 0 ? Lyrics.Fold(parts[0]) : "balancar";
        return new WordAnim(type, F(1, 1), F(2, 1));
    }

    /// <summary>
    /// Curva o contorno como se o texto estivesse sobre uma bola: as pontas das linhas de cima descem,
    /// as de baixo sobem e o miolo fica maior. A largura e a altura do bloco continuam as mesmas.
    /// </summary>
    static GraphicsPath Spherize(GraphicsPath source, RectangleF block, float amount)
    {
        const float Step = 6; // retas longas viram vários pontos, senão as hastes não curvam
        float cx = block.X + block.Width / 2, cy = block.Y + block.Height / 2;
        float hw = Math.Max(1, block.Width / 2), hh = Math.Max(1, block.Height / 2);
        float Shrink(float r)
        {
            float a = r * MathF.PI / 2;
            return a < 0.001f ? 1 : 1 + (MathF.Sin(a) / a - 1) * amount;
        }
        float keep = 1 / Shrink(MathF.Sqrt(0.5f)); // o meio da borda continua onde estava
        PointF Bend(PointF q)
        {
            float u = (q.X - cx) / hw, v = (q.Y - cy) / hh;
            float s = Shrink(MathF.Sqrt((u * u + v * v) / 2)) * keep;
            return new PointF(cx + u * s * hw, cy + v * s * hh);
        }

        using var flat = (GraphicsPath)source.Clone();
        flat.Flatten(null, 0.25f);
        if (flat.PointCount == 0) return flat.Clone() as GraphicsPath ?? new GraphicsPath();
        var pts = flat.PathPoints;
        var types = flat.PathTypes;
        var outPts = new List<PointF>(pts.Length * 2);
        var outTypes = new List<byte>(pts.Length * 2);
        void Segment(PointF a, PointF b)
        {
            int n = (int)MathF.Ceiling(MathF.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y)) / Step);
            for (int k = 1; k < n; k++)
            {
                outPts.Add(Bend(new PointF(a.X + (b.X - a.X) * k / n, a.Y + (b.Y - a.Y) * k / n)));
                outTypes.Add(1);
            }
        }
        var start = pts[0];
        for (int i = 0; i < pts.Length; i++)
        {
            int kind = types[i] & 0x07;
            bool close = (types[i] & 0x80) != 0;
            if (kind == 0) start = pts[i];
            else Segment(pts[i - 1], pts[i]);
            outPts.Add(Bend(pts[i]));
            if (close)
            {
                outTypes.Add((byte)kind);
                Segment(pts[i], start); // a reta que fecha a letra também curva
                outPts.Add(Bend(start));
                outTypes.Add(1 | 0x80);
            }
            else outTypes.Add((byte)kind);
        }
        return new GraphicsPath([.. outPts], [.. outTypes], source.FillMode);
    }

    /// <summary>Remove as marcações (para medir/mostrar o texto puro).</summary>
    public static string StripTags(string text) => Tag.Replace(text, "");

    sealed record Piece(string Text, Run Run, float Size, float Width, bool Space);
    sealed record Line(List<Piece> Pieces, float Width, float Height, float Ascent);

    /// <summary>Transições que movem palavra por palavra ou linha por linha (precisam de um pedaço por palavra/linha).</summary>
    static bool PerWord(string t) => t is "palavra" or "maquina";
    static bool PerLine(string t) => t is "linha";

    /// <summary>Desenha o slide, diminuindo a fonte até caber, e separa os pedaços que a GPU vai mover.</summary>
    public static LyricsFrame Render(string? text, LyricStyle style)
    {
        string transition = Lyrics.Fold(style.Transition ?? "fade");
        float seconds = Math.Max(0, style.FadeMs / 1000f);
        if (string.IsNullOrWhiteSpace(StripTags(text ?? ""))) return EmptyFrame(transition, seconds);

        using var staticBmp = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
        using var animBmp = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
        using var boxBmp = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
        var sprites = new List<LyricSprite>();
        bool anyAnim = false, anyBox = false;
        RectangleF boxRect = RectangleF.Empty;
        int wordCount = 0, lineCount;

        using (var gs = Graphics.FromImage(staticBmp))
        using (var ga = Graphics.FromImage(animBmp))
        using (var gb = Graphics.FromImage(boxBmp))
        {
            foreach (var g in new[] { gs, ga, gb })
            {
                g.Clear(System.Drawing.Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            }

            var (family, ownedFamily) = FontStore.Find(style.FontFamily);

            float margin = Math.Clamp(style.Margin, 0, Width / 3f);
            var area = new RectangleF(margin, margin * 0.6f, Width - 2 * margin, Height - 1.2f * margin);
            var paragraphs = Parse(text!, style);

            List<Line> lines = [];
            for (float size = Math.Max(12, style.FontSize); size >= 12; size *= 0.92f)
            {
                lines = Layout(gs, family, paragraphs, size, area.Width, style.LineSpacing);
                if (lines.Sum(l => l.Height) <= area.Height && lines.All(l => l.Width <= area.Width + 1)) break;
            }
            lineCount = lines.Count;

            float total = lines.Sum(l => l.Height);
            float y = style.Position switch
            {
                "top" => area.Top,
                "bottom" => area.Bottom - total,
                _ => area.Top + (area.Height - total) / 2,
            };

            // um contorno vetorial por palavra; as animadas vão para outra imagem
            var staticAll = new GraphicsPath();
            var animAll = new GraphicsPath();
            var colored = new List<(GraphicsPath Path, Color? Color, bool Anim)>();
            var words = new List<(RectangleF Rect, int Line, WordAnim? Anim)>();
            using var format = (StringFormat)StringFormat.GenericTypographic.Clone();
            format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
            float pad = style.OutlineWidth + (style.Shadow ? 8 : 2);
            // a bola abraça o bloco de texto inteiro, então cada palavra é curvada pela posição dela no bloco
            float blockWidth = lines.Count > 0 ? lines.Max(l => l.Width) : 0;
            var block = new RectangleF(style.Align switch
            {
                "left" => area.Left,
                "right" => area.Right - blockWidth,
                _ => area.Left + (area.Width - blockWidth) / 2,
            }, y, blockWidth, total);
            for (int li = 0; li < lines.Count; li++)
            {
                var line = lines[li];
                float x = style.Align switch
                {
                    "left" => area.Left,
                    "right" => area.Right - line.Width,
                    _ => area.Left + (area.Width - line.Width) / 2,
                };
                float baseline = y + line.Ascent;
                foreach (var p in line.Pieces)
                {
                    if (!p.Space)
                    {
                        var (ff, fs) = Face(family, p.Run);
                        float ascent = p.Size * ff.GetCellAscent(fs) / ff.GetEmHeight(fs);
                        var path = new GraphicsPath();
                        path.AddString(p.Text, ff, (int)fs, p.Size, new PointF(x, baseline - ascent), format);
                        if (style.Sphere > 0.001f) { var bent = Spherize(path, block, Math.Clamp(style.Sphere, 0, 1)); path.Dispose(); path = bent; }
                        bool isAnim = p.Run.Anim != null;
                        (isAnim ? animAll : staticAll).AddPath(path, false);
                        colored.Add((path, p.Run.Color, isAnim));
                        var b = path.GetBounds();
                        words.Add((RectangleF.Inflate(b, pad, pad), li, p.Run.Anim));
                        anyAnim |= isAnim;
                    }
                    x += p.Width;
                }
                y += line.Height;
            }
            wordCount = words.Count;

            var union = staticAll.GetBounds();
            var animBounds = animAll.GetBounds();
            if (animBounds.Width > 0) union = union.Width > 0 ? RectangleF.Union(union, animBounds) : animBounds;
            if (style.Box && union.Width > 0)
            {
                boxRect = RectangleF.Inflate(union, 30, 18);
                using var brush = new SolidBrush(ParseColor(style.BoxColor, style.BoxOpacity));
                using var rounded = Rounded(boxRect, 18);
                gb.FillPath(brush, rounded);
                anyBox = true;
            }

            DrawText(gs, staticAll, colored.Where(c => !c.Anim), style);
            if (anyAnim) DrawText(ga, animAll, colored.Where(c => c.Anim), style);
            foreach (var c in colored) c.Path.Dispose();
            staticAll.Dispose();
            animAll.Dispose();
            if (ownedFamily) family.Dispose();

            // pedaços parados: o slide inteiro, uma linha ou uma palavra cada (conforme a transição)
            var staticWords = words.Select((w, i) => (w, i)).Where(t => t.w.Anim == null).ToList();
            if (PerWord(transition))
                foreach (var (w, i) in staticWords) sprites.Add(new LyricSprite(w.Rect, false, i, w.Line, null));
            else if (PerLine(transition))
                foreach (var g in staticWords.GroupBy(t => t.w.Line))
                    sprites.Add(new LyricSprite(g.Select(t => t.w.Rect).Aggregate(RectangleF.Union), false, g.Key, g.Key, null));
            else if (staticWords.Count > 0)
                sprites.Add(new LyricSprite(new RectangleF(0, 0, Width, Height), false, 0, 0, null));

            // grupos animados: palavras seguidas, na mesma linha, com a mesma animação, se mexem juntas
            for (int i = 0; i < words.Count; i++)
            {
                if (words[i].Anim is not { } a) continue;
                var rect = words[i].Rect;
                int j = i;
                while (j + 1 < words.Count && words[j + 1].Anim == a && words[j + 1].Line == words[i].Line)
                    rect = RectangleF.Union(rect, words[++j].Rect);
                sprites.Add(new LyricSprite(rect, true, i, words[i].Line, a));
                i = j;
            }
        }

        return new LyricsFrame
        {
            Static = ToBytes(staticBmp),
            Animated = anyAnim ? ToBytes(animBmp) : null,
            Box = anyBox ? ToBytes(boxBmp) : null,
            Sprites = sprites,
            BoxRect = boxRect,
            Transition = transition,
            TransitionSeconds = seconds,
            WordCount = wordCount,
            LineCount = lineCount,
        };
    }

    /// <summary>Largura máxima de cada pedaço da tira do aviso (placas DirectX 10 aceitam até 8192).</summary>
    public const int TickerChunk = 2048;
    const int TickerMaxWidth = 60000;

    /// <summary>Junta as linhas do aviso numa só, separadas por um ponto.</summary>
    public static string OneLine(string? text) => string.Join("   •   ",
        (text ?? "").Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => StripTags(l).Trim().Length > 0));

    /// <summary>
    /// Aviso numa linha só, encostado em cima ou embaixo (Posição do estilo; "center" fica no meio). Se couber
    /// na largura, fica parado no alinhamento escolhido; se não couber, a tira vai passando pela tela.
    /// </summary>
    public static LyricsFrame RenderTicker(string? text, LyricStyle style)
    {
        string transition = Lyrics.Fold(style.Transition ?? "fade");
        if (PerWord(transition) || PerLine(transition)) transition = "fade"; // a faixa entra inteira
        float seconds = Math.Max(0, style.FadeMs / 1000f);
        string line1 = OneLine(text);
        if (string.IsNullOrWhiteSpace(StripTags(line1))) return EmptyFrame(transition, seconds);

        var (family, ownedFamily) = FontStore.Find(style.FontFamily);
        try
        {
            var paragraphs = Parse(line1, style);
            float size = Math.Clamp(style.FontSize, 12, 400);
            Line line;
            using (var probe = new Bitmap(1, 1))
            using (var gm = Graphics.FromImage(probe))
            {
                gm.TextRenderingHint = TextRenderingHint.AntiAlias;
                while (true)
                {
                    var lines = Layout(gm, family, paragraphs, size, float.MaxValue, 1);
                    line = lines.Count > 0 ? lines[0] : new Line([], 0, size, size * 0.8f);
                    if (line.Width <= TickerMaxWidth || size <= 12) break;
                    size *= 0.9f; // texto enorme: diminui em vez de criar uma tira gigante
                }
            }

            float pad = style.OutlineWidth + (style.Shadow ? 8 : 2);
            int stripW = Math.Max(1, (int)Math.Ceiling(line.Width + 2 * pad));
            int stripH = Math.Max(1, (int)Math.Ceiling(line.Height + 2 * pad));

            using var bmp = new Bitmap(stripW, stripH, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(System.Drawing.Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                using var format = (StringFormat)StringFormat.GenericTypographic.Clone();
                format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                var all = new GraphicsPath();
                var colored = new List<(GraphicsPath Path, Color? Color, bool Anim)>();
                float x = pad, baseline = pad + line.Ascent;
                foreach (var p in line.Pieces)
                {
                    if (!p.Space)
                    {
                        var (ff, fs) = Face(family, p.Run);
                        float ascent = p.Size * ff.GetCellAscent(fs) / ff.GetEmHeight(fs);
                        var path = new GraphicsPath();
                        path.AddString(p.Text, ff, (int)fs, p.Size, new PointF(x, baseline - ascent), format);
                        all.AddPath(path, false);
                        colored.Add((path, p.Run.Color, false));
                    }
                    x += p.Width;
                }
                DrawText(g, all, colored, style);
                foreach (var c in colored) c.Path.Dispose();
                all.Dispose();
            }

            // pedaços da tira (cada um vira uma textura pequena)
            var chunks = new List<(byte[] Pixels, int Width)>();
            var data = bmp.LockBits(new Rectangle(0, 0, stripW, stripH), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int x0 = 0; x0 < stripW; x0 += TickerChunk)
                {
                    int w = Math.Min(TickerChunk, stripW - x0);
                    var px = new byte[w * stripH * 4];
                    for (int y = 0; y < stripH; y++)
                        System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride + x0 * 4, px, y * w * 4, w * 4);
                    chunks.Add((px, w));
                }
            }
            finally { bmp.UnlockBits(data); }

            // a faixa: encostada na borda, um pouco mais alta que o texto
            float padY = Math.Max(6, size * 0.18f);
            float barH = stripH + 2 * padY - 2 * pad;
            float barTop = style.Position switch
            {
                "top" => 0,
                "center" => (Height - barH) / 2,
                _ => Height - barH,
            };
            float margin = Math.Clamp(style.Margin, 0, Width / 3f);
            bool scrolls = line.Width > Width - 2 * margin;
            float tx = scrolls ? margin - pad : style.Align switch
            {
                "left" => margin - pad,
                "right" => Width - margin - line.Width - pad,
                _ => (Width - stripW) / 2f,
            };
            byte[]? bar = null;
            if (style.Box)
            {
                var c = ParseColor(style.BoxColor, style.BoxOpacity);
                bar = new byte[4 * 4 * 4];
                for (int i = 0; i < bar.Length; i += 4) { bar[i] = c.B; bar[i + 1] = c.G; bar[i + 2] = c.R; bar[i + 3] = c.A; }
            }
            return new LyricsFrame
            {
                Static = null, Animated = null, Box = null, Sprites = [], BoxRect = RectangleF.Empty,
                Transition = transition, TransitionSeconds = seconds, WordCount = 1, LineCount = 1,
                Ticker = new TickerStrip
                {
                    Chunks = chunks, Width = stripW, Height = stripH,
                    X = tx, Y = barTop + padY - pad, Scrolls = scrolls,
                    Gap = Math.Max(160, size * 3),
                    Bar = bar, BarRect = new RectangleF(0, barTop, Width, barH),
                },
            };
        }
        finally
        {
            if (ownedFamily) family.Dispose();
        }
    }

    static void DrawText(Graphics g, GraphicsPath all, IEnumerable<(GraphicsPath Path, Color? Color, bool Anim)> pieces, LyricStyle style)
    {
        if (style.Shadow)
        {
            using var shadow = (GraphicsPath)all.Clone();
            using var m = new Matrix();
            m.Translate(5, 6);
            shadow.Transform(m);
            using var sb = new SolidBrush(System.Drawing.Color.FromArgb(150, 0, 0, 0));
            g.FillPath(sb, shadow);
        }
        if (style.OutlineWidth > 0)
        {
            using var pen = new Pen(ParseColor(style.OutlineColor, 1), style.OutlineWidth * 2) { LineJoin = LineJoin.Round };
            g.DrawPath(pen, all);
        }
        var baseColor = ParseColor(style.Color, 1);
        foreach (var (path, color, _) in pieces)
        {
            using var fill = new SolidBrush(color ?? baseColor);
            g.FillPath(fill, path);
        }
    }

    static byte[] ToBytes(Bitmap bmp)
    {
        var pixels = new byte[Bytes];
        var data = bmp.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        for (int y = 0; y < Height; y++)
            System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * Width * 4, Width * 4);
        bmp.UnlockBits(data);
        return pixels;
    }

    /// <summary>Família e estilo de um trecho (usa o arquivo próprio de negrito/itálico das fontes importadas).</summary>
    static (FontFamily Family, FontStyle Style) Face(FontFamily family, Run run)
    {
        // <fonte Nome>: o trecho usa outra família (importada ou do Windows)
        if (run.Font != null) family = FontStore.Shared(run.Font);
        return FontStore.Face(family, FontStyleFor(family, run));
    }

    static FontStyle FontStyleFor(FontFamily family, Run run)
    {
        var fs = FontStyle.Regular;
        if (run.Bold) fs |= FontStyle.Bold;
        if (run.Italic) fs |= FontStyle.Italic;
        if (run.Underline) fs |= FontStyle.Underline;
        if (family.IsStyleAvailable(fs)) return fs;
        return family.IsStyleAvailable(FontStyle.Regular) ? (run.Underline ? FontStyle.Underline : FontStyle.Regular) : FontStyle.Bold;
    }

    /// <summary>Quebra as linhas por palavra respeitando tamanhos diferentes dentro da mesma linha.</summary>
    static List<Line> Layout(Graphics g, FontFamily family, List<List<Run>> paragraphs, float size, float maxWidth, float spacing)
    {
        using var format = (StringFormat)StringFormat.GenericTypographic.Clone();
        format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
        var lines = new List<Line>();

        foreach (var para in paragraphs)
        {
            var pieces = new List<Piece>();
            foreach (var run in para)
            {
                float s = size * run.Scale;
                var (ff, fs) = Face(family, run);
                using var font = new Font(ff, s, fs, GraphicsUnit.Pixel);
                foreach (Match m in Regex.Matches(run.Text, @"\s+|\S+"))
                {
                    bool space = char.IsWhiteSpace(m.Value[0]);
                    float w = g.MeasureString(space ? " " : m.Value, font, PointF.Empty, format).Width;
                    pieces.Add(new Piece(m.Value, run, s, w, space));
                }
            }

            var current = new List<Piece>();
            float width = 0;
            void Flush()
            {
                while (current.Count > 0 && current[^1].Space) { width -= current[^1].Width; current.RemoveAt(current.Count - 1); }
                float maxSize = current.Count > 0 ? current.Max(p => p.Size) : size;
                float ascent = current.Count > 0
                    ? current.Max(p => { var (ff, fs) = Face(family, p.Run); return p.Size * ff.GetCellAscent(fs) / ff.GetEmHeight(fs); })
                    : size * 0.8f;
                var fsMain = FontStyle.Regular;
                float lineHeight = maxSize * family.GetLineSpacing(fsMain) / family.GetEmHeight(fsMain) * spacing;
                lines.Add(new Line([.. current], width, lineHeight, ascent));
                current = [];
                width = 0;
            }
            foreach (var p in pieces)
            {
                if (p.Space && current.Count == 0) continue;
                if (!p.Space && current.Count > 0 && width + p.Width > maxWidth) Flush();
                current.Add(p);
                width += p.Width;
            }
            Flush();
        }
        return lines;
    }

    static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    static Color ParseColor(string hex, float opacity)
    {
        Color c;
        try { c = ColorTranslator.FromHtml(hex.Trim()); }
        catch { c = System.Drawing.Color.White; }
        return System.Drawing.Color.FromArgb((int)(Math.Clamp(opacity, 0, 1) * 255), c.R, c.G, c.B);
    }
}
