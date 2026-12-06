using VJApp.Model;
using Xunit;

namespace VJApp.Tests;

public class NetCameraTests
{
    [Theory]
    [InlineData("rtsp://192.168.0.20:8554/live", true)]
    [InlineData("SRT://10.0.0.5:9000", true)]
    [InlineData("http://192.168.0.20:4747/video", true)]
    [InlineData("OBS Virtual Camera", false)]
    [InlineData("celular:Pastor", false)]
    [InlineData("file:///c:/video.mp4", false)]
    [InlineData(null, false)]
    public void IsUrl(string? path, bool expected) => Assert.Equal(expected, NetCamera.IsUrl(path));

    [Fact]
    public void PhonePathIsNetworkButNotUrl()
    {
        Assert.True(NetCamera.IsPhone("celular:Púlpito"));
        Assert.True(NetCamera.IsNetwork("celular:Púlpito"));
        Assert.Equal("Púlpito", NetCamera.PhoneName("celular:Púlpito"));
        Assert.Equal("Celular Púlpito", NetCamera.DisplayName("celular:Púlpito"));
        Assert.False(NetCamera.IsNetwork("Logitech C920"));
    }

    [Theory]
    [InlineData("192.168.0.20:4747/video", "http://192.168.0.20:4747/video")]
    [InlineData("  rtsp://cam.local/live  ", "rtsp://cam.local/live")]
    [InlineData("rtsp://", null)]
    [InlineData("ftp://x/y", null)]
    [InlineData("rtsp://a b/c", null)]
    [InlineData("", null)]
    public void NormalizeUrl(string input, string? expected) => Assert.Equal(expected, NetCamera.NormalizeUrl(input));

    [Fact]
    public void DisplayNameHidesPassword()
    {
        var name = NetCamera.DisplayName("rtsp://admin:segredo@192.168.0.30:554/stream1");
        Assert.DoesNotContain("segredo", name);
        Assert.Equal("RTSP 192.168.0.30:554/stream1", name);
    }

    [Fact]
    public void RtspUsesTcpAndTimeout()
    {
        var o = NetCamera.OpenOptions("rtsp://cam/live");
        Assert.Equal("tcp", o["rtsp_transport"]);
        Assert.True(o.ContainsKey("timeout"));
        Assert.False(o.ContainsKey("fflags")); // nobuffer perdia o primeiro quadro-chave
        Assert.True(NetCamera.OpenOptions("http://127.0.0.1:8082/video/A.h264").ContainsKey("rw_timeout"));
    }

    [Theory]
    [InlineData("http://127.0.0.1:8082/video/Celular.h264", "h264")]
    [InlineData("http://127.0.0.1:8082/video/Celular.mjpeg", "mjpeg")]
    [InlineData("rtsp://cam/live", null)]
    public void FormatHint(string url, string? expected) => Assert.Equal(expected, NetCamera.FormatHint(url));

    [Theory]
    [InlineData("2026-12-06T00:02:40Z INF |  https://seasonal-deck-organisms-sf.trycloudflare.com                    |", "https://seasonal-deck-organisms-sf.trycloudflare.com")]
    [InlineData("2026-12-06T00:02:34Z INF Requesting new quick Tunnel on trycloudflare.com...", null)]
    [InlineData("failed to request quick Tunnel: Post \"https://api.trycloudflare.com/tunnel\": dial tcp: no such host", null)]
    public void TunnelUrl(string line, string? expected) => Assert.Equal(expected, NetCamera.TunnelUrl(line));

    [Theory]
    [InlineData("  Púlpito 2 ", "Púlpito 2")]
    [InlineData("<script>", "script")]
    [InlineData("../../x", "x")]
    [InlineData("", "Celular")]
    [InlineData(null, "Celular")]
    public void CleanPhoneName(string? input, string expected) => Assert.Equal(expected, NetCamera.CleanPhoneName(input));
}
