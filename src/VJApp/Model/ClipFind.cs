namespace VJApp.Model;

/// <summary>Achar um clip do grid pelo nome (fundo escolhido na letra: <c>{fundo: Céu azul}</c>).</summary>
static class ClipFind
{
    /// <summary>
    /// Primeiro clip com esse nome (sem diferença de maiúsculas e acentos): primeiro na aba aberta, depois nas
    /// outras abas. Clips "Letras" não contam (o fundo não pode tirar a letra do ar).
    /// </summary>
    public static (int Layer, int Column, Clip Clip, string DeckId)? ByName(Composition comp, string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || comp.Decks.Count == 0) return null;
        string f = Lyrics.Fold(name);
        bool Match(Clip? c) => c != null && c.Kind != ClipKind.Lyrics && Lyrics.Fold(c.Name) == f;
        for (int l = 0; l < comp.Layers.Count; l++)
            for (int c = 0; c < comp.Layers[l].Clips.Length; c++)
                if (Match(comp.Layers[l].Clips[c])) return (l, c, comp.Layers[l].Clips[c]!, comp.Current.Id);
        foreach (var deck in comp.Decks)
        {
            if (deck == comp.Current) continue;
            for (int l = 0; l < Math.Min(deck.Clips.Count, comp.Layers.Count); l++)
                for (int c = 0; c < deck.Clips[l].Length; c++)
                    if (Match(deck.Clips[l][c])) return (l, c, deck.Clips[l][c]!, deck.Id);
        }
        return null;
    }
}
