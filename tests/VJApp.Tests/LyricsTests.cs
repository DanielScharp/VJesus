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
            Assert.Equal(2, Lyrics.Slides(song.Text).Count);
            Assert.Equal(3, LyricsLibrary.Slides(song.Text).Count); // + o slide vazio do fim
            Assert.NotEmpty(back.Scenes); // biblioteca sem cenas ganha as de fábrica
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData(@"C:\Fundos\ceu.mp4", true)]
    [InlineData("Show - mídia/cruz.PNG", true)]
    [InlineData("Céu azul", false)]
    [InlineData("fundo.mp4", false)] // sem pasta: é o nome de um clip do grid
    [InlineData(@"C:\Docs\letra.txt", false)]
    public void FundoArquivoOuClipDoGrid(string bg, bool file) => Assert.Equal(file, LyricsMedia.IsFile(bg));

    [Fact]
    public void FundoArquivoNoSlideEntraComoFundoDoSlide()
    {
        var s = Lyrics.Slides("{fundo: C:\\Fundos\\ceu.mp4}\nSanto")[0];
        Assert.Equal(@"C:\Fundos\ceu.mp4", s.Background);
    }

    [Fact]
    public void ArquivosDeFundoDaMusicaETrocaDeCaminho()
    {
        var song = new Song
        {
            Background = @"C:\A\musica.png",
            Text = "[Verso]\n{fundo: C:\\A\\v1.mp4}\nLinha\n\n{fundo: Céu azul}\nOutra\n\n{FUNDO: D:\\B\\v2.mov}\nMais",
        };
        var when = song.UpdatedAt;
        Assert.Equal([@"C:\A\musica.png", @"C:\A\v1.mp4", @"D:\B\v2.mov"], LyricsMedia.Files(song));
        Assert.True(LyricsMedia.Rewrite(song, f => "Show - mídia/" + f.Split('\\').Last()));
        Assert.Equal("Show - mídia/musica.png", song.Background);
        Assert.Contains("{fundo: Show - mídia/v1.mp4}", song.Text);
        Assert.Contains("{fundo: Céu azul}", song.Text);   // clip do grid: não muda
        Assert.Contains("{FUNDO: Show - mídia/v2.mov}", song.Text);
        Assert.Equal(when, song.UpdatedAt);                  // o mesmo fundo em outro lugar não é edição
        Assert.False(LyricsMedia.Rewrite(song, _ => null));
    }

    [Fact]
    public void AchaOFundoNaPastaDeMidiaQuandoOCaminhoEDeOutroComputador()
    {
        var have = new HashSet<string> { Path.Combine("proj", "Show - mídia", "v1.mp4") };
        Assert.Equal(Path.Combine("proj", "Show - mídia", "v1.mp4"),
            LyricsMedia.Locate(@"C:\Users\Outro\Drive\Show - mídia\v1.mp4", "proj", Path.Combine("proj", "Show - mídia"), have.Contains));
        Assert.Null(LyricsMedia.Locate(@"C:\x\nada.mp4", "proj", Path.Combine("proj", "Show - mídia"), have.Contains));
    }

    [Fact]
    public void FormatacaoPropriaNaoApareceNoTelao()
    {
        var s = Lyrics.Slides("[Refrão final]\n{iguais: não}\n<cor #FF0000>Santo</cor>")[0];
        Assert.Equal("<cor #FF0000>Santo</cor>", s.Text);
        Assert.Equal("Refrão final", s.Label);
    }

    [Fact]
    public void TodaMusicaTerminaNumSlideVazio()
    {
        var slides = LyricsLibrary.Slides("[Verso]\nSanto\n\n[Refrão]\nDigno és");
        Assert.Equal(3, slides.Count);
        Assert.True(slides[2].EndBlank);
        Assert.Equal("", slides[2].Text);
        Assert.Empty(slides[2].Actions);
        Assert.Null(slides[2].Background);
        // o vazio não entra no texto nem na lista da letra
        Assert.Equal(2, Lyrics.Slides("[Verso]\nSanto\n\n[Refrão]\nDigno és").Count);
    }

    [Fact]
    public void NaoDuplicaOVazioNemCriaEmMusicaSemLetra()
    {
        Assert.Empty(LyricsLibrary.Slides(""));
        Assert.Empty(LyricsLibrary.Slides("[Intro]\n\n{cena: Destaque}"));
        // quem já termina com um slide sem letra (ponto, traço, só formatação) fica como está
        var dot = LyricsLibrary.Slides("Santo\n\n.");
        Assert.Equal(2, dot.Count);
        Assert.False(dot[1].EndBlank);
        Assert.Equal(2, LyricsLibrary.Slides("Santo\n\n<b> </b>").Count);
    }

    [Fact]
    public void FundoDaMusicaContinuaNoSlideVazio()
    {
        var song = new Song { Text = "Santo", Background = "Céu" };
        Assert.Equal("Céu", LyricsLibrary.Slides(song.Text)[^1].BackgroundFor(song));
    }
}
