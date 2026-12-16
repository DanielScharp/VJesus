using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace VJApp.Engine;

/// <summary>O que um envio manda: a composição do telão, só a letra ou as layers escolhidas.</summary>
enum StreamSource { All = 0, Lyrics = 1, Layers = 2 }

/// <summary>Como o envio sai: Spout (mesmo PC), NDI (rede) ou link (página que o OBS abre como fonte Navegador).</summary>
enum StreamProtocol { Spout = 0, Ndi = 1, Link = 2 }

/// <summary>Um envio pedido pela tela (já arrumado: nomes únicos por protocolo).</summary>
sealed record StreamSendSpec(string Id, StreamProtocol Protocol, string Name, StreamSource Source, int[] Layers, bool Transparent);

/// <summary>
/// Saídas de rede/compartilhamento: vários envios Spout (mesmo PC, direto da placa de vídeo), NDI (rede)
/// e link (imagem reduzida lida da placa e entregue pelo servidor web, só enquanto alguém está com o link aberto).
/// Um envio "tudo" reaproveita a composição do telão (custo quase zero no Spout). "Só a letra" e "layers
/// escolhidas" montam uma composição própria só com aquelas layers, e só enquanto o envio está ligado.
/// </summary>
partial class Renderer
{
    /// <summary>Erro ao ligar um envio: id e mensagem (o envio não é ligado).</summary>
    public event Action<string, string>? StreamError;
    /// <summary>Envios que estão no ar (ids).</summary>
    public event Action<string[]>? StreamState;

    /// <summary>
    /// Quadro de um envio por link, lido da placa de vídeo: id, pixels BGRA (válidos só durante a chamada:
    /// copie e volte logo, é a thread de render), largura, altura, bytes por linha e se tem canal alfa.
    /// </summary>
    public event LinkFrameHandler? LinkFrame;
    public delegate void LinkFrameHandler(string id, IntPtr bgra, int width, int height, int pitch, bool alpha);
    /// <summary>O link quer um quadro agora? (alguém com ele aberto e o anterior já entregue). Sem isso, nada é montado nem lido.</summary>
    public Func<string, bool>? LinkWanted;
    /// <summary>Intervalo entre os quadros dos links (40 ms = 25 por segundo; mais no modo computador fraco).</summary>
    public volatile int LinkIntervalMs = 40;
    /// <summary>Tamanho máximo da imagem dos links (reduzida da composição, mantendo a proporção).</summary>
    const int LinkMaxWidth = 1280, LinkMaxHeight = 720;

    sealed class ActiveSend : IDisposable
    {
        public StreamSendSpec Spec = null!;
        public SpoutSender? Spout;
        public NdiSender? Ndi;
        /// <summary>Envio por link: imagem reduzida e a cópia para o processador.</summary>
        public RenderTexture? LinkRt;
        public ID3D11Texture2D? LinkStaging;
        public bool LinkPending, LinkAlpha;
        public long LinkLast;
        public readonly ID3D11Texture2D?[] Staging = new ID3D11Texture2D?[2];
        public int Frame;
        /// <summary>Composição própria (letra ou layers escolhidas); null no envio "tudo".</summary>
        public RenderTexture?[]? Pair;

        public void Dispose()
        {
            Spout?.Dispose();
            Ndi?.Dispose();
            foreach (var s in Staging) s?.Dispose();
            LinkStaging?.Dispose();
            LinkRt?.Dispose();
            if (Pair != null) foreach (var t in Pair) t?.Dispose();
        }
    }

    volatile StreamSendSpec[] _wantSends = [];
    volatile bool _streamDirty;
    readonly List<ActiveSend> _sends = [];

    /// <summary>Liga/desliga os envios (lista vazia = nenhum).</summary>
    public void SetStreaming(StreamSendSpec[] sends)
    {
        _wantSends = sends;
        _streamDirty = true;
    }

