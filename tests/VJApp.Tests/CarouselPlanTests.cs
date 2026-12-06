using System.Text.Json;
using VJApp.Model;

namespace VJApp.Tests;

/// <summary>Sequências salvas do carrossel: escolher clips do grid, fixos e fila, e a ordem em que passam.</summary>
public class CarouselPlanTests
{
    // layer 0 = painel central (artes), layer 1 = laterais (candidatos)
    static Deck Grade()
    {
        static Clip C(string n) => new() { Kind = ClipKind.Video, Name = n, Path = $"C:\\{n}.png" };
        return new Deck
        {
            Columns = 4,
            Clips =
            [
                [C("Logo"), C("Arte orador"), null, null],
                [C("Ana"), C("Bruno"), C("Carla"), C("Davi")],
            ],
        };
    }

    [Fact]
    public void MarcarFixoEFila()
    {
        var deck = Grade();
        var seq = new CarouselSequence { Name = "Melhor orador" };
        Assert.True(CarouselPlan.Toggle(deck, seq, 0, 1, fixedRole: true));
        Assert.True(CarouselPlan.Toggle(deck, seq, 1, 3, fixedRole: false));
        Assert.True(CarouselPlan.Toggle(deck, seq, 1, 0, fixedRole: false));
        Assert.False(CarouselPlan.Toggle(deck, seq, 0, 2, fixedRole: false)); // célula vazia

        Assert.Equal(deck.Clips[0][1]!.Id, Assert.Single(seq.Fixed));
        Assert.Equal(new[] { deck.Clips[1][3]!.Id!, deck.Clips[1][0]!.Id! }, seq.Items); // ordem do clique
        Assert.Equal(new[] { 0, 1 }, CarouselPlan.Layers(deck, seq));

        // clicar de novo tira; marcar como fixo um clip da fila tira ele da fila
        CarouselPlan.Toggle(deck, seq, 1, 3, fixedRole: false);
        CarouselPlan.Toggle(deck, seq, 1, 0, fixedRole: true);
        Assert.Empty(seq.Items);
        Assert.Equal(2, seq.Fixed.Count);
    }

    [Fact]
    public void FilaDaVoltaEPulaClipQueSaiuDoGrid()
    {
        var deck = Grade();
        var seq = new CarouselSequence();
        foreach (int c in new[] { 0, 1, 2 }) CarouselPlan.Toggle(deck, seq, 1, c, fixedRole: false);

        Assert.Equal(0, CarouselPlan.Next(deck, seq, -1));
        Assert.Equal(1, CarouselPlan.Next(deck, seq, 0));
        Assert.Equal(0, CarouselPlan.Next(deck, seq, 2)); // depois do último, volta ao primeiro
        Assert.Equal(2, CarouselPlan.Next(deck, seq, 0, -1)); // ◀ do primeiro vai para o último

        deck.Clips[1][1] = null; // Bruno saiu do grid
        Assert.Equal(2, CarouselPlan.Next(deck, seq, 0));

        deck.Clips[1] = new Clip?[4];
        Assert.Equal(-1, CarouselPlan.Next(deck, seq, 0)); // ninguém da fila no grid
    }

    [Fact]
    public void ClipMudandoDeCelulaContinuaNaSequencia()
    {
        var deck = Grade();
        var seq = new CarouselSequence();
        CarouselPlan.Toggle(deck, seq, 1, 2, fixedRole: false); // Carla
        // arrastou a Carla para a última coluna (troca de lugar com o Davi)
        (deck.Clips[1][2], deck.Clips[1][3]) = (deck.Clips[1][3], deck.Clips[1][2]);
        Assert.Equal((1, 3), CarouselPlan.Find(deck, seq.Items[0]));
    }

    [Fact]
    public void CopiaDoClipNaoEntraNaSequencia()
    {
        var deck = Grade();
        var seq = new CarouselSequence();
        CarouselPlan.Toggle(deck, seq, 1, 0, fixedRole: false);
        var copy = ClipCopy.Copy(deck.Clips[1][0]!);
        Assert.Null(copy.Id);

        // cópia antiga com o mesmo Id (de antes desta versão): marcar a cópia dá outro Id a ela
        copy.Id = deck.Clips[1][0]!.Id;
        deck.Clips[0][2] = copy;
        CarouselPlan.Toggle(deck, seq, 0, 2, fixedRole: true);
        Assert.NotEqual(deck.Clips[1][0]!.Id, copy.Id);
        Assert.Equal((1, 0), CarouselPlan.Find(deck, seq.Items[0]));
    }

    [Fact]
    public void SequenciasSaoSalvasNoProjeto()
    {
        var deck = Grade();
        var seq = new CarouselSequence { Name = "Geral" };
        CarouselPlan.Toggle(deck, seq, 0, 0, fixedRole: true);
        CarouselPlan.Toggle(deck, seq, 1, 1, fixedRole: false);
        deck.Carousel = new CarouselSettings { Sequences = [seq], Sequence = seq.Id };

        var back = JsonSerializer.Deserialize<Deck>(JsonSerializer.Serialize(deck))!;
        var q = back.Carousel!.ActiveSequence()!;
        Assert.Equal("Geral", q.Name);
        Assert.Equal((0, 0), CarouselPlan.Find(back, q.Fixed[0]));
        Assert.Equal((1, 1), CarouselPlan.Find(back, q.Items[0]));
        // clips sem sequência não ganham Id no arquivo
        Assert.DoesNotContain("\"Id\":null", JsonSerializer.Serialize(back));
    }
}
