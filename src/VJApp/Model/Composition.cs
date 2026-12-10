using System.Text.Json;
using System.Text.Json.Serialization;

using VJApp;

namespace VJApp.Model;

/// <summary>Tipo de fonte de um clip.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClipKind>))]
enum ClipKind { Video, Plasma, TestCard, Camera, Spout, Lyrics, Ndi, Presentation, Web, Screen, Window }

/// <summary>Transição ao trocar o clip de uma layer (a ordem bate com o shader).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TransitionType>))]
enum TransitionType { Cut, Crossfade, Dip, Wipe, Push, Zoom, Blur }

/// <summary>Blend modes disponíveis por layer (a ordem bate com o shader Composite.hlsl).</summary>
enum BlendMode
{
    Normal, Add, Multiply, Screen, Overlay, Difference, Lighten, Darken,
    Subtract, Exclusion, HardLight, SoftLight, ColorDodge, ColorBurn, LinearLight, Divide, Hue, Saturation, Color, Luminosity,
}

/// <summary>Posição, tamanho, giro e cantos arredondados de uma layer inteira.</summary>
sealed class LayerTransform
{
    /// <summary>Deslocamento (-1..1 = meia tela).</summary>
    public float X { get; set; }
    public float Y { get; set; }
    public float Scale { get; set; } = 1;
    /// <summary>Largura e altura (1 = 100%), multiplicadas pela escala.</summary>
    public float Width { get; set; } = 1;
    public float Height { get; set; } = 1;
    /// <summary>Graus, sentido horário.</summary>
    public float Rotation { get; set; }
    /// <summary>Raio de cada canto em pixels: superior esquerdo, superior direito, inferior direito, inferior esquerdo.</summary>
    public float[] Radius { get; set; } = [0, 0, 0, 0];
}

