using System.Diagnostics;
using System.Runtime.InteropServices;

namespace VJApp.Control;

/// <summary>
/// Link da câmera do celular pela internet (4G, outra rede), sem abrir portas no roteador e sem conta: um túnel
/// gratuito da Cloudflare ("quick tunnel", programa cloudflared). O VJesus baixa o cloudflared na primeira vez,
/// e ele dá um endereço https://….trycloudflare.com novo a cada vez que é ligado. O túnel aponta só para a porta
/// da câmera (PhoneCameraServer.TunnelPort): o controle remoto e o telão não aparecem na internet.
/// </summary>
sealed class InternetTunnel : IDisposable
{
    public enum Status { Off, Downloading, Starting, On, Error }

    public Status State { get; private set; } = Status.Off;
    /// <summary>Endereço público (só com State == On).</summary>
    public string? Url { get; private set; }
    public string? Message { get; private set; }
    public event Action? Changed;

    readonly int _port;
    readonly string _dir;
    Process? _process;
    CancellationTokenSource? _cts;
    readonly object _lock = new();

    public InternetTunnel(int port, string dir)
    {
        _port = port;
        _dir = dir;
    }

    string ExePath => Path.Combine(_dir, "cloudflared.exe");

    static string DownloadUrl => RuntimeInformation.OSArchitecture == Architecture.X86
        ? "https://github.com/cloudflare/cloudflared/releases/latest/download/cloudflared-windows-386.exe"
        : "https://github.com/cloudflare/cloudflared/releases/latest/download/cloudflared-windows-amd64.exe";


    void Set(Status state, string? url = null, string? message = null)
    {
        State = state;
        Url = url;
        Message = message;
        Changed?.Invoke();
    }

    public void Start()
    {
        lock (_lock)
        {
            if (_cts != null) return;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _ = Task.Run(() => Run(token));
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            _cts?.Cancel();
            _cts = null;
            Kill(_process);
            _process = null;
        }
        Set(Status.Off);
    }

    async Task Run(CancellationToken token)
    {
        try
        {
            if (!File.Exists(ExePath)) await Download(token);
            KillOrphans();
            int failures = 0;
            while (!token.IsCancellationRequested)
            {
                Set(Status.Starting, message: failures == 0 ? null : "A conexão caiu; abrindo de novo (o link muda).");
                var started = DateTime.UtcNow;
                await RunOnce(token);
                if (token.IsCancellationRequested) return;
                failures = DateTime.UtcNow - started > TimeSpan.FromMinutes(2) ? 1 : failures + 1;
                if (failures >= 5)
                {
                    Set(Status.Error, message: "Não consegui abrir o link pela internet. Confira se este computador está com internet e tente de novo.");
                    lock (_lock) { _cts = null; }
                    return;
                }
                await Task.Delay(TimeSpan.FromSeconds(3 * failures), token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Program.LogError("túnel da câmera", ex);
            Set(Status.Error, message: ex.Message);
            lock (_lock) { _cts = null; }
        }
    }

    async Task Download(CancellationToken token)
    {
        Set(Status.Downloading, message: "Baixando o cloudflared da Cloudflare (uma vez só, cerca de 60 MB)…");
        Directory.CreateDirectory(_dir);
        string tmp = ExePath + ".baixando";
        using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) })
        {
            http.DefaultRequestHeaders.UserAgent.ParseAdd("VJesus");
            using var res = await http.GetAsync(DownloadUrl, HttpCompletionOption.ResponseHeadersRead, token);
            res.EnsureSuccessStatusCode();
            await using (var file = File.Create(tmp))
                await res.Content.CopyToAsync(file, token);
        }
        if (new FileInfo(tmp).Length < 5_000_000) { File.Delete(tmp); throw new InvalidOperationException("O download do cloudflared veio incompleto."); }
        File.Move(tmp, ExePath, overwrite: true);
    }

    async Task RunOnce(CancellationToken token)
    {
        var psi = new ProcessStartInfo(ExePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        foreach (var a in new[] { "tunnel", "--no-autoupdate", "--url", $"http://127.0.0.1:{_port}" }) psi.ArgumentList.Add(a);
        var p = Process.Start(psi) ?? throw new InvalidOperationException("Não consegui abrir o cloudflared.");
        lock (_lock)
        {
            if (token.IsCancellationRequested) { Kill(p); return; }
            _process = p;
        }
        void OnLine(string? line)
        {
            if (line == null || State == Status.On) return;
            if (VJApp.Model.NetCamera.TunnelUrl(line) is { } url) Set(Status.On, url);
        }
        p.ErrorDataReceived += (_, e) => OnLine(e.Data);
        p.OutputDataReceived += (_, e) => OnLine(e.Data);
        p.BeginErrorReadLine();
        p.BeginOutputReadLine();
        try { await p.WaitForExitAsync(token); }
        catch (OperationCanceledException) { Kill(p); throw; }
        finally { p.Dispose(); }
    }

    static void Kill(Process? p)
    {
        try { if (p is { HasExited: false }) p.Kill(entireProcessTree: true); } catch { }
    }

    /// <summary>Um cloudflared que ficou aberto de uma vez em que o VJesus fechou de repente.</summary>
    void KillOrphans()
    {
        foreach (var p in Process.GetProcessesByName("cloudflared"))
        {
            try
            {
                if (string.Equals(p.MainModule?.FileName, ExePath, StringComparison.OrdinalIgnoreCase)) Kill(p);
            }
            catch { }
            finally { p.Dispose(); }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _cts?.Cancel();
            _cts = null;
            Kill(_process);
            _process = null;
        }
    }
}
