using VJApp.Model;

namespace VJApp.Tests;

public class VoiceFollowTests
{
    static readonly string[] Song =
    [
        "Quão grande és tu, Senhor meu Deus\nas obras tuas são maravilhosas",          // 0 verso 1
        "Então minh'alma canta a ti Senhor\nquão grande és tu, quão grande és tu", // 1 refrão
        "Quando eu medito em tua criação\nos céus e o mar e toda a natureza",       // 2 verso 2
        "Por isso eu louvo ao rei da glória\nque reina para sempre sem fim",        // 3 final
    ];

    /// <summary>Canta as palavras uma a uma (como frase parcial), fechando a frase a cada linha.</summary>
    static List<int> Sing(VoiceFollower f, string text, ref double t, double wordsPerSecond = 2.5)
    {
        var moves = new List<int>();
        foreach (var line in text.Split('\n'))
        {
            var said = new List<string>();
            foreach (var w in line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                said.Add(w);
                t += 1 / wordsPerSecond;
                if (f.Hear(string.Join(" ", said), final: false, t) is { } m) moves.Add(m);
            }
            if (f.Hear(string.Join(" ", said), final: true, t) is { } fm) moves.Add(fm);
        }
        return moves;
    }

    [Fact]
    public void PalavrasSemAcentoESemFormatacao()
    {
        Assert.Equal(["agua", "viva", "e", "pao"], VoiceWords.Of("<b>Água</b> viva, e pão! [unk]"));
    }

    [Fact]
    public void VocabularioIgnoraRotulosEDiretivas()
    {
        var v = VoiceWords.Vocabulary("[Refrão]\n{cena: Destaque}\nSanto, santo é o Senhor");
        Assert.Equal(["santo", "é", "o", "senhor"], v);
    }

    [Fact]
    public void AceitaPequenosErrosSoEmPalavrasLongas()
    {
        Assert.True(VoiceWords.Match("maravilhosa", "maravilhosas"));
        Assert.True(VoiceWords.Match("senhô", "senhor") || VoiceWords.Match("senho", "senhor"));
        Assert.False(VoiceWords.Match("de", "da"));
        Assert.False(VoiceWords.Match("mar", "paz"));
    }

    [Fact]
    public void PassaParaOProximoAntesDoFimDoSlide()
    {
        var f = new VoiceFollower(Song, 0) { Anticipation = 1.0 };
        double t = 0;
        // canta o verso 1 sem as duas últimas palavras: já deve ter ido para o refrão
        var moves = Sing(f, "Quão grande és tu Senhor meu Deus\nas obras tuas são", ref t);
        Assert.Equal([1], moves);
        Assert.Equal(1, f.Current);
    }

    [Fact]
    public void SemAntecedenciaPassaSoNaUltimaPalavra()
    {
        var f = new VoiceFollower(Song, 0) { Anticipation = 0 };
        double t = 0;
        Assert.Empty(Sing(f, "Quão grande és tu Senhor meu Deus\nas obras tuas são", ref t));
        Assert.Equal([1], Sing(f, "maravilhosas", ref t));
    }

    [Fact]
    public void FinalDoSlideCantadoNaoVoltaParaOAnterior()
    {
        var f = new VoiceFollower(Song, 0) { Anticipation = 1.5 };
        double t = 0;
        var moves = Sing(f, Song[0], ref t);
        Assert.Equal([1], moves); // as últimas palavras do verso não puxam de volta
        Assert.Equal(1, f.Current);
    }

    [Fact]
    public void SegueAMusicaInteira()
    {
        var f = new VoiceFollower(Song, 0) { Anticipation = 0.8 };
        double t = 0;
        var moves = new List<int>();
        foreach (var s in Song) moves.AddRange(Sing(f, s, ref t));
        Assert.Equal([1, 2, 3], moves);
    }

    [Fact]
    public void RefraoRepetidoVoltaParaORefrao()
    {
        var f = new VoiceFollower(Song, 2) { Anticipation = 0.5 };
        double t = 0;
        var moves = Sing(f, Song[2], ref t); // fim do verso 2: vai para o slide 3 (o seguinte)
        Assert.Equal([3], moves);
        // mas a pessoa canta o refrão de novo
        moves = Sing(f, "Então minh'alma canta a ti Senhor", ref t);
        Assert.Contains(1, moves);
        Assert.Equal(1, f.Current);
    }

    [Fact]
    public void DepoisDoRefraoRepetidoVaiParaOFinalQueFoiCantado()
    {
        // ordem cantada: verso 1, refrão, verso 2, refrão, final (o refrão está escrito uma vez só)
        var f = new VoiceFollower(Song, 0) { Anticipation = 1.0 };
        double t = 0;
        foreach (int k in new[] { 0, 1, 2, 1 }) Sing(f, Song[k], ref t);
        // errou o "próximo" (foi para o verso 2), mas a pessoa canta o final: vai para ele
        Sing(f, "eu luz la rei da o\npara sempre sem fim", ref t);
        Assert.Equal(3, f.Current);
    }

    [Fact]
    public void ReconheceMesmoComPalavrasErradasEPerdidas()
    {
        var f = new VoiceFollower(Song, 0) { Anticipation = 1.0 };
        double t = 0;
        var moves = new List<int>();
        moves.AddRange(Sing(f, "Quão és tu, Senhor meu Deus\nas obras são maravilhosas", ref t));
        moves.AddRange(Sing(f, "Então minh'alma canta a ti Senhor\nde tu, quão grande és tu", ref t));
        moves.AddRange(Sing(f, "Quando eu medito criação\nos céus de o e toda a que", ref t));
        Assert.Equal([1, 2, 3], moves);
    }

    [Fact]
    public void RuidoEPalavrasSoltasNaoPassamSlide()
    {
        var f = new VoiceFollower(Song, 0) { Anticipation = 1 };
        double t = 0;
        Assert.Empty(Sing(f, "o e a de que eu tu", ref t));
        Assert.Empty(Sing(f, "obrigado igreja podem sentar", ref t));
        Assert.Equal(0, f.Current);
    }

    [Fact]
    public void OperadorTrocandoSlideReiniciaOSeguidor()
    {
        var f = new VoiceFollower(Song, 0) { Anticipation = 1 };
        double t = 0;
        Sing(f, "Quão grande és tu", ref t);
        f.SetCurrent(2, t);
        Assert.Equal(2, f.Current);
        Assert.Equal([3], Sing(f, "Quando eu medito em tua criação\nos céus e o mar e toda", ref t));
    }

    [Fact]
    public void ReamostraPara16kHz()
    {
        var r = new VoiceResampler(48000);
        var pcm = r.Push(new float[4800]); // 100 ms
        Assert.Equal(1600 * 2, pcm.Length);
        var up = new VoiceResampler(8000).Push(Enumerable.Repeat(0.5f, 800).ToArray());
        Assert.Equal(1600 * 2, up.Length);
        Assert.InRange(BitConverter.ToInt16(up, 0), (short)16380, (short)16390);
    }
}
