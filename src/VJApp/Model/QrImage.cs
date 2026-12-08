namespace VJApp.Model;

/// <summary>
/// QR codes criados no VJesus: a interface desenha o QR (com a legenda) e manda a imagem PNG; aqui ela vira um
/// arquivo em %AppData%\VJesus\qrcodes e entra na grade como uma imagem comum (vai junto ao salvar o projeto).
/// Cada edição grava um arquivo novo: uma cópia do clip (Copiar/Colar) continua com o QR que tinha.
/// </summary>
static class QrImage
{
    public static string Dir => Path.Combine(AppInfo.DataDir, "qrcodes");

    static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>Limite da imagem (um QR de 1080 px tem poucos KB; isto só barra algo errado).</summary>
    public const int MaxBytes = 8 * 1024 * 1024;

    /// <summary>Decodifica o PNG (base64, com ou sem o prefixo "data:image/png;base64,"); null se não for um PNG válido.</summary>
    public static byte[]? Decode(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64)) return null;
        int comma = base64.IndexOf(',');
        if (base64.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && comma > 0) base64 = base64[(comma + 1)..];
        if (base64.Length > MaxBytes / 3 * 4 + 4) return null;
        byte[] bytes;
        try { bytes = Convert.FromBase64String(base64.Trim()); }
        catch (FormatException) { return null; }
        return bytes.Length > PngSignature.Length && bytes.AsSpan(0, PngSignature.Length).SequenceEqual(PngSignature) ? bytes : null;
    }

    /// <summary>Largura e altura lidas do cabeçalho do PNG.</summary>
    public static (int Width, int Height) Size(byte[] png) =>
        png.Length >= 24 ? (ReadInt(png, 16), ReadInt(png, 20)) : (0, 0);

    static int ReadInt(byte[] b, int at) => (b[at] << 24) | (b[at + 1] << 16) | (b[at + 2] << 8) | b[at + 3];

    /// <summary>Nome de arquivo seguro e reconhecível a partir do nome do clip ("QR Pix" → "qr-pix-1a2b3c4d.png").</summary>
    public static string FileName(string? name)
    {
        var normalized = (name ?? "").Normalize(System.Text.NormalizationForm.FormD);
        var sb = new System.Text.StringBuilder();
        foreach (var ch in normalized)
        {
            if (char.IsAsciiLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
            else if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) == System.Globalization.UnicodeCategory.NonSpacingMark) continue;
            else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
            if (sb.Length >= 40) break;
        }
        var slug = sb.ToString().Trim('-');
        if (!slug.StartsWith("qr")) slug = slug.Length > 0 ? "qr-" + slug : "qr";
        return $"{slug}-{Guid.NewGuid().ToString("N")[..8]}.png";
    }

    /// <summary>Grava o PNG na pasta de QR codes e devolve o caminho.</summary>
    public static string Save(byte[] png, string? name, string? dir = null)
    {
        dir ??= Dir;
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, FileName(name));
        File.WriteAllBytes(path, png);
        return path;
    }
}
