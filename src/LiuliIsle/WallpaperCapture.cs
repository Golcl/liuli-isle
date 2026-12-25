using System;
using System.Runtime.InteropServices;
using System.Threading;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;

namespace LiuliIsle;

/// <summary>
/// 用 Windows.Graphics.Capture 直接捕获「我们窗口下面那一层桌面」(Progman / WorkerW，
/// 里面包含 Wallpaper Engine 的 DX11 子窗口和桌面图标)。
///
/// 为什么必须这么做：液态玻璃要折射，就必须拿到卡片背后的真实像素。
/// 截整屏会把卡片自己也截进去 -> 自我反馈；靠 WDA_EXCLUDEFROMCAPTURE 临时藏自己，
/// 还原有约 40ms 延迟，刷新越快、用户自己的截图/录屏里越容易看不到卡片
/// （实测 25fps 时 83% 的截图丢失卡片）。
///
/// 直接捕获背景窗口就彻底没有这个矛盾：
///   · 画面里永远没有我们自己的窗口 -> 一次都不需要“隐身”，截图/录屏 100% 正常；
///   · DWM 合成器直出，动态壁纸实时跟手；
///   · 只把需要的那一小块从 GPU 拷回来，整屏再大也不心疼。
/// </summary>
internal static class WallpaperCapture
{
    [DllImport("d3d11.dll", EntryPoint = "CreateDirect3D11DeviceFromDXGIDevice")]
    static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowW(string cls, string? name);
    const uint GW_HWNDNEXT = 2;

    [StructLayout(LayoutKind.Sequential)]
    internal struct RECT { public int L, T, R, B; }

