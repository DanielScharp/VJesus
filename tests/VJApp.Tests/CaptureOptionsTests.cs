using VJApp.Model;

namespace VJApp.Tests;

/// <summary>Câmera Virtual do OBS abre em NV12 na resolução do OBS (os outros formatos chegavam verdes).</summary>
public class CaptureOptionsTests
{
    [Theory]
    [InlineData("OBS Virtual Camera", true)]
    [InlineData("OBS-Camera", true)]
    [InlineData("obs virtual camera", true)]
    [InlineData("Integrated Webcam", false)]
    [InlineData("Logitech HD Pro Webcam C920", false)]
    [InlineData("Jobs Cam", false)]
    public void ReconheceCameraVirtualDoObs(string device, bool obs) =>
        Assert.Equal(obs, CaptureOptions.IsObsVirtualCamera(device));

    [Fact]
    public void ObsPedeNv12SemTrocarResolucao()
    {
        var tries = CaptureOptions.For("OBS Virtual Camera", "1280x720", 60);
        Assert.Equal("nv12", tries[0]["pixel_format"]);
        Assert.False(tries[0].ContainsKey("video_size"));
        Assert.False(tries[0].ContainsKey("framerate"));
        Assert.Empty(tries[^1]); // se o OBS não aceitar NV12, abre no padrão dele
    }

    [Fact]
    public void CameraComumRecebeOQueFoiPedido()
    {
        var tries = Assert.Single(CaptureOptions.For("Integrated Webcam", "1920x1080", 30));
        Assert.Equal("1920x1080", tries["video_size"]);
        Assert.Equal("30", tries["framerate"]);
        Assert.False(tries.ContainsKey("pixel_format"));
        Assert.Empty(Assert.Single(CaptureOptions.For("Integrated Webcam", null, null)));
    }
}
