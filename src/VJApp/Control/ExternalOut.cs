using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using Melanchall.DryWetMidi.Common;
using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Multimedia;
using VJApp.Model;

namespace VJApp.Control;

/// <summary>
/// Manda comandos para outros sistemas: grandMA2 pelo Telnet (fica conectado e reconecta sozinho),
/// OSC por UDP e MIDI para uma saída escolhida. Nada aqui roda na thread da tela: um slide entrando no ar
/// nunca espera a rede, e uma mesa desligada só gera um aviso no log.
/// </summary>
sealed class ExternalOut : IDisposable
{
    /// <summary>Comando da MA2 que esperou mais que isto (mesa desconectada) é descartado: um Go atrasado é pior que nenhum.</summary>
    static readonly TimeSpan Ma2MaxDelay = TimeSpan.FromSeconds(3);

    /// <summary>Texto para o log e se é um erro. Chamado de outras threads.</summary>
    public event Action<string, bool>? Log;
    /// <summary>A conexão com a grandMA2 mudou. Chamado de outras threads.</summary>
    public event Action? StatusChanged;

    OutSettings _settings = new();
    Channel<(string Command, DateTime At)> _ma2Queue = NewQueue();
    CancellationTokenSource? _ma2Cts;
    readonly object _midiLock = new();
    OutputDevice? _midiOut;
    string? _midiOpenName;
    readonly UdpClient _udp = new(AddressFamily.InterNetwork);
    volatile string _ma2Status = "desligado";

    /// <summary>desligado, conectando, conectado ou "sem conexão: motivo".</summary>
    public string Ma2Status => _ma2Status;

    static Channel<(string, DateTime)> NewQueue() =>
        Channel.CreateBounded<(string, DateTime)>(new BoundedChannelOptions(64) { FullMode = BoundedChannelFullMode.DropOldest });

    /// <summary>Saídas MIDI do computador (para escolher na tela).</summary>
    public static IReadOnlyList<string> MidiOutputs()
    {
        try
        {
            var all = OutputDevice.GetAll();
            var names = all.Select(d => d.Name).ToList();
            foreach (var d in all) d.Dispose();
            return names;
        }
        catch { return []; }
    }

    /// <summary>Aplica os ajustes (reconecta na MA2 se o endereço ou o usuário mudou).</summary>
    public void Apply(OutSettings s)
    {
        var old = _settings;
        _settings = s;
        bool ma2Changed = old.Ma2Host != s.Ma2Host || old.Ma2Port != s.Ma2Port || old.Ma2User != s.Ma2User
            || old.Ma2Password != s.Ma2Password || _ma2Cts == null;
        if (ma2Changed) RestartMa2();
        lock (_midiLock)
        {
            if (_midiOpenName != s.MidiDevice) CloseMidi();
        }
    }

