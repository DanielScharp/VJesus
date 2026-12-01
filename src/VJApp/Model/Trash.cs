using System.Text.Json;

namespace VJApp.Model;

/// <summary>Uma coisa apagada que ainda pode voltar: música, culto, itens de um culto ou aba da grade.</summary>
sealed class TrashItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    /// <summary>song, plan ou deck.</summary>
    public string Kind { get; set; } = "";
    /// <summary>O que aparece na lista (ex.: "Música: Oceanos").</summary>
    public string Label { get; set; } = "";
    public DateTime DeletedAt { get; set; } = DateTime.Now;
    /// <summary>O objeto apagado, em JSON, do jeito que estava.</summary>
    public string Json { get; set; } = "";
}

/// <summary>
/// Lixeira (%AppData%\VJesus\lixeira.json): o que foi apagado fica 30 dias, até 300 itens, e volta com um clique.
/// Antes, depois do "Excluir?" não havia volta.
/// </summary>
sealed class TrashBin
{
    public const int Days = 30, MaxItems = 300;
    public List<TrashItem> Items { get; set; } = [];

    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    public static string DefaultPath => Path.Combine(VJApp.AppInfo.DataDir, "lixeira.json");

    public static TrashBin LoadOrDefault(string path)
    {
        var bin = SafeFile.Load(path, t => JsonSerializer.Deserialize<TrashBin>(t, JsonOptions), "lixeira") ?? new TrashBin();
        bin.Purge();
        return bin;
    }

    public void Save(string path) => SafeFile.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));

    public TrashItem Add<T>(string kind, string label, T value)
    {
        var item = new TrashItem { Kind = kind, Label = label, Json = JsonSerializer.Serialize(value) };
        Items.Insert(0, item);
        Purge();
        return item;
    }

    /// <summary>Tira da lixeira e devolve o objeto (null = não existe mais).</summary>
    public T? Take<T>(string id, out TrashItem? item) where T : class
    {
        item = Items.FirstOrDefault(i => i.Id == id);
        if (item == null) return null;
        Items.Remove(item);
        try { return JsonSerializer.Deserialize<T>(item.Json); } catch { return null; }
    }

    /// <summary>Apaga de vez o que passou de 30 dias e o excesso (os mais antigos).</summary>
    public void Purge()
    {
        var limit = DateTime.Now.AddDays(-Days);
        Items.RemoveAll(i => i.DeletedAt < limit);
        if (Items.Count > MaxItems) Items.RemoveRange(MaxItems, Items.Count - MaxItems);
    }
}
