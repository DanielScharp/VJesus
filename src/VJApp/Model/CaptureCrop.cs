namespace VJApp.Model;

/// <summary>
/// Recorte de uma captura (tela espelhada ou janela): quanto tirar de cada lado, em fração (0.1 = 10%).
/// Ordem: esquerda, topo, direita, base. Serve para tirar as abas do navegador, a barra de tarefas etc.
/// </summary>
static class CaptureCrop
{
    /// <summary>No máximo 45% de cada lado: sempre sobra pelo menos 10% da imagem.</summary>
    public const float MaxSide = 0.45f;

    /// <summary>Valores válidos ou null (sem recorte).</summary>
    public static float[]? Normalize(float[]? crop)
    {
        if (crop == null || crop.Length < 4) return null;
        var c = new float[4];
        for (int i = 0; i < 4; i++) c[i] = float.IsFinite(crop[i]) ? Math.Clamp(crop[i], 0, MaxSide) : 0;
        return c.All(v => v < 0.0005f) ? null : c;
    }

    /// <summary>Retângulo em pixels (x, y, largura, altura) que sobra de uma imagem w × h. Largura e altura pares (vídeo gosta).</summary>
    public static (int X, int Y, int W, int H) Apply(int w, int h, float[]? crop)
    {
        var c = Normalize(crop);
        if (c == null || w <= 0 || h <= 0) return (0, 0, Math.Max(0, w), Math.Max(0, h));
        int x0 = (int)MathF.Round(w * c[0]), y0 = (int)MathF.Round(h * c[1]);
        int x1 = w - (int)MathF.Round(w * c[2]), y1 = h - (int)MathF.Round(h * c[3]);
        int cw = Math.Max(2, x1 - x0), ch = Math.Max(2, y1 - y0);
        cw -= cw % 2; ch -= ch % 2;
        x0 = Math.Clamp(x0, 0, w - cw); y0 = Math.Clamp(y0, 0, h - ch);
        return (x0, y0, cw, ch);
    }
}

/// <summary>Uma janela aberta no Windows que dá para capturar (Meet no navegador, PowerPoint, outro programa).</summary>
sealed record WindowInfo(IntPtr Handle, string App, string Title)
{
    /// <summary>Como o clip guarda a janela: "programa|título". O número da janela muda toda vez que ela abre.</summary>
    public string Id => WindowMatch.MakeId(App, Title);
}

/// <summary>Acha de novo a janela de um clip (o programa pode ter sido reaberto, o título muda quando troca de aba).</summary>
static class WindowMatch
{
    public static string MakeId(string app, string title) => app + "|" + title;

    public static (string App, string Title) ParseId(string? id)
    {
        if (string.IsNullOrEmpty(id)) return ("", "");
        int bar = id.IndexOf('|');
        return bar < 0 ? ("", id) : (id[..bar], id[(bar + 1)..]);
    }

    /// <summary>Primeira parte do título ("Meet - abc-defg-hij - Google Chrome" → "Meet").</summary>
    static string Head(string title)
    {
        int cut = title.IndexOfAny(['-', '–', '—', '|', ':']);
        return (cut > 0 ? title[..cut] : title).Trim();
    }

    /// <summary>
    /// A melhor janela para o clip, em ordem: mesmo programa e mesmo título; mesmo título em qualquer programa;
    /// mesmo programa e começo do título igual; a única janela daquele programa. Nenhuma: null.
    /// </summary>
    public static WindowInfo? Find(IReadOnlyList<WindowInfo> windows, string? id)
    {
        var (app, title) = ParseId(id);
        if (title.Length == 0 && app.Length == 0) return null;
        bool SameApp(WindowInfo w) => app.Length > 0 && string.Equals(w.App, app, StringComparison.OrdinalIgnoreCase);
        var sameApp = windows.Where(SameApp).ToList();
        if (sameApp.FirstOrDefault(w => w.Title == title) is { } exact) return exact;
        if (title.Length > 0 && windows.FirstOrDefault(w => w.Title == title) is { } titled) return titled;
        string head = Head(title);
        if (head.Length > 0 && sameApp.FirstOrDefault(w => string.Equals(Head(w.Title), head, StringComparison.OrdinalIgnoreCase)) is { } similar) return similar;
        return sameApp.Count == 1 ? sameApp[0] : null;
    }

    /// <summary>Nome curto para o clip: o título sem o nome do navegador no fim, no máximo 40 letras.</summary>
    public static string ClipName(string title)
    {
        string t = title.Trim();
        foreach (var suffix in new[] { " - Google Chrome", " — Mozilla Firefox", " - Mozilla Firefox", " - Microsoft Edge", " - Microsoft\u200b Edge", " - Brave", " - Opera" })
            if (t.EndsWith(suffix, StringComparison.Ordinal)) { t = t[..^suffix.Length].TrimEnd(); break; }
        if (t.Length == 0) t = "Janela";
        return t.Length > 40 ? t[..39].TrimEnd() + "…" : t;
    }
}
