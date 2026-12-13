using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

using VJApp;

namespace VJApp.Model;

/// <summary>Uma música da biblioteca. O texto é dividido em slides por linhas em branco.</summary>
sealed class Song
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    /// <summary>
    /// Letra completa. Linha em branco separa slides. No começo de cada slide podem vir:
    /// <c>[Refrão]</c> (rótulo), <c>{cena: Nome}</c> (cena só deste slide) e
    /// <c>{estilo: tamanho=110; cor=#FFCC00; posicao=bottom}</c> (ajustes só deste slide).
    /// No meio do texto: &lt;b&gt;, &lt;i&gt;, &lt;u&gt;, &lt;cor #RRGGBB&gt; e &lt;tam 130%&gt; formatam trechos.
    /// </summary>
    public string Text { get; set; } = "";
    /// <summary>Cena aplicada à música inteira (null = estilo padrão).</summary>
    public string? SceneId { get; set; }
    /// <summary>Fundo da música inteira: nome de um clip do grid, tocado quando um slide entra no ar (null = o que estiver no grid).</summary>
    public string? Background { get; set; }
    /// <summary>
    /// Animação de letra (tipografia cinética): { enabled, transparent, styles: [estilo de cada slide] }.
    /// Guardado como veio da interface; quem desenha é a página da animação.
    /// </summary>
    public System.Text.Json.Nodes.JsonNode? Kinetic { get; set; }
    /// <summary>Favorita: aparece no topo da lista de músicas.</summary>
    public bool Favorite { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}

/// <summary>Um slide pronto para projetar.</summary>
sealed record LyricSlide(string? Label, string? Scene, Dictionary<string, string> Overrides, string Text)
{
    /// <summary>Comandos para outros sistemas quando o slide entra no ar (<c>{ma2: Go Executor 1.1}</c>; veja <see cref="OutActions"/>).</summary>
    public List<string> Actions { get; init; } = [];
    /// <summary>Fundo só deste slide (<c>{fundo: Nome do clip}</c>); null = o da música.</summary>
    public string? Background { get; init; }

    /// <summary>Slide vazio automático do fim da música (não existe no texto; veja <see cref="Lyrics.WithEndBlank"/>).</summary>
    public bool EndBlank { get; init; }

    /// <summary>Fundo que vale para o slide: o dele, senão o da música.</summary>
    public string? BackgroundFor(Song? song) => Background ?? (string.IsNullOrWhiteSpace(song?.Background) ? null : song!.Background!.Trim());
}

/// <summary>Uma cena: um estilo de texto com nome, reaproveitável em várias músicas e slides.</summary>
sealed class LyricScene
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "Cena";
    public LyricStyle Style { get; set; } = new();
}

/// <summary>Aparência do texto projetado.</summary>
sealed class LyricStyle
{
    public string FontFamily { get; set; } = "Segoe UI";
    public float FontSize { get; set; } = 80;
    public bool Bold { get; set; } = true;
    public bool Italic { get; set; }
    public bool Uppercase { get; set; }
    public string Color { get; set; } = "#FFFFFF";
    public string OutlineColor { get; set; } = "#000000";
    public float OutlineWidth { get; set; } = 6;
    public bool Shadow { get; set; } = true;
    public bool Box { get; set; }
    public string BoxColor { get; set; } = "#000000";
    public float BoxOpacity { get; set; } = 0.55f;
    /// <summary>"top", "center" ou "bottom".</summary>
    public string Position { get; set; } = "center";
    /// <summary>"left", "center" ou "right".</summary>
    public string Align { get; set; } = "center";
    /// <summary>Margem lateral/vertical em pixels da composição (1920×1080).</summary>
    public float Margin { get; set; } = 120;
    public float LineSpacing { get; set; } = 1.1f;
    /// <summary>Quanto a frase contorna uma bola (0 = reta, 1 = bem curva).</summary>
    public float Sphere { get; set; }
    /// <summary>Duração da transição entre slides (ms).</summary>
    public int FadeMs { get; set; } = 300;
    /// <summary>
    /// Como o slide entra: fade, corte, subir, descer, esquerda, direita, zoom, aproximar,
    /// palavra (palavra por palavra), linha (linha por linha) ou maquina (máquina de escrever).
    /// </summary>
    public string Transition { get; set; } = "fade";

