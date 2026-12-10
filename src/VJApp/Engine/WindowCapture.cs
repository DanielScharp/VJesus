using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Vortice.Direct3D11;
using Vortice.DXGI;
using VJApp.Model;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;

namespace VJApp.Engine;

/// <summary>Lista as janelas abertas que dá para capturar (como a lista de janelas do Alt+Tab).</summary>
static class WindowList
{
    delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc fn, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, char[] text, int max);
    [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] internal static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] internal static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);

    [StructLayout(LayoutKind.Sequential)] internal struct RECT { public int Left, Top, Right, Bottom; }

    const uint GW_OWNER = 4;
    const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80, DWMWA_CLOAKED = 14;

    public static List<WindowInfo> Enumerate()
    {
        var list = new List<WindowInfo>();
        int self = Environment.ProcessId;
        var names = new Dictionary<uint, string>();
        EnumWindows((hwnd, _) =>
        {
            try
            {
                if (!IsWindowVisible(hwnd) || GetWindow(hwnd, GW_OWNER) != IntPtr.Zero) return true;
                if ((GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) != 0) return true;
                // janelas "escondidas" pelo Windows (apps da loja suspensos, outras áreas de trabalho)
                if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, 4) == 0 && cloaked != 0) return true;
                int len = GetWindowTextLength(hwnd);
                if (len <= 0) return true;
                var buf = new char[len + 1];
                string title = new string(buf, 0, GetWindowText(hwnd, buf, buf.Length)).Trim();
                if (title.Length == 0 || title == "Program Manager") return true;
                if (!GetWindowRect(hwnd, out var r) || r.Right - r.Left < 80 || r.Bottom - r.Top < 60) return true;
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid == self) return true; // as janelas do próprio VJesus (saída, palco) não
                if (!names.TryGetValue(pid, out var app))
                {
                    try { using var p = Process.GetProcessById((int)pid); app = p.ProcessName; } catch { app = ""; }
                    names[pid] = app;
                }
                list.Add(new WindowInfo(hwnd, app, title));
            }
            catch { }
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>Retângulo visível da janela (sem a borda invisível de redimensionar do Windows 10/11).</summary>
    internal static bool VisibleRect(IntPtr hwnd, out RECT window, out RECT visible)
    {
        if (!GetWindowRect(hwnd, out window)) { visible = default; return false; }
        visible = DwmGetWindowAttribute(hwnd, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out RECT ext, Marshal.SizeOf<RECT>()) == 0 ? ext : window;
        return true;
    }

    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT value, int size);
}

/// <summary>
/// Captura de uma janela (Meet no navegador, PowerPoint, outro programa) como fonte ao vivo, igual a uma câmera.
/// Usa a captura de janelas do Windows (Windows.Graphics.Capture, Windows 10 1903 ou mais novo): a imagem fica
/// na placa de vídeo, sem gastar processador, e funciona mesmo com a janela atrás de outras. Sem ela (Windows
/// antigo, placa sem suporte), copia a janela pelo Windows (PrintWindow), ~15 qps.
/// Se a janela fechar, procura de novo pelo programa e título a cada 2 s (reabrir o Meet volta sozinho).
/// </summary>
sealed class WindowSource : FrameFeedSource
{
    readonly string _id;
    volatile IntPtr _hwnd;
    readonly Stopwatch _clock = Stopwatch.StartNew();
    double _searchAt;
    Task<WindowInfo?>? _search;
    volatile bool _running = true;

    // captura do Windows (na placa de vídeo)
    IDirect3DDevice? _winrtDevice;
    GraphicsCaptureItem? _item;
    Direct3D11CaptureFramePool? _pool;
    GraphicsCaptureSession? _session;
    SizeInt32 _poolSize;
    volatile bool _itemClosed;
    ID3D11Texture2D? _gpuTexture;
    ID3D11ShaderResourceView? _gpuSrv;
    int _gpuW, _gpuH;
    bool _gpuFailed;
    int _gpuErrors;

    // plano B: cópia pelo Windows numa thread
    Thread? _copier;
    bool _useCopy;

