using System.Text.Json.Nodes;
using VJApp.Model;

namespace VJApp;

/// <summary>
/// Copiar, colar e duplicar clips da grade (Ctrl+C / Ctrl+V, botão direito e Ctrl+arrastar).
/// A área de transferência guarda uma cópia do clip na hora do Copiar: mudar o original depois não muda o que será colado.
/// Serve entre colunas, layers e abas.
/// </summary>
sealed partial class MainForm
{
    Clip? _clipClipboard;

    void OnClipCopyMessage(string type, JsonNode msg)
    {
        int layer = (int?)msg["layer"] ?? -1, column = (int?)msg["column"] ?? -1;
        switch (type)
        {
            case "clipCopy":
            {
                if (!ClipCopy.IsCell(_comp, layer, column) || _comp.Layers[layer].Clips[column] is not { } clip) return;
                _clipClipboard = ClipCopy.Copy(clip);
                SendClipClipboard();
                Send(new { type = "notice", message = $"Copiado: {clip.Name}" });
                break;
            }
            case "clipClipboardGet":
                SendClipClipboard();
                break;
            case "clipPaste":
                if (_clipClipboard is null) { Send(new { type = "notice", message = "Nada copiado ainda (botão direito num clip → Copiar)" }); return; }
                PlaceCopy(_clipClipboard, layer, column);
                break;
            case "clipDuplicate":
            {
                // Ctrl+arrastar (fromLayer/fromColumn → layer/column) ou "Duplicar ao lado" (sem destino: próxima célula vazia)
                int fl = (int?)msg["fromLayer"] ?? layer, fc = (int?)msg["fromColumn"] ?? column;
                if (!ClipCopy.IsCell(_comp, fl, fc) || _comp.Layers[fl].Clips[fc] is not { } src) return;
                if (msg["fromLayer"] is null)
                {
                    (layer, column) = (fl, ClipCopy.NextEmpty(_comp, fl, fc));
                    if (column < 0) { Send(new { type = "notice", message = "Não há célula vazia à direita nesta layer (adicione uma coluna com +)" }); return; }
                }
                if (fl == layer && fc == column) return;
                PlaceCopy(src, layer, column);
                break;
            }
        }
    }

    void SendClipClipboard() => Send(new { type = "clipClipboard", name = _clipClipboard?.Name, kind = _clipClipboard?.Kind.ToString().ToLowerInvariant() });

    /// <summary>Põe a cópia na célula. Se havia outro clip lá, Ctrl+Z traz ele de volta.</summary>
    void PlaceCopy(Clip source, int layer, int column)
    {
        if (!ClipCopy.IsCell(_comp, layer, column)) return;
        var previous = ClipCopy.Paste(_comp, source, layer, column);
        var placed = _comp.Layers[layer].Clips[column]!;
        if (previous != null)
        {
            var deckId = _comp.Current.Id;
            PushUndo($"Colar por cima de \"{previous.Name}\"", () =>
            {
                _comp.StoreDeck();
                var deck = _comp.Decks.FirstOrDefault(d => d.Id == deckId) ?? throw new InvalidOperationException("a aba não existe mais");
                if (layer >= deck.Clips.Count || column >= deck.Clips[layer].Length) throw new InvalidOperationException("a grade mudou de tamanho");
                if (!ReferenceEquals(deck.Clips[layer][column], placed)) throw new InvalidOperationException("a célula já mudou de novo");
                deck.Clips[layer][column] = previous;
                _comp.LoadDeck(_comp.CurrentDeck);
                CompositionChanged();
            });
        }
        // colou por cima do clip que está no ar: entra o novo (como ao trocar o clip pelo menu)
        if (_comp.ActiveHere(_comp.Layers[layer]) == column) Retrigger(layer, column);
        CompositionChanged();
    }
}
