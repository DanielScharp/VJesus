using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace VJApp.Control;

/// <summary>
/// Controle remoto pelo celular/tablet: servidor web na rede local (porta 8080) com uma página
/// (Remote/index.html) que conversa com o app por WebSocket em /ws.
/// </summary>
sealed class RemoteServer : IAsyncDisposable
{
    readonly WebApplication _app;
    readonly ConcurrentDictionary<WebSocket, SemaphoreSlim> _clients = new();
    readonly Action<string> _onMessage;
    readonly Func<string> _snapshot;

    public int Port { get; }
    public string Url => $"http://{LocalIp()}:{Port}/";

    RemoteServer(WebApplication app, int port, Action<string> onMessage, Func<string> snapshot)
    {
        _app = app;
        Port = port;
        _onMessage = onMessage;
        _snapshot = snapshot;
    }

    /// <param name="onMessage">JSON recebido de um controle remoto.</param>
    /// <param name="snapshot">JSON com o estado atual, mandado quando um remoto conecta.</param>
    public static async Task<RemoteServer> StartAsync(int port, Action<string> onMessage, Func<string> snapshot)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls($"http://0.0.0.0:{port}");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        var server = new RemoteServer(app, port, onMessage, snapshot);

        string Page(string name) => Path.Combine(AppContext.BaseDirectory, "Remote", name);
        app.UseWebSockets();
        app.MapGet("/", () => Results.File(Page("index.html"), "text/html; charset=utf-8"));
        app.Map("/ws", server.HandleSocket);
        // outros computadores da rede: o telão ao vivo, o roteiro e a letra (para o OBS)
        app.MapGet("/telao", () => Results.File(Page("telao.html"), "text/html; charset=utf-8"));
        app.MapGet("/roteiro", () => Results.File(Page("roteiro.html"), "text/html; charset=utf-8"));
        app.MapGet("/letra", () => Results.File(Page("letra.html"), "text/html; charset=utf-8"));
        app.MapGet("/telao.mjpg", server.HandleStream);
        // envios por link (Conexões → OBS): página que o OBS abre como fonte "Navegador"
        app.MapGet("/saida/{id}", () => Results.File(Page("saida.html"), "text/html; charset=utf-8"));
        app.Map("/saida/{id}/ws", (HttpContext ctx, string id) => server.HandleLink(ctx, id));
        app.MapGet("/eventos", server.HandleEvents);
        // câmera do celular: o navegador só libera a câmera em página segura, então manda para o HTTPS dela
        app.MapGet("/camera", (HttpContext ctx) =>
            Results.Redirect($"https://{ctx.Request.Host.Host}:{PhoneCameraServer.HttpsPort}/camera{ctx.Request.QueryString}"));
        await app.StartAsync();
        return server;
    }

    async Task HandleSocket(HttpContext ctx)
    {
        if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
        using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
        var gate = new SemaphoreSlim(1, 1);
        _clients[ws] = gate;
        await SendTo(ws, gate, _snapshot());

        var buffer = new byte[16 * 1024];
        try
        {
            while (ws.State == WebSocketState.Open)
            {
                var r = await ws.ReceiveAsync(buffer, ctx.RequestAborted);
                if (r.MessageType == WebSocketMessageType.Close) break;
                if (r.EndOfMessage) _onMessage(Encoding.UTF8.GetString(buffer, 0, r.Count));
            }
        }
        catch { /* celular desconectou */ }
        finally
        {
            _clients.TryRemove(ws, out _);
        }
    }

    /// <summary>Manda o JSON para todos os remotos conectados.</summary>
    public void Broadcast(string json)
    {
        foreach (var (ws, gate) in _clients) _ = SendTo(ws, gate, json);
    }

    static async Task SendTo(WebSocket ws, SemaphoreSlim gate, string json)
    {
        await gate.WaitAsync();
        try
        {
            if (ws.State == WebSocketState.Open)
                await ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None);
        }
        catch { }
        finally { gate.Release(); }
    }

    // ---------------- telão ao vivo (MJPEG: funciona em qualquer navegador e no OBS) ----------------

    byte[]? _frame;
    int _frameVersion, _viewers;

    /// <summary>Alguém está vendo o telão pela rede (só então o app gera as imagens para isso).</summary>
    public bool WantsFrames => Volatile.Read(ref _viewers) > 0;

    public void PublishFrame(byte[] jpeg)
    {
        Volatile.Write(ref _frame, jpeg);
        Interlocked.Increment(ref _frameVersion);
    }

    /// <summary>Quantos computadores podem assistir ao telão ao mesmo tempo (cada um custa um JPEG por quadro na rede).</summary>
    const int MaxViewers = 4;

    async Task HandleStream(HttpContext ctx)
    {
        if (Interlocked.Increment(ref _viewers) > MaxViewers)
        {
            Interlocked.Decrement(ref _viewers);
            ctx.Response.StatusCode = 503;
            await ctx.Response.WriteAsync($"O telão já está aberto em {MaxViewers} computadores. Feche uma das janelas e tente de novo.");
            return;
        }
        const string boundary = "quadro";
        ctx.Response.ContentType = $"multipart/x-mixed-replace; boundary={boundary}";
        ctx.Response.Headers.CacheControl = "no-cache, no-store";
        int sent = -1;
        try
        {
            while (!ctx.RequestAborted.IsCancellationRequested)
            {
                int v = Volatile.Read(ref _frameVersion);
                if (v != sent && Volatile.Read(ref _frame) is { } jpeg)
                {
                    sent = v;
                    var head = Encoding.ASCII.GetBytes($"--{boundary}\r\nContent-Type: image/jpeg\r\nContent-Length: {jpeg.Length}\r\n\r\n");
                    await ctx.Response.Body.WriteAsync(head, ctx.RequestAborted);
                    await ctx.Response.Body.WriteAsync(jpeg, ctx.RequestAborted);
                    await ctx.Response.Body.WriteAsync("\r\n"u8.ToArray(), ctx.RequestAborted);
                    await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
                }
                await Task.Delay(40, ctx.RequestAborted);
            }
        }
        catch { /* o outro computador fechou a página */ }
        finally { Interlocked.Decrement(ref _viewers); }
    }

    // ---------------- envios por link (imagem para a fonte "Navegador" do OBS) ----------------

    /// <summary>Um envio por link: último quadro (1 byte de formato + JPEG) e quantos estão com ele aberto.</summary>
    sealed class LinkFeed
    {
        public string Name = "";
        public byte[]? Frame;
        public int Version, Viewers;
    }

    readonly ConcurrentDictionary<string, LinkFeed> _links = new();

    /// <summary>Endereço de um envio por link (o OBS no mesmo PC ou em outro da rede abre este).</summary>
    public string LinkUrl(string id) => $"{Url}saida/{id}";

    /// <summary>Envios por link que existem agora (id e nome). Quem estava com um link removido é desconectado.</summary>
    public void SetLinks(IEnumerable<(string Id, string Name)> links)
    {
        var keep = new HashSet<string>();
        foreach (var (id, name) in links)
        {
            keep.Add(id);
            _links.GetOrAdd(id, _ => new LinkFeed()).Name = name;
        }
        foreach (var id in _links.Keys)
            if (!keep.Contains(id)) _links.TryRemove(id, out _);
    }

    /// <summary>Alguém está com este link aberto (só então o app monta e codifica a imagem).</summary>
    public bool LinkWatched(string id) => _links.TryGetValue(id, out var f) && Volatile.Read(ref f.Viewers) > 0;

    /// <summary>Novo quadro do link: <paramref name="alpha"/> = a imagem tem a cor em cima e o alfa (cinza) embaixo.</summary>
    public void PublishLink(string id, byte[] jpeg, bool alpha)
    {
        if (!_links.TryGetValue(id, out var f)) return;
        var msg = new byte[jpeg.Length + 1];
        msg[0] = alpha ? (byte)1 : (byte)0;
        Buffer.BlockCopy(jpeg, 0, msg, 1, jpeg.Length);
        Volatile.Write(ref f.Frame, msg);
        Interlocked.Increment(ref f.Version);
    }

    async Task HandleLink(HttpContext ctx, string id)
    {
        if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
        using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
        if (!_links.TryGetValue(id, out var feed))
        {
            await ws.SendAsync("{\"erro\":\"Este link não existe mais no VJesus. Copie o link de novo em Conexões → OBS (Spout, NDI, link).\"}"u8.ToArray(),
                WebSocketMessageType.Text, true, CancellationToken.None);
            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
            return;
        }
        if (Interlocked.Increment(ref feed.Viewers) > MaxViewers)
        {
            Interlocked.Decrement(ref feed.Viewers);
            await ws.SendAsync(Encoding.UTF8.GetBytes($"{{\"erro\":\"Este link já está aberto em {MaxViewers} lugares. Feche um e tente de novo.\"}}"),
                WebSocketMessageType.Text, true, CancellationToken.None);
            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
            return;
        }

        // a página não manda nada: lê só para saber quando ela fecha
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
        _ = Task.Run(async () =>
        {
            var buf = new byte[256];
            try { while (ws.State == WebSocketState.Open && (await ws.ReceiveAsync(buf, cts.Token)).MessageType != WebSocketMessageType.Close) { } }
            catch { }
            finally { try { cts.Cancel(); } catch (ObjectDisposedException) { } }
        });

        int sent = -1;
        try
        {
            await ws.SendAsync(Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(new { nome = feed.Name })),
                WebSocketMessageType.Text, true, cts.Token);
            while (!cts.IsCancellationRequested && ws.State == WebSocketState.Open && _links.ContainsKey(id))
            {
                int v = Volatile.Read(ref feed.Version);
                if (v != sent && Volatile.Read(ref feed.Frame) is { } frame)
                {
                    sent = v;
                    await ws.SendAsync(frame, WebSocketMessageType.Binary, true, cts.Token);
                }
                await Task.Delay(15, cts.Token);
            }
        }
        catch { /* o OBS fechou a fonte ou a rede caiu */ }
        finally
        {
            Interlocked.Decrement(ref feed.Viewers);
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
        }
    }

    // ---------------- estado ao vivo (roteiro e letra), por Server-Sent Events ----------------

    string _live = "{}";
    readonly ConcurrentDictionary<HttpResponse, SemaphoreSlim> _listeners = new();

    /// <summary>Alguém está com o roteiro ou a letra aberta pela rede.</summary>
    public bool HasListeners => !_listeners.IsEmpty;

    public void PublishLive(string json)
    {
        if (json == _live) return;
        _live = json;
        foreach (var (res, gate) in _listeners) _ = WriteEvent(res, gate, json);
    }

    static async Task WriteEvent(HttpResponse res, SemaphoreSlim gate, string json)
    {
        await gate.WaitAsync();
        try
        {
            await res.WriteAsync($"data: {json}\n\n");
            await res.Body.FlushAsync();
        }
        catch { }
        finally { gate.Release(); }
    }

    async Task HandleEvents(HttpContext ctx)
    {
        ctx.Response.ContentType = "text/event-stream; charset=utf-8";
        ctx.Response.Headers.CacheControl = "no-cache";
        var gate = new SemaphoreSlim(1, 1);
        _listeners[ctx.Response] = gate;
        try
        {
            await WriteEvent(ctx.Response, gate, _live);
            // mantém a conexão viva (alguns roteadores derrubam conexões paradas)
            while (!ctx.RequestAborted.IsCancellationRequested)
            {
                await Task.Delay(15000, ctx.RequestAborted);
                await gate.WaitAsync();
                try { await ctx.Response.WriteAsync(": ping\n\n"); await ctx.Response.Body.FlushAsync(); }
                finally { gate.Release(); }
            }
        }
        catch { }
        finally { _listeners.TryRemove(ctx.Response, out _); }
    }

    /// <summary>IP da máquina na rede local (para mostrar o endereço do remoto).</summary>
    internal static string LocalIp()
    {
        var ip = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .Select(n => n.GetIPProperties())
            .Where(p => p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))
            .SelectMany(p => p.UnicastAddresses)
            .Select(a => a.Address)
            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
        return ip?.ToString() ?? IPAddress.Loopback.ToString();
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
