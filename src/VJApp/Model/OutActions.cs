using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace VJApp.Model;

/// <summary>
/// Comandos que o VJesus manda para outros sistemas quando um slide de letra ou um clip do grid entra no ar.
/// Cada ação é um texto "tipo: comando":
/// <list type="bullet">
/// <item><c>ma2: Go Executor 1.1</c> — linha de comando da grandMA2, pelo Telnet (porta 30000).</item>
/// <item><c>osc: /cue/go 1</c> — mensagem OSC por UDP (endereço e argumentos; texto entre aspas vira string).</item>
/// <item><c>midi: nota 60 127 canal 1</c> — nota, cc ou programa para uma saída MIDI.</item>
/// </list>
/// Nas letras a ação vai no começo do slide, como as outras diretivas: <c>{ma2: Go Executor 1.1}</c>.
/// </summary>
static class OutActions
{
    public static readonly string[] Kinds = ["ma2", "osc", "midi"];

    /// <summary>Separa "tipo: comando". Null se o tipo não é conhecido ou o comando está vazio.</summary>
    public static (string Kind, string Command)? Split(string? action)
    {
        if (string.IsNullOrWhiteSpace(action)) return null;
        int i = action.IndexOf(':');
        if (i <= 0) return null;
        string? kind = NormalizeKind(action[..i]);
        string command = action[(i + 1)..].Trim();
        if (kind == null || command.Length == 0) return null;
        return (kind, command);
    }

    /// <summary>Nome do tipo como o usuário escreve ("MA2", "grandMA2", "OSC"...) → ma2, osc ou midi.</summary>
    public static string? NormalizeKind(string raw) => Lyrics.Fold(raw).Replace(" ", "") switch
    {
        "ma2" or "ma" or "grandma2" or "grandma" or "gma2" => "ma2",
        "osc" => "osc",
        "midi" => "midi",
        _ => null,
    };

    /// <summary>O que está errado com a ação (null = está certa). Para avisar na hora de salvar.</summary>
    public static string? Problem(string? action)
    {
        if (Split(action) is not { } a) return "Escreva o tipo (ma2, osc ou midi), dois pontos e o comando, ex.: ma2: Go Executor 1.1";
        try
        {
            if (a.Kind == "osc") Osc(a.Command);
            else if (a.Kind == "midi") Midi(a.Command);
            else if (a.Command.Contains('\n')) return "O comando da grandMA2 deve ficar numa linha só.";
        }
        catch (FormatException ex) { return ex.Message; }
        return null;
    }

    // ---------------- grandMA2 (Telnet) ----------------

    /// <summary>Comando de login da grandMA2 (usuário e senha entre aspas).</summary>
    public static string Ma2Login(string user, string password) => $"Login \"{Quote(user)}\" \"{Quote(password)}\"";

    static string Quote(string s) => s.Replace("\"", "");

    static readonly Regex Ansi = new(@"\x1B\[[0-9;?]*[ -/]*[@-~]", RegexOptions.Compiled);

    /// <summary>
    /// Tira do que a mesa mandou os códigos de negociação do Telnet (IAC) e as cores ANSI.
    /// Para cada pedido de opção da mesa (DO/WILL), põe em <paramref name="reply"/> a recusa (WONT/DONT):
    /// o VJesus só precisa de texto puro.
    /// </summary>
    public static string TelnetText(ReadOnlySpan<byte> data, List<byte> reply)
    {
        const byte IAC = 255, DONT = 254, DO = 253, WONT = 252, WILL = 251, SB = 250, SE = 240;
        var text = new List<byte>(data.Length);
        for (int i = 0; i < data.Length; i++)
        {
            byte b = data[i];
            if (b != IAC) { text.Add(b); continue; }
            if (i + 1 >= data.Length) break;
            byte cmd = data[++i];
            switch (cmd)
            {
                case IAC: text.Add(IAC); break;
                case DO or DONT or WILL or WONT:
                    if (i + 1 >= data.Length) break;
                    byte opt = data[++i];
                    if (cmd == DO) reply.AddRange([IAC, WONT, opt]);
                    else if (cmd == WILL) reply.AddRange([IAC, DONT, opt]);
                    break;
                case SB:
                    // subnegociação: pula até IAC SE
                    while (i + 1 < data.Length && !(data[i] == IAC && data[i + 1] == SE)) i++;
                    i++;
                    break;
            }
        }
        return Ansi.Replace(Encoding.UTF8.GetString([.. text]), "");
    }

    /// <summary>Linha que a grandMA2 respondeu indica erro (comando errado, login recusado...)?</summary>
    public static bool Ma2IsError(string line)
    {
        var f = Lyrics.Fold(line);
        return f.Contains("error") || f.Contains("illegal") || f.Contains("unknown command") || f.Contains("not executed") || f.Contains("login failed");
    }

    // ---------------- OSC ----------------

