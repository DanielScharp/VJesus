using System.Net;
using System.Net.Sockets;
using VJApp.Engine;

namespace VJApp.EngineTests;

/// <summary>
/// Vídeo que muda de tamanho no meio (640×480 → 320×240), como um celular que gira ou um iPhone que troca a
/// resolução da câmera. Antes o conversor de cor lia fora da memória do quadro e derrubava o VJesus inteiro.
/// </summary>
public class NetCameraPlayerTests
{
    static string Sample => Path.Combine(AppContext.BaseDirectory, "troca-tamanho.h264");

    [Fact]
    public void ArquivoQueMudaDeTamanhoNaoDerrubaOPrograma()
    {
        // MPEG-TS (com tempos de quadro, como uma transmissão): 15 quadros 640×480 e depois 15 em 320×240
        using var player = new VideoPlayer(Path.Combine(AppContext.BaseDirectory, "troca-tamanho.ts"));
        Assert.Equal(640, player.Width);
        int frames = 0;
        VideoFrame? shown = null;
        var until = DateTime.UtcNow.AddSeconds(4); // passa pela troca e dá a volta no loop
        while (DateTime.UtcNow < until)
        {
            if (player.TakeFrame(shown) is { } f) { shown = f; frames++; }
            Thread.Sleep(10);
        }
        Assert.True(frames > 20, $"só {frames} quadros (a troca de tamanho é no 16º)");
    }

    [Fact]
    public void CameraDaRedeQueMudaDeTamanhoPedeParaReabrir()
    {
        // servidor mínimo que entrega o arquivo como o VJesus entrega a câmera do celular
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var data = File.ReadAllBytes(Sample);
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            var buf = new byte[4096];
            _ = await stream.ReadAsync(buf); // o pedido HTTP (só precisa chegar)
            await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nConnection: close\r\n\r\n"u8.ToArray());
            // devagar, como ao vivo, e segura a conexão aberta depois (só o tamanho novo deve encerrar)
            for (int i = 0; i < data.Length; i += 2048)
            {
                await stream.WriteAsync(data.AsMemory(i, Math.Min(2048, data.Length - i)));
                await Task.Delay(20);
            }
            await Task.Delay(8000);
        });
        try
        {
            using var player = new VideoPlayer($"http://127.0.0.1:{port}/video/Teste.h264", liveDevice: true);
            Assert.True(player.IsNetwork);
            Assert.Equal(640, player.Width);
            var until = DateTime.UtcNow.AddSeconds(8);
            VideoFrame? shown = null;
            while (!player.Ended && DateTime.UtcNow < until)
            {
                if (player.TakeFrame(shown) is { } f) shown = f;
                Thread.Sleep(10);
            }
            Assert.True(player.Ended, "a troca de tamanho deveria pedir para reabrir a câmera");
        }
        finally { listener.Stop(); }
    }
}
