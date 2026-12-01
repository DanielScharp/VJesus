using VJApp.Model;

namespace VJApp.Tests;

/// <summary>Lixeira: o que foi apagado volta igual, e o que passou de 30 dias sai sozinho.</summary>
public class TrashTests : TempDirTest
{
    [Fact]
    public void MusicaApagadaVoltaIgual()
    {
        var bin = new TrashBin();
        var song = new Song { Title = "Oceanos", Artist = "Hillsong", Text = "A\n\nB" };
        var item = bin.Add("song", "Música: Oceanos", song);
        var back = bin.Take<Song>(item.Id, out var taken);
        Assert.NotNull(taken);
        Assert.Equal(song.Id, back!.Id);
        Assert.Equal(song.Text, back.Text);
        Assert.Empty(bin.Items);
    }

    [Fact]
    public void SalvaEAbreDeVolta()
    {
        var path = Path.Combine(Dir, "lixeira.json");
        var bin = new TrashBin();
        bin.Add("plan", "Culto: Domingo", new ServicePlan { Name = "Domingo", Items = [new ServiceItem { Title = "x" }] });
        bin.Save(path);
        var loaded = TrashBin.LoadOrDefault(path);
        var plan = loaded.Take<ServicePlan>(loaded.Items[0].Id, out _);
        Assert.Equal("Domingo", plan!.Name);
        Assert.Single(plan.Items);
    }

    [Fact]
    public void MaisDeTrintaDiasSaiSozinho()
    {
        var bin = new TrashBin();
        bin.Items.Add(new TrashItem { Kind = "song", Label = "velha", DeletedAt = DateTime.Now.AddDays(-31) });
        bin.Add("song", "nova", new Song());
        Assert.Equal(["nova"], bin.Items.Select(i => i.Label));
    }

    [Fact]
    public void GuardaNoMaximoTrezentos()
    {
        var bin = new TrashBin();
        for (int i = 0; i < 310; i++) bin.Add("song", "m" + i, new Song());
        Assert.Equal(TrashBin.MaxItems, bin.Items.Count);
        Assert.Equal("m309", bin.Items[0].Label); // os mais novos ficam
    }

    [Fact]
    public void IdInexistenteDevolveNull() => Assert.Null(new TrashBin().Take<Song>("nada", out _));
}
