using VJApp.Model;

namespace VJApp.Tests;

/// <summary>Abrir um projeto junta as músicas, cultos e ataques dele com os do computador, sem perder nada.</summary>
public class ProjectMergeTests
{
    static readonly DateTime Old = DateTime.Now.AddDays(-2), Newer = DateTime.Now.AddDays(-1);

    static (LyricsLibrary local, Dictionary<string, string> map, int added, int updated, int scenes) MergeSample()
    {
        var local = new LyricsLibrary
        {
            Scenes = [new LyricScene { Id = "sc1", Name = "Destaque" }],
            Songs =
            [
                new Song { Id = "a", Title = "Grande é o Senhor", Artist = "X", Text = "local", UpdatedAt = Newer },
                new Song { Id = "b", Title = "Oceanos", Artist = "Hillsong", Text = "local b", UpdatedAt = Old },
                new Song { Id = "c", Title = "Só local", Text = "c" },
            ],
        };
        var project = new LyricsLibrary
        {
            Scenes = [new LyricScene { Id = "scX", Name = "destaque" }, new LyricScene { Id = "sc2", Name = "Rodapé" }],
            Songs =
            [
                new Song { Id = "a", Title = "Grande é o Senhor", Artist = "X", Text = "velha do projeto", UpdatedAt = Old },
                new Song { Id = "b", Title = "Oceanos", Artist = "Hillsong", Text = "editada em outro PC", UpdatedAt = Newer },
                new Song { Id = "z", Title = "OCEÂNOS", Artist = "hillsong", Text = "duplicada" },
                new Song { Id = "n", Title = "Nova", Text = "n", SceneId = "scX" },
            ],
        };
        var map = ProjectMerge.MergeLyrics(local, project, out var added, out var updated, out var scenes);
        return (local, map, added, updated, scenes);
    }

    [Fact]
    public void FavoritaMarcadaEmOutroPcChega()
    {
        var local = new LyricsLibrary { Songs = [new Song { Id = "f", Title = "Favorita", Text = "t", UpdatedAt = Old }] };
        var project = new LyricsLibrary { Songs = [new Song { Id = "f", Title = "Favorita", Text = "t", Favorite = true, UpdatedAt = Newer }] };
        ProjectMerge.MergeLyrics(local, project, out _, out var updated, out _);
        Assert.Equal(1, updated);
        Assert.True(local.Songs[0].Favorite);
    }

    [Fact]
    public void FundoDaMusicaTrocadoEmOutroPcChega()
    {
        var local = new LyricsLibrary { Songs = [new Song { Id = "f", Title = "Fundo", Text = "t", UpdatedAt = Old }] };
        var project = new LyricsLibrary { Songs = [new Song { Id = "f", Title = "Fundo", Text = "t", Background = "Céu azul", UpdatedAt = Newer }] };
        ProjectMerge.MergeLyrics(local, project, out _, out var updated, out _);
        Assert.Equal(1, updated);
        Assert.Equal("Céu azul", local.Songs[0].Background);
    }

    [Fact]
    public void MusicaSoDoComputadorContinua() => Assert.Contains(MergeSample().local.Songs, s => s.Id == "c");

    [Fact]
    public void VersaoMaisNovaVence()
    {
        var (local, _, _, _, _) = MergeSample();
        Assert.Equal("local", local.Songs.First(s => s.Id == "a").Text);
        Assert.Equal("editada em outro PC", local.Songs.First(s => s.Id == "b").Text);
    }

    [Fact]
    public void MesmoTituloEArtistaNaoDuplica()
    {
        var (local, map, _, _, _) = MergeSample();
        Assert.DoesNotContain(local.Songs, s => s.Id == "z");
        Assert.Equal("b", map["z"]);
    }

    [Fact]
    public void CenaComMesmoNomeEhAMesma()
    {
        var (local, _, added, updated, scenes) = MergeSample();
        Assert.Equal("sc1", local.Songs.First(s => s.Id == "n").SceneId);
        Assert.Equal((1, 1, 1, 4, 2), (added, updated, scenes, local.Songs.Count, local.Scenes.Count));
    }

    [Fact]
    public void CultosExistentesFicamENovosEntramApontandoParaAsMusicasLocais()
    {
        var map = MergeSample().map;
        var local = new ServiceLibrary { Plans = [new ServicePlan { Id = "p1", Name = "Domingo" }], ActivePlan = "p1" };
        var project = new ServiceLibrary
        {
            Plans = [new ServicePlan { Id = "p1", Name = "Domingo (projeto)" }, new ServicePlan { Id = "p2", Name = "Evento", Items = [new ServiceItem { Kind = "song", SongId = "z" }] }],
            ActivePlan = "p2",
        };
        Assert.Equal(1, ProjectMerge.MergeServices(local, project, map));
        Assert.Equal("Domingo", local.Plans[0].Name);
        Assert.Equal("b", local.Plans[1].Items[0].SongId);
        Assert.Equal("p2", local.ActivePlan);
    }

    [Fact]
    public void CultoNoFormatoAntigoEntra()
    {
        var local = new ServiceLibrary { Plans = [new ServicePlan { Id = "q" }] };
        var old = new ServiceLibrary { Name = "Antigo", Items = [new ServiceItem { Title = "x" }] };
        Assert.Equal(1, ProjectMerge.MergeServices(local, old, new Dictionary<string, string>()));
        Assert.Equal(2, local.Plans.Count);
    }

    [Fact]
    public void AtaquesDeFabricaNaoDuplicamETeclaRepetidaSai()
    {
        var local = new AttackLibrary();
        int before = local.Attacks.Count;
        var project = new AttackLibrary();
        project.Attacks.Add(new AttackPreset { Name = "Meu flash", Key = "1" });
        Assert.Equal(1, ProjectMerge.MergeAttacks(local, project));
        Assert.Equal(before + 1, local.Attacks.Count);
        Assert.Null(local.Attacks.Last().Key);
    }
}
