using System.Diagnostics;
using System.IO.Pipes;
using System.Text;

namespace VJApp;

/// <summary>
/// Um VJesus só por vez. Em computador lento a pessoa clica de novo achando que não abriu; com duas cópias, as duas
/// iam para o projetor, disputavam a placa de vídeo e gravavam os mesmos arquivos. A segunda cópia agora só avisa a
/// primeira (que vem para a frente e, se foi um duplo clique num .vjproj, abre o projeto) e fecha.
/// </summary>
static class SingleInstance
{
    static readonly string Id = $"VJesus-{Process.GetCurrentProcess().SessionId}-{Environment.UserName}";
    static Mutex? _mutex;
    static int _listening;

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int processId);

    /// <summary>
    /// Tenta ser a cópia principal. Espera um pouco (<paramref name="wait"/>) porque a cópia anterior pode estar fechando:
    /// reabrir depois de um erro (--recuperar) ou abrir a versão nova depois da atualização.
    /// </summary>
    public static bool TryAcquire(TimeSpan wait)
    {
        _mutex = new Mutex(false, @"Local\" + Id);
        try { return _mutex.WaitOne(wait); }
        catch (AbandonedMutexException) { return true; } // a anterior fechou sem soltar (travou ou foi encerrada): é nossa agora
    }

    /// <summary>
    /// Manda o pedido (caminho de um .vjproj, ou vazio = só aparecer) para a cópia aberta.
    /// Devolve false se ela não respondeu (travada ou ainda abrindo).
    /// </summary>
    public static bool SendToRunning(string? project)
    {
        try
        {
            AllowSetForegroundWindow(-1); // deixa a cópia aberta vir para a frente (o Windows só deixa quem foi clicado)
            using var pipe = new NamedPipeClientStream(".", Id, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            pipe.Connect(3000);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
            writer.WriteLine(project ?? "");
            var answer = Task.Run(reader.ReadLine);
            return answer.Wait(5000) && answer.Result == "ok";
        }
        catch { return false; }
    }

    /// <summary>
    /// Escuta as próximas cópias numa thread própria. <paramref name="onRequest"/> roda na thread da tela e
    /// deve devolver logo; se a tela estiver travada por mais de 3 s, a outra cópia avisa a pessoa.
    /// </summary>
    public static void Listen(System.Windows.Forms.Control ui, Action<string?> onRequest)
    {
        if (Interlocked.Exchange(ref _listening, 1) == 1) return; // a janela pode recriar o handle: uma escuta só
        var thread = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    using var pipe = new NamedPipeServerStream(Id, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly);
                    pipe.WaitForConnection();
                    using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
                    using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                    var line = reader.ReadLine();
                    string? project = string.IsNullOrWhiteSpace(line) ? null : line.Trim();
                    var done = new ManualResetEventSlim(); // sem using: a tela travada pode chamar Set depois da resposta
                    if (ui.IsDisposed) return;
                    ui.BeginInvoke(() => { try { onRequest(project); } finally { done.Set(); } });
                    writer.WriteLine(done.Wait(3000) ? "ok" : "ocupado");
                }
                catch (ObjectDisposedException) { return; }
                catch (InvalidOperationException) { return; } // janela fechando
                catch (Exception ex) { Program.LogError("outra cópia", ex); Thread.Sleep(5000); }
            }
        }) { IsBackground = true, Name = "Outra cópia do VJesus" };
        thread.Start();
    }
}
