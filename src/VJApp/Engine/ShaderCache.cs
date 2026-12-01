using System.Security.Cryptography;
using System.Text;
using Vortice.D3DCompiler;

namespace VJApp.Engine;

/// <summary>
/// Shaders já compilados ficam guardados em %LocalAppData%\VJesus\shaders, um arquivo por combinação de
/// código + função + perfil. Na abertura seguinte o motor só lê o arquivo (milissegundos) em vez de chamar
/// o compilador HLSL de novo para cada shader e cada efeito. Mudou o código de um shader ou efeito, muda o
/// nome do arquivo e ele é compilado de novo. Qualquer problema com a pasta: compila como antes.
/// </summary>
static class ShaderCache
{
    /// <summary>Muda junto com o pacote do compilador: shaders de outra versão não são reaproveitados.</summary>
    static readonly string Version = "1|" + typeof(Compiler).Assembly.GetName().Version;
    static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppInfo.Name, "shaders");
    static int _pruned;

    public static ReadOnlyMemory<byte> Compile(string source, string entry, string sourceName, string profile)
    {
        string? file = null;
        try
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{Version}\n{profile}\n{entry}\n{source}"));
            file = Path.Combine(Dir, Convert.ToHexString(hash, 0, 16) + ".cso");
            if (File.Exists(file))
            {
                var cached = File.ReadAllBytes(file);
                if (LooksValid(cached)) return cached;
            }
        }
        catch { file = null; }

        var code = Compiler.Compile(source, entry, sourceName, profile); // erro de compilação sobe como antes
        if (file != null)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                // arquivo temporário + troca: um desligamento no meio não deixa um shader pela metade
                var tmp = file + "." + Environment.CurrentManagedThreadId + ".tmp";
                File.WriteAllBytes(tmp, code.ToArray());
                File.Move(tmp, file, overwrite: true);
                if (Interlocked.Exchange(ref _pruned, 1) == 0) Task.Run(Prune);
            }
            catch { }
        }
        return code;
    }

    /// <summary>Um shader compilado começa com "DXBC" e traz o próprio tamanho no cabeçalho.</summary>
    static bool LooksValid(byte[] b) =>
        b.Length > 32 && b[0] == 'D' && b[1] == 'X' && b[2] == 'B' && b[3] == 'C' && BitConverter.ToUInt32(b, 24) == b.Length;

    /// <summary>Guarda só os 300 mais recentes (versões antigas de efeitos editados vão saindo).</summary>
    static void Prune()
    {
        try
        {
            var files = new DirectoryInfo(Dir).GetFiles("*.cso").OrderByDescending(f => f.LastWriteTimeUtc).ToList();
            foreach (var f in files.Skip(300)) f.Delete();
            foreach (var f in new DirectoryInfo(Dir).GetFiles("*.tmp")) if (f.LastWriteTimeUtc < DateTime.UtcNow.AddHours(-1)) f.Delete();
        }
        catch { }
    }
}
