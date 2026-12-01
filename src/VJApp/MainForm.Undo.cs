using System.Text.Json;
using System.Text.Json.Nodes;
using VJApp.Model;

namespace VJApp;

/// <summary>
/// Desfazer e lixeira. Ctrl+Z na grade volta a última remoção (clip, coluna, aba ou layer) sem parar o que
/// está tocando. Músicas, cultos, itens de culto e abas apagados vão para a lixeira e voltam por 30 dias.
/// </summary>
sealed partial class MainForm
{
    const int MaxUndo = 30;
    readonly List<(string Label, Action Undo)> _undo = [];
    TrashBin _trash = TrashBin.LoadOrDefault(TrashBin.DefaultPath);

    /// <summary>Guarda como desfazer a remoção que vai acontecer agora.</summary>
    void PushUndo(string label, Action undo)
    {
        _undo.Add((label, undo));
        if (_undo.Count > MaxUndo) _undo.RemoveAt(0);
        SendUndo();
    }

    void SendUndo() => Send(new { type = "undoState", label = _undo.Count > 0 ? _undo[^1].Label : null });

    void Undo()
    {
        if (_undo.Count == 0) { Send(new { type = "notice", message = "Nada para desfazer" }); return; }
        var (label, undo) = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        try
        {
            undo();
            Send(new { type = "notice", message = "Desfeito: " + label });
        }
        catch (Exception ex) { Send(new { type = "error", message = $"Não consegui desfazer \"{label}\": {ex.Message}" }); }
        SendUndo();
    }

    static T Clone<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;

    // ---------------- lixeira ----------------

    void ToTrash<T>(string kind, string label, T value)
    {
        _trash.Add(kind, label, value);
        try { _trash.Save(TrashBin.DefaultPath); } catch { }
        SendTrash();
    }

    void SendTrash() => Send(new
    {
        type = "trash",
        items = _trash.Items.Select(i => new { id = i.Id, kind = i.Kind, label = i.Label, deletedAt = i.DeletedAt }),
        days = TrashBin.Days,
    });

    void OnTrashMessage(string type, JsonNode msg)
    {
        if (type == "trashGet") { SendTrash(); return; }
        if (type == "trashEmpty")
        {
            _trash.Items.Clear();
            try { _trash.Save(TrashBin.DefaultPath); } catch { }
            SendTrash();
            return;
        }
        if (type != "trashRestore" || (string?)msg["id"] is not { } id) return;
        var kind = _trash.Items.FirstOrDefault(i => i.Id == id)?.Kind;
        string? restored = null;
        switch (kind)
        {
            case "song" when _trash.Take<Song>(id, out var item) is { } song:
                if (_lyrics.Songs.Any(s => s.Id == song.Id)) song.Id = Guid.NewGuid().ToString("N")[..10];
                song.UpdatedAt = DateTime.Now;
                _lyrics.Songs.Add(song);
                LyricsChanged(sendLibrary: false);
                Send(new { type = "lyricsSong", song });
                restored = item!.Label;
                break;
            case "plan" when _trash.Take<ServicePlan>(id, out var item) is { } plan:
                if (_service.Plans.Any(p => p.Id == plan.Id)) { plan.Id = Guid.NewGuid().ToString("N")[..10]; plan.Name += " (recuperado)"; }
                foreach (var it in plan.Items) it.Id = Guid.NewGuid().ToString("N")[..10];
                _service.Plans.Add(plan);
                OpenPlan(plan.Id);
                restored = item!.Label;
                break;
            case "deck" when _trash.Take<Deck>(id, out var item) is { } deck:
                RestoreDeck(deck, _comp.Decks.Count);
                restored = item!.Label;
                break;
        }
        try { _trash.Save(TrashBin.DefaultPath); } catch { }
        SendTrash();
        if (restored != null) Send(new { type = "notice", message = "Recuperado: " + restored });
    }

    /// <summary>Põe uma aba de volta (com o mesmo número de layers de agora; linhas a mais ou a menos são ajustadas).</summary>
    void RestoreDeck(Deck deck, int index)
    {
        _comp.StoreDeck();
        if (_comp.Decks.Any(d => d.Id == deck.Id)) deck.Id = Guid.NewGuid().ToString("N")[..8];
        while (deck.Clips.Count < _comp.Layers.Count) deck.Clips.Add(new Clip?[deck.Columns]);
        if (deck.Clips.Count > _comp.Layers.Count) deck.Clips.RemoveRange(_comp.Layers.Count, deck.Clips.Count - _comp.Layers.Count);
        index = Math.Clamp(index, 0, _comp.Decks.Count);
        int current = _comp.CurrentDeck;
        _comp.Decks.Insert(index, deck);
        _comp.LoadDeck(index <= current ? current + 1 : current);
        CompositionChanged();
    }
}
