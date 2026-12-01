using System.Text.Json.Nodes;
using VJApp.Model;

namespace VJApp;

/// <summary>Grade de clips: colunas (adicionar/remover) e abas de clips (como os decks do Resolume).</summary>
sealed partial class MainForm
{
    /// <summary>
    /// Garante pelo menos <paramref name="needed"/> colunas (acrescenta no fim). Usado ao soltar vários
    /// arquivos de uma vez: o que não cabe ganha colunas novas em vez de ficar de fora.
    /// </summary>
    void EnsureColumns(int needed)
    {
        needed = Math.Min(needed, 500);
        if (needed <= _comp.Columns) return;
        int add = needed - _comp.Columns;
        foreach (var l in _comp.Layers) l.Clips = [.. l.Clips, .. new Clip?[add]];
        _comp.Columns = needed;
    }

    void OnGridMessage(string type, JsonNode msg)
    {
        int Int(string key, int def = 0) => (int?)msg[key] ?? def;
        switch (type)
        {
            case "columnAdd":
            {
                // nova coluna no fim ou depois de "after"
                int at = Math.Clamp(Int("after", _comp.Columns - 1) + 1, 0, _comp.Columns);
                foreach (var l in _comp.Layers)
                {
                    l.Clips = [.. l.Clips.Take(at), null, .. l.Clips.Skip(at)];
                    if (_comp.ActiveHere(l) >= at) l.Active++;
                }
                _comp.ColumnNames.Insert(Math.Min(at, _comp.ColumnNames.Count), null);
                _comp.Columns++;
                break;
            }
            case "columnRemove":
            {
                int col = Int("column", -1);
                if (_comp.Columns <= 1 || col < 0 || col >= _comp.Columns) return;
                {
                    // desfazer: devolve a coluna com os clips no mesmo lugar, na mesma aba
                    var deckId = _comp.Current.Id;
                    var removed = _comp.Layers.Select(l => l.Clips[col]).ToArray();
                    var colName = col < _comp.ColumnNames.Count ? _comp.ColumnNames[col] : null;
                    PushUndo($"Remover coluna {col + 1}", () => RestoreColumn(deckId, col, removed, colName));
                }
                for (int i = 0; i < _comp.Layers.Count; i++)
                {
                    var l = _comp.Layers[i];
                    int here = _comp.ActiveHere(l);
                    if (here == col) ClearLayer(i);
                    else if (here > col) l.Active--;
                    l.Clips = [.. l.Clips.Take(col), .. l.Clips.Skip(col + 1)];
                }
                if (col < _comp.ColumnNames.Count) _comp.ColumnNames.RemoveAt(col);
                _comp.Columns--;
                break;
            }
            case "columnRename":
            {
                int col = Int("column", -1);
                if (col < 0 || col >= _comp.Columns) return;
                while (_comp.ColumnNames.Count < _comp.Columns) _comp.ColumnNames.Add(null);
                var name = ((string?)msg["name"])?.Trim();
                _comp.ColumnNames[col] = string.IsNullOrEmpty(name) ? null : name;
                break;
            }
            case "deckAdd":
            {
                _comp.StoreDeck();
                var name = ((string?)msg["name"])?.Trim();
                var deck = new Deck
                {
                    Name = string.IsNullOrEmpty(name) ? $"Aba {_comp.Decks.Count + 1}" : name,
                    Columns = Composition.DefaultColumns,
                    Clips = [.. _comp.Layers.Select(_ => new Clip?[Composition.DefaultColumns])],
                };
                _comp.Decks.Add(deck);
                _comp.LoadDeck(_comp.Decks.Count - 1);
                break;
            }
            case "deckSelect":
                _comp.StoreDeck();
                _comp.LoadDeck(Int("index"));
                break;
            case "deckRename":
            {
                int i = Int("index", -1);
                var name = ((string?)msg["name"])?.Trim();
                if (i < 0 || i >= _comp.Decks.Count || string.IsNullOrEmpty(name)) return;
                _comp.Decks[i].Name = name;
                break;
            }
            case "deckRemove":
            {
                int i = Int("index", -1);
                if (_comp.Decks.Count <= 1 || i < 0 || i >= _comp.Decks.Count) return;
                _comp.StoreDeck();
                {
                    var gone = Clone(_comp.Decks[i]);
                    int at = i;
                    ToTrash("deck", "Aba da grade: " + gone.Name, gone);
                    PushUndo($"Apagar a aba \"{gone.Name}\"", () =>
                    {
                        // tira da lixeira a mesma aba (se ainda estiver lá) e põe de volta no lugar
                        var t = _trash.Items.FirstOrDefault(x => x.Kind == "deck" && x.Label == "Aba da grade: " + gone.Name);
                        if (t != null) { _trash.Items.Remove(t); try { _trash.Save(TrashBin.DefaultPath); } catch { } SendTrash(); }
                        RestoreDeck(Clone(gone), at);
                    });
                }
                // clips tocando dessa aba param
                var id = _comp.Decks[i].Id;
                for (int k = 0; k < _comp.Layers.Count; k++)
                    if (_comp.Layers[k].ActiveDeck == id) ClearLayer(k);
                int current = _comp.CurrentDeck;
                _comp.Decks.RemoveAt(i);
                _comp.LoadDeck(current > i || current >= _comp.Decks.Count ? Math.Max(0, current - 1) : current);
                break;
            }
            case "deckMove":
            {
                int i = Int("index", -1), d = Int("direction");
                int j = i + d;
                if (i < 0 || j < 0 || i >= _comp.Decks.Count || j >= _comp.Decks.Count) return;
                _comp.StoreDeck();
                var cur = _comp.Current;
                (_comp.Decks[i], _comp.Decks[j]) = (_comp.Decks[j], _comp.Decks[i]);
                _comp.CurrentDeck = _comp.Decks.IndexOf(cur);
                break;
            }
        }
        CompositionChanged();
    }

    /// <summary>Desfaz a remoção de uma coluna: reinsere os clips e o nome dela na aba de onde saiu.</summary>
    void RestoreColumn(string deckId, int col, Clip?[] clips, string? name)
    {
        _comp.StoreDeck();
        var deck = _comp.Decks.FirstOrDefault(d => d.Id == deckId) ?? throw new InvalidOperationException("a aba não existe mais");
        if (deck.Clips.Count != clips.Length) throw new InvalidOperationException("o número de layers mudou depois");
        col = Math.Clamp(col, 0, deck.Columns);
        bool open = _comp.Current.Id == deckId;
        for (int i = 0; i < deck.Clips.Count; i++)
        {
            var row = deck.Clips[i];
            deck.Clips[i] = [.. row.Take(col), clips[i], .. row.Skip(col)];
            // a coluna tocando anda uma casa para a direita
            if (open && _comp.Layers[i].Active >= col && _comp.Layers[i].ActiveDeck == deckId) _comp.Layers[i].Active++;
        }
        while (deck.ColumnNames.Count < col) deck.ColumnNames.Add(null);
        deck.ColumnNames.Insert(col, name);
        deck.Columns++;
        _comp.LoadDeck(_comp.CurrentDeck);
        CompositionChanged();
    }
}
