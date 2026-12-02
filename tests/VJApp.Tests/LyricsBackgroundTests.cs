using VJApp.Model;

namespace VJApp.Tests;

/// <summary>Fundo escolhido na letra: para a música inteira ou só para um slide.</summary>
public class LyricsBackgroundTests
{
    [Fact]
    public void SlideTemFundoProprioOuOdaMusica()
    {
        var song = new Song { Background = "Céu azul", Text = "Verso um\n\n{fundo: Fogo}\n[Refrão]\nSanto\n\nVerso dois" };
        var slides = Lyrics.Slides(song.Text);
        Assert.Equal(3, slides.Count);
        Assert.Null(slides[0].Background);
        Assert.Equal("Céu azul", slides[0].BackgroundFor(song));
        Assert.Equal("Fogo", slides[1].BackgroundFor(song));
        Assert.Equal("Refrão", slides[1].Label);
        Assert.Equal("Santo", slides[1].Text);
        Assert.Equal("Céu azul", slides[2].BackgroundFor(song));
    }

    [Fact]
    public void SemFundoNenhum()
    {
        var song = new Song { Text = "Só texto" };
        Assert.Null(Lyrics.Slides(song.Text)[0].BackgroundFor(song));
    }

    static Composition Grid()
    {
        var comp = Composition.CreateDefault();
        comp.Layers[0].Clips[0] = new Clip { Kind = ClipKind.Video, Name = "Ceu Azul", Path = "a.mp4" };
        comp.Layers[1].Clips[2] = new Clip { Kind = ClipKind.Lyrics, Name = "Fogo" };
        comp.StoreDeck();
        var other = new Deck { Name = "Outra", Columns = comp.Columns, Clips = [.. comp.Layers.Select(_ => new Clip?[comp.Columns])] };
        other.Clips[1][3] = new Clip { Kind = ClipKind.Plasma, Name = "Fogo" };
        comp.Decks.Add(other);
        return comp;
    }

    [Fact]
    public void AchaPeloNomeSemAcentoNaAbaAberta()
    {
        var hit = ClipFind.ByName(Grid(), "céu azul");
        Assert.NotNull(hit);
        Assert.Equal((0, 0), (hit.Value.Layer, hit.Value.Column));
    }

    [Fact]
    public void IgnoraClipLetrasEProcuraNasOutrasAbas()
    {
        var comp = Grid();
        var hit = ClipFind.ByName(comp, "Fogo");
        Assert.NotNull(hit);
        Assert.Equal(ClipKind.Plasma, hit.Value.Clip.Kind);
        Assert.Equal((1, 3), (hit.Value.Layer, hit.Value.Column));
        Assert.Equal(comp.Decks[1].Id, hit.Value.DeckId);
    }

    [Fact]
    public void NomeQueNaoExiste() => Assert.Null(ClipFind.ByName(Grid(), "Não tem"));
}