    /// <summary>Dispara uma ação ("ma2: ...", "osc: ...", "midi: ..."). <paramref name="origin"/> vai para o log.</summary>
    public void Fire(string action, string origin, bool evenIfPaused = false)
    {
        var s = _settings;
        if (s.Paused && !evenIfPaused) { Log?.Invoke($"{origin}: {action} (não enviado: envios pausados)", false); return; }
        if (OutActions.Split(action) is not { } a) { Log?.Invoke($"{origin}: \"{action}\" não é uma ação válida", true); return; }
        switch (a.Kind)
        {
            case "ma2":
                if (string.IsNullOrWhiteSpace(s.Ma2Host)) { Log?.Invoke($"{origin}: {action} (configure o IP da grandMA2 em Conexões)", true); return; }
                _ma2Queue.Writer.TryWrite((a.Command, DateTime.UtcNow));
                break;
            case "osc":
                if (string.IsNullOrWhiteSpace(s.OscHost)) { Log?.Invoke($"{origin}: {action} (configure o destino OSC em Conexões)", true); return; }
                byte[] packet;
                try { packet = OutActions.Osc(a.Command); }
                catch (FormatException ex) { Log?.Invoke($"{origin}: {action} ({ex.Message})", true); return; }
                _ = SendOscAsync(packet, s.OscHost!.Trim(), s.OscPort, $"{origin}: OSC → {s.OscHost}:{s.OscPort} {a.Command}");
                break;
            case "midi":
                if (string.IsNullOrWhiteSpace(s.MidiDevice)) { Log?.Invoke($"{origin}: {action} (escolha a saída MIDI em Conexões)", true); return; }
                OutActions.MidiMessage msg;
                try { msg = OutActions.Midi(a.Command); }
                catch (FormatException ex) { Log?.Invoke($"{origin}: {action} ({ex.Message})", true); return; }
                string device = s.MidiDevice!;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        SendMidi(device, msg);
                        Log?.Invoke($"{origin}: MIDI → {device} {a.Command}", false);
                        // nota: solta logo depois (a mesa trata como um toque no botão, não como botão preso)
                        if (msg.Type == "note" && msg.Value > 0)
                        {
                            await Task.Delay(100);
                            SendMidi(device, msg with { Type = "noteoff" });
                        }
                    }
                    catch (Exception ex) { Log?.Invoke($"{origin}: MIDI {a.Command} falhou: {ex.Message}", true); }
                });
                break;
        }
    }

    // ---------------- OSC ----------------

    async Task SendOscAsync(byte[] packet, string host, int port, string log)
    {
        try
        {
            if (!IPAddress.TryParse(host, out var ip))
                ip = (await Dns.GetHostAddressesAsync(host)).First(a => a.AddressFamily == AddressFamily.InterNetwork);
            if (ip.Equals(IPAddress.Broadcast) || host.EndsWith(".255")) _udp.EnableBroadcast = true;
            await _udp.SendAsync(packet, new IPEndPoint(ip, port));
            Log?.Invoke(log, false);
        }
        catch (Exception ex) { Log?.Invoke($"{log} falhou: {ex.Message}", true); }
    }

    // ---------------- MIDI ----------------

    void SendMidi(string device, OutActions.MidiMessage m)
    {
        lock (_midiLock)
        {
            if (_midiOut == null || _midiOpenName != device)
            {
                CloseMidi();
                _midiOut = OutputDevice.GetByName(device) ?? throw new InvalidOperationException($"saída MIDI \"{device}\" não encontrada");
                _midiOut.PrepareForEventsSending();
                _midiOpenName = device;
            }
            var ch = (FourBitNumber)m.Channel;
            MidiEvent ev = m.Type switch
            {
                "note" => new NoteOnEvent((SevenBitNumber)m.Number, (SevenBitNumber)m.Value) { Channel = ch },
                "noteoff" => new NoteOffEvent((SevenBitNumber)m.Number, (SevenBitNumber)0) { Channel = ch },
                "cc" => new ControlChangeEvent((SevenBitNumber)m.Number, (SevenBitNumber)m.Value) { Channel = ch },
                _ => new ProgramChangeEvent((SevenBitNumber)m.Number) { Channel = ch },
            };
            try { _midiOut.SendEvent(ev); }
            catch { CloseMidi(); throw; } // aparelho desligado: na próxima tenta abrir de novo
        }
    }

    void CloseMidi()
    {
        try { _midiOut?.Dispose(); } catch { }
        _midiOut = null;
        _midiOpenName = null;
    }

    // ---------------- grandMA2 (Telnet) ----------------

    void RestartMa2()
    {
        _ma2Cts?.Cancel();
        _ma2Cts = new CancellationTokenSource();
        _ma2Queue = NewQueue();
        var s = _settings;
        if (string.IsNullOrWhiteSpace(s.Ma2Host)) { SetStatus("desligado"); return; }
        var cts = _ma2Cts;
        var queue = _ma2Queue;
        _ = Task.Run(() => Ma2Loop(s, queue, cts.Token));
    }

    void SetStatus(string status)
    {
        if (_ma2Status == status) return;
        _ma2Status = status;
        StatusChanged?.Invoke();
    }

    async Task Ma2Loop(OutSettings s, Channel<(string Command, DateTime At)> queue, CancellationToken stop)
    {
        string host = s.Ma2Host!.Trim();
        int delayMs = 1000;
        string? lastError = null;
        // um laço antigo (ajustes trocados) não mexe mais no estado
        void Status(string st) { if (!stop.IsCancellationRequested) SetStatus(st); }
        while (!stop.IsCancellationRequested)
        {
            try
            {
                Status("conectando");
                using var tcp = new TcpClient { NoDelay = true };
                using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(stop))
                {
                    connectCts.CancelAfter(TimeSpan.FromSeconds(4));
                    try { await tcp.ConnectAsync(host, s.Ma2Port, connectCts.Token); }
                    catch (OperationCanceledException) when (!stop.IsCancellationRequested) { throw new TimeoutException("a mesa não respondeu"); }
                }
                tcp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                var stream = tcp.GetStream();
                using var conn = CancellationTokenSource.CreateLinkedTokenSource(stop);
                _ = ReadLoop(stream, conn);
                await WriteLine(stream, OutActions.Ma2Login(s.Ma2User, s.Ma2Password), conn.Token);
                Status("conectado");
                Log?.Invoke($"grandMA2 conectada ({host}:{s.Ma2Port})", false);
                lastError = null;
                delayMs = 1000;
                while (true)
                {
                    var (command, at) = await queue.Reader.ReadAsync(conn.Token);
                    if (DateTime.UtcNow - at > Ma2MaxDelay)
                    {
                        Log?.Invoke($"MA2: \"{command}\" descartado (esperou demais pela conexão)", true);
                        continue;
                    }
                    await WriteLine(stream, command, conn.Token);
                    Log?.Invoke($"MA2 ← {command}", false);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                string why = ex is OperationCanceledException ? "a mesa fechou a conexão" : ex.Message;
                Status($"sem conexão: {why}");
                if (why != lastError) Log?.Invoke($"grandMA2 ({host}:{s.Ma2Port}): {why}. Tentando de novo…", true);
                lastError = why;
            }
            try { await Task.Delay(delayMs, stop); } catch (OperationCanceledException) { break; }
            delayMs = Math.Min(delayMs * 2, 10_000);
        }
    }

    static Task WriteLine(NetworkStream stream, string line, CancellationToken ct) =>
        stream.WriteAsync(Encoding.UTF8.GetBytes(line.Trim() + "\r\n"), ct).AsTask();

    /// <summary>Lê o que a mesa responde (para o log). Se a conexão cai, cancela <paramref name="conn"/> e o laço reconecta.</summary>
    async Task ReadLoop(NetworkStream stream, CancellationTokenSource conn)
    {
        var buf = new byte[4096];
        var pending = new StringBuilder();
        try
        {
            while (!conn.IsCancellationRequested)
            {
                int n = await stream.ReadAsync(buf, conn.Token);
                if (n <= 0) break;
                var reply = new List<byte>();
                pending.Append(OutActions.TelnetText(buf.AsSpan(0, n), reply));
                if (reply.Count > 0) await stream.WriteAsync(reply.ToArray(), conn.Token);
                string all = pending.ToString().Replace("\r", "");
                int last = all.LastIndexOf('\n');
                if (last < 0) continue;
                pending.Clear().Append(all[(last + 1)..]);
                foreach (var raw in all[..last].Split('\n'))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || (line.StartsWith('[') && line.EndsWith(">"))) continue; // prompt da linha de comando
                    Log?.Invoke($"MA2: {line}", OutActions.Ma2IsError(line));
                }
            }
        }
        catch { }
        try { conn.Cancel(); } catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        _ma2Cts?.Cancel();
        lock (_midiLock) CloseMidi();
        _udp.Dispose();
    }
}
