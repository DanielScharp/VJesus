using System.Diagnostics;
using Sdcb.FFmpeg.Raw;
using Vortice.DXGI;
using static Sdcb.FFmpeg.Raw.ffmpeg;

namespace VJApp.Engine;

/// <summary>
/// Quadro pronto para subir na GPU: BGRA (vídeo comum) ou blocos DXT/BC (HAP, sem descompactar na CPU).
/// </summary>
sealed class VideoFrame
{
    /// <summary>
    /// Folga depois da imagem: o FFmpeg escreve nesta memória por fora do .NET. Se ele passar do fim (formato ou
    /// tamanho de imagem que o conversor trata mal), a escrita cai aqui em vez de estragar a memória vizinha do
    /// programa, o que derrubava o VJesus inteiro alguns segundos depois ("fechou sem aviso", erro no coreclr.dll).
    /// </summary>
    const int GuardMin = 4096;
    const byte GuardByte = 0xA5;

    public VideoFrame(int bytes, int stride, int rows)
    {
        Bytes = bytes;
        Stride = stride;
        Rows = rows;
        // uma linha inteira de folga (o caso mais comum de passar do fim é escrever uma linha a mais)
        Pixels = new byte[bytes + Math.Max(GuardMin, stride)];
        Pixels.AsSpan(bytes).Fill(GuardByte);
    }

    /// <summary>Imagem + folga. Só os primeiros <see cref="Bytes"/> são a imagem.</summary>
    public readonly byte[] Pixels;
    /// <summary>Tamanho da imagem em bytes (sem a folga).</summary>
    public readonly int Bytes;
    /// <summary>Bytes por linha (de pixels ou de blocos 4×4).</summary>
    public readonly int Stride;
    /// <summary>Linhas (de pixels ou de blocos 4×4).</summary>
    public readonly int Rows;
    /// <summary>Tempo de apresentação contínuo (cresce a cada volta do loop).</summary>
    public double Time;

    /// <summary>
    /// Confere se a escrita passou do fim da imagem. Devolve quantos bytes da folga foram mexidos (0 = tudo certo)
    /// e refaz a folga para a próxima conferência.
    /// </summary>
    public int CheckGuard()
    {
        var guard = Pixels.AsSpan(Bytes);
        int last = guard.LastIndexOfAnyExcept(GuardByte);
        if (last < 0) return 0;
        guard.Fill(GuardByte);
        return last + 1;
    }
}

/// <summary>
/// Lê um arquivo de vídeo (ou câmera) com FFmpeg numa thread própria e entrega quadros para o render
/// thread. HAP vai direto para a GPU em blocos DXT; os demais codecs são decodificados para BGRA.
/// Se o arquivo tiver áudio, ele é convertido para float estéreo 48 kHz e fica num buffer para o mixer.
/// Toca em loop; suporta pausa e seek.
/// </summary>
sealed unsafe class VideoPlayer : IDisposable
{
    const int QueueSize = 4;
    const int AVERROR_EOF = -541478725;
    const int AVERROR_EAGAIN = -11;
    const int SWS_BILINEAR = 2;
    const int AVSEEK_FLAG_BACKWARD = 1;
    const long NoPts = long.MinValue; // AV_NOPTS_VALUE

    public const int AudioRate = 48000;

    public string FilePath { get; }
    public string CodecName { get; }
    /// <summary>Tamanho da imagem entregue ao motor (vídeos maiores que 1920 px num lado são reduzidos).</summary>
    public int Width { get; }
    public int Height { get; }
    /// <summary>Tamanho original do arquivo.</summary>
    public int SourceWidth { get; }
    public int SourceHeight { get; }
    /// <summary>
    /// Maior lado entregue ao motor. A composição tem 1920×1080: um vídeo 4K reduzido para 1920 no
    /// lado maior fica com a mesma nitidez na tela e pesa 4 vezes menos para copiar para a placa de vídeo.
    /// </summary>
    const int MaxSide = 1920;
    public double Duration { get; }
    public double FrameRate { get; }
    /// <summary>Câmera/dispositivo ao vivo (sem duração; sempre mostra o quadro mais novo).</summary>
    public bool IsLive { get; }
    /// <summary>Câmera pela rede (endereço RTSP/SRT/HTTP ou celular): quando a conexão cai, <see cref="Ended"/> fica true.</summary>
    public bool IsNetwork { get; }
    /// <summary>A câmera da rede parou de mandar imagem (conexão caiu): quem abriu deve abrir de novo.</summary>
    public bool Ended => _ended;
    volatile bool _ended;
    /// <summary>Guardado para o coletor de lixo não liberar o callback enquanto o FFmpeg pode chamá-lo.</summary>
    AVIOInterruptCB_callback? _interrupt;
    /// <summary>Formato da textura: B8G8R8A8 (BGRA), BC1/BC3/BC7 (HAP direto na GPU) ou R8 (luminância do NV12).</summary>
    public Format TextureFormat { get; } = Format.B8G8R8A8_UNorm;
    public HapColor Color { get; } = HapColor.Rgb;
    /// <summary>
    /// NV12 (Color == Nv12): o quadro vem em YUV, como sai do decoder, e a placa de vídeo converte para RGB no shader.
    /// Converter para BGRA no processador (swscale) era a parte mais cara de tocar vídeo num PC fraco; assim a CPU só
    /// copia (ou reduz) os planos, e sobe 1,5 byte por pixel para a placa em vez de 4.
    /// </summary>
    public bool IsNv12 => Color == HapColor.Nv12;
    /// <summary>Conversão de cor para o shader (NV12): bit 0 = BT.709 (senão BT.601), bit 1 = faixa completa 0–255 (senão 16–235).</summary>
    public int YuvMatrix => Volatile.Read(ref _yuvMatrix);
    int _yuvMatrix;
    /// <summary>Conversão de cor na placa de vídeo (NV12 → RGB no shader). Desligada, volta ao BGRA no processador.
    /// Vem de Menu → Desempenho do vídeo e vale para os vídeos que começarem a tocar depois.</summary>
    public static volatile bool GpuColor = true;
    /// <summary>Tamanho da textura (HAP arredonda para múltiplos de 4).</summary>
    public int TextureWidth { get; }
    public int TextureHeight { get; }
    public bool HasAudio => _audioCodec != null;
    /// <summary>Quantas vezes faltou áudio para a placa de som (todas as layers; só para medir).</summary>
    public static int AudioUnderruns;
    public static string? LastUnderrun;

