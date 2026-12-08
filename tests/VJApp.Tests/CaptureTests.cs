using VJApp.Model;
namespace VJApp.Tests;

public class CaptureTests
{
    [Fact]
    public void SemRecorteDevolveAImagemInteira()
    {
        Assert.Equal((0, 0, 1920, 1080), CaptureCrop.Apply(1920, 1080, null));
        Assert.Equal((0, 0, 1920, 1080), CaptureCrop.Apply(1920, 1080, [0, 0, 0, 0]));
        Assert.Null(CaptureCrop.Normalize([0, 0, 0, 0]));
    }

    [Fact]
    public void RecortaCadaLadoEmFracao()
    {
        // tira 10% de cada lado
        Assert.Equal((192, 108, 1536, 864), CaptureCrop.Apply(1920, 1080, [0.1f, 0.1f, 0.1f, 0.1f]));
        // só o topo (abas do navegador)
        Assert.Equal((0, 108, 1920, 972), CaptureCrop.Apply(1920, 1080, [0, 0.1f, 0, 0]));
    }

    [Fact]
    public void ValoresForaDaFaixaSaoLimitados()
    {
        var c = CaptureCrop.Normalize([-1, 2, float.NaN, 0.2f])!;
        Assert.Equal(new float[] { 0, CaptureCrop.MaxSide, 0, 0.2f }, c);
        var (x, y, w, h) = CaptureCrop.Apply(101, 99, [0.45f, 0.45f, 0.45f, 0.45f]);
        Assert.True(w >= 2 && h >= 2 && w % 2 == 0 && h % 2 == 0);
        Assert.True(x + w <= 101 && y + h <= 99);
    }

    static readonly WindowInfo[] Abertas =
    [
        new(1, "chrome", "Meet - abc-defg-hij - Google Chrome"),
        new(2, "chrome", "YouTube - Google Chrome"),
        new(3, "POWERPNT", "Culto.pptx - PowerPoint"),
        new(4, "obs64", "OBS 31.0.0 - Perfil: Culto"),
    ];

    [Fact]
    public void AchaAMesmaJanelaPeloTitulo()
    {
        Assert.Equal(1, (int)WindowMatch.Find(Abertas, "chrome|Meet - abc-defg-hij - Google Chrome")!.Handle);
    }

    [Fact]
    public void AchaAJanelaMesmoComOTituloMudando()
    {
        // outra reunião do Meet, mesmo programa
        Assert.Equal(1, (int)WindowMatch.Find(Abertas, "chrome|Meet - xyz-wxyz-abc - Google Chrome")!.Handle);
        // OBS mudou de versão: é a única janela dele
        Assert.Equal(4, (int)WindowMatch.Find(Abertas, "obs64|OBS 30.2.0 - Perfil: Culto")!.Handle);
    }

    [Fact]
    public void NaoInventaJanelaQueNaoExiste()
    {
        Assert.Null(WindowMatch.Find(Abertas, "zoom|Reunião Zoom"));
        Assert.Null(WindowMatch.Find(Abertas, "chrome|Gmail - Google Chrome")); // duas janelas do Chrome, nenhuma parecida
        Assert.Null(WindowMatch.Find(Abertas, null));
    }

    [Fact]
    public void IdGuardaProgramaETitulo()
    {
        var w = Abertas[0];
        Assert.Equal(("chrome", w.Title), WindowMatch.ParseId(w.Id));
        Assert.Equal(("", "só título"), WindowMatch.ParseId("só título"));
    }

    [Fact]
    public void NomeDoClipSemONomeDoNavegador()
    {
        Assert.Equal("Meet - abc-defg-hij", WindowMatch.ClipName("Meet - abc-defg-hij - Google Chrome"));
        Assert.Equal("Janela", WindowMatch.ClipName("   "));
        Assert.Equal(40, WindowMatch.ClipName(new string('a', 80)).Length);
    }
}
