namespace VJApp.Model;

/// <summary>
/// Nomes dos arquivos na pasta "&lt;projeto&gt; - mídia". Dois vídeos com o mesmo nome vindos de pastas
/// diferentes (ex.: duas "fundo.mp4") não podem virar um arquivo só: o segundo ganha " (2)" no nome.
/// </summary>
static class ProjectMedia
{
    /// <summary>
    /// Nome que cada arquivo terá dentro da pasta de mídia. Os que já estão nela mantêm o nome; os outros
    /// recebem o próprio nome ou, se ele já for de outro arquivo, "nome (2).ext", "nome (3).ext"…
    /// Um arquivo que já está na pasta com conteúdo DIFERENTE nunca é trocado (o outro computador pode
    /// estar usando): a arte nova com o mesmo nome entra como "nome (2).ext".
    /// A ordem não depende da posição no grid (é por caminho), então o resultado é sempre o mesmo.
    /// </summary>
    public static Dictionary<string, string> AssignNames(IEnumerable<string> files, string mediaDir, Func<string, string, bool>? sameContent = null)
    {
        sameContent ??= SameContent;
        var cmp = StringComparer.OrdinalIgnoreCase;
        var result = new Dictionary<string, string>(cmp);
        var taken = new HashSet<string>(cmp);
        var all = files.Select(Path.GetFullPath).Distinct(cmp).OrderBy(f => f, cmp).ToList();
        var dir = Path.GetFullPath(mediaDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        // primeiro os que já moram na pasta de mídia: o nome deles é deles
        foreach (var f in all.Where(f => cmp.Equals(Path.GetDirectoryName(f), dir)))
        {
            result[f] = Path.GetFileName(f);
            taken.Add(Path.GetFileName(f));
        }
        foreach (var f in all.Where(f => !result.ContainsKey(f)))
        {
            var name = Path.GetFileName(f);
            bool Free(string n) => !taken.Contains(n) && (!File.Exists(Path.Combine(dir, n)) || sameContent(f, Path.Combine(dir, n)));
            if (!Free(name))
            {
                var stem = Path.GetFileNameWithoutExtension(name);
                var ext = Path.GetExtension(name);
                int n = 2;
                while (!Free(name = $"{stem} ({n}){ext}")) n++;
            }
            result[f] = name;
            taken.Add(name);
        }
        return result;
    }

    /// <summary>Os dois arquivos têm o mesmo conteúdo (byte a byte; tamanho diferente já responde)?</summary>
    public static bool SameContent(string a, string b)
    {
        try
        {
            var fa = new FileInfo(a);
            var fb = new FileInfo(b);
            if (!fa.Exists || !fb.Exists || fa.Length != fb.Length) return false;
            using var sa = fa.OpenRead();
            using var sb = fb.OpenRead();
            var ba = new byte[1 << 16];
            var bb = new byte[1 << 16];
            int n;
            while ((n = sa.ReadAtLeast(ba, ba.Length, throwOnEndOfStream: false)) > 0)
            {
                if (sb.ReadAtLeast(bb, n, throwOnEndOfStream: false) != n || !ba.AsSpan(0, n).SequenceEqual(bb.AsSpan(0, n))) return false;
            }
            return true;
        }
        catch { return false; }
    }

    /// <summary>O que fazer quando o arquivo do projeto foi alterado por outro computador (pasta do Drive/OneDrive).</summary>
    public enum ExternalAction { None, Reload, WaitOffAir, Conflict }

    /// <summary>
    /// Decide o que fazer antes de salvar: <paramref name="diskHash"/> é o conteúdo atual do arquivo,
    /// <paramref name="knownHash"/> o que este computador leu ou gravou por último.
    /// </summary>
    public static ExternalAction OnExternalChange(string? diskHash, string? knownHash, bool localChanged, bool onAir)
    {
        if (diskHash == null || knownHash == null || diskHash == knownHash) return ExternalAction.None;
        if (localChanged) return ExternalAction.Conflict;      // os dois mudaram: nada se perde, o do outro vira cópia
        return onAir ? ExternalAction.WaitOffAir : ExternalAction.Reload; // não interrompe o que está no telão
    }

    /// <summary>Nome da cópia guardada quando os dois computadores mudaram o projeto ao mesmo tempo.</summary>
    public static string ConflictCopyPath(string projectPath, DateTime when) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(projectPath))!,
            $"{Path.GetFileNameWithoutExtension(projectPath)} (do outro computador {when:yyyy-MM-dd HH'h'mm}){Path.GetExtension(projectPath)}");
}