    AVFormatContext* _fmt;
    AVCodecContext* _codec;
    SwsContext* _sws;
    int _swsFormat = -1;
    /// <summary>Tamanho de entrada para o qual o conversor (swscale) foi criado.</summary>
    int _swsWidth, _swsHeight;
    /// <summary>Formato que o swscale entrega: BGRA ou NV12.</summary>
    AVPixelFormat _dstFormat = AVPixelFormat.Bgra;
    /// <summary>Quadro na memória para onde vai a imagem decodificada pela placa.</summary>
    AVFrame* _swFrame;

    /// <summary>
    /// Onde os vídeos novos são decodificados: "auto" (placa de vídeo quando ela aceita o formato,
    /// senão o processador), "gpu" (mesmo que "auto", mas avisa quando não deu) ou "cpu" (só o processador).
    /// Vale para os vídeos abertos depois da troca.
    /// </summary>
    public static volatile string DecodeMode = "auto";

    /// <summary>Este vídeo está sendo decodificado pela placa de vídeo.</summary>
    public bool HardwareDecode { get; }

    /// <summary>Liga a decodificação D3D11VA (Windows 8+, qualquer placa com DirectX 11) se o codec tiver.</summary>
    bool TryHardware(AVCodec* decoder)
    {
        const AVHWDeviceType D3D11 = (AVHWDeviceType)7; // AV_HWDEVICE_TYPE_D3D11VA
        const int HwDeviceCtx = 1;                       // AV_CODEC_HW_CONFIG_METHOD_HW_DEVICE_CTX
        bool supported = false;
        for (int i = 0; ; i++)
        {
            var cfg = avcodec_get_hw_config(decoder, i);
            if (cfg == null) break;
            if (cfg->device_type == D3D11 && (cfg->methods & HwDeviceCtx) != 0) { supported = true; break; }
        }
        if (!supported) return false;
        AVBufferRef* device = null;
        if (av_hwdevice_ctx_create(&device, D3D11, null, null, 0) < 0 || device == null) return false;
        _codec->hw_device_ctx = device; // o codec fica dono da referência
        return true;
    }
    readonly int _stream;
    readonly AVRational _timeBase;
    readonly long _startPts;
    readonly bool _hap;

    // áudio
    readonly int _audioStream = -1;
    AVCodecContext* _audioCodec;
    SwrContext* _swr;
    readonly float[] _audioRing = new float[AudioRate * 2 * 2]; // 2 s estéreo
    /// <summary>
    /// O áudio tem sua própria leitura do arquivo e sua própria thread: se o computador não der conta de
    /// decodificar o vídeo na velocidade certa (4K num PC fraco), a imagem pula quadros mas o som não falha.
    /// </summary>
    AVFormatContext* _afmt;
    Thread? _audioThread;
    double _audioSeek = -1;
    /// <summary>Quanto som fica decodificado à frente (o anel guarda 2 s).</summary>
    const int AudioAhead = AudioRate * 2; // 1 s estéreo
    int _audioRead, _audioCount;

    /// <summary>Leitura do arquivo. Imagem parada: termina depois do primeiro quadro; vinda do cache, nem existe.</summary>
    readonly Thread? _thread;
    /// <summary>Imagem parada: o quadro entregue (vai para o cache quando a leitura termina).</summary>
    VideoFrame? _stillFrame;
    volatile bool _running = true;

    // fila de quadros prontos e quadros livres
    readonly object _lock = new();
    readonly Queue<VideoFrame> _ready = new();
    readonly Stack<VideoFrame> _free = new();

    // relógio de reprodução (tempo contínuo; posição = tempo % duração)
    readonly Stopwatch _clock = new();
    double _clockBase;
    double _seekTarget = -1;
    int _loops;
    bool _stillShown;

    static readonly string[] StillExtensions = [".png", ".jpg", ".jpeg", ".bmp", ".webp", ".tif", ".tiff"];
    /// <summary>Imagem parada (png, jpg...): mostra um quadro e segura, sem loop.</summary>
    public bool IsStill => !IsLive && StillExtensions.Contains(Path.GetExtension(FilePath).ToLowerInvariant());

    public bool Playing => _clock.IsRunning;

    double _speed = 1;
    /// <summary>Tempo do clip agora (com a velocidade do clip). Chamar com _lock.</summary>
    double ClockNow => _clockBase + _clock.Elapsed.TotalSeconds * _speed;

    /// <summary>Velocidade de reprodução do clip (1 = normal). Fora de 1 o som do clip fica mudo.</summary>
    public double Speed
    {
        get { lock (_lock) return _speed; }
        set
        {
            lock (_lock)
            {
                double now = ClockNow;
                _speed = Math.Clamp(value, 0.05, 8);
                _clockBase = now;
                if (_clock.IsRunning) _clock.Restart(); else _clock.Reset();
            }
        }
    }

    /// <summary>No fim do arquivo, para no último quadro em vez de repetir.</summary>
    public volatile bool HoldAtEnd;

    // trecho que toca (pontos de corte): de _in até _out; o loop volta para _in
    double _in, _out;
    volatile bool _hitOut;
    double End => _out > 0 && _out <= Duration ? _out : Duration;
    double LoopLength => Math.Max(0.05, End - _in);

    /// <summary>Pontos de entrada e saída do clip (segundos; saída 0 = até o fim).</summary>
    public void SetRange(double inPoint, double outPoint)
    {
        if (IsLive || IsStill || Duration <= 0) return;
        double a = Math.Clamp(inPoint, 0, Math.Max(0, Duration - 0.1));
        double b = outPoint <= 0 ? 0 : Math.Clamp(outPoint, a + 0.1, Duration);
        bool changed;
        lock (_lock) { changed = a != _in || b != _out; _in = a; _out = b; }
        if (!changed) return;
        double pos = Position;
        if (pos < a - 0.01 || pos > End + 0.01 || (a > 0 && _clockBase == 0 && pos < a + 0.05)) Seek(a);
    }

    public double InPoint { get { lock (_lock) return _in; } }
    public double OutPoint { get { lock (_lock) return End; } }

    /// <summary>Volta para a entrada e pausa.</summary>
    public void Stop()
    {
        Pause();
        Seek(InPoint);
    }

    static bool _devicesRegistered;

    static void RegisterDevices()
    {
        if (_devicesRegistered) return;
        avdevice_register_all();
        _devicesRegistered = true;
    }

