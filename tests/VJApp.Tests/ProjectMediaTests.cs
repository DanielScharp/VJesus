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
