namespace VJApp.Model;

/// <summary>Uma célula da grade (layer, coluna).</summary>
readonly record struct GridCell(int Layer, int Column);

/// <summary>Um clip que mudou de lugar: de onde saiu (aba e célula) para onde foi.</summary>
sealed record GridMove(Clip Clip, string FromDeck, GridCell From, string ToDeck, GridCell To);

/// <summary>
/// Operações da grade que não dependem da tela: manter sempre uma coluna vazia no fim e mover vários clips
/// de uma vez (para outra layer, coluna ou aba) sem apagar nenhum clip que já estava lá.
/// </summary>
static class GridOps
{
    /// <summary>Limite de colunas criadas sozinhas (o mesmo de EnsureColumns).</summary>
    public const int MaxColumns = 500;

    /// <summary>
    /// Se a última coluna da aba aberta tem algum clip, acrescenta uma coluna vazia no fim (para a próxima
    /// imagem já ter lugar, sem precisar clicar no "+"). Devolve true se criou.
    /// </summary>
    public static bool KeepEmptyLastColumn(Composition c)
    {
        int last = c.Columns - 1;
        if (c.Columns >= MaxColumns || last < 0) return false;
        if (!c.Layers.Any(l => last < l.Clips.Length && l.Clips[last] != null)) return false;
        foreach (var l in c.Layers) l.Clips = [.. l.Clips, null];
        while (c.ColumnNames.Count < c.Columns) c.ColumnNames.Add(null);
        c.ColumnNames.Add(null);
        c.Columns++;
        return true;
    }

    /// <summary>O mesmo que <see cref="KeepEmptyLastColumn(Composition)"/>, numa aba guardada (fechada).</summary>
    public static bool KeepEmptyLastColumn(Deck d, int layers)
    {
        Fit(d, layers);
        int last = d.Columns - 1;
        if (d.Columns >= MaxColumns || last < 0) return false;
        if (!d.Clips.Any(r => r[last] != null)) return false;
        AddColumn(d);
        return true;
    }

    /// <summary>
    /// Para onde vai cada clip: layer/coluna fixas (null = a mesma de antes) ou deslocamento (arrastar um grupo).
    /// A layer fica dentro das que existem e a coluna nunca é negativa.
    /// </summary>
    public static GridCell Target(GridCell from, int? layer, int? column, int dLayer, int dColumn, int layerCount)
        => new(Math.Clamp((layer ?? from.Layer) + dLayer, 0, Math.Max(0, layerCount - 1)), Math.Max(0, (column ?? from.Column) + dColumn));

    /// <summary>
    /// Move os clips das <paramref name="cells"/> da aba <paramref name="from"/> para a aba <paramref name="to"/>
    /// (pode ser a mesma). Os clips saem todos primeiro e depois entram na ordem (coluna, layer). Se o lugar já
    /// tem outro clip, vai para a próxima célula vazia à direita na mesma layer, criando colunas se preciso:
    /// nada é apagado. As duas abas precisam estar guardadas (Composition.StoreDeck) antes.
    /// </summary>
    public static List<GridMove> MoveClips(Deck from, IEnumerable<GridCell> cells, Deck to, int layerCount, Func<GridCell, GridCell> target)
    {
        Fit(from, layerCount);
        Fit(to, layerCount);
        var picked = cells.Distinct()
            .Where(c => c.Layer >= 0 && c.Layer < layerCount && c.Column >= 0 && c.Column < from.Columns && from.Clips[c.Layer][c.Column] != null)
            .OrderBy(c => c.Column).ThenByDescending(c => c.Layer)
            .Select(c => (Cell: c, Clip: from.Clips[c.Layer][c.Column]!))
            .ToList();
        foreach (var (cell, _) in picked) from.Clips[cell.Layer][cell.Column] = null;

        var moves = new List<GridMove>();
        foreach (var (cell, clip) in picked)
        {
            var dest = target(cell);
            int layer = Math.Clamp(dest.Layer, 0, layerCount - 1), col = Math.Max(0, dest.Column);
            while (col < to.Columns && to.Clips[layer][col] != null) col++;
            while (col >= to.Columns) AddColumn(to);
            to.Clips[layer][col] = clip;
            moves.Add(new GridMove(clip, from.Id, cell, to.Id, new GridCell(layer, col)));
        }
        KeepEmptyLastColumn(to, layerCount);
        return moves;
    }

    /// <summary>Tira da aba os clips das células (as que existem e não estão vazias). Devolve o que saiu.</summary>
    public static List<(GridCell Cell, Clip Clip)> RemoveClips(Deck deck, IEnumerable<GridCell> cells, int layerCount)
    {
        Fit(deck, layerCount);
        var removed = new List<(GridCell, Clip)>();
        foreach (var c in cells.Distinct())
        {
            if (c.Layer < 0 || c.Layer >= layerCount || c.Column < 0 || c.Column >= deck.Columns) continue;
            if (deck.Clips[c.Layer][c.Column] is not { } clip) continue;
            deck.Clips[c.Layer][c.Column] = null;
            removed.Add((c, clip));
        }
        return removed;
    }

    /// <summary>Linhas da aba com o número de layers e de colunas certos.</summary>
    static void Fit(Deck d, int layers)
    {
        d.Columns = Math.Max(1, d.Columns);
        while (d.Clips.Count < layers) d.Clips.Add(new Clip?[d.Columns]);
        for (int i = 0; i < d.Clips.Count; i++)
            if (d.Clips[i].Length != d.Columns) d.Clips[i] = [.. d.Clips[i].Take(d.Columns), .. new Clip?[Math.Max(0, d.Columns - d.Clips[i].Length)]];
    }

    static void AddColumn(Deck d)
    {
        for (int i = 0; i < d.Clips.Count; i++) d.Clips[i] = [.. d.Clips[i], null];
        while (d.ColumnNames.Count < d.Columns) d.ColumnNames.Add(null);
        d.ColumnNames.Add(null);
        d.Columns++;
    }
}
