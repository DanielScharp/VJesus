using System.Globalization;
using System.Text;

namespace VJApp.Model;

/// <summary>
/// Câmeras que chegam pela rede, sem cabo nem placa de captura:
/// <list type="bullet">
/// <item>celular com a página /camera aberta no navegador (o caminho do clip é "celular:Nome");</item>
/// <item>câmeras IP e apps de celular que transmitem (DroidCam, IP Webcam, Larix...) por RTSP, SRT, RTMP, HTTP, UDP ou TCP
/// (o caminho do clip é o próprio endereço).</item>
/// </list>
/// </summary>
static class NetCamera
{
    public const string PhonePrefix = "celular:";

    static readonly string[] Schemes = ["rtsp", "rtsps", "srt", "rtmp", "rtmps", "http", "https", "udp", "tcp", "rtp"];

    /// <summary>Câmera de celular conectada pela página /camera.</summary>
    public static bool IsPhone(string? path) => path != null && path.StartsWith(PhonePrefix, StringComparison.OrdinalIgnoreCase);

    public static string PhoneName(string path) => path[PhonePrefix.Length..];

    /// <summary>Endereço de rede (RTSP, SRT, HTTP...) aberto direto pelo FFmpeg.</summary>
    public static bool IsUrl(string? path)
    {
        if (path == null) return false;
        int i = path.IndexOf("://", StringComparison.Ordinal);
        return i > 0 && Schemes.Contains(path[..i].ToLowerInvariant());
    }

    /// <summary>Câmera que vem pela rede (celular ou endereço): pode cair e voltar, e é reaberta sozinha.</summary>
    public static bool IsNetwork(string? path) => IsPhone(path) || IsUrl(path);

    /// <summary>
    /// Confere e arruma o endereço digitado pelo operador. Sem protocolo, entende como página do celular (http).
    /// Devolve null se não der para usar.
    /// </summary>
    public static string? NormalizeUrl(string? text)
    {
        var url = text?.Trim();
        if (string.IsNullOrEmpty(url) || url.Any(char.IsWhiteSpace)) return null;
        if (!url.Contains("://")) url = "http://" + url;
        if (!IsUrl(url)) return null;
        return Uri.TryCreate(url, UriKind.Absolute, out var u) && !string.IsNullOrEmpty(u.Host) ? url : null;
    }

    /// <summary>Nome curto para mostrar (sem usuário e senha que possam estar no endereço).</summary>
    public static string DisplayName(string path)
    {
        if (IsPhone(path)) return "Celular " + PhoneName(path);
        if (!Uri.TryCreate(path, UriKind.Absolute, out var u)) return path;
        var port = u.IsDefaultPort || u.Port < 0 ? "" : ":" + u.Port.ToString(CultureInfo.InvariantCulture);
        return $"{u.Scheme.ToUpperInvariant()} {u.Host}{port}{u.AbsolutePath.TrimEnd('/')}";
    }

    /// <summary>
    /// Opções do FFmpeg para abrir o endereço com o menor atraso possível e sem travar se a rede cair:
    /// análise curta e tempo limite de leitura (a câmera é reaberta sozinha depois).
    /// <para>
    /// Sem "fflags nobuffer": com ele, os pacotes lidos na análise são jogados fora, inclusive o primeiro quadro-chave,
    /// e a imagem só aparecia no quadro-chave seguinte (2 s depois, medido). O celular manda H.264 puro começando num
    /// quadro-chave com a configuração junto, então a análise lê um quadro só (abre em ~0,1 s).
    /// </para>
    /// </summary>
    public static Dictionary<string, string> OpenOptions(string url)
    {
        string scheme = url[..url.IndexOf("://", StringComparison.Ordinal)].ToLowerInvariant();
        bool phone = FormatHint(url) != null;
        var o = new Dictionary<string, string>
        {
            ["flags"] = "low_delay",
            ["probesize"] = phone ? "32" : "500000",
            ["analyzeduration"] = phone ? "100000" : "700000",
        };
        if (phone) o["fpsprobesize"] = "0";
        switch (scheme)
        {
            case "rtsp" or "rtsps":
                o["rtsp_transport"] = "tcp"; // Wi-Fi perde pacotes; por TCP a imagem não fica cheia de quadrados
                o["timeout"] = "5000000";
                break;
            case "srt":
                o["timeout"] = "5000000";
                o["latency"] = "200000";
                break;
            case "udp" or "rtp":
                o["timeout"] = "5000000";
                o["fifo_size"] = "1000000";
                o["overrun_nonfatal"] = "1";
                break;
            default: // http, https, tcp, rtmp
                o["rw_timeout"] = "5000000";
                break;
        }
        if (scheme is "http" or "https")
            o["reconnect"] = "0"; // quem reconecta é o VJesus (reabre a câmera inteira)
        return o;
    }

    /// <summary>Formato do fluxo quando o endereço não diz (o celular manda H.264 puro ou JPEGs em sequência).</summary>
    public static string? FormatHint(string url)
    {
        var path = url.Split('?')[0];
        if (path.EndsWith(".h264", StringComparison.OrdinalIgnoreCase)) return "h264";
        if (path.EndsWith(".mjpeg", StringComparison.OrdinalIgnoreCase)) return "mjpeg";
        return null;
    }

    /// <summary>
    /// Link do túnel gratuito da Cloudflare numa linha do log do cloudflared ("https://palavras-aleatorias.trycloudflare.com").
    /// O log também cita https://api.trycloudflare.com (o pedido do túnel, inclusive nas mensagens de erro), que não é o link.
    /// </summary>
    public static string? TunnelUrl(string line)
    {
        var m = System.Text.RegularExpressions.Regex.Match(line, @"https://(?!api\.)[a-z0-9-]+\.trycloudflare\.com\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return m.Success ? m.Value : null;
    }

    /// <summary>Nome do celular como o operador vê: só letras, números, espaço e traço, até 30 caracteres.</summary>
    public static string CleanPhoneName(string? name)
    {
        var sb = new StringBuilder();
        foreach (var c in (name ?? "").Trim())
        {
            if (char.IsLetterOrDigit(c) || c is ' ' or '-' or '_') sb.Append(c);
            if (sb.Length >= 30) break;
        }
        var s = sb.ToString().Trim();
        return s.Length == 0 ? "Celular" : s;
    }
}
