using System.Text.Json;

namespace VJApp.Model;

/// <summary>
/// Um envio de imagem para outro programa (OBS, vMix, outro VJesus): por Spout (mesmo PC), NDI (rede)
/// ou link (endereço que o OBS abre como fonte "Navegador", sem instalar plugin).
/// Cada envio escolhe o que manda: tudo (igual ao telão), só a letra ou só as layers marcadas.
/// </summary>
sealed class StreamSend
{
    public const string SourceAll = "all", SourceLyrics = "lyrics", SourceLayers = "layers";
    public const string Spout = "spout", Ndi = "ndi", Link = "link";

    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public bool Enabled { get; set; } = true;
    /// <summary>"spout", "ndi" ou "link".</summary>
    public string Protocol { get; set; } = "spout";
    /// <summary>Nome que aparece no OBS (único por protocolo).</summary>
    public string Name { get; set; } = "VJesus";
    /// <summary>all (composição do telão), lyrics (layers tocando letra) ou layers (as de <see cref="Layers"/>).</summary>
    public string Source { get; set; } = SourceAll;
    /// <summary>Layers (índices, 0 = primeira) quando Source = layers.</summary>
    public List<int> Layers { get; set; } = [];
    /// <summary>Fundo transparente (canal alfa) em vez de preto. Não vale para "all", que é a imagem final do telão.</summary>
    public bool Transparent { get; set; }
}

/// <summary>Os envios salvos em streaming.json. Lê também o formato antigo (um Spout e um NDI da composição).</summary>
sealed class StreamSettings
{
    /// <summary>Limite de envios: cada um a mais custa uma composição e, no NDI e no link, uma leitura da placa de vídeo.</summary>
    public const int MaxSends = 6;

    /// <summary>Formato antigo: nome do sender Spout da composição (null = desligado).</summary>
    public string? Spout { get; set; }
    /// <summary>Formato antigo: nome do sender NDI da composição (null = desligado).</summary>
    public string? Ndi { get; set; }
    public List<StreamSend>? Sends { get; set; }

    public static StreamSettings Load(string path)
    {
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<StreamSettings>(File.ReadAllText(path)) is { } s)
                return new StreamSettings { Sends = Normalize(s.ToSends()) };
        }
        catch { }
        return new StreamSettings { Sends = [] };
    }

    /// <summary>Envios deste arquivo; o formato antigo vira um envio "tudo" por protocolo ligado.</summary>
    public List<StreamSend> ToSends()
    {
        if (Sends != null) return Sends;
        var list = new List<StreamSend>();
        if (!string.IsNullOrWhiteSpace(Spout)) list.Add(new StreamSend { Protocol = "spout", Name = Spout });
        if (!string.IsNullOrWhiteSpace(Ndi)) list.Add(new StreamSend { Protocol = "ndi", Name = Ndi });
        return list;
    }

    /// <summary>
    /// Arruma o que veio da tela ou do arquivo: protocolo e fonte conhecidos, nome sem espaços nas pontas,
    /// nomes repetidos no mesmo protocolo ganham " 2", " 3"… (o OBS não distingue dois senders iguais),
    /// layers válidas e sem repetir, no máximo <see cref="MaxSends"/>.
    /// </summary>
    public static List<StreamSend> Normalize(IEnumerable<StreamSend?>? sends, int layerCount = int.MaxValue)
    {
        var result = new List<StreamSend>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<string>();
        foreach (var s in sends ?? [])
        {
            if (s == null || result.Count >= MaxSends) continue;
            string protocol = s.Protocol?.ToLowerInvariant() switch { StreamSend.Ndi => StreamSend.Ndi, StreamSend.Link => StreamSend.Link, _ => StreamSend.Spout };
            string source = s.Source is StreamSend.SourceLyrics or StreamSend.SourceLayers ? s.Source : StreamSend.SourceAll;
            string baseName = string.IsNullOrWhiteSpace(s.Name) ? "VJesus" : s.Name.Trim();
            if (baseName.Length > 60) baseName = baseName[..60];
            string name = baseName;
            for (int n = 2; !used.Add(protocol + "|" + name); n++) name = $"{baseName} {n}";
            string id = string.IsNullOrWhiteSpace(s.Id) || !ids.Add(s.Id) ? NewId(ids) : s.Id;
            result.Add(new StreamSend
            {
                Id = id,
                Enabled = s.Enabled,
                Protocol = protocol,
                Name = name,
                Source = source,
                Layers = [.. (s.Layers ?? []).Where(i => i >= 0 && i < layerCount).Distinct().Order()],
                Transparent = source != StreamSend.SourceAll && s.Transparent,
            });
        }
        return result;
    }

    static string NewId(HashSet<string> ids)
    {
        string id;
        do id = Guid.NewGuid().ToString("N")[..8]; while (!ids.Add(id));
        return id;
    }
}
