using System.Diagnostics.Eventing.Reader;

namespace VJApp;

/// <summary>
/// Quando o VJesus some sem conseguir anotar nada (falha dentro de um driver de vídeo, do FFmpeg ou do próprio
/// .NET), o Windows ainda costuma anotar no "Visualizador de Eventos" qual parte falhou (ex.: nvwgf2umx.dll é o
/// driver da NVIDIA). Isto procura essas anotações do VJesus.exe desde que a sessão foi aberta.
/// </summary>
static class CrashEventLog
{
    public static string? Describe(DateTime sessionStartUtc)
    {
        try
        {
            var since = sessionStartUtc.AddMinutes(-1).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
            // 1000 = Application Error (programa parou), 1002 = Application Hang (travou e foi fechado), 1026 = .NET Runtime
            var query = new EventLogQuery("Application", PathType.LogName,
                $"*[System[(EventID=1000 or EventID=1002 or EventID=1026) and TimeCreated[@SystemTime>='{since}']]]")
            { ReverseDirection = true };
            using var reader = new EventLogReader(query);
            var found = new List<string>();
            var stop = DateTime.UtcNow.AddSeconds(3); // não fica procurando muito num PC lento
            for (var ev = reader.ReadEvent(); ev != null && found.Count < 2 && DateTime.UtcNow < stop; ev = reader.ReadEvent())
            {
                using (ev)
                {
                    string text;
                    try { text = ev.FormatDescription() ?? string.Join(" | ", ev.Properties.Select(p => p.Value?.ToString())); }
                    catch { text = string.Join(" | ", ev.Properties.Select(p => p.Value?.ToString())); }
                    if (!text.Contains("VJesus", StringComparison.OrdinalIgnoreCase)) continue;
                    var kind = ev.Id switch { 1000 => "Falha do programa", 1002 => "Programa travado", _ => "Erro do .NET" };
                    found.Add($"{kind} em {ev.TimeCreated:dd/MM HH:mm:ss}: {Summarize(ev, text)}");
                }
            }
            return found.Count > 0 ? string.Join("\n", found) : null;
        }
        catch { return null; }
    }

    /// <summary>Do evento 1000, o que importa é o módulo que falhou e o código; o resto do texto vai junto, curto.</summary>
    static string Summarize(EventRecord ev, string text)
    {
        try
        {
            if (ev.Id == 1000 && ev.Properties.Count > 6)
            {
                var module = ev.Properties[3].Value?.ToString();
                var moduleVersion = ev.Properties[4].Value?.ToString();
                var code = ev.Properties[6].Value is { } c ? (c is uint u ? $"0x{u:x8}" : c is int i ? $"0x{i:x8}" : c.ToString()) : "?";
                var offset = ev.Properties.Count > 7 ? ev.Properties[7].Value?.ToString() : null;
                return $"módulo {module} {moduleVersion}, código {code}{(offset != null ? $", posição {offset}" : "")}";
            }
        }
        catch { }
        text = text.Replace("\r", "").Trim();
        return text.Length > 1500 ? text[..1500] + "…" : text;
    }
}
