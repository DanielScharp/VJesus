using System.Text;
using System.Text.RegularExpressions;

namespace VJApp.Model;

/// <summary>Palavras de um texto, do jeito que a voz é comparada com a letra (sem acento, sem formatação).</summary>
static class VoiceWords
{
    static readonly Regex Tag = new(@"<[^>]*>", RegexOptions.Compiled);

    /// <summary>Palavras sem acento e em minúsculas ("Água viva!" → agua, viva). Tags de formatação e "[unk]" saem.</summary>
    public static List<string> Of(string text)
    {
        var list = new List<string>();
        foreach (var w in Split(Lyrics.Fold(Tag.Replace(text.Replace("[unk]", " "), " "))))
            list.Add(w);
        return list;
    }

    /// <summary>
    /// Vocabulário da música para o reconhecedor (minúsculas, com acento, como no modelo de voz).
    /// Limitar o reconhecimento às palavras da música deixa ele bem mais certeiro com música ao fundo.
    /// </summary>
    public static List<string> Vocabulary(string songText)
    {
        var text = Tag.Replace(songText, " ");
        // linhas de cabeçalho ([Refrão], {cena: ...}) não são cantadas
        var sung = string.Join(" ", text.Replace("\r\n", "\n").Split('\n')
            .Where(l => !Regex.IsMatch(l, @"^\s*(\[.*\]|\{.*\})\s*$")));
        return Split(sung.ToLowerInvariant()).Distinct().ToList();
    }

    static IEnumerable<string> Split(string s)
    {
        var sb = new StringBuilder();
        foreach (char ch in s)
        {
            if (char.IsLetterOrDigit(ch)) sb.Append(ch);
            else if (sb.Length > 0) { yield return sb.ToString(); sb.Clear(); }
        }
        if (sb.Length > 0) yield return sb.ToString();
    }

    /// <summary>A palavra ouvida é a da letra? Aceita pequenos erros do reconhecedor nas palavras maiores.</summary>
    public static bool Match(string heard, string lyric)
    {
        if (heard == lyric) return true;
        int min = Math.Min(heard.Length, lyric.Length), max = Math.Max(heard.Length, lyric.Length);
        if (min <= 3 || max - min > 2) return false;
        int allowed = max <= 6 ? 1 : 2;
        return Distance(heard, lyric, allowed) <= allowed;
    }

    /// <summary>Quanto a palavra pesa como prova: "de", "o", "eu" aparecem em todo lugar e quase não contam.</summary>
    public static double Weight(string w) => w.Length <= 2 ? 0.3 : w.Length == 3 ? 0.65 : 1.0;

    static int Distance(string a, string b, int limit)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            int rowMin = cur[0];
            for (int j = 1; j <= b.Length; j++)
            {
                cur[j] = Math.Min(Math.Min(prev[j] + 1, cur[j - 1] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                rowMin = Math.Min(rowMin, cur[j]);
            }
            if (rowMin > limit) return rowMin;
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }
}

/// <summary>
/// Segue quem está cantando: recebe as palavras que o reconhecedor de voz entendeu e decide quando
/// passar para o próximo slide (com a antecedência escolhida) ou pular para outra parte da música
/// (refrão de novo, ponte...). Não sabe nada de áudio: só palavras e tempo, para dar para testar.
/// </summary>
sealed class VoiceFollower
{
    /// <summary>Quantas palavras recentes são comparadas com a letra.</summary>
    const int Window = 10;

    readonly List<string>[] _slides;
    readonly List<string> _heard = [];   // palavras confirmadas desde a última troca de slide
    List<string> _partial = [];          // frase que ainda está sendo reconhecida
    int _ignore;                         // palavras do começo da frase atual que eram do slide anterior
    int _pos = -1;                       // última palavra do slide atual que já foi cantada
    double _posTime;
    double _changedAt = double.NegativeInfinity;
    readonly Dictionary<int, int> _learned = []; // fim do slide A → foi para B (refrão repetido, por exemplo)