    void ApplyStreaming()
    {
        if (!_streamDirty) return;
        _streamDirty = false;
        var want = _wantSends;

        // fecha os que saíram ou trocaram de nome/protocolo antes de abrir os novos (o nome pode passar de um para outro)
        for (int i = _sends.Count - 1; i >= 0; i--)
        {
            var a = _sends[i];
            var w = Array.Find(want, x => x.Id == a.Spec.Id);
            if (w == null || w.Protocol != a.Spec.Protocol || w.Name != a.Spec.Name)
            {
                a.Dispose();
                _sends.RemoveAt(i);
            }
            else
            {
                // mudou só o conteúdo: a composição própria é criada/solta conforme precisa
                if (w.Source == StreamSource.All && a.Pair != null) { foreach (var t in a.Pair) t?.Dispose(); a.Pair = null; }
                a.Spec = w;
            }
        }

        foreach (var w in want)
        {
            if (_sends.Any(a => a.Spec.Id == w.Id)) continue;
            var a = new ActiveSend { Spec = w };
            try
            {
                if (w.Protocol == StreamProtocol.Link)
                {
                    var (lw, lh) = LinkSize(_rw, _rh);
                    a.LinkRt = new RenderTexture(_device!, lw, lh);
                    a.LinkStaging = _device!.CreateTexture2D(new Texture2DDescription(
                        Format.B8G8R8A8_UNorm, (uint)lw, (uint)lh, 1, 1, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
                }
                else if (w.Protocol == StreamProtocol.Ndi)
                {
                    a.Ndi = new NdiSender(w.Name, _rw, _rh);
                    for (int i = 0; i < 2; i++)
                        a.Staging[i] = _device!.CreateTexture2D(new Texture2DDescription(
                            Format.B8G8R8A8_UNorm, (uint)_rw, (uint)_rh, 1, 1, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
                }
                else a.Spout = new SpoutSender(_device!, w.Name, _rw, _rh);
                _sends.Add(a);
            }
            catch (Exception ex)
            {
                a.Dispose();
                StreamError?.Invoke(w.Id, ex.Message);
            }
        }
        StreamState?.Invoke([.. _sends.Select(a => a.Spec.Id)]);
    }

    /// <summary>A composição mudou de tamanho: os envios recomeçam no tamanho novo.</summary>
    void RestartStreams()
    {
        foreach (var a in _sends) a.Dispose();
        _sends.Clear();
        _streamDirty = true;
        ApplyStreaming();
    }

    /// <summary>Layer tocando letra (ou saindo dela numa transição): entra no envio "só a letra".</summary>
    static bool IsLyricsLayer(LayerSlot slot) =>
        slot.Current?.Lyrics != null || (slot.TransitionActive && slot.Outgoing?.Lyrics != null);

    void SendStreams(RenderTexture comp, float time)
    {
        foreach (var a in _sends)
        {
            if (a.LinkRt != null) { SendLink(a, comp, time); continue; }
            // NDI vai a 30 fps (copia num quadro, lê no seguinte): nos quadros em que não copia, nem monta a imagem
            int k = a.Frame++ & 3;
            bool ndiCopies = a.Ndi != null && (k == 0 || k == 2);
            if (a.Spout == null && !ndiCopies)
            {
                if (a.Ndi != null) ReadNdi(a, a.Staging[k == 1 ? 0 : 1]!);
                continue;
            }

            var tex = SendImage(a, comp, time);
            a.Spout?.Send(_ctx!, tex.Texture);
            if (ndiCopies) _ctx!.CopyResource(a.Staging[k == 0 ? 0 : 1]!, tex.Texture);
        }
    }

    /// <summary>A imagem do envio: a composição do telão ou uma composição própria (letra / layers escolhidas).</summary>
    RenderTexture SendImage(ActiveSend a, RenderTexture comp, float time)
    {
        var spec = a.Spec;
        if (spec.Source == StreamSource.All) return comp;
        a.Pair ??= [new RenderTexture(_device!, _rw, _rh), new RenderTexture(_device!, _rw, _rh)];
        var layers = spec.Layers;
        Func<LayerSlot, bool> include = spec.Source == StreamSource.Lyrics
            ? IsLyricsLayer
            : s => Array.IndexOf(layers, Array.IndexOf(Layers, s)) >= 0;
        int r = Compose(time, a.Pair, include, main: false, transparent: spec.Transparent);
        return a.Pair[r]!;
    }

    /// <summary>Tamanho da imagem do link: a composição reduzida para caber em 1280×720 (par, para o JPEG).</summary>
    public static (int W, int H) LinkSize(int w, int h)
    {
        double k = Math.Min(1, Math.Min((double)LinkMaxWidth / w, (double)LinkMaxHeight / h));
        return (Math.Max(2, (int)(w * k) & ~1), Math.Max(2, (int)(h * k) & ~1));
    }

    /// <summary>
    /// Envio por link: reduz a imagem, copia para o processador e entrega no quadro seguinte (sem esperar a placa).
    /// Ninguém com o link aberto = nada é montado nem copiado.
    /// </summary>
    void SendLink(ActiveSend a, RenderTexture comp, float time)
    {
        var ctx = _ctx!;
        var rt = a.LinkRt!;
        if (a.LinkPending)
        {
            if (ctx.Map(a.LinkStaging!, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.DoNotWait, out var map).Failure) return;
            a.LinkPending = false;
            try { LinkFrame?.Invoke(a.Spec.Id, map.DataPointer, rt.Width, rt.Height, (int)map.RowPitch, a.LinkAlpha); }
            finally { ctx.Unmap(a.LinkStaging!, 0); }
        }

        long now = Environment.TickCount64;
        if (now - a.LinkLast < LinkIntervalMs || LinkWanted?.Invoke(a.Spec.Id) != true) return;
        a.LinkLast = now;

        var tex = SendImage(a, comp, time);
        SetFrameParams(rt.Width, rt.Height, time);
        ctx.RSSetViewport(new Viewport(rt.Width, rt.Height));
        Pass(_psCopy!, rt.Rtv, tex.Srv);
        ctx.PSSetShaderResource(0, null!);
        ctx.CopyResource(a.LinkStaging!, rt.Texture);
        a.LinkPending = true;
        a.LinkAlpha = a.Spec.Source != StreamSource.All && a.Spec.Transparent;
    }

    void ReadNdi(ActiveSend a, ID3D11Texture2D staging)
    {
        var map = _ctx!.Map(staging, 0, MapMode.Read);
        try { a.Ndi!.Send(map.DataPointer, (int)map.RowPitch, 30); }
        finally { _ctx.Unmap(staging, 0); }
    }

    void DisposeStreams()
    {
        foreach (var a in _sends) a.Dispose();
        _sends.Clear();
    }
}