    public LyricStyle Clone() => (LyricStyle)MemberwiseClone();

    /// <summary>Aplica os ajustes de um slide (<c>{estilo: chave=valor; ...}</c>) sobre uma cópia.</summary>
    public LyricStyle With(Dictionary<string, string> o)
    {
        var s = Clone();
        foreach (var (rawKey, value) in o)
        {
            string key = Lyrics.Fold(rawKey);
            float F() => float.Parse(value.Replace(',', '.').TrimEnd('%', 'p', 'x'), CultureInfo.InvariantCulture);
            bool B() => Lyrics.Fold(value) is "sim" or "s" or "true" or "1" or "on";
            try
            {
                switch (key)
                {
                    case "tamanho": s.FontSize = F(); break;
                    case "fonte": s.FontFamily = value; break;
                    case "cor": s.Color = value; break;
                    case "contorno": s.OutlineColor = value; break;
                    case "espessura": s.OutlineWidth = F(); break;
                    case "posicao": s.Position = Lyrics.Fold(value) switch { "cima" or "top" => "top", "baixo" or "bottom" => "bottom", _ => "center" }; break;
                    case "alinhamento": s.Align = Lyrics.Fold(value) switch { "esquerda" or "left" => "left", "direita" or "right" => "right", _ => "center" }; break;
                    case "negrito": s.Bold = B(); break;
                    case "italico": s.Italic = B(); break;
                    case "maiusculas": s.Uppercase = B(); break;
                    case "sombra": s.Shadow = B(); break;
                    case "caixa": s.Box = B(); break;
                    case "corcaixa": s.BoxColor = value; break;
                    case "margem": s.Margin = F(); break;
                    case "transicao": s.Transition = Lyrics.Fold(value); break;
                    case "duracao": s.FadeMs = (int)F(); break;
                }
            }
            catch { /* valor inválido: ignora este ajuste */ }
        }
        return s;
    }
}

sealed class LyricsLibrary
{
    public List<Song> Songs { get; set; } = [];
    /// <summary>Estilo padrão (usado quando a música não tem cena).</summary>
    public LyricStyle Style { get; set; } = new();
    public List<LyricScene> Scenes { get; set; } = [];

    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string DefaultPath => Path.Combine(
        AppInfo.DataDir, "letras.json");

    public static LyricsLibrary LoadOrDefault(string path)
    {
        // arquivo danificado: volta a cópia de segurança (SafeFile); sem nenhuma boa, começa do zero sem apagar o antigo
        if (SafeFile.Load(path, t => JsonSerializer.Deserialize<LyricsLibrary>(t, JsonOptions), "biblioteca de músicas") is { } lib)
        {
            if (lib.Scenes.Count == 0) lib.Scenes = DefaultScenes();
            return lib;
        }

        // biblioteca nova: uma música de exemplo (texto próprio) para mostrar o formato
        return new LyricsLibrary
        {
            Scenes = DefaultScenes(),
            Songs =
            [
                new Song
                {
                    Title = "Exemplo de formato",
                    Artist = "VJesus",
                    Text = "[Verso 1]\nCada slide é um bloco de linhas\nSepare os blocos com uma linha em branco\n\n" +
                           "[Refrão]\n{cena: Destaque}\nUse colchetes para nomear a seção\nO <cor #FFCC00>rótulo</cor> não aparece no telão\n\n" +
                           "[Final]\nClique num slide para projetar\nSetas do teclado passam para o <b>próximo</b>",
                },
            ],
        };
    }

    static List<LyricScene> DefaultScenes() =>
    [
        new LyricScene { Name = "Destaque", Style = new LyricStyle { FontSize = 110, Color = "#FFE082", Uppercase = true } },
        new LyricScene { Name = "Rodapé", Style = new LyricStyle { FontSize = 64, Position = "bottom", Box = true, Margin = 80 } },
    ];

