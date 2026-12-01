using VJApp.Model;

namespace VJApp.Tests;

public class LyricsTests
{
    [Fact]
    public void LinhaEmBrancoSeparaSlides()
    {
        var slides = Lyrics.Slides("Linha 1\nLinha 2\n\nLinha 3\r\n\r\nLinha 4");
        Assert.Equal(3, slides.Count);
        Assert.Equal("Linha 1\nLinha 2", slides[0].Text);
        Assert.Equal("Linha 3", slides[1].Text);
        Assert.Equal("Linha 4", slides[2].Text);
    }

    [Fact]
    public void VariasLinhasEmBrancoEEspacosNaoCriamSlideVazio()
    {
        var slides = Lyrics.Slides("\n\nA\n   \n\n\nB\n\n");
        Assert.Equal(["A", "B"], slides.Select(s => s.Text));
    }

    [Fact]
    public void RotuloCenaEEstiloNoComecoDoSlide()
    {
        var s = Lyrics.Slides("[Refrão]\n{cena: Destaque}\n{estilo: tamanho=110; cor=#FFCC00}\nSanto, santo")[0];
        Assert.Equal("Refrão", s.Label);
        Assert.Equal("Destaque", s.Scene);
        Assert.Equal("110", s.Overrides["tamanho"]);
        Assert.Equal("#FFCC00", s.Overrides["cor"]);
        Assert.Equal("Santo, santo", s.Text);
    }

    [Fact]
    public void DiretivaSemAcentoOuMaiusculaTambemVale()
    {
        var s = Lyrics.Slides("{CENA: Rodapé}\nTexto")[0];
        Assert.Equal("Rodapé", s.Scene);
    }

    [Fact]
    public void SlideSoComRotuloNaoApareceVazio()
    {
        var slides = Lyrics.Slides("[Intro]\n\nPrimeira linha");
        Assert.Single(slides);
        Assert.Equal("Primeira linha", slides[0].Text);
    }

    [Fact]
    public void ColcheteNoMeioDoTextoNaoViraRotulo()
    {
        var s = Lyrics.Slides("Cantai [bis]\nAleluia")[0];
        Assert.Null(s.Label);
        Assert.Equal("Cantai [bis]\nAleluia", s.Text);
    }

    [Theory]
    [InlineData("Oceanos", "OCEÂNOS")]
    [InlineData("  Grande é o Senhor ", "grande e o senhor")]
    [InlineData("Coração", "coracao")]
    public void FoldIgnoraAcentoMaiusculaEEspacos(string a, string b) => Assert.Equal(Lyrics.Fold(a), Lyrics.Fold(b));

    [Fact]
    public void BibliotecaSalvaELeDeVolta()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vjesus-letras-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "letras.json");
            var lib = new LyricsLibrary { Songs = [new Song { Title = "Teste", Artist = "Igreja", Text = "A\n\nB" }] };
            lib.Save(path);
            var back = LyricsLibrary.LoadOrDefault(path);
            var song = Assert.Single(back.Songs);
            Assert.Equal("Teste", song.Title);
            Assert.Equal(2, LyricsLibrary.Slides(song.Text).Count);
            Assert.NotEmpty(back.Scenes); // biblioteca sem cenas ganha as de fábrica
        }
        finally { Directory.Delete(dir, true); }
    }
}
