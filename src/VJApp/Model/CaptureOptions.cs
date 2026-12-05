namespace VJApp.Model;

/// <summary>
/// Opções que o FFmpeg recebe ao abrir uma câmera ou placa de captura (DirectShow).
/// </summary>
static class CaptureOptions
{
    /// <summary>
    /// Câmera Virtual do OBS ("OBS Virtual Camera"; o plugin antigo aparece como "OBS-Camera").
    /// </summary>
    public static bool IsObsVirtualCamera(string device) =>
        System.Text.RegularExpressions.Regex.IsMatch(device, @"\bOBS\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
        && (device.Contains("Virtual", StringComparison.OrdinalIgnoreCase) || device.Contains("Cam", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Opções na ordem de tentativa: a primeira que o aparelho aceitar é usada. Câmeras comuns recebem só o que foi
    /// pedido (resolução e fps); se não aceitarem, quem chama reabre no padrão e avisa.
    /// <para>
    /// Câmera Virtual do OBS: a imagem ficava verde. Ela oferece NV12, I420 e YUY2, e só o NV12 sai sempre certo
    /// (I420 e YUY2 têm defeitos de cor e uma faixa verde no próprio OBS). Pedir outra resolução ou outro fps faz o
    /// OBS passar a imagem por um conversor interno, que também deixa tudo esverdeado quando a faixa de cor é a
    /// completa. Por isso ela abre em NV12, na resolução e no fps do próprio OBS (quem manda neles é o OBS, em
    /// Configurações → Vídeo), sem converter nada: o NV12 vai direto para a placa de vídeo, o mais leve possível.
    /// </para>
    /// </summary>
    public static List<Dictionary<string, string>> For(string device, string? size, int? fps)
    {
        var tries = new List<Dictionary<string, string>>();
        if (IsObsVirtualCamera(device))
        {
            tries.Add(new() { ["pixel_format"] = "nv12" });
            tries.Add([]); // OBS antigo que não oferece NV12: o padrão dele
            return tries;
        }
        var asked = new Dictionary<string, string>();
        if (!string.IsNullOrEmpty(size)) asked["video_size"] = size;
        if (fps is > 0) asked["framerate"] = fps.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        tries.Add(asked);
        return tries;
    }
}