sealed class Clip
{
    /// <summary>
    /// Identidade do clip na aba (para as sequências do carrossel acharem o clip mesmo se ele mudar de célula).
    /// Só ganha um quando entra numa sequência; a cópia (Copiar/Colar, Duplicar) nasce sem.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Id { get; set; }
    public ClipKind Kind { get; set; }
    public string? Path { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Propriedades só deste clip (null = padrão): velocidade, ajuste na tela, volume, fim e efeitos.</summary>
    public ClipProps? Props { get; set; }
    /// <summary>Fundo gerado (Plasma): tipo, cores e movimento. null = arco-íris clássico.</summary>
    public GeneratorSettings? Gen { get; set; }
    /// <summary>
    /// QR code criado no VJesus (o clip é a imagem PNG gerada): o conteúdo e as cores, para "Editar QR code…"
    /// refazer a imagem. Os campos são os do editor da interface (qr.ts).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public System.Text.Json.Nodes.JsonObject? Qr { get; set; }
    /// <summary>Câmera/placa de captura: resolução pedida (ex.: "1920x1080"; null = a padrão do aparelho).</summary>
    public string? CaptureSize { get; set; }
    /// <summary>Câmera/placa de captura: quadros por segundo pedidos (null = padrão).</summary>
    public int? CaptureFps { get; set; }
    /// <summary>Duração do vídeo em segundos (anotada quando ele toca pela primeira vez; para os pontos de corte).</summary>
    public double? Duration { get; set; }
    /// <summary>Tamanho original da imagem (para mostrar largura e altura em pixels nas propriedades).</summary>
    public int? SourceWidth { get; set; }
    public int? SourceHeight { get; set; }

    public static Clip FromFile(string path) =>
        new() { Kind = ClipKind.Video, Path = path, Name = System.IO.Path.GetFileNameWithoutExtension(path) };

    /// <summary>Entrada ao vivo: câmera/placa de captura (DirectShow), sender Spout ou fonte NDI (Path = nome).</summary>
    public static Clip Live(ClipKind kind, string name) => new() { Kind = kind, Path = name, Name = name };

    public static Clip Generator(ClipKind kind) =>
        new() { Kind = kind, Name = kind == ClipKind.Plasma ? "Plasma" : "Test card" };
}

/// <summary>Ajustes individuais de um clip da grade.</summary>
sealed class ClipProps
{
    /// <summary>Velocidade do vídeo (1 = normal; fora de 1 o som do clip fica mudo).</summary>
    public float Speed { get; set; } = 1;
    /// <summary>encaixar (inteiro, com bordas), preencher (sem bordas, corta) ou esticar.</summary>
    public string Fit { get; set; } = "encaixar";
    public float Zoom { get; set; } = 1;
    public float OffsetX { get; set; }
    public float OffsetY { get; set; }
    public float Volume { get; set; } = 1;
    /// <summary>repetir, parar (segura o último quadro) ou seguir (toca o que está em Next).</summary>
    public string End { get; set; } = "repetir";
    /// <summary>O que entra quando o vídeo acaba (End = "seguir").</summary>
    public ClipNext? Next { get; set; }
    /// <summary>Pontos de corte (segundos): o clip toca só deste trecho (saída 0 = até o fim).</summary>
    public double InPoint { get; set; }
    public double OutPoint { get; set; }
    /// <summary>Giro (graus), largura e altura (1 = 100%) e raio de cada canto em pixels (↖ ↗ ↘ ↙).</summary>
    public float Rotation { get; set; }
    public float Width { get; set; } = 1;
    public float Height { get; set; } = 1;
    public float[] Radius { get; set; } = [0, 0, 0, 0];
    /// <summary>Opacidade do clip (0..1), somada à da layer.</summary>
    public float Opacity { get; set; } = 1;
    /// <summary>Mistura do clip (nome do BlendMode); null = a da layer.</summary>
    public string? BlendMode { get; set; }
    /// <summary>Giro em 3D (graus): X inclina para frente/trás, Y vira para os lados (com perspectiva).</summary>
    public float RotationX { get; set; }
    public float RotationY { get; set; }
    /// <summary>Âncora (pixels da composição, a partir do centro do clip): o ponto em volta do qual o clip gira e cresce.</summary>
    public float AnchorX { get; set; }
    public float AnchorY { get; set; }
    public List<EffectInstance> Effects { get; set; } = [];
    /// <summary>Recorte da tela espelhada ou da janela capturada: esquerda, topo, direita, base em fração (null = inteira). Veja <see cref="CaptureCrop"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? Crop { get; set; }
    /// <summary>Comandos para outros sistemas quando o clip entra no ar ("ma2: Go Executor 1.1"; veja <see cref="OutActions"/>).</summary>
    public List<string>? Actions { get; set; }
}

/// <summary>Próxima exibição programada: outro clip (de qualquer aba e layer), a próxima coluna ou limpar a layer.</summary>
sealed class ClipNext
{
    /// <summary>clip, proxima ou limpar.</summary>
    public string Action { get; set; } = "clip";
    public string? DeckId { get; set; }
    public int Layer { get; set; } = -1;
    public int Column { get; set; } = -1;
}

/// <summary>Ajustes do fundo gerado (para fundos leves de culto).</summary>
sealed class GeneratorSettings
{
    /// <summary>ondas, nuvens, aurora, luzes, gradiente, feixes, arcoiris</summary>
    public string Type { get; set; } = "ondas";
    public float Speed { get; set; } = 0.4f;
    public float Intensity { get; set; } = 0.8f;
    public float Scale { get; set; } = 1f;
    public float Detail { get; set; } = 0.5f;
    /// <summary>Direção do movimento em graus.</summary>
    public float Angle { get; set; } = 90;
    public List<string> Colors { get; set; } = ["#0A1030", "#1E4A9A", "#8CC8FF"];
}

/// <summary>Um efeito aplicado numa layer ou no master, com os valores dos parâmetros.</summary>
sealed class EffectInstance
{
    public string Effect { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public Dictionary<string, float> Values { get; set; } = [];
}

sealed class Layer
{
    public string Name { get; set; } = "";
    /// <summary>Propriedades só deste clip (null = padrão): velocidade, ajuste na tela, volume, fim e efeitos.</summary>
    public ClipProps? Props { get; set; }
    /// <summary>Fundo gerado (Plasma): tipo, cores e movimento. null = arco-íris clássico.</summary>
    public GeneratorSettings? Gen { get; set; }
    /// <summary>Câmera/placa de captura: resolução pedida (ex.: "1920x1080"; null = a padrão do aparelho).</summary>
    public string? CaptureSize { get; set; }
    /// <summary>Câmera/placa de captura: quadros por segundo pedidos (null = padrão).</summary>
    public int? CaptureFps { get; set; }
    public float Opacity { get; set; } = 1f;
    public BlendMode Blend { get; set; }
    public LayerTransform Transform { get; set; } = new();
    public Clip?[] Clips { get; set; } = [];
    public List<EffectInstance> Effects { get; set; } = [];
    /// <summary>Layers novas já trocam de clip com um crossfade curto (mais confortável para quem assiste).</summary>
    public TransitionType Transition { get; set; } = TransitionType.Crossfade;
    public float TransitionSeconds { get; set; } = 0.8f;
    /// <summary>Quando usar a transição: ao entrar (vazio → clip), ao trocar de clip e ao sair (clip → vazio).</summary>
    public bool TransitionIn { get; set; } = true;
    public bool TransitionBetween { get; set; } = true;
    public bool TransitionOut { get; set; } = true;
    public float Volume { get; set; } = 1f;
    /// <summary>Som da layer desligado (sem perder o volume escolhido).</summary>
    public bool Muted { get; set; }
    /// <summary>Quando esta layer está tocando, ela aparece no item "Telão" da tela de retorno.</summary>
    public bool SendToStage { get; set; }

