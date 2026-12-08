using System.Text.Json.Nodes;
using VJApp.Model;

namespace VJApp;

/// <summary>
/// "Criar QR code…" no botão direito da célula: a interface desenha o QR (Pix, link, Wi-Fi, WhatsApp, texto) e
/// manda o PNG; ele vira uma imagem na célula, com os dados guardados no clip para editar depois.
/// </summary>
sealed partial class MainForm
{
    void SetQrCode(int layer, int column, JsonNode msg)
    {
        if (!ClipCopy.IsCell(_comp, layer, column)) return;
        if (QrImage.Decode((string?)msg["png"]) is not { } png)
        {
            Send(new { type = "error", message = "Não consegui criar a imagem do QR code." });
            return;
        }
        string name = ((string?)msg["name"])?.Trim() is { Length: > 0 } n ? n : "QR code";
        string path;
        try { path = QrImage.Save(png, name); }
        catch (Exception ex)
        {
            Send(new { type = "error", message = $"Não consegui gravar o QR code: {ex.Message}" });
            return;
        }
        var (w, h) = QrImage.Size(png);
        // editando um QR que já estava aqui: mantém tamanho/posição na tela, efeitos e o lugar no carrossel
        var old = _comp.Layers[layer].Clips[column];
        bool editing = old?.Qr != null;
        _comp.Layers[layer].Clips[column] = new Clip
        {
            Kind = ClipKind.Video,
            Path = path,
            Name = name,
            Qr = (msg["qr"] as JsonObject)?.DeepClone() as JsonObject,
            Props = editing ? old!.Props : null,
            Id = editing ? old!.Id : null,
            SourceWidth = w > 0 ? w : null,
            SourceHeight = h > 0 ? h : null,
        };
        if (_comp.ActiveHere(_comp.Layers[layer]) == column) Retrigger(layer, column);
        CompositionChanged();
        Send(new { type = "notice", message = editing ? $"QR code atualizado: {name}" : $"QR code criado: {name}" });
    }
}