    public void Save(string path) => SafeFile.WriteAllText(path, ToJson());

    /// <summary>O arquivo inteiro como texto (para gravar fora da thread da tela).</summary>
    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    /// <summary>Estilo final de um slide: padrão → cena da música → cena do slide → ajustes do slide.</summary>
    public LyricStyle ResolveStyle(Song? song, LyricSlide? slide)
    {
        var style = Style;
        if (song?.SceneId is { } sid && Scenes.FirstOrDefault(s => s.Id == sid) is { } songScene) style = songScene.Style;
        if (slide?.Scene is { } name && Scenes.FirstOrDefault(s => Lyrics.Fold(s.Name) == Lyrics.Fold(name)) is { } slideScene)
            style = slideScene.Style;
        return slide is { Overrides.Count: > 0 } ? style.With(slide.Overrides) : style.Clone();
    }

    /// <summary>
    /// Slides que vão para o telão: os da letra (<see cref="Lyrics.Slides"/>) e, no fim, um slide vazio para tirar
    /// a letra sem F9/Esc (mesma regra de withEndBlank em ui/src/lyrics.ts). O vazio não fica no texto da música.
    /// </summary>
    public static List<LyricSlide> Slides(string text) => Lyrics.WithEndBlank(Lyrics.Slides(text));
}

static class Lyrics
{
    static readonly Regex BlankLines = new(@"\n\s*\n", RegexOptions.Compiled);
    static readonly Regex LabelLine = new(@"^\s*\[(.+?)\]\s*$", RegexOptions.Compiled);
    static readonly Regex DirectiveLine = new(@"^\s*\{\s*([^:}]+?)\s*:\s*([^}]*)\}\s*$", RegexOptions.Compiled);

    public static List<LyricSlide> Slides(string text)
    {
        var slides = new List<LyricSlide>();
        foreach (var block in BlankLines.Split(text.Replace("\r\n", "\n")))
        {
            var lines = block.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0).ToList();
            string? label = null, scene = null;
            var overrides = new Dictionary<string, string>();
            var actions = new List<string>();
            string? background = null;
            // cabeçalho do slide: rótulo e diretivas, em qualquer ordem
            while (lines.Count > 0)
            {
                Match m;
                if ((m = LabelLine.Match(lines[0])).Success) label = m.Groups[1].Value;
                else if ((m = DirectiveLine.Match(lines[0])).Success)
                {
                    string key = Fold(m.Groups[1].Value);
                    if (key == "cena") scene = m.Groups[2].Value.Trim();
                    else if (key == "fundo") background = m.Groups[2].Value.Trim() is { Length: > 0 } bg ? bg : null;
                    else if (OutActions.NormalizeKind(key) is { } kind)
                    {
                        string command = m.Groups[2].Value.Trim();
                        if (command.Length > 0) actions.Add($"{kind}: {command}");
                    }
                    else if (key == "estilo")
                        foreach (var part in m.Groups[2].Value.Split(';', StringSplitOptions.RemoveEmptyEntries))
                        {
                            var kv = part.Split('=', 2);
                            if (kv.Length == 2) overrides[kv[0].Trim()] = kv[1].Trim();
                        }
                }
                else break;
                lines.RemoveAt(0);
            }
            if (lines.Count == 0) continue;
            slides.Add(new LyricSlide(label, scene, overrides, string.Join("\n", lines)) { Actions = actions, Background = background });
        }
        return slides;
    }

    static readonly Regex Tags = new(@"</?(b|i|u|cor|tam|anim|fonte)(\s+[^>]*)?>", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Slide sem nada para ler (só espaço, pontuação ou marcação): já serve de tela vazia.</summary>
    public static bool IsBlankText(string text) => !Tags.Replace(text, "").Any(char.IsLetterOrDigit);

    /// <summary>A lista com um slide vazio no fim (se tiver slides e o último já não for vazio).</summary>
    public static List<LyricSlide> WithEndBlank(List<LyricSlide> slides)
    {
        if (slides.Count == 0 || IsBlankText(slides[^1].Text)) return slides;
        slides.Add(new LyricSlide(null, null, new Dictionary<string, string>(), "") { EndBlank = true });
        return slides;
    }

    /// <summary>Minúsculas e sem acento (para comparar nomes e chaves).</summary>
    public static string Fold(string s)
    {
        var d = s.Trim().ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD);
        return new string(d.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray());
    }
}