    [ComImport, Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDirect3DDxgiInterfaceAccess { IntPtr GetInterface(ref Guid iid); }

    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IGraphicsCaptureItemInterop
    {
        IntPtr CreateForWindow(IntPtr window, ref Guid iid);
        IntPtr CreateForMonitor(IntPtr monitor, ref Guid iid);
    }

    static ID3D11Device? _dev;
    static ID3D11DeviceContext? _ctx;
    static IDirect3DDevice? _winrtDev;
    static Direct3D11CaptureFramePool? _pool;
    static GraphicsCaptureSession? _session;
    static GraphicsCaptureItem? _item;
    static ID3D11Texture2D? _staging;
    static int _stagW, _stagH;

    static IntPtr _src;
    static byte[]? _px;
    static int _pw, _ph, _px0, _py0;
    static int _fresh, _busy;
    static string _why = "";

    // LiveTick 告诉我们这一帧需要屏幕上的哪一块（物理像素）
    static int _wantX0, _wantY0, _wantX1, _wantY1;

    public static bool Running => _session != null;
    public static string Why => _why;
    public static int OriginX { get; private set; }
    public static int OriginY { get; private set; }
    public static int SrcW { get; private set; } = 1;
    public static int SrcH { get; private set; } = 1;

    /// <summary>我们窗口正下方那一层就是桌面背景（Progman / WorkerW）。</summary>
    public static IntPtr FindBackgroundWindow(IntPtr ourHwnd)
    {
        IntPtr below = GetWindow(ourHwnd, GW_HWNDNEXT);
        for (int i = 0; i < 16 && below != IntPtr.Zero; i++)
        {
            if (IsWindowVisible(below) && GetWindowRect(below, out var r)
                && r.R - r.L > 400 && r.B - r.T > 300)
            {
                _why = "below-our-window";
                return below;
            }
            below = GetWindow(below, GW_HWNDNEXT);
        }
        IntPtr pg = FindWindowW("Progman", null);
        if (pg != IntPtr.Zero) { _why = "progman"; return pg; }
        _why = "none";
        return IntPtr.Zero;
    }

    public static void SetRegion(int x0, int y0, int x1, int y1)
    {
        _wantX0 = x0; _wantY0 = y0; _wantX1 = x1; _wantY1 = y1;
    }

    public static bool Start(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        Stop();
        try
        {
            if (!GraphicsCaptureSession.IsSupported()) { _why = "WGC unsupported"; return false; }

            var hr = D3D11.D3D11CreateDevice(
                null, DriverType.Hardware, DeviceCreationFlags.BgraSupport,
                new[] { FeatureLevel.Level_11_0, FeatureLevel.Level_10_1 },
                out ID3D11Device? dev);
            if (hr.Failure || dev == null) { _why = "D3D11 failed"; return false; }
            _dev = dev;
            _ctx = dev.ImmediateContext;

            using var dxgi = dev.QueryInterface<IDXGIDevice>();
            if (CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer, out IntPtr gdPtr) != 0 || gdPtr == IntPtr.Zero)
            { _why = "winrt device failed"; Stop(); return false; }
            _winrtDev = WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(gdPtr);
            Marshal.Release(gdPtr);

            var item = CreateItemForWindow(hwnd);
            if (item == null) { _why = "CreateForWindow failed"; Stop(); return false; }
            _item = item;
            _src = hwnd;
            if (GetWindowRect(hwnd, out var rr))
            {
                OriginX = rr.L; OriginY = rr.T;
                SrcW = Math.Max(1, rr.R - rr.L); SrcH = Math.Max(1, rr.B - rr.T);
            }

            _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                _winrtDev, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, item.Size);
            _pool.FrameArrived += OnFrame;
            _session = _pool.CreateCaptureSession(item);
            try { _session.IsBorderRequired = false; } catch { }
            try { _session.IsCursorCaptureEnabled = false; } catch { }
            _session.StartCapture();
            _why = "capturing";
            return true;
        }
        catch (Exception ex)
        {
            _why = ex.GetType().Name + ": " + ex.Message;
            Stop();
            return false;
        }
    }

    static GraphicsCaptureItem? CreateItemForWindow(IntPtr hwnd)
    {
        var factory = WinRT.ActivationFactory.Get("Windows.Graphics.Capture.GraphicsCaptureItem");
        IntPtr raw = factory.ThisPtr;
        Guid interopIid = new Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
        int qhr = Marshal.QueryInterface(raw, in interopIid, out IntPtr pInterop);
        if (qhr != 0 || pInterop == IntPtr.Zero) return null;
        try
        {
            var interop = (IGraphicsCaptureItemInterop)Marshal.GetObjectForIUnknown(pInterop);
            Guid iid = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");   // IGraphicsCaptureItem
            IntPtr ptr = interop.CreateForWindow(hwnd, ref iid);
            if (ptr == IntPtr.Zero) return null;
            try { return GraphicsCaptureItem.FromAbi(ptr); }
            finally { Marshal.Release(ptr); }
        }
        finally { Marshal.Release(pInterop); }
    }

    public static void Stop()
    {
        try { _session?.Dispose(); } catch { }
        try { _pool?.Dispose(); } catch { }
        _session = null; _pool = null; _item = null;
        try { _staging?.Dispose(); } catch { }
        _staging = null; _stagW = _stagH = 0;
        try { _ctx?.Dispose(); } catch { }
        try { _dev?.Dispose(); } catch { }
        _ctx = null; _dev = null; _winrtDev = null;
        _src = IntPtr.Zero; _pw = _ph = 0;
        Volatile.Write(ref _fresh, 0);
    }


    static void OnFrame(Direct3D11CaptureFramePool sender, object args)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) { return; }
        try
        {
            using var frame = sender.TryGetNextFrame();
            if (frame == null) { return; }
            // 上一帧还没被消费就别再做 GPU->CPU 拷贝（合成器 60fps，我们 30fps 足够）
            if (Volatile.Read(ref _fresh) == 1) return;
            int fw = frame.ContentSize.Width, fh = frame.ContentSize.Height;
            if (fw < 8 || fh < 8 || _ctx == null) return;

            // 屏幕物理坐标 -> 帧内坐标
            double kx = fw / (double)SrcW, ky = fh / (double)SrcH;
            int x0 = (int)Math.Floor((_wantX0 - OriginX) * kx);
            int y0 = (int)Math.Floor((_wantY0 - OriginY) * ky);
            int x1 = (int)Math.Ceiling((_wantX1 - OriginX) * kx);
            int y1 = (int)Math.Ceiling((_wantY1 - OriginY) * ky);
            if (x0 < 0) x0 = 0;
            if (y0 < 0) y0 = 0;
            if (x1 > fw) x1 = fw;
            if (y1 > fh) y1 = fh;
            int rw = x1 - x0, rh = y1 - y0;
            if (rw < 8 || rh < 8 || rw > 4096 || rh > 4096) return;

            // WinRT 的 IDirect3DSurface 不能直接 cast 成 COM 接口，先取 ABI 指针再 QI
            IntPtr unk = WinRT.MarshalInterface<IDirect3DSurface>.FromManaged(frame.Surface);
            IntPtr texPtr;
            try
            {
                var access = (IDirect3DDxgiInterfaceAccess)Marshal.GetObjectForIUnknown(unk);
                Guid iid = typeof(ID3D11Texture2D).GUID;
                texPtr = access.GetInterface(ref iid);
            }
            finally { Marshal.Release(unk); }
            if (texPtr == IntPtr.Zero) return;

            using var tex = new ID3D11Texture2D(texPtr);
            EnsureStaging(rw, rh);
            if (_staging == null) return;

            // 只把需要的那一小块拷回来，整屏多大都不心疼
            var box = new Box(x0, y0, 0, x1, y1, 1);
            _ctx.CopySubresourceRegion(_staging, 0, 0, 0, 0, tex, 0, box);

            var map = _ctx.Map(_staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            try
            {
                int need = rw * rh * 4;
                if (_px == null || _px.Length < need) _px = new byte[need];
                int pitch = (int)map.RowPitch;
                if (pitch == rw * 4) Marshal.Copy(map.DataPointer, _px, 0, need);
                else
                    for (int y = 0; y < rh; y++)
                        Marshal.Copy(IntPtr.Add(map.DataPointer, y * pitch), _px, y * rw * 4, rw * 4);
                _pw = rw; _ph = rh;
                _px0 = OriginX + (int)Math.Round(x0 / kx);
                _py0 = OriginY + (int)Math.Round(y0 / ky);
                Volatile.Write(ref _fresh, 1);
            }
            finally { _ctx.Unmap(_staging, 0); }
        }
        catch { }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    static void EnsureStaging(int w, int h)
    {
        if (_staging != null && _stagW == w && _stagH == h) return;
        try { _staging?.Dispose(); } catch { }
        _staging = null;
        if (_dev == null) return;
        var desc = new Texture2DDescription
        {
            Width = w,
            Height = h,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
        };
        _staging = _dev.CreateTexture2D(desc);
        _stagW = w; _stagH = h;
    }

    /// <summary>取最新一帧：只含我们关心的那一块，物理像素 BGRA。</summary>
    public static bool TryTake(out byte[] px, out int w, out int h, out int ox, out int oy)
    {
        px = _px!; w = _pw; h = _ph; ox = _px0; oy = _py0;
        if (Volatile.Read(ref _fresh) == 0 || _px == null || w < 8) return false;
        Volatile.Write(ref _fresh, 0);
        return true;
    }
}