    /// <summary>O que está atrapalhando (para avisar o operador) ou null se a imagem está chegando.</summary>
    public volatile string? Problem;

    public WindowSource(string id) { _id = id; }

    public override ID3D11ShaderResourceView? Srv => _useCopy ? base.Srv : _gpuSrv;
    public override int Width => _useCopy ? base.Width : _gpuW;
    public override int Height => _useCopy ? base.Height : _gpuH;

    public override void Update(ID3D11Device device, ID3D11DeviceContext ctx)
    {
        FindWindowIfNeeded();
        if (_useCopy) { base.Update(device, ctx); return; }
        var hwnd = _hwnd;
        if (hwnd == IntPtr.Zero) return;
        if (_session == null)
        {
            if (_gpuFailed || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362) || !StartGpu(device, hwnd))
            {
                _gpuFailed = true;
                StartCopier();
                return;
            }
        }
        if (_itemClosed) { StopGpu(); _hwnd = IntPtr.Zero; return; } // janela fechou: volta a procurar
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362)) ReadGpuFrame(device, ctx);
    }

    /// <summary>Sem janela (ainda não achou ou ela fechou): procura em segundo plano, sem travar a imagem.</summary>
    void FindWindowIfNeeded()
    {
        var hwnd = _hwnd;
        if (hwnd != IntPtr.Zero)
        {
            if (_clock.Elapsed.TotalSeconds >= _searchAt)
            {
                _searchAt = _clock.Elapsed.TotalSeconds + 1;
                if (!WindowList.IsWindow(hwnd)) { StopGpu(); _hwnd = IntPtr.Zero; }
                else Problem = WindowList.IsIconic(hwnd) ? "a janela está minimizada (o Windows não desenha janela minimizada); deixe-a aberta, pode ficar atrás de outras" : null;
            }
            return;
        }
        if (_search is { IsCompleted: true } done)
        {
            _search = null;
            if (done.Status == TaskStatus.RanToCompletion && done.Result is { } w) { _hwnd = w.Handle; Problem = null; return; }
            Problem = "a janela não está aberta; abra o programa e ela aparece sozinha";
        }
        if (_search == null && _clock.Elapsed.TotalSeconds >= _searchAt)
        {
            _searchAt = _clock.Elapsed.TotalSeconds + 2;
            string id = _id;
            _search = Task.Run(() => WindowMatch.Find(WindowList.Enumerate(), id));
        }
    }

    [DllImport("d3d11.dll")] static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);
    [DllImport("ole32.dll")] static extern int CoIncrementMTAUsage(out IntPtr cookie);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] static extern int WindowsCreateString(string src, int length, out IntPtr hstring);
    [DllImport("combase.dll")] static extern int WindowsDeleteString(IntPtr hstring);
    [DllImport("combase.dll")] static extern int RoGetActivationFactory(IntPtr classId, ref Guid iid, out IntPtr factory);

    static readonly Guid IID_IGraphicsCaptureItemInterop = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    static readonly Guid IID_IGraphicsCaptureItem = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    static readonly Guid IID_IDirect3DDxgiInterfaceAccess = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
    static readonly Guid IID_ID3D11Texture2D = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");
    static bool _mta;
    static Task? _borderless;

    /// <summary>Liga a captura do Windows nesta janela. false = não deu (o chamador usa o plano B).</summary>
    [SupportedOSPlatform("windows10.0.18362")]
    bool StartGpu(ID3D11Device device, IntPtr hwnd)
    {
        try
        {
            if (!GraphicsCaptureSession.IsSupported()) return false;
            if (!_mta) { CoIncrementMTAUsage(out _); _mta = true; } // a thread do motor não é COM: garante o apartamento comum
            // sem a borda amarela/colorida em volta da janela (Windows 11); no Windows 10 a borda aparece
            if (_borderless == null && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348))
                _borderless = Task.Run(async () => { try { await GraphicsCaptureAccess.RequestAccessAsync(GraphicsCaptureAccessKind.Borderless); } catch { } });

            _item = CreateItem(hwnd);
            if (_item == null) return false;
            _item.Closed += (_, _) => _itemClosed = true;
            _itemClosed = false;

            using (var dxgi = device.QueryInterface<IDXGIDevice>())
            {
                if (CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer, out IntPtr inspectable) < 0) { StopGpu(); return false; }
                try { _winrtDevice = WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(inspectable); }
                finally { Marshal.Release(inspectable); }
            }
            _poolSize = _item.Size;
            // 2 quadros na fila: sempre o mais novo, sem acumular atraso
            _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, _poolSize);
            _session = _pool.CreateCaptureSession(_item);
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
                try { _session.IsCursorCaptureEnabled = false; } catch { } // a seta do mouse não vai para o telão
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348) && _borderless?.IsCompleted == true)
                try { _session.IsBorderRequired = false; } catch { }
            _session.StartCapture();
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Captura de janela pela placa falhou: " + ex.Message);
            StopGpu();
            return false;
        }
    }

    [SupportedOSPlatform("windows10.0.18362")]
    static unsafe GraphicsCaptureItem? CreateItem(IntPtr hwnd)
    {
        WindowsCreateString("Windows.Graphics.Capture.GraphicsCaptureItem", "Windows.Graphics.Capture.GraphicsCaptureItem".Length, out IntPtr name);
        try
        {
            Guid iid = IID_IGraphicsCaptureItemInterop;
            if (RoGetActivationFactory(name, ref iid, out IntPtr interop) < 0 || interop == IntPtr.Zero) return null;
            try
            {
                // IGraphicsCaptureItemInterop: IUnknown (3 métodos), CreateForWindow, CreateForMonitor
                var createForWindow = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)(*(void***)interop)[3];
                Guid itemIid = IID_IGraphicsCaptureItem;
                IntPtr itemPtr;
                if (createForWindow(interop, hwnd, &itemIid, &itemPtr) < 0 || itemPtr == IntPtr.Zero) return null;
                try { return GraphicsCaptureItem.FromAbi(itemPtr); }
                finally { Marshal.Release(itemPtr); }
            }
            finally { Marshal.Release(interop); }
        }
        finally { WindowsDeleteString(name); }
    }

    [SupportedOSPlatform("windows10.0.18362")]
    void ReadGpuFrame(ID3D11Device device, ID3D11DeviceContext ctx)
    {
        if (_pool == null) return;
        // pega só o quadro mais novo (os anteriores são descartados)
        Direct3D11CaptureFrame? frame = null;
        try
        {
            while (_pool.TryGetNextFrame() is { } next) { frame?.Dispose(); frame = next; }
            if (frame == null) return;
            var content = frame.ContentSize;
            using (var surface = frame.Surface)
            using (var tex = TextureOf(surface))
            {
                if (tex != null)
                {
                    var d = tex.Description;
                    int w = Math.Min(content.Width, (int)d.Width), h = Math.Min(content.Height, (int)d.Height);
                    if (w > 0 && h > 0)
                    {
                        // a parte da janela que interessa (o resto da textura é sobra do tamanho antigo)
                        CopyCropped(device, ctx, tex, w, h, d.Format, ref _gpuTexture, ref _gpuSrv, ref _gpuW, ref _gpuH, Crop);
                    }
                }
            }
            // a janela mudou de tamanho: refaz a fila no tamanho novo (o próximo quadro já vem certo)
            if (content.Width > 0 && content.Height > 0 && (content.Width != _poolSize.Width || content.Height != _poolSize.Height))
            {
                _poolSize = content;
                _pool.Recreate(_winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, _poolSize);
            }
        }
        catch (Exception ex)
        {
            // placa reiniciada, janela sumiu no meio do quadro...: recomeça do zero no próximo quadro
            Debug.WriteLine("Quadro da captura de janela falhou: " + ex.Message);
            StopGpu();
            if (++_gpuErrors >= 3) _gpuFailed = true; // falhando sempre: passa para a cópia pelo Windows
        }
        finally { frame?.Dispose(); }
    }

    /// <summary>A textura do Direct3D por trás do quadro capturado (IDirect3DDxgiInterfaceAccess::GetInterface).</summary>
    static unsafe ID3D11Texture2D? TextureOf(IDirect3DSurface surface)
    {
        IntPtr unk = ((WinRT.IWinRTObject)surface).NativeObject.ThisPtr;
        Guid accessIid = IID_IDirect3DDxgiInterfaceAccess;
        IntPtr access;
        var qi = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(void***)unk)[0];
        if (qi(unk, &accessIid, &access) < 0 || access == IntPtr.Zero) return null;
        try
        {
            var getInterface = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(void***)access)[3];
            Guid texIid = IID_ID3D11Texture2D;
            IntPtr tex;
            if (getInterface(access, &texIid, &tex) < 0 || tex == IntPtr.Zero) return null;
            return new ID3D11Texture2D(tex); // o Dispose devolve a referência
        }
        finally { Marshal.Release(access); }
    }

    void StopGpu()
    {
        try { _session?.Dispose(); } catch { }
        try { _pool?.Dispose(); } catch { }
        try { _winrtDevice?.Dispose(); } catch { }
        _session = null; _pool = null; _winrtDevice = null; _item = null;
    }

    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    /// <summary>Plano B: pede para a janela se desenhar numa imagem nossa (funciona atrás de outras janelas), ~15 qps.</summary>
    void StartCopier()
    {
        if (_useCopy) return;
        _useCopy = true;
        _copier = new Thread(() =>
        {
            IntPtr dc = CreateCompatibleDC(IntPtr.Zero), bmp = IntPtr.Zero, bits = IntPtr.Zero, old = IntPtr.Zero;
            int bw = 0, bh = 0;
            try
            {
                while (_running)
                {
                    var t0 = _clock.Elapsed.TotalMilliseconds;
                    try
                    {
                        var hwnd = _hwnd;
                        if (hwnd != IntPtr.Zero && !WindowList.IsIconic(hwnd) && WindowList.VisibleRect(hwnd, out var win, out var vis))
                        {
                            int w = win.Right - win.Left, h = win.Bottom - win.Top;
                            if (w > 0 && h > 0)
                            {
                                if (w != bw || h != bh)
                                {
                                    if (old != IntPtr.Zero) SelectObject(dc, old);
                                    if (bmp != IntPtr.Zero) DeleteObject(bmp);
                                    var bi = new BITMAPINFOHEADER { biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
                                    bmp = CreateDIBSection(dc, ref bi, 0, out bits, IntPtr.Zero, 0);
                                    old = SelectObject(dc, bmp);
                                    bw = w; bh = h;
                                }
                                if (bmp != IntPtr.Zero && PrintWindow(hwnd, dc, 2 /* PW_RENDERFULLCONTENT: navegadores e apps modernos */))
                                {
                                    // só a parte visível (sem a borda invisível de redimensionar)
                                    int ox = Math.Clamp(vis.Left - win.Left, 0, w - 1), oy = Math.Clamp(vis.Top - win.Top, 0, h - 1);
                                    int vw = Math.Clamp(vis.Right - vis.Left, 1, w - ox), vh = Math.Clamp(vis.Bottom - vis.Top, 1, h - oy);
                                    PushRows(bits + oy * w * 4 + ox * 4, w * 4, vw, vh);
                                }
                            }
                        }
                    }
                    catch { }
                    int wait = 66 - (int)(_clock.Elapsed.TotalMilliseconds - t0);
                    Thread.Sleep(Math.Max(wait, 5));
                }
            }
            finally
            {
                if (old != IntPtr.Zero) SelectObject(dc, old);
                if (bmp != IntPtr.Zero) DeleteObject(bmp);
                DeleteDC(dc);
            }
        }) { IsBackground = true, Name = "Captura de janela" };
        _copier.Start();
    }

    public override void Dispose()
    {
        _running = false;
        _copier?.Join(500);
        StopGpu();
        _gpuSrv?.Dispose(); _gpuSrv = null;
        _gpuTexture?.Dispose(); _gpuTexture = null;
        base.Dispose();
    }
}