/// <summary>
/// Fundo da letra que é um arquivo do computador (imagem ou vídeo), não um clip do grid:
/// <c>{fundo: C:\Fundos\ceu.mp4}</c> num slide ou em <see cref="Song.Background"/>.
/// No .vjproj o caminho fica relativo à pasta "&lt;projeto&gt; - mídia", como os vídeos do grid.
/// </summary>
static class LyricsMedia
{
    public static readonly string[] Extensions =
        [".mp4", ".mov", ".m4v", ".mkv", ".avi", ".wmv", ".webm", ".mpg", ".mpeg", ".mxf", ".ts",
         ".png", ".jpg", ".jpeg", ".bmp", ".webp", ".gif", ".tif", ".tiff"];

    static readonly Regex FundoLine = new(@"^(\s*\{\s*fundo\s*:\s*)([^}]*?)(\s*\}\s*)$", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Multiline);

    /// <summary>O fundo é um arquivo (tem pasta no caminho e extensão de imagem/vídeo)? Senão é o nome de um clip do grid.</summary>
    public static bool IsFile(string? background)
    {
        if (string.IsNullOrWhiteSpace(background)) return false;
        var b = background.Trim();
        if (!(b.Contains('\\') || b.Contains('/'))) return false;
        return Extensions.Contains(System.IO.Path.GetExtension(b).ToLowerInvariant());
    }

    /// <summary>Todos os arquivos usados como fundo numa música (o da música e os dos slides).</summary>
    public static IEnumerable<string> Files(Song song)
    {
        if (IsFile(song.Background)) yield return song.Background!.Trim();
        foreach (Match m in FundoLine.Matches(song.Text.Replace("\r\n", "\n")))
            if (IsFile(m.Groups[2].Value)) yield return m.Groups[2].Value.Trim();
    }

    /// <summary>
    /// Troca os caminhos dos fundos-arquivo da música (texto e fundo da música). <paramref name="map"/> devolve o
    /// caminho novo ou null para manter. Não mexe na data da música: é o mesmo fundo, só em outro lugar.
    /// </summary>
    public static bool Rewrite(Song song, Func<string, string?> map)
    {
        bool changed = false;
        if (IsFile(song.Background) && map(song.Background!.Trim()) is { } bg && bg != song.Background)
        {
            song.Background = bg;
            changed = true;
        }
        var text = FundoLine.Replace(song.Text.Replace("\r\n", "\n"), m =>
        {
            var v = m.Groups[2].Value.Trim();
            if (!IsFile(v) || map(v) is not { } to || to == v) return m.Value;
            changed = true;
            return m.Groups[1].Value + to.Replace('{', ' ').Replace('}', ' ').Replace('\n', ' ').Trim() + m.Groups[3].Value;
        });
        if (changed) song.Text = text;
        return changed;
    }

    /// <summary>
    /// Onde está o arquivo neste computador: o próprio caminho; relativo = ao lado do .vjproj; senão a cópia com o
    /// mesmo nome na pasta de mídia do projeto (o caminho veio de outro computador). null = não achou.
    /// </summary>
    public static string? Locate(string background, string? projectDir, string? mediaDir, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        var b = background.Trim();
        string? full = null;
        try
        {
            full = System.IO.Path.IsPathRooted(b) ? b : projectDir != null ? System.IO.Path.GetFullPath(System.IO.Path.Combine(projectDir, b)) : null;
        }
        catch { /* caminho inválido */ }
        if (full != null && exists(full)) return full;
        if (mediaDir != null)
        {
            // o nome do arquivo, venha o caminho do Windows ou não
            var name = b.Replace('\\', '/').Split('/').Last();
            var local = System.IO.Path.Combine(mediaDir, name);
            if (exists(local)) return local;
        }
        return null;
    }
}