    /// <summary>Slide no telão (o que o seguidor acha que está sendo cantado).</summary>
    public int Current { get; private set; }
    /// <summary>Segundos antes do fim do slide para já mostrar o próximo.</summary>
    public double Anticipation { get; set; } = 1.0;
    /// <summary>Velocidade do canto (palavras por segundo), medida enquanto a pessoa canta.</summary>
    public double Rate { get; private set; } = 2.2;
    /// <summary>Palavras recentes (para mostrar na tela o que está sendo entendido).</summary>
    public string Heard => string.Join(" ", _heard.Concat(_partial.Skip(_ignore)).TakeLast(12));
    public int SlideCount => _slides.Length;

    public VoiceFollower(IEnumerable<string> slideTexts, int current)
    {
        _slides = slideTexts.Select(VoiceWords.Of).ToArray();
        Current = Math.Clamp(current, 0, Math.Max(0, _slides.Length - 1));
    }

    /// <summary>O operador trocou o slide (setas, clique, controle remoto): segue a partir dele.</summary>
    public void SetCurrent(int slide, double now)
    {
        if (slide == Current) return;
        MoveTo(slide, -1, now);
    }

    /// <summary>
    /// Novas palavras do reconhecedor. <paramref name="final"/> = a frase terminou (as palavras ficam);
    /// senão é a frase parcial, que ainda pode mudar. Devolve o slide para onde ir, ou null para ficar.
    /// </summary>
    public int? Hear(string text, bool final, double now)
    {
        var words = VoiceWords.Of(text);
        if (final)
        {
            _heard.AddRange(words.Skip(_ignore));
            _partial = [];
            _ignore = 0;
            if (_heard.Count > 40) _heard.RemoveRange(0, _heard.Count - 40);
        }
        else
        {
            if (words.Count < _ignore) _ignore = words.Count; // o reconhecedor reescreveu a frase
            _partial = words;
        }
        return Decide(now);
    }

    int? Decide(double now)
    {
        if (_slides.Length == 0) return null;
        var h = _heard.Concat(_partial.Skip(_ignore)).TakeLast(Window).ToList();
        if (h.Count == 0) return null;
        int n = h.Count;

        var cur = Align(h, _slides[Current]);

        // 1) onde a pessoa está dentro do slide atual
        if (cur.Score >= 1.3 && cur.LastHeard >= n - 3 && cur.LastLyric > _pos)
        {
            if (_pos >= 0 && now - _posTime > 0.15)
            {
                double inst = (cur.LastLyric - _pos) / (now - _posTime);
                if (inst is > 0.4 and < 7) Rate = Math.Clamp(Rate * 0.7 + inst * 0.3, 0.8, 5);
            }
            _pos = cur.LastLyric;
            _posTime = now;
        }

        int next = NextOf(Current);

        // 2) já começou a cantar o próximo slide (passou sem a antecedência perceber)
        if (next >= 0)
        {
            var nx = Align(h, _slides[next]);
            if (nx.Score >= 1.8 && nx.Matched >= 2 && nx.Score > cur.Score + 0.5 && nx.LastHeard >= n - 2
                && nx.LastLyric < Math.Max(3, _slides[next].Count * 2 / 3))
                return MoveTo(next, nx.LastLyric, now);
        }

        // 3) foi para outra parte (refrão de novo, ponte, voltou um verso)
        if (now - _changedAt > 1.5)
        {
            int best = -1;
            Alignment bestA = default;
            for (int k = 0; k < _slides.Length; k++)
            {
                if (k == Current) continue; // o seguinte entra também: a antecedência pode ter ido para o slide errado
                var a = Align(h, _slides[k]);
                if ((a.Strong < 3 && a.Matched < 4) || a.Score < 2.8 || a.LastHeard < n - 2) continue;
                if (a.Score < cur.Score + 1.0) continue;
                // mesmo texto em dois slides (refrão escrito duas vezes): vale o mais perto, para frente
                if (best < 0 || a.Score > bestA.Score + 0.01
                    || (Math.Abs(a.Score - bestA.Score) <= 0.01 && Forward(k) < Forward(best)))
                { best = k; bestA = a; }
            }
            if (best >= 0)
            {
                if (_pos >= _slides[Current].Count * 0.6) _learned[Current] = best;
                return MoveTo(best, bestA.LastLyric, now);
            }
        }

        // 4) antecedência: faltando menos que o tempo escolhido, mostra o próximo
        if (next >= 0 && _pos >= 0 && _slides[Current].Count > 0)
        {
            int remaining = _slides[Current].Count - 1 - _pos;
            if (remaining <= 0 || remaining / Rate <= Anticipation)
                return MoveTo(next, -1, now);
        }
        return null;
    }

