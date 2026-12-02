using System.Diagnostics;

namespace VJApp;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var project = args.FirstOrDefault(a => a.EndsWith(".vjproj", StringComparison.OrdinalIgnoreCase) && File.Exists(a)) is { } p ? Path.GetFullPath(p) : null;
        // um VJesus só: reabrindo depois de um erro, espera a cópia anterior terminar de fechar
        bool recovering = args.Contains("--recuperar");
        if (!SingleInstance.TryAcquire(TimeSpan.FromSeconds(recovering ? 20 : 3)) && !recovering)
        {
            if (!SingleInstance.SendToRunning(project))
                MessageBox.Show("O VJesus já está aberto, mas não está respondendo.\n\n" +
                    "Espere alguns segundos e tente de novo. Se ele travou, feche-o pelo Gerenciador de Tarefas (Ctrl+Shift+Esc) e abra de novo.",
                    AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        AppInfo.MigrateOldData();
        // registro de erros: percebe se a última vez fechou sem aviso e começa a anotar as ações desta sessão
        ErrorReports.Version = MainForm.CurrentVersion;
        ErrorReports.StartSession(CrashEventLog.Describe);
        // Windows desligando ou reiniciando com o programa aberto: não é queda
        Microsoft.Win32.SystemEvents.SessionEnding += (_, _) => ErrorReports.EndSession();
        // uma cópia por dia dos arquivos que dão trabalho para refazer (últimos 7 dias em %AppData%\VJesus\copias)
        Task.Run(() => SafeFile.DailyBackup(new[] { "letras.json", "culto.json", "composicao.json", "biblioteca.json", "mapeamento.json", "retorno.json", "ataques.json" }
            .Select(f => Path.Combine(AppInfo.DataDir, f))));
        // acima dos programas comuns (antivírus, atualizações, navegador): o telão não engasga quando o PC está ocupado
        try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.AboveNormal; } catch { }
        // erro na tela (botão, mensagem): anota e continua; o culto não pode parar por causa de um clique
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => LogError("tela", e.Exception);
        // erro fatal fora da tela: anota e abre o VJesus de novo, que recoloca no telão o que estava tocando
        MainForm? running = null;
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            ErrorReports.Record("fatal", e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject?.ToString()), "fatal");
            ErrorReports.CrashRecorded(); // já anotado: a próxima abertura não conta de novo como "fechou sem aviso"
            running?.SaveLyricsOnCrash(); // a última edição de letra ainda estava esperando para ser gravada
            Relaunch();
        };
        var form = new MainForm { StartupProject = project };
        running = form;
        form.Load += (_, _) => SingleInstance.Listen(form, form.OnOtherInstance);
        form.Shown += (_, _) => form.StartDiagnostics();
        Application.Run(form);
        ErrorReports.EndSession(); // fechou pelo X
    }

    static string RelaunchMark => Path.Combine(AppInfo.DataDir, "ultimo-reinicio.txt");

    /// <summary>Anota um erro (com o que estava sendo feito) em erros.log / erros.jsonl e, se a pessoa deixou, manda para o painel.</summary>
    internal static void LogError(string where, Exception? ex) => ErrorReports.Record(where, ex);

    /// <summary>Reabre o programa (no máximo uma vez por minuto, para não ficar reabrindo sem parar).</summary>
    internal static bool Relaunch()
    {
        try
        {
            // reabre sempre, mas não em laço: no máximo 3 vezes em 5 minutos (um problema que derruba na hora de abrir)
            var recent = File.Exists(RelaunchMark)
                ? File.ReadAllLines(RelaunchMark).Select(l => DateTime.TryParse(l, out var t) ? t : DateTime.MinValue).Where(t => DateTime.Now - t < TimeSpan.FromMinutes(5)).ToList()
                : [];
            if (recent.Count >= 3) return false;
            recent.Add(DateTime.Now);
            File.WriteAllLines(RelaunchMark, recent.Select(t => t.ToString("o")));
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--recuperar") { UseShellExecute = true });
            return true;
        }
        catch { return false; }
    }
}
