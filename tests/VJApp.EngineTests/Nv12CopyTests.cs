using VJApp.Engine;

namespace VJApp.EngineTests;

/// <summary>
/// Vídeo que já chega em NV12, do mesmo tamanho (como a Câmera Virtual do OBS). A cópia do swscale pulava o plano
/// de cor e a imagem ficava toda verde (U e V zerados).
/// </summary>
public class Nv12CopyTests
{
    [Fact]
    public void Nv12DoMesmoTamanhoMantemACor()
    {
        // 64×48 vermelho, rawvideo NV12: Y = 81, U = 90, V = 240
        using var player = new VideoPlayer(Path.Combine(AppContext.BaseDirectory, "nv12-vermelho.avi"));
        Assert.True(player.IsNv12);
        VideoFrame? frame = null;
        var until = DateTime.UtcNow.AddSeconds(4);
        while (frame == null && DateTime.UtcNow < until)
        {
            frame = player.TakeFrame(null);
            Thread.Sleep(10);
        }
        Assert.NotNull(frame);
        int uv = player.Width * player.Height;
        Assert.InRange(frame.Pixels[0], 76, 86);
        Assert.InRange(frame.Pixels[uv], 85, 95);      // U
        Assert.InRange(frame.Pixels[uv + 1], 235, 245); // V
        Assert.InRange(frame.Pixels[frame.Bytes - 1], 235, 245); // última linha de cor também (antes da folga)
    }
}