    /// <summary>Slide que vem depois: o que já se viu nesta execução (refrão repetido) ou o seguinte.</summary>
    int NextOf(int slide)
    {
        if (_learned.TryGetValue(slide, out int learned)) return learned;
        return slide + 1 < _slides.Length ? slide + 1 : -1;
    }

    int Forward(int k) => (k - Current + _slides.Length) % _slides.Length;

    int MoveTo(int slide, int pos, double now)
    {
        Current = slide;
        _pos = pos;
        _posTime = now;
        _changedAt = now;
        // o que já foi ouvido era do slide anterior: não pode puxar de volta
        _heard.Clear();
        _ignore = _partial.Count;
        return slide;
    }

    readonly record struct Alignment(double Score, int Matched, int Strong, int LastHeard, int LastLyric);

    /// <summary>
    /// Compara as palavras ouvidas com as de um slide, na ordem (subsequência comum, com tolerância a erros).
    /// Palavras mais recentes e mais longas valem mais. Diz também onde no slide está a última palavra ouvida.
    /// </summary>
    static Alignment Align(List<string> heard, List<string> lyric)
    {
        int n = heard.Count, m = lyric.Count;
        if (m == 0) return new(0, 0, 0, -1, -1);
        var dp = new double[n + 1, m + 1];
        var w = new double[n];
        for (int i = 0; i < n; i++) w[i] = VoiceWords.Weight(heard[i]) * (0.6 + 0.4 * (i + 1) / n);
        for (int i = 1; i <= n; i++)
            for (int j = 1; j <= m; j++)
            {
                double best = Math.Max(dp[i - 1, j], dp[i, j - 1]);
                if (VoiceWords.Match(heard[i - 1], lyric[j - 1])) best = Math.Max(best, dp[i - 1, j - 1] + w[i - 1]);
                dp[i, j] = best;
            }

        // volta pelo caminho: conta as palavras casadas e acha a mais recente (na posição mais cedo do slide)
        int matched = 0, strong = 0, lastHeard = -1, lastLyric = -1;
        int a = n, b = m;
        while (a > 0 && b > 0)
        {
            if (dp[a, b] == dp[a, b - 1]) { b--; continue; }
            if (VoiceWords.Match(heard[a - 1], lyric[b - 1]) && Math.Abs(dp[a, b] - (dp[a - 1, b - 1] + w[a - 1])) < 1e-9)
            {
                matched++;
                if (heard[a - 1].Length >= 4) strong++;
                if (lastHeard < 0) { lastHeard = a - 1; lastLyric = b - 1; }
                a--; b--;
                continue;
            }
            a--;
        }
        return new(dp[n, m], matched, strong, lastHeard, lastLyric);
    }
}

/// <summary>
/// Converte o som do microfone (qualquer taxa, 1 ou mais canais, float) para o que o reconhecedor
/// usa: 16 kHz, mono, 16 bits. Faz a média das amostras de cada pedaço (filtra o agudo sem custo).
/// </summary>
sealed class VoiceResampler
{
    public const int Rate = 16000;
    readonly int _srcRate;
    long _phase;
    double _sum;
    int _count;

    public VoiceResampler(int sourceRate) => _srcRate = Math.Max(1, sourceRate);

    /// <summary>Recebe amostras mono (−1..1) e devolve PCM 16 bits little-endian a 16 kHz.</summary>
    public byte[] Push(ReadOnlySpan<float> mono)
    {
        var output = new List<byte>(mono.Length * 2 * Rate / _srcRate + 4);
        foreach (float s in mono)
        {
            _sum += s;
            _count++;
            _phase += Rate;
            // taxa menor que 16 kHz: repete a amostra; maior: tira a média do pedaço
            while (_phase >= _srcRate)
            {
                _phase -= _srcRate;
                double v = _count > 0 ? _sum / _count : 0;
                short pcm = (short)Math.Clamp(Math.Round(v * 32767), -32768, 32767);
                output.Add((byte)(pcm & 0xFF));
                output.Add((byte)((pcm >> 8) & 0xFF));
                if (_srcRate >= Rate) { _sum = 0; _count = 0; }
            }
            if (_srcRate < Rate) { _sum = 0; _count = 0; }
        }
        return output.ToArray();
    }
}
