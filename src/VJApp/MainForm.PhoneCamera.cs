using System.Security.Cryptography;
using System.Text.Json;
using VJApp.Control;
using VJApp.Model;

namespace VJApp;

/// <summary>
/// Câmera do celular pela rede, sem cabo nem placa de captura (Conexões → Câmera do celular):
/// o celular abre um link (QR code) no navegador e manda a câmera; na mesma rede pelo HTTPS local, de fora pela
/// internet com o túnel gratuito da Cloudflare. Câmeras IP e apps como DroidCam e IP Webcam entram pelo endereço
/// (RTSP, SRT, HTTP). Ver PhoneCameras, PhoneCameraServer e InternetTunnel.
/// </summary>
sealed partial class MainForm
{
    sealed class PhoneCamSettings
    {
        public string? Token { get; set; }
    }

    static string PhoneCamSettingsPath => Path.Combine(AppDataDir, "celular.json");
    readonly PhoneCameras _phones = new();
    PhoneCameraServer? _phoneServer;
    InternetTunnel? _tunnel;
    string? _phoneError;

    async Task StartPhoneCameras()
    {
        var settings = new PhoneCamSettings();
        try
        {
            if (File.Exists(PhoneCamSettingsPath))
                settings = JsonSerializer.Deserialize<PhoneCamSettings>(File.ReadAllText(PhoneCamSettingsPath)) ?? new();
        }
        catch { }
        if (string.IsNullOrEmpty(settings.Token))
        {
            settings.Token = NewPhoneToken();
            SafeFile.WriteAllText(PhoneCamSettingsPath, JsonSerializer.Serialize(settings));
        }
        _phones.Token = settings.Token;
        _phones.Changed += () => BeginInvoke(SendPhoneCamInfo);
        try
        {
            _phoneServer = await PhoneCameraServer.StartAsync(_phones, Path.Combine(AppDataDir, "celular-certificado.pfx"));
        }
        catch (Exception ex)
        {
            _phoneError = $"Câmera do celular (portas {PhoneCameraServer.HttpsPort}, {PhoneCameraServer.TunnelPort} e {PhoneCameraServer.ReaderPort}): {ex.Message}";
            Program.LogError("câmera do celular", ex);
        }
        _tunnel = new InternetTunnel(PhoneCameraServer.TunnelPort, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppInfo.Name, "cloudflared"));
        _tunnel.Changed += () => BeginInvoke(SendPhoneCamInfo);
        SendPhoneCamInfo();
    }

    static string NewPhoneToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();

    void StopPhoneCameras()
    {
        _tunnel?.Dispose();
        if (_phoneServer != null) _ = _phoneServer.DisposeAsync().AsTask();
    }

    void SendPhoneCamInfo()
    {
        string key = Uri.EscapeDataString(_phones.Token);
        Send(new
        {
            type = "phoneCam",
            lanUrl = _phoneServer?.LanUrl,
            tunnel = (_tunnel?.State ?? InternetTunnel.Status.Off).ToString().ToLowerInvariant(),
            internetUrl = _tunnel is { State: InternetTunnel.Status.On, Url: { } u } ? $"{u}/camera?k={key}" : null,
            tunnelMessage = _tunnel?.Message,
            phones = _phones.List().Select(p => new { name = p.Name, format = p.Format, width = p.Width, height = p.Height, viewers = p.Viewers, device = p.Device }),
            error = _phoneError,
        });
    }

    /// <summary>Mensagens da tela de controle sobre a câmera do celular. Devolve false se não for dela.</summary>
    bool OnPhoneCamMessage(string? type, System.Text.Json.Nodes.JsonNode msg)
    {
        switch (type)
        {
            case "phoneCamInfo":
                SendPhoneCamInfo();
                return true;
            case "phoneTunnel":
                if ((bool?)msg["on"] == true) _tunnel?.Start(); else _tunnel?.Stop();
                SendPhoneCamInfo();
                return true;
            case "phoneNewLink":
            {
                // link vazou ou alguém de fora mandou imagem: os links antigos param de funcionar
                _phones.Token = NewPhoneToken();
                SafeFile.WriteAllText(PhoneCamSettingsPath, JsonSerializer.Serialize(new PhoneCamSettings { Token = _phones.Token }));
                SendPhoneCamInfo();
                return true;
            }
        }
        return false;
    }

    /// <summary>Endereço que o FFmpeg abre para uma câmera da rede (celular vira o endereço local do servidor).</summary>
    string? NetCameraUrl(string path)
    {
        if (!NetCamera.IsPhone(path)) return path;
        return _phoneServer?.ReaderUrl(NetCamera.PhoneName(path));
    }

    static string NetCameraHint(string path) => NetCamera.IsPhone(path)
        ? $" Abra o link da câmera no celular \"{NetCamera.PhoneName(path)}\" (Conexões → Câmera do celular) e deixe a tela dele ligada; a imagem aparece sozinha."
        : " Confira o endereço, se a câmera ou o app está transmitindo e se os dois estão na mesma rede; vou continuar tentando.";
}
