using System.Drawing;
using System.Drawing.Imaging;
using VJApp.Engine;

namespace VJApp.EngineTests;

/// <summary>
/// Imagens paradas: um quadro só, leitura que termina depois de entregar a imagem e cache das usadas há pouco
/// (disparar de novo não abre o arquivo outra vez). Tamanho ímpar de propósito (é onde conversões costumam errar).
/// </summary>
public class StillImageTests
{
    static string MakePng(Color color, int w = 101, int h = 57)
    {
        string path = Path.Combine(Path.GetTempPath(), $"vjesus-still-{Guid.NewGuid():N}.png");
        using var bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(bmp)) g.Clear(color);
        bmp.Save(path, ImageFormat.Png);
        return path;
    }

    static VideoFrame WaitFrame(VideoPlayer player)
    {
        VideoFrame? frame = null;
        var until = DateTime.UtcNow.AddSeconds(4);
        while (frame == null && DateTime.UtcNow < until)
        {
            frame = player.TakeFrame(null);
            if (frame == null) Thread.Sleep(10);
        }
        Assert.NotNull(frame);
        return frame;
    }

    [Fact]
    public void ImagemDisparadaDeNovoVemDoCache()
    {
        string path = MakePng(Color.Red);
        try
        {
            VideoFrame first;
            using (var a = new VideoPlayer(path))
            {
                Assert.True(a.IsStill);
                first = WaitFrame(a);
                Assert.Equal(0, first.CheckGuard()); // a conversão não passou do fim do quadro
                // BGRA: vermelho
                Assert.InRange(first.Pixels[2], 250, 255);
                Assert.InRange(first.Pixels[first.Bytes - 4], 0, 5);
                Thread.Sleep(300); // a leitura termina e guarda no cache
            }
            using (var b = new VideoPlayer(path))
            {
                Assert.Same(first, b.TakeFrame(null)); // na hora, sem abrir o arquivo
                Assert.Equal(101, b.Width);
                Assert.Equal(57, b.Height);
                b.Seek(0); // imagem parada: não tira o quadro da fila
            }
            using (var c = new VideoPlayer(path))
            {
                c.Seek(0);
                Assert.Same(first, c.TakeFrame(null));
            }

            // arquivo trocado no disco (mesmo nome): lê de novo
            Thread.Sleep(50);
            using (var bmp = new Bitmap(101, 57, PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(bmp)) g.Clear(Color.Blue);
                bmp.Save(path, ImageFormat.Png);
            }
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
            using var d = new VideoPlayer(path);
            var blue = WaitFrame(d);
            Assert.NotSame(first, blue);
            Assert.InRange(blue.Pixels[0], 250, 255); // B
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void TrocaRapidaDeImagensNaoDerruba()
    {
        string[] paths = [MakePng(Color.Red, 333, 211), MakePng(Color.Green, 1001, 563), MakePng(Color.White, 1919, 1079)];
        try
        {
            for (int i = 0; i < 60; i++)
            {
                var p = new VideoPlayer(paths[i % paths.Length]);
                var f = WaitFrame(p);
                Assert.Equal(0, f.CheckGuard());
                Task.Run(p.Dispose); // como o motor faz ao trocar o clip da layer
            }
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        finally { foreach (var p in paths) File.Delete(p); }
    }
}
