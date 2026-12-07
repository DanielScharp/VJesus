using System.Text.Json;

namespace VJApp.Model;

/// <summary>
/// Copiar e colar clips na grade. A cópia é inteira e independente: cores do fundo animado, propriedades,
/// efeitos, pontos de corte, captura... tudo vem junto, e mexer na cópia não muda o original (nem o contrário).
/// </summary>
static class ClipCopy
{
    static readonly JsonSerializerOptions Options = new();

    /// <summary>Cópia profunda do clip (nada fica compartilhado com o original).</summary>
    public static Clip Copy(Clip clip)
    {
        var copy = JsonSerializer.Deserialize<Clip>(JsonSerializer.Serialize(clip, Options), Options)
            ?? throw new InvalidOperationException("não consegui copiar o clip");
        copy.Id = null; // a cópia é outro clip: não entra nas sequências do carrossel do original
        return copy;
    }

    /// <summary>Linha de clips copiada célula por célula (para duplicar uma layer sem dividir os clips).</summary>
    public static Clip?[] CopyRow(Clip?[] row) => [.. row.Select(c => c is null ? null : Copy(c))];

    /// <summary>A célula existe na aba aberta?</summary>
    public static bool IsCell(Composition comp, int layer, int column) =>
        layer >= 0 && layer < comp.Layers.Count && column >= 0 && column < comp.Layers[layer].Clips.Length;

    /// <summary>
    /// Põe uma cópia de <paramref name="source"/> na célula e devolve o clip que estava lá (null = estava vazia).
    /// </summary>
    public static Clip? Paste(Composition comp, Clip source, int layer, int column)
    {
        if (!IsCell(comp, layer, column)) throw new ArgumentOutOfRangeException(nameof(layer), "essa célula não existe");
        var row = comp.Layers[layer].Clips;
        var previous = row[column];
        row[column] = Copy(source);
        return previous;
    }

    /// <summary>Próxima célula vazia à direita na mesma layer (-1 = nenhuma).</summary>
    public static int NextEmpty(Composition comp, int layer, int column)
    {
        if (layer < 0 || layer >= comp.Layers.Count) return -1;
        var row = comp.Layers[layer].Clips;
        for (int c = Math.Max(0, column + 1); c < row.Length; c++)
            if (row[c] is null) return c;
        return -1;
    }
}
