using Vortice.DXGI;

namespace VJApp.Engine;

/// <summary>
/// Imagens paradas (png, jpg...) usadas há pouco, já decodificadas. Disparar de novo uma imagem que saiu do ar
/// há pouco não abre nem descompacta o arquivo outra vez: o player usa o mesmo quadro (só leitura). Isso deixa a
/// troca rápida de imagens leve (sem alocar quadros grandes a cada troca, o que também fazia a memória subir e
/// descer o tempo todo). Guarda até <see cref="MaxBytes"/>; as usadas há mais tempo saem primeiro.
/// O arquivo alterado no disco (mesmo nome, outra data ou tamanho) é lido de novo.
/// </summary>
static class StillCache
{
    /// <summary>~8 imagens Full HD. Uma imagem maior que isso sozinha não entra.</summary>
    public const long MaxBytes = 64L * 1024 * 1024;

    public sealed record Entry(VideoFrame Frame, string CodecName, int SourceWidth, int SourceHeight, int Width, int Height,
        HapColor Color, Format TextureFormat);

    sealed record Item(Entry Entry, DateTime Modified, long Length);

    static readonly object Lock = new();
    /// <summary>Do mais antigo (primeiro) para o mais recente (último).</summary>
    static readonly LinkedList<(string Path, Item Item)> Items = new();
    static long _bytes;

    public static Entry? TryGet(string path)
    {
        if (!Stamp(path, out var modified, out var length)) return null;
        lock (Lock)
        {
            for (var n = Items.Last; n != null; n = n.Previous)
            {
                if (!string.Equals(n.Value.Path, path, StringComparison.OrdinalIgnoreCase)) continue;
                if (n.Value.Item.Modified != modified || n.Value.Item.Length != length) { Remove(n); return null; }
                Items.Remove(n);
                Items.AddLast(n); // usada agora: vai para o fim (sai por último)
                return n.Value.Item.Entry;
            }
            return null;
        }
    }

    public static void Add(string path, Entry entry)
    {
        long size = entry.Frame.Pixels.Length;
        if (size > MaxBytes || !Stamp(path, out var modified, out var length)) return;
        lock (Lock)
        {
            for (var n = Items.First; n != null; n = n.Next)
                if (string.Equals(n.Value.Path, path, StringComparison.OrdinalIgnoreCase)) { Remove(n); break; }
            Items.AddLast((path, new Item(entry, modified, length)));
            _bytes += size;
            while (_bytes > MaxBytes && Items.First is { } old) Remove(old);
        }
    }

    static void Remove(LinkedListNode<(string Path, Item Item)> n)
    {
        _bytes -= n.Value.Item.Entry.Frame.Pixels.Length;
        Items.Remove(n);
    }

    static bool Stamp(string path, out DateTime modified, out long length)
    {
        try
        {
            var info = new FileInfo(path);
            modified = info.LastWriteTimeUtc;
            length = info.Exists ? info.Length : -1;
            return info.Exists;
        }
        catch
        {
            modified = default;
            length = -1;
            return false;
        }
    }
}