    /// <summary>Coluna do clip tocando agora (-1 = layer vazia). Não é salvo.</summary>
    [JsonIgnore] public int Active { get; set; } = -1;
    /// <summary>Aba (deck) de onde veio o clip tocando, e o próprio clip (continua tocando ao trocar de aba).</summary>
    [JsonIgnore] public string? ActiveDeck { get; set; }
    [JsonIgnore] public Clip? PlayingClip { get; set; }
}

/// <summary>Uma aba de clips (como os decks do Resolume): a grade inteira de colunas de cada layer.</summary>
sealed class Deck
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "Aba";
    public int Columns { get; set; } = Composition.DefaultColumns;
    /// <summary>Clips[layer][coluna].</summary>
    public List<Clip?[]> Clips { get; set; } = [];
    /// <summary>Nome de cada coluna (null/vazio = só o número).</summary>
    public List<string?> ColumnNames { get; set; } = [];
    /// <summary>Carrossel desta aba (null = nunca configurado).</summary>
    public CarouselSettings? Carousel { get; set; }
}

/// <summary>Carrossel de uma aba: passa de coluna em coluna sozinho.</summary>
sealed class CarouselSettings
{
    /// <summary>Tempo em cada coluna (segundos).</summary>
    public float Seconds { get; set; } = 8;
    /// <summary>Todas as layers da aba, ou só as da lista (índices).</summary>
    public bool AllLayers { get; set; } = true;
    public List<int> Layers { get; set; } = [];
    /// <summary>Pula as colunas sem nenhum clip nas layers do carrossel.</summary>
    public bool SkipEmpty { get; set; } = true;
    /// <summary>Sequências salvas desta aba (clips escolhidos à mão; veja <see cref="CarouselSequence"/>).</summary>
    public List<CarouselSequence> Sequences { get; set; } = [];
    /// <summary>Sequência que roda (Id); null = o carrossel clássico, de coluna em coluna.</summary>
    public string? Sequence { get; set; }

    /// <summary>A sequência escolhida, se ainda existe.</summary>
    public CarouselSequence? ActiveSequence() => Sequence == null ? null : Sequences.FirstOrDefault(q => q.Id == Sequence);
}

/// <summary>
/// Sequência do carrossel: os clips que ficam fixos (ex.: a arte da categoria no painel central) e os que se
/// revezam, na ordem escolhida (ex.: os candidatos nos painéis laterais). Cada clip toca na layer onde está no grid.
/// </summary>
sealed class CarouselSequence
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "Sequência";
    /// <summary>Clips (Id) que se revezam, nesta ordem.</summary>
    public List<string> Items { get; set; } = [];
    /// <summary>Clips (Id) que entram junto com a sequência e ficam parados.</summary>
    public List<string> Fixed { get; set; } = [];
}

