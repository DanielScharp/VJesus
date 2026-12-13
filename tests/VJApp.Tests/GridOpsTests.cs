using VJApp.Model;

namespace VJApp.Tests;

/// <summary>Coluna vazia automática no fim da grade e mover/excluir vários clips de uma vez.</summary>
public class GridOpsTests
{
    static Clip C(string name) => new() { Name = name };

    [Fact]
    public void ClipNaUltimaColunaCriaUmaColunaVazia()
    {
        var comp = Composition.CreateDefault();
        int cols = comp.Columns;
        Assert.False(GridOps.KeepEmptyLastColumn(comp));
        comp.Layers[1].Clips[cols - 1] = C("img");
        Assert.True(GridOps.KeepEmptyLastColumn(comp));
        Assert.Equal(cols + 1, comp.Columns);
        Assert.All(comp.Layers, l => Assert.Equal(cols + 1, l.Clips.Length));
        Assert.Equal(cols + 1, comp.ColumnNames.Count);
        Assert.Null(comp.Layers[1].Clips[cols]);
        // já tem uma vazia no fim: não cria outra
        Assert.False(GridOps.KeepEmptyLastColumn(comp));
    }

    [Fact]
    public void MoverParaOutraLayerNaoApagaQuemJaEstaLa()
    {
        var comp = Composition.CreateDefault();
        comp.Layers[0].Clips[0] = C("a");
        comp.Layers[1].Clips[0] = C("b");
        comp.Layers[2].Clips[0] = C("ocupante");
        comp.StoreDeck();
        var deck = comp.Current;
        var moves = GridOps.MoveClips(deck, [new(0, 0), new(1, 0)], deck, comp.Layers.Count, c => GridOps.Target(c, 2, null, 0, 0, comp.Layers.Count));
        comp.LoadDeck(0);
        Assert.Equal(2, moves.Count);
        Assert.Equal("ocupante", comp.Layers[2].Clips[0]!.Name);
        // a layer de cima entra primeiro na mesma coluna
        Assert.Equal("b", comp.Layers[2].Clips[1]!.Name);
        Assert.Equal("a", comp.Layers[2].Clips[2]!.Name);
        Assert.Null(comp.Layers[0].Clips[0]);
        Assert.Null(comp.Layers[1].Clips[0]);
    }

    [Fact]
    public void MoverParaOutraAbaMantemOLugarECriaColunas()
    {
        var comp = Composition.CreateDefault();
        int last = comp.Columns - 1;
        comp.Layers[0].Clips[last] = C("fim");
        comp.Layers[3].Clips[2] = C("meio");
        comp.StoreDeck();
        var other = new Deck { Name = "Outra", Columns = comp.Columns, Clips = [.. comp.Layers.Select(_ => new Clip?[comp.Columns])] };
        comp.Decks.Add(other);
        var moves = GridOps.MoveClips(comp.Current, [new(0, last), new(3, 2)], other, comp.Layers.Count, c => GridOps.Target(c, null, null, 0, 0, comp.Layers.Count));
        Assert.Equal(2, moves.Count);
        Assert.Equal("fim", other.Clips[0][last]!.Name);
        Assert.Equal("meio", other.Clips[3][2]!.Name);
        // a última coluna da aba de destino ficou com clip: ganhou uma vazia
        Assert.Equal(last + 2, other.Columns);
        Assert.All(other.Clips, r => Assert.Equal(other.Columns, r.Length));
        Assert.Null(comp.Current.Clips[0][last]);
    }

    [Fact]
    public void ArrastarGrupoMantemODesenho()
    {
        var comp = Composition.CreateDefault();
        comp.Layers[0].Clips[0] = C("a");
        comp.Layers[1].Clips[1] = C("b");
        comp.StoreDeck();
        var d = comp.Current;
        GridOps.MoveClips(d, [new(0, 0), new(1, 1)], d, comp.Layers.Count, c => GridOps.Target(c, null, null, 1, 2, comp.Layers.Count));
        Assert.Equal("a", d.Clips[1][2]!.Name);
        Assert.Equal("b", d.Clips[2][3]!.Name);
        // passou do topo: fica na última layer
        Assert.Equal(new GridCell(comp.Layers.Count - 1, 0), GridOps.Target(new(2, 3), null, null, 5, -9, comp.Layers.Count));
    }

    [Fact]
    public void ExcluirVariosIgnoraCelulasVaziasOuForaDaGrade()
    {
        var comp = Composition.CreateDefault();
        comp.Layers[0].Clips[0] = C("a");
        comp.Layers[2].Clips[3] = C("b");
        comp.StoreDeck();
        var removed = GridOps.RemoveClips(comp.Current, [new(0, 0), new(2, 3), new(1, 1), new(9, 99), new(0, 0)], comp.Layers.Count);
        Assert.Equal(["a", "b"], removed.Select(r => r.Clip.Name));
        Assert.All(comp.Current.Clips, r => Assert.All(r, c => Assert.Null(c)));
    }
}
