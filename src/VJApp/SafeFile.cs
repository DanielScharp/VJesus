using System.Collections.Concurrent;
using System.Text;

namespace VJApp;

/// <summary>
/// Gravação à prova de queda de energia. O arquivo novo é escrito ao lado (".tmp"), descarregado no disco e só
/// então troca de lugar com o antigo, que vira a cópia de segurança (".bak"). Assim, faltando luz no meio,
/// sobra sempre o arquivo antigo inteiro ou o novo inteiro, nunca um pela metade.
/// Ao abrir, um arquivo estragado não vira "biblioteca vazia": volta a cópia de segurança e o estragado é
/// guardado à parte (".corrompido-data") para ninguém perder nada.
/// </summary>
static class SafeFile
{
    static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    static readonly ConcurrentDictionary<string, object> Locks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Avisos para o operador (arquivo recuperado ou separado), mostrados quando a tela abre.</summary>
    public static readonly ConcurrentQueue<string> Problems = new();

    public static string BackupPath(string path) => path + ".bak";

    /// <summary>Grava o texto inteiro com troca atômica e guarda o anterior como ".bak".</summary>
    public static void WriteAllText(string path, string text)
    {
        var full = Path.GetFullPath(path);
        lock (Locks.GetOrAdd(full, _ => new object()))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            var tmp = full + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var bytes = Utf8.GetBytes(text);
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(flushToDisk: true); // sem isto o Windows pode guardar na memória e perder na queda de luz
            }
            Swap(tmp, full);
        }
    }

    public static Task WriteAllTextAsync(string path, string text) => Task.Run(() => WriteAllText(path, text));

    static void Swap(string tmp, string path)
    {
        var bak = BackupPath(path);
        if (!File.Exists(path)) { File.Move(tmp, path); return; }
        try
        {
            File.Replace(tmp, path, bak, ignoreMetadataErrors: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // pastas sincronizadas (Google Drive, OneDrive) ou antivírus segurando o arquivo: troca em dois passos
            try { File.Copy(path, bak, overwrite: true); } catch { }
            File.Move(tmp, path, overwrite: true);
        }
    }

    /// <summary>
    /// Lê e interpreta o arquivo. Se ele estiver estragado (vazio, cortado, JSON inválido), usa a cópia de segurança e
    /// recoloca-a no lugar. Se as duas estiverem ruins, guarda o estragado à parte e devolve null (o chamador começa do
    /// padrão, mas o arquivo antigo continua no disco). Também devolve null quando o arquivo simplesmente não existe.
    /// </summary>
    /// <param name="parse">Interpreta o texto; devolver null ou lançar exceção conta como arquivo estragado.</param>
    /// <param name="label">Nome para o aviso ao operador (ex.: "biblioteca de músicas").</param>
    public static T? Load<T>(string path, Func<string, T?> parse, string label) where T : class
    {
        var full = Path.GetFullPath(path);
        lock (Locks.GetOrAdd(full, _ => new object()))
        {
            var bak = BackupPath(full);
            bool mainExists = File.Exists(full);
            if (!mainExists && !File.Exists(bak)) return null;

            if (mainExists && TryParse(full, parse, out var value)) return value;

            if (File.Exists(bak) && TryParse(bak, parse, out var fromBak))
            {
                string? kept = mainExists ? Quarantine(full) : null;
                try { File.Copy(bak, full, overwrite: true); } catch { }
                Report(kept != null
                    ? $"O arquivo da {label} estava danificado (queda de energia?). Recuperei a última cópia de segurança; o danificado ficou guardado como {Path.GetFileName(kept)}."
                    : $"O arquivo da {label} tinha sumido. Recuperei a última cópia de segurança.");
                return fromBak;
            }

            if (mainExists)
            {
                string? kept = Quarantine(full);
                Report($"O arquivo da {label} está danificado e não havia cópia boa. Comecei do zero; o arquivo antigo ficou guardado como {(kept != null ? Path.GetFileName(kept) : full)}.");
            }
            return null;
        }
    }

    static bool TryParse<T>(string file, Func<string, T?> parse, out T? value) where T : class
    {
        value = null;
        try
        {
            var text = File.ReadAllText(file);
            if (string.IsNullOrWhiteSpace(text) || text.TrimStart().StartsWith('\0')) return false;
            value = parse(text);
            return value != null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Program.LogError("arquivo " + Path.GetFileName(file), ex);
            return false;
        }
    }

    /// <summary>Copia o arquivo estragado para "nome.corrompido-AAAAMMDD-HHMMSS" (fica fora de qualquer lista de *.json).</summary>
    static string? Quarantine(string file)
    {
        try
        {
            var dest = $"{file}.corrompido-{DateTime.Now:yyyyMMdd-HHmmss}";
            File.Copy(file, dest, overwrite: true);
            return dest;
        }
        catch { return null; }
    }

    static void Report(string message)
    {
        Problems.Enqueue(message);
        Program.LogError("arquivo", new Exception(message));
    }

    // ---------------- cópia diária ----------------

    public static string DailyDir => Path.Combine(AppInfo.DataDir, "copias");

    /// <summary>
    /// Uma cópia por dia de cada arquivo importante em %AppData%\VJesus\copias (letras-2026-11-30.json…), guardando
    /// os últimos <paramref name="keep"/> dias. Protege também contra apagar sem querer, não só contra a queda de luz.
    /// </summary>
    public static void DailyBackup(IEnumerable<string> files, int keep = 7)
    {
        try
        {
            Directory.CreateDirectory(DailyDir);
            string today = DateTime.Now.ToString("yyyy-MM-dd");
            foreach (var file in files)
            {
                try
                {
                    if (!File.Exists(file) || new FileInfo(file).Length == 0) continue;
                    string name = Path.GetFileNameWithoutExtension(file), ext = Path.GetExtension(file);
                    var dest = Path.Combine(DailyDir, $"{name}-{today}{ext}");
                    if (!File.Exists(dest)) File.Copy(file, dest);
                    // apaga as mais antigas (o nome tem a data, então a ordem alfabética é a ordem do tempo)
                    var old = Directory.GetFiles(DailyDir, $"{name}-????-??-??{ext}").OrderDescending().Skip(keep);
                    foreach (var f in old) try { File.Delete(f); } catch { }
                }
                catch (Exception ex) { Program.LogError("cópia diária", ex); }
            }
        }
        catch (Exception ex) { Program.LogError("cópia diária", ex); }
    }
}