/// <summary>
/// A composição: uma grade de layers × colunas, igual ao Resolume.
/// Layer 0 fica embaixo (é desenhada primeiro).
/// </summary>
sealed class Composition
{
    public const int DefaultLayers = 4;
    public const int MaxLayers = 32;
    public const int DefaultColumns = 8;

    public int Columns { get; set; } = DefaultColumns;
    public List<Layer> Layers { get; set; } = [];
    public List<EffectInstance> MasterEffects { get; set; } = [];
    public float Bpm { get; set; } = 120f;
    public float MasterVolume { get; set; } = 1f;
    /// <summary>Abas de clips. A aba aberta fica em Columns e Layers[].Clips (cópia de trabalho).</summary>
    public List<Deck> Decks { get; set; } = [];
    /// <summary>Nomes das colunas da aba aberta (cópia de trabalho, como os clips).</summary>
    [JsonIgnore] public List<string?> ColumnNames { get; set; } = [];
    public int CurrentDeck { get; set; }

    public Deck Current => Decks[CurrentDeck];

    /// <summary>Guarda a grade aberta na aba atual (antes de salvar ou trocar de aba).</summary>
    public void StoreDeck()
    {
        if (Decks.Count == 0) return;
        Current.Columns = Columns;
        Current.Clips = [.. Layers.Select(l => l.Clips)];
        Current.ColumnNames = [.. ColumnNames.Take(Columns)];
    }

    /// <summary>Abre a aba <paramref name="index"/> (os clips tocando continuam tocando).</summary>
    public void LoadDeck(int index)
    {
        CurrentDeck = Math.Clamp(index, 0, Decks.Count - 1);
        var d = Current;
        Columns = Math.Max(1, d.Columns);
        ColumnNames = [.. d.ColumnNames.Take(Columns), .. Enumerable.Repeat<string?>(null, Math.Max(0, Columns - d.ColumnNames.Count))];
        for (int i = 0; i < Layers.Count; i++)
        {
            var row = i < d.Clips.Count ? d.Clips[i] : [];
            Layers[i].Clips = row.Length == Columns ? row : [.. row.Take(Columns), .. new Clip?[Math.Max(0, Columns - row.Length)]];
        }
        StoreDeck();
    }

    /// <summary>Coluna tocando nesta layer, se o clip é da aba aberta (senão -1).</summary>
    public int ActiveHere(Layer l) => Decks.Count > 0 && l.ActiveDeck == Current.Id ? l.Active : -1;

    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string DefaultPath => System.IO.Path.Combine(
        AppInfo.DataDir, "composicao.json");

    public static Composition CreateDefault()
    {
        var c = new Composition();
        for (int i = 0; i < DefaultLayers; i++)
            c.Layers.Add(new Layer { Name = $"Layer {i + 1}", Clips = new Clip?[DefaultColumns] });
        return c.Normalize();
    }

    public static Composition LoadOrDefault(string path)
    {
        var c = SafeFile.Load(path, t => JsonSerializer.Deserialize<Composition>(t, JsonOptions), "grade de clips");
        return c is { Layers.Count: > 0 } ? c.Normalize() : CreateDefault();
    }

    /// <summary>Garante o número fixo de layers do motor e o tamanho das linhas da grade.</summary>
    public Composition Normalize()
    {
        if (Columns < 1) Columns = DefaultColumns;
        // quantas layers a pessoa quiser (de 1 a 32); projeto vazio começa com 4
        if (Layers.Count == 0) while (Layers.Count < DefaultLayers) Layers.Add(new Layer { Name = $"Layer {Layers.Count + 1}" });
        if (Layers.Count > MaxLayers) Layers.RemoveRange(MaxLayers, Layers.Count - MaxLayers);
        foreach (var l in Layers)
        {
            if (l.Clips.Length != Columns) l.Clips = [.. l.Clips.Take(Columns), .. new Clip?[Math.Max(0, Columns - l.Clips.Length)]];
            l.Active = -1;
        }
        if (Decks.Count == 0) Decks.Add(new Deck { Name = "Principal", Columns = Columns, Clips = [.. Layers.Select(l => l.Clips)] });
        LoadDeck(CurrentDeck);
        return this;
    }

    public void Save(string path)
    {
        StoreDeck();
        SafeFile.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
    }
}
