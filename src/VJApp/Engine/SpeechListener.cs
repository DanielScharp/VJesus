using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text.Json;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using VJApp.Model;

namespace VJApp.Engine;

/// <summary>
/// Ouve uma entrada de áudio (microfone, mesa de som) e transforma o canto em texto, sem internet
/// (Vosk, modelo pequeno de português, ~50 MB de memória). O som é capturado numa thread do Windows e
/// reconhecido em outra; se o PC não der conta, os pedaços mais antigos são descartados para o texto
/// não atrasar. Nada aqui pode derrubar o programa: qualquer problema vira o evento <see cref="Failed"/>.
/// </summary>
sealed class SpeechListener : IDisposable
{
    /// <summary>Texto reconhecido: final = a frase terminou; senão é a frase parcial (ainda pode mudar).</summary>
    public event Action<string, bool>? Heard;
    /// <summary>A entrada parou (microfone desconectado, erro do reconhecedor). O texto é para mostrar na tela.</summary>
    public event Action<string>? Failed;

    /// <summary>Volume da entrada (0..1), para o medidor na tela.</summary>
    public float Level => _level;
    public string DeviceName { get; }

    readonly global::Vosk.Model _model;
    readonly WasapiCapture _capture;
    readonly VoiceResampler _resampler;
    readonly BlockingCollection<byte[]> _queue = new(boundedCapacity: 25); // ~2,5 s de som
    readonly Thread _worker;
    readonly CancellationTokenSource _stop = new();
    volatile float _level;
    volatile string? _vocabulary;     // JSON da gramática pedida (null = todas as palavras)
    bool _failed;

    static int _logOff;

    /// <summary>Carrega o modelo de voz (demora 1–3 s; chame fora da thread da tela).</summary>
    public static global::Vosk.Model LoadModel(string dir)
    {
        if (Interlocked.Exchange(ref _logOff, 1) == 0) global::Vosk.Vosk.SetLogLevel(-1);
        return new global::Vosk.Model(dir);
    }

    /// <summary>Entradas de áudio ativas do Windows (id, nome).</summary>
    public static List<(string Id, string Name)> Devices()
    {
        var list = new List<(string, string)>();
        try
        {
            using var en = new MMDeviceEnumerator();
            foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
                using (d) list.Add((d.ID, d.FriendlyName));
        }
        catch { /* sem serviço de áudio: lista vazia */ }
        return list;
    }

    /// <param name="deviceId">null ou não encontrada = entrada padrão do Windows.</param>
    public SpeechListener(global::Vosk.Model model, string? deviceId, string? vocabularyJson)
    {
        _model = model;
        _vocabulary = vocabularyJson;
        using var en = new MMDeviceEnumerator();
        MMDevice? device = null;
        if (!string.IsNullOrEmpty(deviceId))
            try { device = en.GetDevice(deviceId); if (device.State != DeviceState.Active) device = null; } catch { device = null; }
        device ??= en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
        DeviceName = device.FriendlyName;

        _capture = new WasapiCapture(device, true, 100);
        var fmt = _capture.WaveFormat;
        _resampler = new VoiceResampler(fmt.SampleRate);
        _capture.DataAvailable += OnData;
        _capture.RecordingStopped += (_, e) =>
        {
            if (!_stop.IsCancellationRequested)
                Fail(e.Exception != null ? $"a entrada de áudio parou ({e.Exception.Message})" : "a entrada de áudio parou");
        };

        _worker = new Thread(Recognize) { IsBackground = true, Name = "VJesus voz", Priority = ThreadPriority.BelowNormal };
        _worker.Start();
        try { _capture.StartRecording(); }
        catch { _stop.Cancel(); _capture.Dispose(); throw; }
    }

    /// <summary>Troca as palavras que o reconhecedor procura (a música que entrou no ar). null = qualquer palavra.</summary>
    public void SetVocabulary(IReadOnlyCollection<string>? words) =>
        _vocabulary = words == null || words.Count == 0 ? null : JsonSerializer.Serialize(words.Append("[unk]"));

