using System.Collections.Concurrent;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace VJApp;

/// <summary>
/// Envios por link (Conexões → OBS (Spout, NDI, link)): o OBS abre http://IP:8080/saida/ID como fonte "Navegador".
/// O motor só monta e lê a imagem enquanto alguém está com o link aberto; aqui ela vira JPEG fora da thread
/// de render. Com fundo transparente o JPEG leva a cor em cima e o alfa (em cinza) embaixo, e a página junta os dois.
/// </summary>
sealed partial class MainForm
{
    /// <summary>Codificação de um link: um quadro por vez (os que chegam enquanto codifica são pulados).</summary>
    sealed class LinkEncoder
    {
        public int Busy;
        public byte[] Pixels = [];
        public int Width, Height, Pitch;
        public bool Alpha;
        public ulong LastSample;
        public int SameCount;
    }

    readonly ConcurrentDictionary<string, LinkEncoder> _linkEncoders = new();

    /// <summary>Liga o motor ao servidor web (também quando o motor é recriado).</summary>
    void HookLinks(Engine.Renderer r)
    {
        r.LinkWanted = id => _remote?.LinkWatched(id) == true
            && (!_linkEncoders.TryGetValue(id, out var e) || Volatile.Read(ref e.Busy) == 0);
        r.LinkFrame += OnLinkFrame;
    }

    /// <summary>Avisa o servidor web de quais links existem (chamado quando a lista de envios muda).</summary>
    void UpdateLinks()
    {
        var links = _sends.Where(s => s.Enabled && s.Protocol == Model.StreamSend.Link).Select(s => (s.Id, s.Name)).ToList();
        _remote?.SetLinks(links);
        foreach (var id in _linkEncoders.Keys)
            if (!links.Any(l => l.Id == id)) _linkEncoders.TryRemove(id, out _);
    }

    /// <summary>Thread de render: só copia os pixels e manda codificar em outra thread.</summary>
    void OnLinkFrame(string id, IntPtr bgra, int width, int height, int pitch, bool alpha)
    {
        var enc = _linkEncoders.GetOrAdd(id, _ => new LinkEncoder());
        if (Interlocked.Exchange(ref enc.Busy, 1) == 1) return;
        int size = pitch * height;
        if (enc.Pixels.Length != size) enc.Pixels = new byte[size];
        Marshal.Copy(bgra, enc.Pixels, 0, size);
        (enc.Width, enc.Height, enc.Pitch, enc.Alpha) = (width, height, pitch, alpha);
        Task.Run(() => EncodeLink(id, enc));
    }

    void EncodeLink(string id, LinkEncoder enc)
    {
        try
        {
            if (_remote is not { } remote) return;
            int w = enc.Width, h = enc.Height, pitch = enc.Pitch;
            var px = enc.Pixels;
            // imagem parada (letra no ar, fundo fixo): não codifica de novo; a cada ~2 s manda mesmo assim
            ulong sample = SampleFrame(px, w, h, pitch) ^ (enc.Alpha ? 1UL : 0UL);
            if (sample == enc.LastSample && ++enc.SameCount % 50 != 0) return;
            if (sample != enc.LastSample) enc.SameCount = 0;
            enc.LastSample = sample;

            using var bmp = new Bitmap(w, enc.Alpha ? h * 2 : h, PixelFormat.Format32bppRgb);
            var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
            try
            {
                for (int y = 0; y < h; y++)
                    Marshal.Copy(px, y * pitch, data.Scan0 + y * data.Stride, w * 4);
                if (enc.Alpha)
                {
                    // metade de baixo: o alfa de cada ponto como cinza
                    var row = new byte[w * 4];
                    for (int y = 0; y < h; y++)
                    {
                        int src = y * pitch;
                        for (int x = 0; x < w; x++)
                        {
                            byte a = px[src + x * 4 + 3];
                            int d = x * 4;
                            row[d] = row[d + 1] = row[d + 2] = a;
                            row[d + 3] = 255;
                        }
                        Marshal.Copy(row, 0, data.Scan0 + (h + y) * data.Stride, row.Length);
                    }
                }
            }
            finally { bmp.UnlockBits(data); }

            using var ms = new MemoryStream();
            using var ps = new EncoderParameters(1);
            ps.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 85L);
            bmp.Save(ms, JpegCodec, ps);
            remote.PublishLink(id, ms.ToArray(), enc.Alpha);
        }
        catch (Exception ex) { Program.LogError("link para o OBS", ex); }
        finally { Interlocked.Exchange(ref enc.Busy, 0); }
    }

    static readonly ImageCodecInfo JpegCodec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
}
