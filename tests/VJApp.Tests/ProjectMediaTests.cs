using VJApp.Model;
using static VJApp.Model.ProjectMedia;

namespace VJApp.Tests;

/// <summary>Pasta de mídia do projeto e projeto numa pasta sincronizada (Drive/OneDrive) usada em dois computadores.</summary>
public class ProjectMediaTests
{
    static readonly string Root = Path.Combine(Path.GetTempPath(), "vjesus-midia-teste");
    static string P(params string[] parts) => Path.GetFullPath(Path.Combine([Root, .. parts]));

    [Fact]
    public void SameNameFromDifferentFoldersGetsDistinctNames()
    {
        var media = P("Culto - mídia");
        var names = AssignNames([P("Videos", "fundo.mp4"), P("Downloads", "fundo.mp4"), P("Downloads", "fundo (2).mp4")], media);
        Assert.Equal(3, names.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains("fundo.mp4", names.Values);
        Assert.Contains("fundo (3).mp4", names.Values); // "fundo (2).mp4" já existia como nome de outro arquivo
    }

    [Fact]
    public void NamesDoNotDependOnGridOrder()
    {
        var media = P("Culto - mídia");
        string[] a = [P("Videos", "fundo.mp4"), P("Downloads", "fundo.mp4")];
        Assert.Equal(AssignNames(a, media), AssignNames(a.Reverse(), media));
    }

    [Fact]
    public void FilesAlreadyInMediaFolderKeepTheirName()
    {
        var media = P("Culto - mídia");
        var names = AssignNames([P("Aaa", "fundo.mp4"), P("Culto - mídia", "fundo.mp4")], media);
        Assert.Equal("fundo.mp4", names[P("Culto - mídia", "fundo.mp4")]);
        Assert.Equal("fundo (2).mp4", names[P("Aaa", "fundo.mp4")]);
    }

    [Fact]
    public void SameFileTwiceIsOneEntry()
    {
        var names = AssignNames([P("Videos", "a.mp4"), P("Videos", "A.MP4")], P("m"));
        Assert.Single(names);
    }

    [Fact]
    public void NewArtWithSameNameNeverReplacesTheOldOne()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vjesus-midia-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var media = Path.Combine(dir, "Culto - mídia");
            var home = Path.Combine(dir, "Downloads");
            Directory.CreateDirectory(media);
            Directory.CreateDirectory(home);
            File.WriteAllText(Path.Combine(media, "aviso-1.png"), "arte da igreja");    // a igreja ainda pode usar
            File.WriteAllText(Path.Combine(home, "aviso-1.png"), "arte nova de casa"); // mesmo nome, outra arte
            var names = AssignNames([Path.Combine(home, "aviso-1.png")], media);
            Assert.Equal("aviso-1 (2).png", names[Path.GetFullPath(Path.Combine(home, "aviso-1.png"))]);

            // mesmo tamanho em bytes, conteúdo diferente: também não troca
            File.WriteAllText(Path.Combine(home, "aviso-1.png"), "arte da igrejX");
            Assert.Equal("aviso-1 (2).png", AssignNames([Path.Combine(home, "aviso-1.png")], media).Values.Single());

            // o mesmo conteúdo que já está lá: usa o que existe (não copia de novo)
            File.WriteAllText(Path.Combine(home, "aviso-1.png"), "arte da igreja");
            Assert.Equal("aviso-1.png", AssignNames([Path.Combine(home, "aviso-1.png")], media).Values.Single());
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void SameContentComparesBytes()
    {
        var a = Path.GetTempFileName();
        var b = Path.GetTempFileName();
        try
        {
            File.WriteAllText(a, "abc"); File.WriteAllText(b, "abc");
            Assert.True(SameContent(a, b));
            File.WriteAllText(b, "abd");
            Assert.False(SameContent(a, b));
            Assert.False(SameContent(a, b + ".nao-existe"));
        }
        finally { File.Delete(a); File.Delete(b); }
    }

    [Theory]
    [InlineData("h1", "h1", false, false, "None")]     // ninguém mexeu
    [InlineData("h2", "h1", false, false, "Reload")]   // outro PC mudou, aqui nada: abre a versão nova
    [InlineData("h2", "h1", false, true, "WaitOffAir")] // mas não no meio do culto
    [InlineData("h2", "h1", true, false, "Conflict")]  // os dois mudaram: junta e guarda cópia
    [InlineData("h2", "h1", true, true, "Conflict")]
    [InlineData("h1", null, true, false, "None")]      // ainda não sabe o que viu por último
    public void ExternalChangeDecision(string disk, string? known, bool localChanged, bool onAir, string expected) =>
        Assert.Equal(expected, OnExternalChange(disk, known, localChanged, onAir).ToString());

    [Fact]
    public void ConflictCopyStaysBesideProject()
    {
        var path = P("Drive", "Culto.vjproj");
        var copy = ConflictCopyPath(path, new DateTime(2026, 12, 13, 9, 5, 0));
        Assert.Equal(P("Drive"), Path.GetDirectoryName(copy));
        Assert.EndsWith(".vjproj", copy);
        Assert.Contains("2026-12-13 09h05", copy);
    }
}
