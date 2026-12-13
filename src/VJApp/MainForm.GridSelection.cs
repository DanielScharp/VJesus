using System.Text.Json.Nodes;
using VJApp.Model;

namespace VJApp;

/// <summary>
/// Vários clips selecionados na grade (Ctrl+clique / Shift+clique): excluir todos ou mover para outra layer,
/// coluna ou aba de uma vez. Ctrl+Z desfaz os dois.
/// </summary>
sealed partial class MainForm
{
    static List<GridCell> ParseCells(JsonNode? node)
    {
        var cells = new List<GridCell>();
        if (node is not JsonArray arr) return cells;
        foreach (var n in arr)
            if ((int?)n?["layer"] is int l && (int?)n?["column"] is int c) cells.Add(new GridCell(l, c));
        return cells;
    }

    void OnClipsSelectionMessage(string type, JsonNode msg)
    {
        var cells = ParseCells(msg["cells"]);
        if (cells.Count == 0) return;
        switch (type)
        {
            case "clipsRemove": RemoveSelectedClips(cells); break;
            case "clipsMove": MoveSelectedClips(cells, msg); break;
        }
    }

    void RemoveSelectedClips(List<GridCell> cells)
    {
        _comp.StoreDeck();
        var deck = _comp.Current;
        // o que está tocando e vai sair da grade para
        foreach (var c in cells)
            if (c.Layer >= 0 && c.Layer < _comp.Layers.Count && _comp.ActiveHere(_comp.Layers[c.Layer]) == c.Column && _comp.Layers[c.Layer].Clips[c.Column] != null)
                ClearLayer(c.Layer);
        var removed = GridOps.RemoveClips(deck, cells, _comp.Layers.Count);
        _comp.LoadDeck(_comp.CurrentDeck);
        if (removed.Count == 0) return;

        string deckId = deck.Id;
        PushUndo(removed.Count == 1 ? $"Remover o clip \"{removed[0].Clip.Name}\"" : $"Remover {removed.Count} clips", () =>
        {
            _comp.StoreDeck();
            var d = _comp.Decks.FirstOrDefault(x => x.Id == deckId) ?? throw new InvalidOperationException("a aba não existe mais");
            int skipped = 0;
            foreach (var (cell, clip) in removed)
            {
                if (cell.Layer < d.Clips.Count && cell.Column < d.Clips[cell.Layer].Length && d.Clips[cell.Layer][cell.Column] == null)
                    d.Clips[cell.Layer][cell.Column] = clip;
                else skipped++;
            }
            _comp.LoadDeck(_comp.CurrentDeck);
            CompositionChanged();
            if (skipped > 0) Send(new { type = "notice", message = $"{skipped} clip(s) não voltaram: o lugar deles já tem outro clip" });
        });
        Send(new { type = "notice", message = removed.Count == 1 ? $"Removido: {removed[0].Clip.Name} (Ctrl+Z volta)" : $"{removed.Count} clips removidos (Ctrl+Z volta)" });
        CompositionChanged();
    }

    void MoveSelectedClips(List<GridCell> cells, JsonNode msg)
    {
        _comp.StoreDeck();
        var from = _comp.Current;
        int deckIndex = (int?)msg["deck"] ?? _comp.CurrentDeck;
        if (deckIndex < 0 || deckIndex >= _comp.Decks.Count) return;
        var to = _comp.Decks[deckIndex];
        int? layer = (int?)msg["layer"], column = (int?)msg["column"];
        int dLayer = (int?)msg["dLayer"] ?? 0, dColumn = (int?)msg["dColumn"] ?? 0;
        int layers = _comp.Layers.Count;

        // clips tocando: quem está tocando de cada layer (para seguir o clip se ele ficar na mesma layer)
        var playing = new Dictionary<int, Clip>();
        for (int i = 0; i < layers; i++)
        {
            int here = _comp.ActiveHere(_comp.Layers[i]);
            if (here >= 0 && here < _comp.Layers[i].Clips.Length && _comp.Layers[i].Clips[here] is { } pc) playing[i] = pc;
        }

        var moves = GridOps.MoveClips(from, cells, to, layers, c => GridOps.Target(c, layer, column, dLayer, dColumn, layers));
        foreach (var m in moves)
        {
            if (!playing.TryGetValue(m.From.Layer, out var pc) || !ReferenceEquals(pc, m.Clip)) continue;
            // mesma layer: continua tocando, só muda o lugar na grade; outra layer: para (a imagem é de outra layer)
            if (m.To.Layer == m.From.Layer) { _comp.Layers[m.From.Layer].Active = m.To.Column; _comp.Layers[m.From.Layer].ActiveDeck = m.ToDeck; }
            else ClearLayer(m.From.Layer);
        }
        _comp.LoadDeck(_comp.CurrentDeck);
        if (moves.Count == 0) return;

        PushUndo(moves.Count == 1 ? $"Mover o clip \"{moves[0].Clip.Name}\"" : $"Mover {moves.Count} clips", () =>
        {
            _comp.StoreDeck();
            int skipped = 0;
            // ao contrário: cada clip sai de onde foi parar e volta para onde estava (se ainda estiver lá e o lugar estiver livre)
            foreach (var m in Enumerable.Reverse(moves))
            {
                var dTo = _comp.Decks.FirstOrDefault(x => x.Id == m.ToDeck);
                var dFrom = _comp.Decks.FirstOrDefault(x => x.Id == m.FromDeck);
                if (dTo == null || dFrom == null
                    || m.To.Layer >= dTo.Clips.Count || m.To.Column >= dTo.Clips[m.To.Layer].Length || !ReferenceEquals(dTo.Clips[m.To.Layer][m.To.Column], m.Clip)
                    || m.From.Layer >= dFrom.Clips.Count || m.From.Column >= dFrom.Clips[m.From.Layer].Length || dFrom.Clips[m.From.Layer][m.From.Column] != null)
                { skipped++; continue; }
                dTo.Clips[m.To.Layer][m.To.Column] = null;
                dFrom.Clips[m.From.Layer][m.From.Column] = m.Clip;
                var l = _comp.Layers[m.From.Layer];
                if (m.To.Layer == m.From.Layer && l.ActiveDeck == m.ToDeck && l.Active == m.To.Column && ReferenceEquals(l.PlayingClip, m.Clip))
                { l.Active = m.From.Column; l.ActiveDeck = m.FromDeck; }
            }
            _comp.LoadDeck(_comp.CurrentDeck);
            CompositionChanged();
            if (skipped > 0) Send(new { type = "notice", message = $"{skipped} clip(s) ficaram onde estavam: a grade mudou depois" });
        });

        string where = to == from ? "" : $" para a aba \"{to.Name}\"";
        Send(new { type = "notice", message = (moves.Count == 1 ? $"Clip movido{where}" : $"{moves.Count} clips movidos{where}") + " (Ctrl+Z volta)" });
        CompositionChanged();
    }
}
