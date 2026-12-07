using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http;
using VJApp.Model;

namespace VJApp.Control;

/// <summary>
/// Celulares mandando a câmera para o VJesus pela página /camera (navegador, sem instalar app).
/// <para>
/// O celular codifica a imagem em H.264 (WebCodecs, na placa de vídeo do celular) ou, em navegadores antigos, em JPEG,
/// e manda por WebSocket. Cada pedaço chega com um byte na frente: 1 = quadro-chave (dá para começar a decodificar
/// dali), 0 = quadro que depende dos anteriores. O VJesus abre a câmera como um endereço local
/// (http://127.0.0.1:porta/video/Nome.h264) no mesmo FFmpeg das outras câmeras; cada leitor começa num quadro-chave.
/// </para>
/// </summary>
sealed class PhoneCameras
{
    /// <summary>Chave dos links da câmera (sem ela ninguém da rede ou da internet manda imagem para o telão).</summary>
    public string Token { get; set; } = "";

    public bool TokenOk(string? key) =>
        !string.IsNullOrEmpty(Token) && key != null
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(Token));

    /// <summary>Celular entrou, saiu, mudou de resolução ou alguém começou/parou de usar a câmera dele.</summary>
    public event Action? Changed;

    sealed class Reader
    {
        // ~2 s de vídeo: se o VJesus atrasar mais que isso (PC muito ocupado), descarta e recomeça no próximo quadro-chave
        public readonly Channel<byte[]> Queue = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(60)
            { SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.DropWrite });
        public volatile bool WaitKey = true;
    }

    sealed class Feed(string name, WebSocket ws)
    {
        public readonly string Name = name;
        public readonly WebSocket Socket = ws;
        public readonly SemaphoreSlim SendGate = new(1, 1);
        public readonly List<Reader> Readers = [];
        public string Format = "h264";
        public int Width, Height;
        public bool Started;
        public long Bytes;
        public string? Device;
    }

    readonly ConcurrentDictionary<string, Feed> _feeds = new(StringComparer.OrdinalIgnoreCase);

    public record PhoneInfo(string Name, string Format, int Width, int Height, int Viewers, string? Device);

    public List<PhoneInfo> List()
    {
        var list = new List<PhoneInfo>();
        foreach (var f in _feeds.Values)
        {
            if (!f.Started) continue;
            int viewers;
            lock (f.Readers) viewers = f.Readers.Count;
            list.Add(new PhoneInfo(f.Name, f.Format, f.Width, f.Height, viewers, f.Device));
        }
        return [.. list.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Formato do celular conectado com esse nome (h264 ou mjpeg), ou null se ele não estiver conectado.</summary>
    public string? FormatOf(string name) => _feeds.TryGetValue(name, out var f) && f.Started ? f.Format : null;

    /// <summary>WebSocket do celular (/camera/ws).</summary>
    public async Task HandlePhone(HttpContext ctx)
    {
        if (!ctx.WebSockets.IsWebSocketRequest || !TokenOk(ctx.Request.Query["k"])) { ctx.Response.StatusCode = 403; return; }
        using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
        Feed? feed = null;
        var buffer = new byte[64 * 1024];
        var message = new MemoryStream();
        try
        {
            while (ws.State == WebSocketState.Open)
            {
                var r = await ws.ReceiveAsync(buffer, ctx.RequestAborted);
                if (r.MessageType == WebSocketMessageType.Close) break;
                if (message.Length + r.Count > 8 * 1024 * 1024) break; // um quadro não passa disso: alguém mandando lixo
                message.Write(buffer, 0, r.Count);
                if (!r.EndOfMessage) continue;
                var data = message.ToArray();
                message.SetLength(0);

                if (r.MessageType == WebSocketMessageType.Text)
                {
                    feed = OnHello(ws, feed, Encoding.UTF8.GetString(data));
                    continue;
                }
                if (feed is not { Started: true } || data.Length < 2) continue;
                Distribute(feed, data[0] == 1, data);
            }
        }
        catch { /* celular saiu do Wi-Fi, bloqueou a tela, fechou a página */ }
        finally
        {
            if (feed != null) Remove(feed);
            try { if (ws.State is WebSocketState.Open or WebSocketState.CloseReceived) await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None); }
            catch { }
        }
    }

    Feed? OnHello(WebSocket ws, Feed? feed, string json)
    {
        JsonElement hello;
        try { hello = JsonDocument.Parse(json).RootElement; } catch { return feed; }
        if (!hello.TryGetProperty("type", out var t) || t.GetString() != "hello") return feed;
        string name = NetCamera.CleanPhoneName(hello.TryGetProperty("name", out var n) ? n.GetString() : null);
        string format = hello.TryGetProperty("format", out var fm) && fm.GetString() == "mjpeg" ? "mjpeg" : "h264";
        int w = hello.TryGetProperty("width", out var wv) && wv.TryGetInt32(out var wi) ? wi : 0;
        int h = hello.TryGetProperty("height", out var hv) && hv.TryGetInt32(out var hi) ? hi : 0;
        string? device = hello.TryGetProperty("device", out var dv) ? dv.GetString() : null;
        if (device is { Length: > 60 }) device = device[..60];

        // repetiu o mesmo (renomeou só a câmera do aparelho, trocou a qualidade): segue sem reabrir nada
        if (feed != null && feed.Name == name && feed.Format == format && feed.Width == w && feed.Height == h)
        {
            feed.Device = device;
            return feed;
        }
        // o mesmo celular mandando de novo (girou a tela, trocou de câmera) ou outro com o mesmo nome:
        // o novo assume, e quem estava lendo reabre (a resolução pode ter mudado)
        if (feed != null) Remove(feed, notify: false);
        var fresh = new Feed(name, ws) { Format = format, Width = w, Height = h, Started = true, Device = device };
        if (_feeds.TryGetValue(name, out var old) && old != fresh) Remove(old, notify: false);
        _feeds[name] = fresh;
        _ = SendTo(fresh, new { type = "ok", name, viewers = 0 });
        Changed?.Invoke();
        return fresh;
    }

    void Distribute(Feed feed, bool key, byte[] data)
    {
        feed.Bytes += data.Length;
        bool needKey = false;
        lock (feed.Readers)
        {
            foreach (var reader in feed.Readers)
            {
                if (reader.WaitKey && !key) { needKey = true; continue; }
                reader.WaitKey = false;
                if (!reader.Queue.Writer.TryWrite(data))
                {
                    // o VJesus não está dando conta: joga fora e espera o próximo quadro-chave
                    reader.WaitKey = true;
                    needKey = true;
                }
            }
        }
        if (needKey && feed.Format == "h264") RequestKey(feed);
    }

    long _lastKeyAsk;

    void RequestKey(Feed feed)
    {
        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastKeyAsk) < 500) return;
        Interlocked.Exchange(ref _lastKeyAsk, now);
        _ = SendTo(feed, new { type = "key" });
    }

    void Remove(Feed feed, bool notify = true)
    {
        _feeds.TryRemove(new KeyValuePair<string, Feed>(feed.Name, feed));
        lock (feed.Readers)
        {
            foreach (var r in feed.Readers) r.Queue.Writer.TryComplete();
            feed.Readers.Clear();
        }
        if (notify) Changed?.Invoke();
    }

    static async Task SendTo(Feed feed, object message)
    {
        await feed.SendGate.WaitAsync();
        try
        {
            if (feed.Socket.State == WebSocketState.Open)
                await feed.Socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message), WebSocketMessageType.Text, true, CancellationToken.None);
        }
        catch { }
        finally { feed.SendGate.Release(); }
    }

    void SendViewers(Feed feed)
    {
        int n;
        lock (feed.Readers) n = feed.Readers.Count;
        _ = SendTo(feed, new { type = "viewers", count = n });
        Changed?.Invoke();
    }

    /// <summary>O FFmpeg do VJesus lendo a câmera de um celular (/video/Nome.h264).</summary>
    public async Task HandleReader(HttpContext ctx, string file)
    {
        string name = Path.GetFileNameWithoutExtension(file);
        if (!_feeds.TryGetValue(name, out var feed) || !feed.Started) { ctx.Response.StatusCode = 404; return; }
        var reader = new Reader();
        lock (feed.Readers) feed.Readers.Add(reader);
        SendViewers(feed);
        if (feed.Format == "h264") _ = SendTo(feed, new { type = "key" });
        try
        {
            ctx.Response.ContentType = "application/octet-stream";
            ctx.Response.Headers.CacheControl = "no-cache, no-store";
            await ctx.Response.StartAsync(ctx.RequestAborted);
            await foreach (var chunk in reader.Queue.Reader.ReadAllAsync(ctx.RequestAborted))
            {
                await ctx.Response.Body.WriteAsync(chunk.AsMemory(1), ctx.RequestAborted);
                await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
            }
        }
        catch { /* a câmera foi fechada no VJesus */ }
        finally
        {
            bool removed;
            lock (feed.Readers) removed = feed.Readers.Remove(reader);
            if (removed) SendViewers(feed);
        }
    }
}