    /// <summary>Câmeras e entradas de vídeo do Windows (DirectShow): webcams, placas de captura, Câmera Virtual do OBS.</summary>
    public static List<string> ListCameras()
    {
        RegisterDevices();
        var names = new List<string>();
        AVDeviceInfoList* list = null;
        if (avdevice_list_input_sources(av_find_input_format("dshow"), null, null, &list) >= 0 && list != null)
        {
            for (int i = 0; i < list->nb_devices; i++)
            {
                var dev = list->devices[i];
                bool video = false;
                for (int k = 0; k < dev->nb_media_types; k++) video |= dev->media_types[k] == AVMediaType.Video;
                if (video) names.Add(new string((sbyte*)dev->device_description));
            }
            avdevice_free_list_devices(&list);
        }
        // a lista do FFmpeg às vezes vem vazia (ex.: Câmera Virtual do OBS); o DirectShow sempre sabe
        foreach (var n in DirectShowDevices.VideoInputs())
            if (!names.Contains(n)) names.Add(n);
        return names;
    }

    /// <param name="path">Arquivo de vídeo, ou nome do dispositivo quando <paramref name="liveDevice"/> é true.</param>
    /// <param name="captureSize">Câmera/placa: resolução pedida ("1920x1080"); null = padrão do aparelho.</param>
    /// <param name="captureFps">Câmera/placa: quadros por segundo pedidos; null = padrão.</param>
    public VideoPlayer(string path, bool liveDevice = false, string? captureSize = null, int? captureFps = null, string? decodeMode = null)
    {
        FilePath = path;
        IsLive = liveDevice;
        // imagem parada já aberta há pouco: usa o quadro pronto (sem FFmpeg, sem thread, sem memória nova)
        if (IsStill && StillCache.TryGet(path) is { } cached)
        {
            CodecName = cached.CodecName;
            SourceWidth = cached.SourceWidth;
            SourceHeight = cached.SourceHeight;
            Width = TextureWidth = cached.Width;
            Height = TextureHeight = cached.Height;
            Color = cached.Color;
            TextureFormat = cached.TextureFormat;
            FrameRate = 30;
            _stream = -1;
            cached.Frame.Time = 0;
            _ready.Enqueue(cached.Frame);
            return;
        }
        AVFormatContext* fmt = null;
        if (liveDevice && VJApp.Model.NetCamera.IsUrl(path))
        {
            // câmera pela rede (celular, câmera IP, DroidCam, RTSP/SRT/HTTP): pode demorar ou cair; o callback de
            // interrupção deixa fechar a qualquer hora sem esperar o tempo limite da rede
            IsNetwork = true;
            _interrupt = _ => _running ? 0 : 1;
            fmt = avformat_alloc_context();
            fmt->interrupt_callback.callback = _interrupt;
            AVDictionary* opts = null;
            foreach (var (key, value) in VJApp.Model.NetCamera.OpenOptions(path)) av_dict_set(&opts, key, value, 0);
            var hint = VJApp.Model.NetCamera.FormatHint(path);
            int r = avformat_open_input(&fmt, path, hint != null ? av_find_input_format(hint) : null, &opts);
            av_dict_free(&opts);
            Check(r, $"abrir a câmera {VJApp.Model.NetCamera.DisplayName(path)}");
        }
        else if (liveDevice)
        {
            RegisterDevices();
            // Câmera Virtual do OBS: pede NV12 na resolução do próprio OBS (os outros formatos chegavam verdes)
            int r = -1;
            foreach (var options in VJApp.Model.CaptureOptions.For(path, captureSize, captureFps))
            {
                AVDictionary* opts = null;
                av_dict_set(&opts, "rtbufsize", "256M", 0);
                foreach (var (key, value) in options) av_dict_set(&opts, key, value, 0);
                fmt = null;
                r = avformat_open_input(&fmt, "video=" + path, av_find_input_format("dshow"), &opts);
                av_dict_free(&opts);
                if (r >= 0) break;
            }
            Check(r, $"abrir a câmera {path}");
        }
        else
        {
            Check(avformat_open_input(&fmt, path, null, null), "abrir arquivo");
        }
        _fmt = fmt;
        Check(avformat_find_stream_info(_fmt, null), "ler streams");

        AVCodec* decoder = null;
        _stream = av_find_best_stream(_fmt, AVMediaType.Video, -1, -1, &decoder, 0);
        Check(_stream, "achar stream de vídeo");

        var st = _fmt->streams[_stream];
        _timeBase = st->time_base;
        _startPts = st->start_time == NoPts ? 0 : st->start_time;
        CodecName = new string((sbyte*)decoder->name);
        SourceWidth = st->codecpar->width;
        SourceHeight = st->codecpar->height;
        // tamanho que não faz sentido (câmera da rede que ainda não mandou a configuração, dado estragado):
        // não abre, em vez de criar quadros de tamanho zero ou enormes
        if (SourceWidth <= 0 || SourceHeight <= 0 || SourceWidth > 8192 || SourceHeight > 8192)
            throw new InvalidOperationException($"tamanho de imagem inválido ({SourceWidth}×{SourceHeight})");
        Width = SourceWidth;
        Height = SourceHeight;
        // a do stream de vídeo: o arquivo inteiro pode durar mais quando o áudio é mais longo, e o vídeo ficaria parado no fim
        Duration = IsLive ? 0 : st->duration > 0 && st->duration != NoPts ? st->duration * Q(_timeBase) : _fmt->duration > 0 ? _fmt->duration / 1_000_000.0 : 0;
        FrameRate = st->avg_frame_rate.Den != 0 ? Q(st->avg_frame_rate) : 30;

        // HAP: lê o primeiro pacote para descobrir a variante; se suportada, pula o decoder do FFmpeg
        HapFrame.Info? hap = st->codecpar->codec_id == AVCodecID.Hap ? ProbeHap() : null;
        int framesBytes, stride, rows;
        if (hap != null)
        {
            _hap = true;
            TextureFormat = hap.Format;
            Color = hap.Color;
            TextureWidth = (SourceWidth + 3) / 4 * 4;
            TextureHeight = (SourceHeight + 3) / 4 * 4;
            stride = TextureWidth / 4 * hap.BlockBytes;
            rows = TextureHeight / 4;
            framesBytes = stride * rows;
            CodecName = "hap (GPU)";
        }
        else
        {
            _codec = avcodec_alloc_context3(decoder);
            Check(avcodec_parameters_to_context(_codec, st->codecpar), "configurar codec");
            // placa de vídeo (D3D11VA) quando a escolha permite e ela aceita o formato; senão, o processador
            string mode = decodeMode ?? DecodeMode;
            // automático: a placa só entra onde o processador sofre (maior que Full HD, ou HEVC/AV1/VP9);
            // um 1080p H.264 o processador abre sem esforço, e copiar da placa de volta custaria mais
            bool heavy = (long)SourceWidth * SourceHeight > 1920L * 1088 || CodecName is "hevc" or "av1" or "libdav1d" or "vp9";
            HardwareDecode = !IsLive && !IsStill && (mode == "gpu" || mode == "auto" && heavy) && TryHardware(decoder);
            _codec->thread_count = HardwareDecode ? 1 : 0; // na placa, mais threads só gastam memória
            if (IsNetwork)
            {
                // câmera da rede: threads por fatia (não por quadro), senão cada thread segura um quadro e soma atraso
                _codec->thread_type = 2; // FF_THREAD_SLICE
                _codec->flags |= 1 << 19; // AV_CODEC_FLAG_LOW_DELAY
            }
            Check(avcodec_open2(_codec, decoder, null), "abrir codec");
            // reduz na mesma passada que converte a cor (não custa a mais)
            double shrink = Math.Min(1, Math.Min((double)MaxSide / SourceWidth, (double)MaxSide / SourceHeight));
            if (shrink < 1)
            {
                Width = Math.Max(2, (int)Math.Round(SourceWidth * shrink / 2) * 2);
                Height = Math.Max(2, (int)Math.Round(SourceHeight * shrink / 2) * 2);
            }
            // a conversão de cor é criada no primeiro quadro: vindo da placa, o formato só é conhecido nessa hora
            // PNG/WebP/TIFF com transparência (e vídeos com alpha, ex.: ProRes 4444): o BGRA já sai com o alpha
            // do arquivo; o shader passa a usá-lo e as layers de baixo aparecem. Sem alpha, o swscale preenche 255.
            if (!HardwareDecode && HasAlpha(_codec->pix_fmt)) Color = HapColor.Rgba;
            // vídeo em YUV sem transparência (quase todos: H.264, HEVC, VP9, AV1, MPEG-2, câmeras): a cor é
            // convertida na placa de vídeo. Imagens paradas, vídeos com alpha, RGB e tamanhos ímpares seguem em BGRA.
            if (GpuColor && !IsStill && Color == HapColor.Rgb && Width % 2 == 0 && Height % 2 == 0
                && (HardwareDecode || IsPlainYuv(_codec->pix_fmt)))
            {
                Color = HapColor.Nv12;
                _dstFormat = AVPixelFormat.Nv12;
                TextureFormat = Format.R8_UNorm;
            }
            if (!HardwareDecode)
            {
                _sws = sws_getContext(SourceWidth, SourceHeight, _codec->pix_fmt, Width, Height, _dstFormat,
                    SWS_BILINEAR, null, null, null);
                if (_sws == null) throw new InvalidOperationException("Formato de pixel não suportado.");
                _swsFormat = (int)_codec->pix_fmt;
                _swsWidth = SourceWidth;
                _swsHeight = SourceHeight;
                if (IsNv12) _yuvMatrix = ChooseMatrix(_codec->colorspace, KeepRange(_sws) || _codec->color_range == AVColorRange.Jpeg, SourceHeight);
            }
            TextureWidth = Width;
            TextureHeight = Height;
            if (IsNv12)
            {
                // um bloco só: plano Y (largura × altura) e logo depois o UV intercalado (metade × metade, 2 bytes)
                stride = Width;
                rows = Height + Height / 2;
            }
            else
            {
                stride = Width * 4;
                rows = Height;
            }
            framesBytes = stride * rows;
        }
        // imagem parada: um quadro só (ela é decodificada uma vez e fica parada)
        for (int i = 0, n = IsStill ? 1 : QueueSize; i < n; i++) _free.Push(new VideoFrame(framesBytes, stride, rows));

        if (!IsLive) _audioStream = OpenAudio();

        _thread = new Thread(DecodeLoop) { IsBackground = true, Name = "Decode " + Path.GetFileName(path), Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        if (_audioStream >= 0)
        {
            _audioThread = new Thread(AudioLoop) { IsBackground = true, Name = "Audio " + Path.GetFileName(path), Priority = ThreadPriority.AboveNormal };
            _audioThread.Start();
        }
        // o relógio começa no primeiro quadro mostrado (TakeFrame): abrir o arquivo não "come" o começo do clip
    }

    /// <summary>Ainda não mostrou nenhum quadro (e ninguém pausou nem deu play manualmente).</summary>
    bool _autoStart = true;

    HapFrame.Info? ProbeHap()
    {
        AVPacket* pkt = av_packet_alloc();
        try
        {
            for (int i = 0; i < 50 && av_read_frame(_fmt, pkt) >= 0; i++)
            {
                if (pkt->stream_index == _stream)
                    return HapFrame.Probe(new ReadOnlySpan<byte>(pkt->data, pkt->size));
                av_packet_unref(pkt);
            }
            return null;
        }
        finally
        {
            av_packet_free(&pkt);
            av_seek_frame(_fmt, _stream, 0, AVSEEK_FLAG_BACKWARD);
        }
    }

    int OpenAudio()
    {
        AVCodec* dec = null;
        int index = av_find_best_stream(_fmt, AVMediaType.Audio, -1, _stream, &dec, 0);
        if (index < 0 || dec == null) return -1;
        try
        {
            AVFormatContext* afmt = null;
            Check(avformat_open_input(&afmt, FilePath, null, null), "abrir o áudio");
            _afmt = afmt;
            Check(avformat_find_stream_info(_afmt, null), "ler o áudio");
            if (index >= (int)_afmt->nb_streams) throw new InvalidOperationException("stream de áudio sumiu");
            _audioCodec = avcodec_alloc_context3(dec);
            Check(avcodec_parameters_to_context(_audioCodec, _afmt->streams[index]->codecpar), "configurar áudio");
            Check(avcodec_open2(_audioCodec, dec, null), "abrir áudio");

            AVChannelLayout outLayout;
            av_channel_layout_default(&outLayout, 2);
            SwrContext* swr = null;
            Check(swr_alloc_set_opts2(&swr, &outLayout, AVSampleFormat.Flt, AudioRate,
                &_audioCodec->ch_layout, _audioCodec->sample_fmt, _audioCodec->sample_rate, 0, null), "configurar conversão de áudio");
            Check(swr_init(swr), "iniciar conversão de áudio");
            _swr = swr;
            return index;
        }
        catch
        {
            // sem áudio não é erro: o vídeo toca mudo
            if (_audioCodec != null) { var c = _audioCodec; avcodec_free_context(&c); _audioCodec = null; }
            if (_afmt != null) { var a = _afmt; avformat_close_input(&a); _afmt = null; }
            return -1;
        }
    }

    /// <summary>Lê só o cabeçalho do arquivo (rápido, sem decodificar): tamanho, codec e quadros por segundo.</summary>
    public static (int Width, int Height, string Codec, double Fps)? Probe(string path)
    {
        AVFormatContext* fmt = null;
        if (avformat_open_input(&fmt, path, null, null) < 0) return null;
        try
        {
            if (avformat_find_stream_info(fmt, null) < 0) return null;
            AVCodec* dec = null;
            int s = av_find_best_stream(fmt, AVMediaType.Video, -1, -1, &dec, 0);
            if (s < 0) return null;
            var st = fmt->streams[s];
            string codec = dec != null ? new string((sbyte*)dec->name) : st->codecpar->codec_id.ToString().ToLowerInvariant();
            return (st->codecpar->width, st->codecpar->height, codec, st->avg_frame_rate.Den != 0 ? Q(st->avg_frame_rate) : 30);
        }
        finally { avformat_close_input(&fmt); }
    }
    static double Q(AVRational r) => r.Den == 0 ? 0 : (double)r.Num / r.Den;

    static void Check(int ret, string what)
    {
        if (ret >= 0) return;
        byte* buf = stackalloc byte[256];
        av_strerror(ret, buf, 256);
        throw new InvalidOperationException($"FFmpeg falhou ao {what}: {new string((sbyte*)buf)}");
    }

    // ---------- controle (chamado pela UI) ----------

    public double Position
    {
        get
        {
            lock (_lock)
            {
                double t = ClockNow;
                if (Duration <= 0) return t;
                if (HoldAtEnd) return Math.Min(t, End);
                return t < _in ? t : _in + (t - _in) % LoopLength;
            }
        }
    }

    public void Play() { lock (_lock) { _autoStart = false; _clock.Start(); } }
    public void Pause() { lock (_lock) { _autoStart = false; _clock.Stop(); } }

    public void Seek(double seconds)
    {
        // imagem parada: não há o que buscar, e o único quadro (talvez do cache, dividido com outros players)
        // não pode voltar para a fila de quadros livres
        if (IsStill) return;
        lock (_lock)
        {
            seconds = Math.Clamp(seconds, _in, Math.Max(_in, End - 0.001));
            _seekTarget = seconds;
            _audioSeek = seconds;
            _clockBase = seconds;
            if (_clock.IsRunning) _clock.Restart(); else _clock.Reset();
            while (_ready.Count > 0) _free.Push(_ready.Dequeue());
            _audioCount = 0;
            Monitor.PulseAll(_lock);
        }
    }

    // ---------- consumo (render thread e mixer de áudio) ----------

    /// <summary>Retorna o quadro que deve estar na tela agora, ou null se nada mudou.</summary>
    public VideoFrame? TakeFrame(VideoFrame? previous)
    {
        lock (_lock)
        {
            double now = ClockNow;
            VideoFrame? pick = null;
            while (_ready.Count > 0 && (_ready.Peek().Time <= now || pick == null && previous == null))
            {
                if (pick != null) _free.Push(pick);
                pick = _ready.Dequeue();
            }
            if (pick == null) return null;
            if (_autoStart) { _autoStart = false; _clock.Start(); }
            if (previous != null) _free.Push(previous);
            Monitor.PulseAll(_lock);
            return pick;
        }
    }

    /// <summary>Soma (com ganho) o áudio disponível em <paramref name="dest"/> (float estéreo intercalado).</summary>
    public void MixAudio(Span<float> dest, float gain)
    {
        if (!HasAudio || !Playing) return;
        lock (_lock)
        {
            int n = Math.Min(dest.Length, _audioCount);
            // faltou som no meio do vídeo (o decoder ficou para trás): conta para o diagnóstico de desempenho
            if (n < dest.Length && Position is var pos && pos > _in + 0.5 && pos < End - 0.3) { Interlocked.Increment(ref AudioUnderruns); LastUnderrun = Path.GetFileName(FilePath); }
            for (int i = 0; i < n; i++)
            {
                dest[i] += _audioRing[_audioRead] * (_speed == 1 ? gain : 0);
                _audioRead = (_audioRead + 1) % _audioRing.Length;
            }
            _audioCount -= n;
        }
    }

    // ---------- decodificação ----------

    void DecodeLoop()
    {
        AVPacket* pkt = av_packet_alloc();
        AVFrame* frame = av_frame_alloc();
        try
        {
            double dropBefore = -1;
            while (_running && !_ended)
            {
                // seek pendente?
                double target;
                lock (_lock) { target = _seekTarget; _seekTarget = -1; }
                if (target >= 0)
                {
                    long ts = (long)(target / Q(_timeBase));
                    av_seek_frame(_fmt, _stream, ts, AVSEEK_FLAG_BACKWARD);
                    if (_codec != null) avcodec_flush_buffers(_codec);
                    lock (_lock) _loops = 0; // o áudio busca sozinho, na thread dele
                    _stillShown = false;
                    dropBefore = target - 0.5 / FrameRate;
                }

                int ret = av_read_frame(_fmt, pkt);
                if (ret < 0 && IsNetwork && ret != AVERROR_EAGAIN)
                {
                    // conexão caiu ou o tempo limite passou: segura o último quadro e avisa para reabrir
                    _ended = true;
                    break;
                }
                if (ret < 0 && IsLive) { Thread.Sleep(5); continue; } // câmera sem quadro novo ainda
                if (_hitOut && ret >= 0) { av_packet_unref(pkt); ret = AVERROR_EOF; } // ponto de saída = fim do trecho
                if (ret == AVERROR_EOF && IsStill && _stillShown) { FinishStill(); return; } // imagem parada: já entregou o quadro
                if (ret == AVERROR_EOF)
                {
                    // fim do arquivo: drena o decoder e volta para o início (loop)
                    if (_codec != null)
                    {
                        avcodec_send_packet(_codec, null);
                        while (avcodec_receive_frame(_codec, frame) >= 0) Deliver(frame, ref dropBefore);
                        avcodec_flush_buffers(_codec);
                    }
                    if (IsStill) { _stillShown = true; continue; }
                    _hitOut = false;
                    if (HoldAtEnd)
                    {
                        // "parar no fim": segura o último quadro até alguém voltar o clip (seek) ou mudar para repetir
                        while (_running && HoldAtEnd && Volatile.Read(ref _seekTarget) < 0) Thread.Sleep(20);
                        if (Volatile.Read(ref _seekTarget) >= 0) continue;
                    }
                    // volta para a entrada do trecho (o começo do arquivo, sem pontos de corte)
                    double from;
                    lock (_lock) { from = _in; _loops++; }
                    av_seek_frame(_fmt, _stream, (long)(from / Q(_timeBase)), AVSEEK_FLAG_BACKWARD);
                    if (from > 0) dropBefore = from - 0.5 / FrameRate;
                    continue;
                }
                if (ret < 0) { Thread.Sleep(5); continue; }

                if (pkt->stream_index == _stream)
                {
                    if (_hap)
                    {
                        DeliverHap(pkt, ref dropBefore);
                    }
                    else if (avcodec_send_packet(_codec, pkt) >= 0)
                    {
                        while (_running && avcodec_receive_frame(_codec, frame) >= 0)
                            Deliver(frame, ref dropBefore);
                    }
                }
                // o áudio é lido por outra thread, numa segunda abertura do arquivo (AudioLoop)
                av_packet_unref(pkt);
            }
        }
        catch (Exception ex)
        {
            // arquivo com defeito, decodificação na placa que falhou...: o clip para, o programa continua
            if (IsNetwork) _ended = true; // câmera da rede: é reaberta
            else VJApp.Program.LogError("vídeo " + Path.GetFileName(FilePath), ex);
        }
        finally
        {
            av_frame_free(&frame);
            av_packet_free(&pkt);
        }
    }

    /// <summary>Pega um quadro livre para escrever (ou null se o player está parando/buscando).</summary>
    VideoFrame? AcquireSlot(double t)
    {
        lock (_lock)
        {
            if (IsLive)
            {
                // ao vivo: nunca espera; se a fila encheu, reaproveita o quadro mais antigo (menos atraso)
                var s = _free.Count > 0 ? _free.Pop() : _ready.Count > 0 ? _ready.Dequeue() : null;
                if (s != null) s.Time = ClockNow;
                return s;
            }
            while (_running && _free.Count == 0 && _seekTarget < 0) Monitor.Wait(_lock, 50);
            if (!_running || _seekTarget >= 0) return null;
            var slot = _free.Pop();
            slot.Time = t + _loops * LoopLength;
            return slot;
        }
    }

    void Publish(VideoFrame slot)
    {
        lock (_lock)
        {
            if (_seekTarget >= 0) { _free.Push(slot); return; }
            _ready.Enqueue(slot);
        }
    }

    /// <summary>YUV de 3 componentes, sem alpha, sem paleta e sem RGB (yuv420p, nv12, yuvj422p, p010...): vai para o shader.</summary>
    static bool IsPlainYuv(AVPixelFormat fmt)
    {
        const ulong Pal = 1UL << 1, Rgb = 1UL << 5, Alpha = 1UL << 7, Bayer = 1UL << 8, Float = 1UL << 9;
        var desc = av_pix_fmt_desc_get(fmt);
        return desc != null && desc->nb_components == 3 && (desc->flags & (Pal | Rgb | Alpha | Bayer | Float)) == 0;
    }

    /// <summary>
    /// Matriz de cor do vídeo para o shader. Sem informação no arquivo, vale a regra usual: HD (720p ou mais) é BT.709,
    /// SD é BT.601. <paramref name="full"/>: faixa completa 0–255 (câmeras, MJPEG, "yuvj"); senão 16–235.
    /// </summary>
    static int ChooseMatrix(AVColorSpace space, bool full, int height)
    {
        bool bt709 = space switch
        {
            AVColorSpace.Bt709 or AVColorSpace.Bt2020Ncl or AVColorSpace.Bt2020Cl => true,
            AVColorSpace.Bt470bg or AVColorSpace.Smpte170m or AVColorSpace.Smpte240m or AVColorSpace.Fcc => false,
            _ => height >= 720,
        };
        return (bt709 ? 1 : 0) | (full ? 2 : 0);
    }

    /// <summary>
    /// YUV → NV12 sem mexer na faixa de valores: o swscale converteria 0–255 para 16–235 em alguns formatos e não em
    /// outros; deixando igual, quem converte é o shader, sabendo qual é. Devolve true quando a faixa é a completa.
    /// </summary>
    static bool KeepRange(SwsContext* sws)
    {
        int* inv, table;
        int srcRange, dstRange, brightness, contrast, saturation;
        if (sws_getColorspaceDetails(sws, &inv, &srcRange, &table, &dstRange, &brightness, &contrast, &saturation) < 0) return false;
        if (srcRange != dstRange) sws_setColorspaceDetails(sws, inv, srcRange, table, srcRange, brightness, contrast, saturation);
        return srcRange != 0;
    }

    /// <summary>O formato de pixel tem canal alpha (rgba, ya8, pal8 com transparência, yuva...).</summary>
    static bool HasAlpha(AVPixelFormat fmt)
    {
        const ulong AV_PIX_FMT_FLAG_ALPHA = 1UL << 7;
        var desc = av_pix_fmt_desc_get(fmt);
        return desc != null && (desc->flags & AV_PIX_FMT_FLAG_ALPHA) != 0;
    }

    double PtsToSeconds(long pts) => pts == NoPts ? 0 : (pts - _startPts) * Q(_timeBase);

    void Deliver(AVFrame* frame, ref double dropBefore)
    {
        double t = PtsToSeconds(frame->best_effort_timestamp);
        if (t < dropBefore) return; // quadros antes do ponto de seek
        if (_out > 0 && t >= _out) { _hitOut = true; return; } // passou do ponto de saída
        dropBefore = -1;
        if (SkipLate(t)) return;

        var slot = AcquireSlot(t);
        if (slot == null) return;
        var decoded = frame; // a cópia da placa não traz a informação de cor: ela é lida do quadro original
        if (frame->hw_frames_ctx != null)
        {
            // quadro decodificado na placa: copia para a memória (NV12, metade do tamanho do BGRA) e converte
            if (_swFrame == null) _swFrame = av_frame_alloc();
            av_frame_unref(_swFrame);
            if (av_hwframe_transfer_data(_swFrame, frame, 0) < 0) { lock (_lock) _free.Push(slot); return; }
            _swFrame->pts = frame->pts;
            frame = _swFrame;
        }
        // o quadro precisa ter o tamanho que o conversor espera: um quadro maior ou menor fazia o swscale ler fora da
        // memória do quadro e derrubava o programa inteiro (iPhone pela rede). Câmera da rede: reabre no tamanho novo.
        int fw = frame->width, fh = frame->height;
        if (fw <= 0 || fh <= 0) { lock (_lock) _free.Push(slot); return; }
        if (IsNetwork && (fw != SourceWidth || fh != SourceHeight))
        {
            lock (_lock) _free.Push(slot);
            _ended = true;
            return;
        }
        if (_sws == null || _swsFormat != frame->format || fw != _swsWidth || fh != _swsHeight)
        {
            if (_sws != null) sws_freeContext(_sws);
            // a saída continua do mesmo tamanho (os quadros da fila e a textura já existem)
            _sws = sws_getContext(fw, fh, (AVPixelFormat)frame->format, Width, Height, _dstFormat,
                SWS_BILINEAR, null, null, null);
            _swsFormat = frame->format;
            _swsWidth = fw;
            _swsHeight = fh;
            if (_sws == null) { lock (_lock) _free.Push(slot); return; }
            if (IsNv12) Volatile.Write(ref _yuvMatrix, ChooseMatrix(decoded->colorspace, KeepRange(_sws) || decoded->color_range == AVColorRange.Jpeg, SourceHeight));
        }
        fixed (byte* dst = slot.Pixels)
        {
            // NV12: plano Y e, logo abaixo dele no mesmo bloco, o plano UV (mesma largura em bytes)
            byte*[] dstData = [dst, IsNv12 ? dst + Width * Height : null, null, null];
            int[] dstStride = IsNv12 ? [Width, Width, 0, 0] : [slot.Stride, 0, 0, 0];
            byte*[] srcData = [(byte*)frame->data[0], (byte*)frame->data[1], (byte*)frame->data[2], (byte*)frame->data[3]];
            int[] srcStride = [frame->linesize[0], frame->linesize[1], frame->linesize[2], frame->linesize[3]];
            if (IsNv12 && frame->format == (int)AVPixelFormat.Nv12 && fw == Width && fh == Height)
            {
                // NV12 do mesmo tamanho (Câmera Virtual do OBS, vídeo decodificado na placa): o swscale "só copia",
                // mas a cópia dele pula o plano UV do NV12 (o FFmpeg 7.1 trata o NV12 como se tivesse 3 planos e
                // ignora o segundo quando não há terceiro). Sem cor, a imagem ficava toda verde. Copia aqui mesmo,
                // linha por linha, o que ainda é mais leve.
                CopyPlane(srcData[0], srcStride[0], dstData[0], Width, Width, Height);
                CopyPlane(srcData[1], srcStride[1], dstData[1], Width, Width, Height / 2);
            }
            else sws_scale(_sws, srcData, srcStride, 0, fh, dstData, dstStride);
        }
        if (slot.CheckGuard() is var over and > 0) ReportOverrun(over, frame, fw, fh);
        if (IsStill) _stillFrame = slot;
        Publish(slot);
    }

    /// <summary>
    /// Imagem parada entregue: guarda o quadro no cache e libera o FFmpeg já (a thread termina em seguida).
    /// Antes a thread ficava acordando a cada 0,1 s com o arquivo e o decoder abertos enquanto a imagem estava no ar.
    /// </summary>
    void FinishStill()
    {
        if (_stillFrame is { } f && !_hap)
            StillCache.Add(FilePath, new StillCache.Entry(f, CodecName, SourceWidth, SourceHeight, Width, Height, Color, TextureFormat));
        if (_audioThread == null) FreeFFmpeg(); // (imagem não tem som; se tiver, o Dispose libera depois da thread do som)
    }

    bool _overrunReported;

    /// <summary>
    /// A conversão escreveu além do fim do quadro (a folga segurou, o programa segue). Anota uma vez por arquivo,
    /// com o formato e o tamanho, para descobrir qual imagem/vídeo provoca isso.
    /// </summary>
    void ReportOverrun(int bytes, AVFrame* frame, int fw, int fh)
    {
        if (_overrunReported) return;
        _overrunReported = true;
        string fmt = ((AVPixelFormat)frame->format).ToString();
        VJApp.Program.LogError("vídeo " + Path.GetFileName(FilePath), new InvalidOperationException(
            $"a conversão da imagem escreveu {bytes} bytes além do fim do quadro (contido pela folga): " +
            $"{CodecName} {fmt} {fw}×{fh} → {(IsNv12 ? "nv12" : "bgra")} {Width}×{Height}"));
    }

    /// <summary>Copia um plano de imagem linha por linha (as linhas de origem podem ter sobra no fim).</summary>
    static void CopyPlane(byte* src, int srcStride, byte* dst, int dstStride, int bytesPerRow, int rows)
    {
        if (srcStride == dstStride && srcStride == bytesPerRow)
        {
            Buffer.MemoryCopy(src, dst, (long)bytesPerRow * rows, (long)bytesPerRow * rows);
            return;
        }
        for (int y = 0; y < rows; y++)
            Buffer.MemoryCopy(src + (long)y * srcStride, dst + (long)y * dstStride, bytesPerRow, bytesPerRow);
    }

    int _lateRun;

    /// <summary>
    /// Computador sem fôlego para o vídeo (ex.: 4K num PC fraco): o quadro que já passou da hora não é
    /// convertido (a conversão de cor é a parte cara) e, muito atrasado, o decoder pula os quadros que
    /// nenhum outro usa. Assim o vídeo alcança o relógio e o áudio, que vem do mesmo arquivo, não falta.
    /// De tempos em tempos um quadro atrasado é mostrado mesmo assim, para a imagem não congelar.
    /// </summary>
    bool SkipLate(double t)
    {
        if (IsLive || IsStill) return false;
        double late;
        lock (_lock)
        {
            if (!_clock.IsRunning) return false;
            late = ClockNow - (t + _loops * LoopLength);
        }
        double frame = 1 / Math.Max(1, FrameRate);
        // muito atrasado: só os quadros-chave (a imagem anda aos saltos, mas o som segue inteiro)
        if (_codec != null) _codec->skip_frame = late > 0.6 ? AVDiscard.Nonkey : late > 0.25 ? AVDiscard.Nonref : AVDiscard.Default;
        if (late <= 1.5 * frame || ++_lateRun > 4) { _lateRun = 0; return false; }
        return true;
    }

    /// <summary>HAP: só tira a compressão Snappy; os blocos DXT vão como estão para a GPU.</summary>
    void DeliverHap(AVPacket* pkt, ref double dropBefore)
    {
        double t = PtsToSeconds(pkt->pts != NoPts ? pkt->pts : pkt->dts);
        if (t < dropBefore) return;
        if (_out > 0 && t >= _out) { _hitOut = true; return; }
        dropBefore = -1;
        if (SkipLate(t)) return; // HAP: quadro atrasado nem é descomprimido

        var slot = AcquireSlot(t);
        if (slot == null) return;
        if (!HapFrame.Decode(new ReadOnlySpan<byte>(pkt->data, pkt->size), slot.Pixels.AsSpan(0, slot.Bytes)))
        {
            lock (_lock) _free.Push(slot); // pacote corrompido: pula o quadro
            return;
        }
        Publish(slot);
    }

    /// <summary>Thread do áudio: lê só os pacotes de som, mantém ~1 s pronto e segue os seeks e o loop do vídeo.</summary>
    void AudioLoop()
    {
        AVPacket* pkt = av_packet_alloc();
        AVFrame* frame = av_frame_alloc();
        try
        {
            double dropBefore = -1;
            bool ended = false;
            while (_running)
            {
                double target;
                lock (_lock) { target = _audioSeek; _audioSeek = -1; }
                if (target < 0 && ended && !HoldAtEnd) target = InPoint; // voltou a repetir
                if (target >= 0)
                {
                    var st = _afmt->streams[_audioStream];
                    long start = st->start_time == NoPts ? 0 : st->start_time;
                    av_seek_frame(_afmt, _audioStream, start + (long)(target / Q(st->time_base)), AVSEEK_FLAG_BACKWARD);
                    avcodec_flush_buffers(_audioCodec);
                    lock (_lock) _audioCount = 0;
                    dropBefore = target;
                    ended = false;
                }
                if (ended) { Thread.Sleep(20); continue; } // "parar no fim": espera alguém voltar o clip

                // já tem som suficiente à frente: espera o mixer consumir
                lock (_lock)
                    while (_running && _audioSeek < 0 && _audioCount > AudioAhead) Monitor.Wait(_lock, 20);
                if (Volatile.Read(ref _audioSeek) >= 0) continue;

                int ret = av_read_frame(_afmt, pkt);
                bool atEnd = ret == AVERROR_EOF;
                if (ret < 0 && !atEnd) { Thread.Sleep(5); continue; }
                if (!atEnd && pkt->stream_index == _audioStream && avcodec_send_packet(_audioCodec, pkt) >= 0)
                {
                    double end;
                    lock (_lock) end = End;
                    while (avcodec_receive_frame(_audioCodec, frame) >= 0)
                    {
                        // o som acaba junto com o vídeo (ponto de saída, ou áudio mais longo que a imagem)
                        double ft = PtsToSecondsAudio(frame->best_effort_timestamp);
                        if (ft >= end) { atEnd = true; break; }
                        WriteAudio(frame, dropBefore);
                        if (dropBefore >= 0 && ft >= dropBefore) dropBefore = -1;
                    }
                }
                if (ret >= 0) av_packet_unref(pkt);
                if (!atEnd) continue;

                if (HoldAtEnd) { ended = true; continue; }
                // loop: volta para a entrada, como o vídeo
                lock (_lock) if (_audioSeek < 0) _audioSeek = _in;
            }
        }
        catch (Exception ex)
        {
            // arquivo com defeito, decodificação na placa que falhou...: o clip para, o programa continua
            VJApp.Program.LogError("vídeo " + Path.GetFileName(FilePath), ex);
        }
        finally
        {
            av_frame_free(&frame);
            av_packet_free(&pkt);
        }
    }

    void WriteAudio(AVFrame* frame, double dropBefore)
    {
        if (_swr == null) return;
        if (dropBefore >= 0 && PtsToSecondsAudio(frame->best_effort_timestamp) < dropBefore) return;

        int maxOut = (int)av_rescale_rnd(swr_get_delay(_swr, _audioCodec->sample_rate) + frame->nb_samples,
            AudioRate, _audioCodec->sample_rate, AVRounding.Up);
        var tmp = new float[maxOut * 2];
        int got;
        fixed (float* outPtr = tmp)
        {
            byte* outBuf = (byte*)outPtr;
            got = swr_convert(_swr, &outBuf, maxOut, frame->extended_data, frame->nb_samples);
        }
        if (got <= 0) return;

        lock (_lock)
        {
            int n = got * 2;
            for (int i = 0; i < n; i++)
            {
                if (_audioCount == _audioRing.Length) { _audioRead = (_audioRead + 1) % _audioRing.Length; _audioCount--; } // cheio: perde o mais antigo
                _audioRing[(_audioRead + _audioCount) % _audioRing.Length] = tmp[i];
                _audioCount++;
            }
        }
    }

    double PtsToSecondsAudio(long pts)
    {
        if (pts == NoPts || _audioStream < 0) return 0;
        var st = _afmt->streams[_audioStream];
        long start = st->start_time == NoPts ? 0 : st->start_time;
        return (pts - start) * Q(st->time_base);
    }

    public void Dispose()
    {
        _running = false;
        lock (_lock) Monitor.PulseAll(_lock);
        bool stopped = _thread?.Join(3000) ?? true;
        stopped &= _audioThread?.Join(3000) ?? true;
        // a thread ainda está lendo (computador muito lento, disco travado): liberar a memória do FFmpeg agora
        // derrubaria o programa inteiro. Melhor deixar como está (fica um pouco de memória presa) do que fechar.
        if (!stopped) { VJApp.Program.LogError("vídeo " + Path.GetFileName(FilePath), new TimeoutException("a leitura não parou a tempo; recursos não liberados")); return; }
        FreeFFmpeg();
    }

    /// <summary>Fecha o arquivo e libera o FFmpeg (só com as threads de leitura paradas). Pode ser chamado de novo.</summary>
    void FreeFFmpeg()
    {
        if (_sws != null) { sws_freeContext(_sws); _sws = null; }
        if (_swFrame != null) { var sf = _swFrame; av_frame_free(&sf); _swFrame = null; }
        if (_swr != null) { var s = _swr; swr_free(&s); _swr = null; }
        if (_codec != null) { var c = _codec; avcodec_free_context(&c); _codec = null; }
        if (_audioCodec != null) { var a = _audioCodec; avcodec_free_context(&a); _audioCodec = null; }
        if (_fmt != null) { var f = _fmt; avformat_close_input(&f); _fmt = null; }
        if (_afmt != null) { var a = _afmt; avformat_close_input(&a); _afmt = null; }
    }
}
