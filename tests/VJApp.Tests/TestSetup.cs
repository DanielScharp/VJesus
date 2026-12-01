// Os testes mexem em coisas globais (pasta de dados, fila de avisos do SafeFile): um de cada vez.
[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]

namespace VJApp.Tests;

/// <summary>Pasta temporária própria de cada teste, apagada no fim. A pasta de dados do programa aponta para ela.</summary>
public abstract class TempDirTest : IDisposable
{
    protected readonly string Dir = Path.Combine(Path.GetTempPath(), "vjesus-teste-" + Guid.NewGuid().ToString("N")[..8]);

    protected TempDirTest()
    {
        Directory.CreateDirectory(Dir);
        AppInfo.DataDir = Dir;
        SafeFile.Problems.Clear();
    }

    public void Dispose()
    {
        try { Directory.Delete(Dir, true); } catch { }
        GC.SuppressFinalize(this);
    }
}
