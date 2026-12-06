using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging;

namespace VJApp.Control;

/// <summary>
/// Servidor da câmera do celular, separado do controle remoto para que um não derrube o outro:
/// <list type="bullet">
/// <item>HTTPS na rede local (porta 8443): o navegador do celular só libera a câmera em página segura. O certificado é
/// criado pelo próprio VJesus (o celular avisa "não é seguro" na primeira vez; é só tocar em Avançado → Continuar).</item>
/// <item>HTTP só neste computador (porta 8081), para o túnel da internet (cloudflared). Por ele passa apenas a página e o
/// WebSocket da câmera: o controle remoto e o telão nunca ficam expostos na internet.</item>
/// <item>HTTP só neste computador (porta 8082), de onde o FFmpeg do VJesus lê a imagem de cada celular.</item>
/// </list>
/// </summary>
sealed class PhoneCameraServer : IAsyncDisposable
{
    public const int HttpsPort = 8443, TunnelPort = 8081, ReaderPort = 8082;

    readonly WebApplication _app;
    public PhoneCameras Phones { get; }

    PhoneCameraServer(WebApplication app, PhoneCameras phones)
    {
        _app = app;
        Phones = phones;
    }

    /// <summary>Link para abrir no celular na mesma rede.</summary>
    public string LanUrl => $"https://{RemoteServer.LocalIp()}:{HttpsPort}/camera?k={Uri.EscapeDataString(Phones.Token)}";

    /// <summary>Endereço que o FFmpeg abre para ler a câmera do celular <paramref name="name"/>.</summary>
    public string ReaderUrl(string name) =>
        $"http://127.0.0.1:{ReaderPort}/video/{Uri.EscapeDataString(name)}.{Phones.FormatOf(name) ?? "h264"}";

    public static async Task<PhoneCameraServer> StartAsync(PhoneCameras phones, string certPath)
    {
        var cert = LoadOrCreateCertificate(certPath);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseKestrel(k =>
        {
            k.Listen(IPAddress.Any, HttpsPort, o => o.UseHttps(cert));
            k.Listen(IPAddress.Loopback, TunnelPort);
            k.Listen(IPAddress.Loopback, ReaderPort);
            k.Limits.MaxRequestBodySize = 1024 * 1024;
            k.Limits.MinResponseDataRate = null; // a imagem sai no ritmo da câmera
        });
        builder.Logging.ClearProviders();
        var app = builder.Build();
        var server = new PhoneCameraServer(app, phones);

        string page = Path.Combine(AppContext.BaseDirectory, "Remote", "camera.html");
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(10) });
        // cada porta só atende o que é dela
        app.Use(async (ctx, next) =>
        {
            int port = ctx.Connection.LocalPort;
            string path = ctx.Request.Path.Value ?? "";
            bool cameraPage = path is "/" or "/camera" or "/camera/ws";
            bool ok = port == ReaderPort ? path.StartsWith("/video/", StringComparison.Ordinal) : cameraPage;
            if (!ok) { ctx.Response.StatusCode = 404; return; }
            ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
            ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
            await next(ctx);
        });
        IResult Page(HttpContext ctx)
        {
            if (!phones.TokenOk(ctx.Request.Query["k"]))
                return Results.Content("<meta name=viewport content='width=device-width'><p style='font:18px sans-serif;padding:20px'>Link incompleto ou antigo. "
                    + "No VJesus, abra Conexões → Câmera do celular e leia o QR code de novo.</p>", "text/html; charset=utf-8", statusCode: 403);
            return Results.File(page, "text/html; charset=utf-8");
        }
        app.MapGet("/", Page);
        app.MapGet("/camera", Page);
        app.Map("/camera/ws", phones.HandlePhone);
        app.MapGet("/video/{file}", (HttpContext ctx, string file) => phones.HandleReader(ctx, file));
        await app.StartAsync();
        return server;
    }

    /// <summary>
    /// Certificado próprio para o HTTPS da rede local, guardado para o celular não reclamar de novo a cada vez que o
    /// VJesus abre. Vale por 10 anos; se o arquivo sumir ou estiver estragado, cria outro.
    /// </summary>
    static X509Certificate2 LoadOrCreateCertificate(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var saved = X509CertificateLoader.LoadPkcs12FromFile(path, null);
                if (saved.NotAfter > DateTime.Now.AddDays(30) && saved.HasPrivateKey) return saved;
            }
        }
        catch { /* estragado: cria outro */ }

        using var key = RSA.Create(2048);
        var req = new CertificateRequest("CN=VJesus (câmera do celular)", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddDnsName(Environment.MachineName);
        san.AddIpAddress(IPAddress.Loopback);
        if (IPAddress.TryParse(RemoteServer.LocalIp(), out var ip)) san.AddIpAddress(ip);
        req.CertificateExtensions.Add(san.Build());
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        using var created = req.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(10));
        var pfx = created.Export(X509ContentType.Pfx);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, pfx);
        }
        catch { /* sem gravar: funciona nesta vez e cria outro na próxima */ }
        // recarregado do PFX: no Windows o SslStream não aceita a chave efêmera do CreateSelfSigned
        return X509CertificateLoader.LoadPkcs12(pfx, null);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
