using VJApp.Model;

namespace VJApp.Tests;

/// <summary>Copiar e colar clips na grade: a cópia leva tudo junto e fica independente do original.</summary>
public class ClipCopyTests
{
    static Clip FundoAnimado() => new()
    {
        Kind = ClipKind.Plasma,
        Name = "Fundo azul",
        Gen = new GeneratorSettings { Type = "aurora", Speed = 0.7f, Angle = 45, Colors = ["#112233", "#445566", "#778899"] },
        Props = new ClipProps
        {
            Speed = 1.5f, Fit = "preencher", Zoom = 1.2f, Opacity = 0.6f, BlendMode = "Screen", Rotation = 10,
            Radius = [4, 8, 12, 16], End = "seguir", Next = new ClipNext { Action = "proxima" },
            Effects = [new EffectInstance { Effect = "Blur", Values = new() { ["amount"] = 0.3f } }],
        },
    };

    [Fact]
    public void CopiaLevaCoresPropriedadesEEfeitos()
    {
        var original = FundoAnimado();
        var copy = ClipCopy.Copy(original);

        Assert.Equal(ClipKind.Plasma, copy.Kind);
        Assert.Equal("Fundo azul", copy.Name);
        Assert.Equal("aurora", copy.Gen!.Type);
        Assert.Equal(0.7f, copy.Gen.Speed);
        Assert.Equal(45, copy.Gen.Angle);
        Assert.Equal(new[] { "#112233", "#445566", "#778899" }, copy.Gen.Colors);
        Assert.Equal(1.5f, copy.Props!.Speed);
        Assert.Equal("preencher", copy.Props.Fit);
        Assert.Equal(0.6f, copy.Props.Opacity);
        Assert.Equal("Screen", copy.Props.BlendMode);
        Assert.Equal(new[] { 4f, 8f, 12f, 16f }, copy.Props.Radius);
        Assert.Equal("proxima", copy.Props.Next!.Action);
        var fx = Assert.Single(copy.Props.Effects);
        Assert.Equal("Blur", fx.Effect);
        Assert.Equal(0.3f, fx.Values["amount"]);
    }

    [Fact]
    public void MexerNaCopiaNaoMudaOOriginal()
    {
        var original = FundoAnimado();
        var copy = ClipCopy.Copy(original);

        copy.Gen!.Colors[0] = "#FFFFFF";
        copy.Props!.Effects[0].Values["amount"] = 1;
        copy.Props.Effects.Add(new EffectInstance { Effect = "Glow" });
        copy.Props.Radius[0] = 99;
        copy.Name = "Outro";

        Assert.Equal("#112233", original.Gen!.Colors[0]);
        Assert.Equal(0.3f, original.Props!.Effects[0].Values["amount"]);
        Assert.Single(original.Props.Effects);
        Assert.Equal(4, original.Props.Radius[0]);
        Assert.Equal("Fundo azul", original.Name);
    }

    [Fact]
    public void ColaEmOutraLayerEColuna()
    {
        var comp = Composition.CreateDefault();
        var original = FundoAnimado();
        comp.Layers[0].Clips[0] = original;

        var previous = ClipCopy.Paste(comp, original, 2, 5);

        Assert.Null(previous);
        var pasted = comp.Layers[2].Clips[5]!;
        Assert.NotSame(original, pasted);
        Assert.Equal(original.Gen!.Colors, pasted.Gen!.Colors);
        Assert.Same(original, comp.Layers[0].Clips[0]);
    }

    [Fact]
    public void ColarPorCimaDevolveOQueEstavaLa()
    {
        var comp = Composition.CreateDefault();
        var antigo = Clip.Generator(ClipKind.TestCard);
        comp.Layers[1].Clips[1] = antigo;

        var previous = ClipCopy.Paste(comp, FundoAnimado(), 1, 1);

        Assert.Same(antigo, previous);
        Assert.Equal(ClipKind.Plasma, comp.Layers[1].Clips[1]!.Kind);
    }

    [Fact]
    public void ColarForaDaGradeNaoMexeEmNada()
    {
        var comp = Composition.CreateDefault();
        Assert.False(ClipCopy.IsCell(comp, -1, 0));
        Assert.False(ClipCopy.IsCell(comp, 0, comp.Columns));
        Assert.False(ClipCopy.IsCell(comp, comp.Layers.Count, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ClipCopy.Paste(comp, FundoAnimado(), 0, comp.Columns));
        Assert.All(comp.Layers, l => Assert.All(l.Clips, c => Assert.Null(c)));
    }

    [Fact]
    public void ColaEmOutraAbaESobreviveASalvar()
    {
        var comp = Composition.CreateDefault();
        comp.Layers[0].Clips[0] = FundoAnimado();
        var copied = ClipCopy.Copy(comp.Layers[0].Clips[0]!);

        // abre outra aba e cola lá
        comp.StoreDeck();
        comp.Decks.Add(new Deck { Name = "Louvor", Columns = comp.Columns });
        comp.LoadDeck(1);
        ClipCopy.Paste(comp, copied, 3, 2);
        comp.StoreDeck();

        Assert.Equal("aurora", comp.Decks[1].Clips[3][2]!.Gen!.Type);
        Assert.Equal("aurora", comp.Decks[0].Clips[0][0]!.Gen!.Type);
        Assert.NotSame(comp.Decks[0].Clips[0][0], comp.Decks[1].Clips[3][2]);
    }

    [Fact]
    public void ProximaCelulaVazia()
    {
        var comp = Composition.CreateDefault();
        comp.Layers[0].Clips[0] = FundoAnimado();
        comp.Layers[0].Clips[1] = FundoAnimado();
        Assert.Equal(2, ClipCopy.NextEmpty(comp, 0, 0));

        for (int c = 0; c < comp.Columns; c++) comp.Layers[1].Clips[c] = FundoAnimado();
        Assert.Equal(-1, ClipCopy.NextEmpty(comp, 1, 0));
        Assert.Equal(-1, ClipCopy.NextEmpty(comp, 99, 0));
    }

    [Fact]
    public void DuplicarLinhaNaoDivideOsClips()
    {
        Clip?[] row = [FundoAnimado(), null, Clip.Generator(ClipKind.TestCard)];
        var copy = ClipCopy.CopyRow(row);

        Assert.Equal(3, copy.Length);
        Assert.Null(copy[1]);
        Assert.NotSame(row[0], copy[0]);
        copy[0]!.Gen!.Colors[0] = "#000000";
        Assert.Equal("#112233", row[0]!.Gen!.Colors[0]);
    }
}