    void OnData(object? sender, WaveInEventArgs e)
    {
        try
        {
            var fmt = _capture.WaveFormat;
            int channels = Math.Max(1, fmt.Channels);
            int bytesPerSample = fmt.BitsPerSample / 8;
            var data = e.BufferSpan;
            int frames = data.Length / (bytesPerSample * channels);
            if (frames <= 0) return;
            var mono = new float[frames];
            bool isFloat = fmt.Encoding == WaveFormatEncoding.IeeeFloat
                || (fmt is WaveFormatExtensible ext && ext.SubFormat == AudioMediaSubtypes.MEDIASUBTYPE_IEEE_FLOAT);
            double sq = 0;
            for (int f = 0, o = 0; f < frames; f++)
            {
                float sum = 0;
                for (int c = 0; c < channels; c++, o += bytesPerSample)
                    sum += Sample(data.Slice(o, bytesPerSample), isFloat);
                float v = sum / channels;
                mono[f] = v;
                sq += v * v;
            }
            _level = (float)Math.Min(1, Math.Sqrt(sq / frames) * 4);
            var pcm = _resampler.Push(mono);
            if (pcm.Length == 0) return;
            // PC sem fôlego: joga fora o mais antigo para o reconhecimento acompanhar o canto
            while (!_queue.TryAdd(pcm)) _queue.TryTake(out _);
        }
        catch (Exception ex) { Fail("erro lendo o áudio: " + ex.Message); }
    }

    static float Sample(ReadOnlySpan<byte> b, bool isFloat) => b.Length switch
    {
        4 when isFloat => BinaryPrimitives.ReadSingleLittleEndian(b),
        4 => BinaryPrimitives.ReadInt32LittleEndian(b) / 2147483648f,
        3 => ((b[0] << 8 | b[1] << 16 | b[2] << 24) >> 8) / 8388608f,
        2 => BinaryPrimitives.ReadInt16LittleEndian(b) / 32768f,
        1 => (b[0] - 128) / 128f,
        _ => 0,
    };

    void Recognize()
    {
        global::Vosk.VoskRecognizer? rec = null;
        string? recVocabulary = "\0"; // força criar na primeira vez
        string lastPartial = "";
        try
        {
            foreach (var chunk in _queue.GetConsumingEnumerable(_stop.Token))
            {
                var wanted = _vocabulary;
                if (rec == null || wanted != recVocabulary)
                {
                    rec?.Dispose();
                    rec = wanted != null
                        ? new global::Vosk.VoskRecognizer(_model, VoiceResampler.Rate, wanted)
                        : new global::Vosk.VoskRecognizer(_model, VoiceResampler.Rate);
                    recVocabulary = wanted;
                    lastPartial = "";
                }
                if (rec.AcceptWaveform(chunk, chunk.Length))
                {
                    string text = ReadText(rec.Result(), "text");
                    lastPartial = "";
                    if (text.Length > 0) Heard?.Invoke(text, true);
                }
                else
                {
                    string partial = ReadText(rec.PartialResult(), "partial");
                    if (partial != lastPartial)
                    {
                        lastPartial = partial;
                        if (partial.Length > 0) Heard?.Invoke(partial, false);
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Fail("erro no reconhecimento de voz: " + ex.Message); }
        finally { rec?.Dispose(); }
    }

    static string ReadText(string json, string key)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty(key, out var v) ? (v.GetString() ?? "").Replace("[unk]", "").Trim() : "";
        }
        catch { return ""; }
    }

    void Fail(string message)
    {
        if (_failed) return;
        _failed = true;
        try { Failed?.Invoke(message); } catch { }
    }

    public void Dispose() => DisposeAndWait();

    /// <summary>Para tudo. true = o reconhecedor terminou (o modelo pode ser liberado com segurança).</summary>
    public bool DisposeAndWait()
    {
        _stop.Cancel();
        try { _capture.StopRecording(); } catch { }
        try { _capture.Dispose(); } catch { }
        bool done = _worker.Join(3000);
        if (done) _queue.Dispose();
        return done;
    }
}
