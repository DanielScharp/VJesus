using System.Text.Json;

namespace VJApp.Tests;

public class SafeFileTests : TempDirTest
{
    sealed class Lib { public List<string> Songs { get; set; } = []; }

    static Lib? Load(string p) => SafeFile.Load(p, t => JsonSerializer.Deserialize<Lib>(t), "biblioteca de músicas");
    static void Save(string p, params string[] songs) => SafeFile.WriteAllText(p, JsonSerializer.Serialize(new Lib { Songs = [.. songs] }));
    string P => Path.Combine(Dir, "letras.json");

    [Fact]
    public void ArquivoInexistenteDevolveNullSemAviso()
    {
        Assert.Null(Load(P));
        Assert.True(SafeFile.Problems.IsEmpty);
    }

    [Fact]
    public void SegundaGravacaoGuardaAAnteriorNoBak()
    {
        Save(P, "A");
        Save(P, "A", "B");
        Assert.Equal(2, Load(P)!.Songs.Count);
        Assert.Single(Load(SafeFile.BackupPath(P))!.Songs);
        Assert.Empty(Directory.GetFiles(Dir, "*.tmp"));
    }

    [Fact]
    public void ArquivoCortadoPelaQuedaDeEnergiaVoltaDoBak()
    {
        Save(P, "A");
        Save(P, "A", "B");
        File.WriteAllText(P, "{\"Songs\":[\"A\",\"B"); // gravação interrompida
        Assert.Single(Load(P)!.Songs);
        Assert.Single(Load(P)!.Songs); // o principal foi recolocado inteiro
        Assert.Single(Directory.GetFiles(Dir, "letras.json.corrompido-*"));
        Assert.Contains(SafeFile.Problems, m => m.Contains("Recuperei"));
    }

    [Fact]
    public void SemNenhumaCopiaBoaComecaDoZeroSemApagarOAntigo()
    {
        File.WriteAllBytes(P, new byte[100]);
        File.WriteAllText(SafeFile.BackupPath(P), "");
        Assert.Null(Load(P));
        Assert.True(File.Exists(P) || Directory.GetFiles(Dir, "letras.json.corrompido-*").Length > 0);
        Assert.Contains(SafeFile.Problems, m => m.Contains("Comecei do zero"));
    }

    [Fact]
    public void PrincipalSumidoVoltaDoBak()
    {
        File.WriteAllText(SafeFile.BackupPath(P), JsonSerializer.Serialize(new Lib { Songs = ["X"] }));
        Assert.Equal("X", Load(P)?.Songs[0]);
        Assert.True(File.Exists(P));
    }

    [Fact]
    public void GravacoesEmParaleloDeixamArquivoValido()
    {
        Parallel.For(0, 50, i => Save(P, i.ToString()));
        Assert.NotNull(Load(P));
        Assert.True(SafeFile.Problems.IsEmpty);
    }

    [Fact]
    public void CopiaDiariaGuardaSeteDias()
    {
        Save(P, "A");
        Directory.CreateDirectory(SafeFile.DailyDir);
        for (int d = 1; d <= 9; d++) File.WriteAllText(Path.Combine(SafeFile.DailyDir, $"letras-2026-10-{d:00}.json"), "x");
        SafeFile.DailyBackup([P]);
        var copies = Directory.GetFiles(SafeFile.DailyDir).Select(Path.GetFileName).Order().ToList();
        Assert.Equal(7, copies.Count);
        Assert.Equal($"letras-{DateTime.Now:yyyy-MM-dd}.json", copies.Last());
    }
}
