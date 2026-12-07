namespace VJApp.Model;

/// <summary>
/// Regras das sequências do carrossel (sem nada de tela ou motor, para dar para testar):
/// achar os clips no grid da aba, escolher o próximo e marcar/desmarcar clips.
/// </summary>
static class CarouselPlan
{
    /// <summary>Onde está o clip com este Id na aba (null = saiu do grid).</summary>
    public static (int Layer, int Column)? Find(Deck deck, string id)
    {
        for (int l = 0; l < deck.Clips.Count; l++)
        {
            var row = deck.Clips[l];
            for (int c = 0; c < row.Length; c++)
                if (row[c]?.Id == id) return (l, c);
        }
        return null;
    }

    /// <summary>
    /// Próximo clip da sequência a partir de <paramref name="current"/> (-1 = do começo), pulando os que saíram do grid.
    /// Volta ao começo depois do último. -1 = nenhum clip da lista está no grid.
    /// </summary>
    public static int Next(Deck deck, CarouselSequence seq, int current, int direction = 1)
    {
        int n = seq.Items.Count;
        if (n == 0) return -1;
        direction = direction < 0 ? -1 : 1;
        int i = current < 0 || current >= n ? (direction > 0 ? -1 : 0) : current;
        for (int k = 0; k < n; k++)
        {
            i = ((i + direction) % n + n) % n;
            if (Find(deck, seq.Items[i]) != null) return i;
        }
        return -1;
    }

    /// <summary>Layers onde a sequência toca alguma coisa (os fixos e os que se revezam).</summary>
    public static List<int> Layers(Deck deck, CarouselSequence seq) =>
        [.. seq.Fixed.Concat(seq.Items).Select(id => Find(deck, id)).OfType<(int Layer, int Column)>().Select(p => p.Layer).Distinct().Order()];

    /// <summary>
    /// Põe ou tira o clip da célula na sequência: <paramref name="fixedRole"/> = fica parado, senão entra no fim da fila.
    /// Um clip é fixo ou da fila, não os dois. Devolve false se a célula está vazia.
    /// </summary>
    public static bool Toggle(Deck deck, CarouselSequence seq, int layer, int column, bool fixedRole)
    {
        if (layer < 0 || layer >= deck.Clips.Count || column < 0 || column >= deck.Clips[layer].Length) return false;
        if (deck.Clips[layer][column] is not { } clip) return false;
        // Id único na aba: se outro clip já usa o mesmo (cópia antiga), este ganha um novo
        if (clip.Id == null || UsedElsewhere(deck, clip.Id, layer, column)) clip.Id = Guid.NewGuid().ToString("N")[..10];
        var id = clip.Id;
        var list = fixedRole ? seq.Fixed : seq.Items;
        var other = fixedRole ? seq.Items : seq.Fixed;
        if (!list.Remove(id))
        {
            other.Remove(id);
            list.Add(id);
        }
        return true;
    }

    /// <summary>Outra célula da aba tem um clip com o mesmo Id?</summary>
    static bool UsedElsewhere(Deck deck, string id, int layer, int column)
    {
        for (int l = 0; l < deck.Clips.Count; l++)
            for (int c = 0; c < deck.Clips[l].Length; c++)
                if ((l != layer || c != column) && deck.Clips[l][c]?.Id == id) return true;
        return false;
    }
}