    /// <summary>
    /// Monta a mensagem OSC: "/endereco arg1 arg2". Número inteiro vira int, número com ponto ou vírgula vira float,
    /// true/false viram T/F e o resto (ou o que estiver entre aspas) vira string.
    /// </summary>
    public static byte[] Osc(string command)
    {
        var parts = Tokenize(command);
        if (parts.Count == 0 || !parts[0].Text.StartsWith('/') || parts[0].Quoted)
            throw new FormatException("O endereço OSC começa com /, ex.: osc: /cue/go 1");
        var tags = new StringBuilder(",");
        var args = new List<byte>();
        foreach (var (text, quoted) in parts.Skip(1))
        {
            if (quoted) { tags.Append('s'); args.AddRange(OscString(text)); continue; }
            string t = text.ToLowerInvariant();
            if (t is "true" or "sim") { tags.Append('T'); continue; }
            if (t is "false" or "nao" or "não") { tags.Append('F'); continue; }
            if (int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int iv))
            {
                tags.Append('i');
                var b = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(b, iv); args.AddRange(b);
            }
            else if (float.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out float fv))
            {
                tags.Append('f');
                var b = new byte[4]; BinaryPrimitives.WriteSingleBigEndian(b, fv); args.AddRange(b);
            }
            else { tags.Append('s'); args.AddRange(OscString(text)); }
        }
        return [.. OscString(parts[0].Text), .. OscString(tags.ToString()), .. args];
    }

    /// <summary>Texto OSC: bytes + zero, completando múltiplo de 4.</summary>
    static byte[] OscString(string s)
    {
        var b = Encoding.UTF8.GetBytes(s);
        var padded = new byte[(b.Length + 4) & ~3];
        b.CopyTo(padded, 0);
        return padded;
    }

    /// <summary>Divide por espaços, mantendo junto o que está entre aspas.</summary>
    static List<(string Text, bool Quoted)> Tokenize(string s)
    {
        var list = new List<(string, bool)>();
        int i = 0;
        while (i < s.Length)
        {
            if (char.IsWhiteSpace(s[i])) { i++; continue; }
            if (s[i] == '"')
            {
                int end = s.IndexOf('"', i + 1);
                if (end < 0) end = s.Length;
                list.Add((s[(i + 1)..end], true));
                i = end + 1;
                continue;
            }
            int start = i;
            while (i < s.Length && !char.IsWhiteSpace(s[i])) i++;
            list.Add((s[start..i], false));
        }
        return list;
    }

    // ---------------- MIDI ----------------

    /// <summary>Uma mensagem MIDI de saída. Canal de 0 a 15 (o usuário escreve de 1 a 16).</summary>
    public sealed record MidiMessage(string Type, int Channel, int Number, int Value)
    {
        /// <summary>Os bytes da mensagem (status, dados).</summary>
        public byte[] ToBytes() => Type switch
        {
            "note" => [(byte)(0x90 | Channel), (byte)Number, (byte)Value],
            "noteoff" => [(byte)(0x80 | Channel), (byte)Number, 0],
            "cc" => [(byte)(0xB0 | Channel), (byte)Number, (byte)Value],
            _ => [(byte)(0xC0 | Channel), (byte)Number],
        };
    }

    /// <summary>
    /// Lê "nota 60 [velocidade] [canal 1]", "noteoff 60", "cc 7 [valor]" ou "programa 5" (também em inglês:
    /// note, control, program/pc). Velocidade e valor padrão 127; canal padrão 1.
    /// </summary>
    public static MidiMessage Midi(string command)
    {
        var words = Lyrics.Fold(command).Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).ToList();
        if (words.Count == 0) throw new FormatException("Escreva o tipo e o número, ex.: midi: nota 60");
        string? type = words[0] switch
        {
            "nota" or "note" or "noteon" or "on" => "note",
            "notaoff" or "noteoff" or "off" or "soltar" => "noteoff",
            "cc" or "controle" or "control" or "controlchange" => "cc",
            "pc" or "programa" or "program" or "programchange" => "pc",
            _ => null,
        };
        if (type == null) throw new FormatException($"Tipo MIDI \"{words[0]}\" desconhecido: use nota, noteoff, cc ou programa.");
        int channel = 1;
        var numbers = new List<int>();
        for (int i = 1; i < words.Count; i++)
        {
            string w = words[i];
            if (w is "canal" or "channel" or "ch" or "c")
            {
                if (i + 1 >= words.Count || !int.TryParse(words[++i], out channel)) throw new FormatException("Depois de \"canal\" vem o número (1 a 16).");
                continue;
            }
            if (w.StartsWith("ch") && int.TryParse(w[2..], out int c2)) { channel = c2; continue; }
            if (!int.TryParse(w, NumberStyles.None, CultureInfo.InvariantCulture, out int n)) throw new FormatException($"\"{w}\" não é um número.");
            numbers.Add(n);
        }
        if (numbers.Count == 0) throw new FormatException(type == "pc" ? "Falta o número do programa, ex.: midi: programa 5" : "Falta o número, ex.: midi: nota 60");
        if (channel is < 1 or > 16) throw new FormatException("O canal MIDI vai de 1 a 16.");
        int number = numbers[0], value = numbers.Count > 1 ? numbers[1] : 127;
        if (number is < 0 or > 127 || value is < 0 or > 127) throw new FormatException("Números MIDI vão de 0 a 127.");
        return new MidiMessage(type, channel - 1, number, value);
    }
}

/// <summary>Onde ficam a grandMA2, o destino OSC e a saída MIDI (arquivo saidas.json).</summary>
sealed class OutSettings
{
    /// <summary>IP da grandMA2 (mesa ou onPC). Vazio = desligado.</summary>
    public string? Ma2Host { get; set; }
    public int Ma2Port { get; set; } = 30000;
    public string Ma2User { get; set; } = "administrator";
    public string Ma2Password { get; set; } = "admin";
    /// <summary>Destino das mensagens OSC. Vazio = desligado.</summary>
    public string? OscHost { get; set; }
    public int OscPort { get; set; } = 8000;
    /// <summary>Nome da saída MIDI (ex.: uma porta do loopMIDI). Vazio = desligado.</summary>
    public string? MidiDevice { get; set; }
    /// <summary>Desliga todos os envios de uma vez (ensaio sem mexer na luz).</summary>
    public bool Paused { get; set; }
}
