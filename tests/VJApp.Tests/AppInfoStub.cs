namespace VJApp;

/// <summary>
/// Versão de teste do AppInfo (o verdadeiro depende de WinForms e WebView2): a pasta de dados vai para um
/// diretório temporário, nunca para o %AppData% de quem roda os testes.
/// </summary>
static class AppInfo
{
    public const string Name = "VJesus";
    public static string DataDir { get; set; } = Path.Combine(Path.GetTempPath(), "vjesus-testes-" + Environment.ProcessId);
}

/// <summary>Só o que o SafeFile usa do Program verdadeiro.</summary>
static class Program
{
    public static readonly List<string> Errors = [];
    internal static void LogError(string where, Exception? ex) { lock (Errors) Errors.Add($"{where}: {ex?.Message}"); }
}
