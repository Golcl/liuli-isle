using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace LiuliIsle;

/// <summary>
/// 「液态玻璃」底图：直接截取卡片背后真实的桌面画面（含 Wallpaper Engine 等动态壁纸）。
///
/// 两条路径：
///  · Live（卡片默认走这条）：只截卡片那一小块区域，后台线程 ~30fps 连续刷新，
///    截屏的一瞬间临时给窗口设置 WDA_EXCLUDEFROMCAPTURE（让截屏里“看不见自己”），截完立刻恢复，
///    所以既不会自我反馈，也不影响用户自己截图 / 录屏时看到卡片。
///  · Layer（菜单 / 弹层 / 设置预览用）：整屏一张模糊底图，按需刷新，不占常驻 CPU。
/// </summary>
public static class GlassBackdrop
{
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool StretchBlt(IntPtr hdcDst, int xDst, int yDst, int wDst, int hDst,
        IntPtr hdcSrc, int xSrc, int ySrc, int wSrc, int hSrc, uint rop);
    [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr hdc, int mode);
    [DllImport("gdi32.dll")] static extern bool SetBrushOrgEx(IntPtr hdc, int x, int y, IntPtr prev);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO bmi, uint usage,
        out IntPtr bits, IntPtr section, uint offset);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    const uint SWP_NOMOVE = 2, SWP_NOSIZE = 1, SWP_NOZORDER = 4, SWP_NOACTIVATE = 0x10, SWP_FRAMECHANGED = 0x20;

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFO
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    const uint WDA_EXCLUDEFROMCAPTURE = 0x11;
    const uint SRCCOPY = 0x00CC0020;
    const int HALFTONE = 4;

    /// <summary>未模糊的整屏桌面（图层近似用）。</summary>
    public static ImageSource? Clear { get; private set; }
    /// <summary>模糊 + 提色后的整屏底图（图层近似用）。</summary>
    public static ImageSource? Blur { get; private set; }
    public static bool HasCapture => Clear != null;
    /// <summary>整屏底图刷新完毕（菜单 / 设置预览用）。</summary>
    public static event Action? Updated;
    /// <summary>拖动项目等交互时暂停截屏，避免抢 CPU。</summary>
    public static Func<bool>? PauseWhen;

    static IntPtr _hwnd;
    static double _wDip, _hDip, _dpi = 1;
    static Dispatcher? _ui;

    // ---------------- Live 实时玻璃 ----------------
    const double LiveScale = 0.5;          // 底图工作分辨率 = 屏幕物理像素 x 0.5
    // WGC 路径不需要“藏自己”，可以放开跑；只有退回整屏截屏时才受 GlassRate 限制
    static int LiveFrameMs => WallpaperCapture.Running
        ? 16
        : Math.Clamp(AppState.Data.Settings.GlassRate, 40, 2000);
    const int LiveCapW = 1700, LiveCapH = 1200;

    static byte[]? _sharpPx, _softPx;
    static int _liveW, _liveH;
    static double _liveX0, _liveY0, _liveK;
    static IntPtr _lmdc, _ldib, _lold, _lbits;
    static int _dibW, _dibH;
    static DispatcherTimer? _liveTimer;
    static volatile bool _liveOn;
    static int _liveUsers;
    static int _liveBusy;

    static readonly List<GlassPane> _panes = new();
    static int _panesBusy;
    static bool _panesPending;

    public static void Attach(IntPtr hwnd, double widthDip, double heightDip, double dpiScale)
    {
        if (hwnd == IntPtr.Zero || widthDip < 10 || heightDip < 10) return;
        _hwnd = hwnd; _wDip = widthDip; _hDip = heightDip; _dpi = dpiScale;
        _ui = Dispatcher.CurrentDispatcher;
    }

    public static void Stop() => StopLive();

    static void StopLive()
    {
        _liveOn = false;
        var t = _liveTimer; _liveTimer = null;
        try { t?.Stop(); } catch { }
    }

    public static void Register(GlassPane pane)
    {
        lock (_panes) { if (!_panes.Contains(pane)) _panes.Add(pane); }
        GlassBackdrop.RequestPanes();
    }

    public static void Unregister(GlassPane pane)
    {
        lock (_panes) { _panes.Remove(pane); }
    }

    /// <summary>
    /// 卡片登记自己是「实时玻璃」用户。
    /// 截屏必须在 UI 线程上做：SetWindowDisplayAffinity 从别的线程调不生效，
    /// 窗口就会一直“藏在”截屏之外（实测 12 张截图里只有 1 张能看到卡片）。
    /// UI 线程上只做「设亲和性 -> StretchBlt -> 拷回内存 -> 还原」这一小段（约 2ms），
    /// 模糊和逐像素折射全部丢给线程池，所以既不会让卡片在用户截图里消失，也不卡界面。
    /// </summary>
    public static void AddLiveUser()
    {
        if (Interlocked.Increment(ref _liveUsers) != 1) return;
        var ui = _ui;
        if (ui == null || _hwnd == IntPtr.Zero || _liveOn) return;
        _liveOn = true;
        _liveTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(LiveFrameMs) };
        _liveTimer.Tick += (_, _) =>
        {
            int ms = LiveFrameMs;
            if (Math.Abs(_liveTimer!.Interval.TotalMilliseconds - ms) > 1)
                _liveTimer.Interval = TimeSpan.FromMilliseconds(ms);
            try { LiveTick(); }
            catch { Interlocked.Exchange(ref _liveBusy, 0); }
        };
        _liveTimer.Start();
    }

    public static void RemoveLiveUser()
    {
        if (Interlocked.Decrement(ref _liveUsers) < 0) Interlocked.Exchange(ref _liveUsers, 0);
        if (Volatile.Read(ref _liveUsers) > 0) return;
        StopLive();
    }

    /// <summary>几何变了（拖动 / 缩放）：用现有底图立刻重算，不重新截屏。</summary>
    public static void RequestPanes()
    {
        var ui = _ui;
        if (ui == null || _softPx == null) return;
        if (Interlocked.CompareExchange(ref _panesBusy, 1, 0) != 0) { _panesPending = true; return; }
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { RenderPanes(ui, geometryOnly: true); }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _panesBusy, 0);
                if (_panesPending) { _panesPending = false; RequestPanes(); }
            }
        });
    }

    static void LiveTick()
    {
        var ui = _ui;
        if (ui == null || _hwnd == IntPtr.Zero || !_liveOn) return;

        GlassPane[] list;
        lock (_panes) { list = _panes.ToArray(); }
        if (list.Length == 0) return;
        if (PauseWhen?.Invoke() == true) return;
        // 上一帧还在算就跳过，绝不堆积
        if (Interlocked.CompareExchange(ref _liveBusy, 1, 0) != 0) return;

        int ax0 = int.MaxValue, ay0 = int.MaxValue, ax1 = int.MinValue, ay1 = int.MinValue;
        foreach (var pane in list)
        {
            pane.Bounds(out int x0, out int y0, out int x1, out int y1);
            if (x0 < ax0) ax0 = x0;
            if (y0 < ay0) ay0 = y0;
            if (x1 > ax1) ax1 = x1;
            if (y1 > ay1) ay1 = y1;
        }
        int pxW = (int)Math.Round(_wDip * _dpi), pxH = (int)Math.Round(_hDip * _dpi);
        if (ax0 < 0) ax0 = 0;
        if (ay0 < 0) ay0 = 0;
        if (ax1 > pxW) ax1 = pxW;
        if (ay1 > pxH) ay1 = pxH;
        int rw = ax1 - ax0, rh = ay1 - ay0;

        // ★ 首选：直接捕获「我们窗口下面那层桌面」(Progman，内含 WE 的 DX11 子窗口 + 桌面图标)。
        //   画面里根本没有我们自己的窗口 -> 一次都不需要“隐身”，
        //   用户自己的截图 / 录屏 100% 正常，而且动态壁纸实时跟手。
        WallpaperCapture.SetRegion(ax0, ay0, ax1, ay1);
        EnsureWgc();
        if (WallpaperCapture.Running)
        {
            if (!WallpaperCapture.TryTake(out byte[] region, out int rw2, out int rh2, out int ox, out int oy))
            {
                Interlocked.Exchange(ref _liveBusy, 0);
                return;                       // 壁纸这一帧没变，什么都不用做
            }
            int ww2 = Math.Max(16, (int)(rw2 * LiveScale)), wh2 = Math.Max(16, (int)(rh2 * LiveScale));
            if (ww2 > LiveCapW || wh2 > LiveCapH || !EnsureLive(ww2, wh2))
            {
                Interlocked.Exchange(ref _liveBusy, 0);
                return;
            }
            Downsample(region, rw2, rh2, 0, 0, rw2, rh2, ww2, wh2);
            _liveX0 = ox; _liveY0 = oy; _liveW = ww2; _liveH = wh2; _liveK = ww2 / (double)rw2;
            var st2 = CurrentStyle();
            int liveW = ww2, liveH = wh2;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    BuildLevels(liveW, liveH, st2.SoftRadius);
                    // 和几何重算共用同一把锁，避免两条路径同时渲染同一块玻璃
                    if (Interlocked.CompareExchange(ref _panesBusy, 1, 0) == 0)
                    {
                        try { RenderPanes(ui, geometryOnly: false); }
                        finally { Interlocked.Exchange(ref _panesBusy, 0); }
                    }
                }
                catch { }
                finally { Interlocked.Exchange(ref _liveBusy, 0); }
            });
            return;
        }

        // 退路：没有可捕获的背景窗口时才截整屏（需要临时藏自己）
        // 先看一眼卡片外面的一小条桌面：壁纸（或别的窗口）压根没动，就完全不截屏 ——
        // 一次都不改显示亲和性，用户自己的截图 / 录屏 100% 正常，CPU 也归零。
        if (!WallpaperMoved(ax0, ay0, ax1, ay1, pxW, pxH))
        {
            Interlocked.Exchange(ref _liveBusy, 0);
            return;
        }
        int ww = Math.Max(16, (int)(rw * LiveScale)), wh = Math.Max(16, (int)(rh * LiveScale));
        if (rw < 8 || rh < 8 || ww > LiveCapW || wh > LiveCapH)
        {
            Interlocked.Exchange(ref _liveBusy, 0);
            return;
        }

        // ① UI 线程上只做这一小段（约 1~2ms）：藏 -> 截 -> 拷回内存 -> 立刻还原。
        //    还原之后窗口对用户自己的截图 / 录屏就重新可见了。
        if (!EnsureLive(ww, wh) || !Grab(ax0, ay0, rw, rh, ww, wh))
        {
            Interlocked.Exchange(ref _liveBusy, 0);
            return;
        }

        _liveX0 = ax0; _liveY0 = ay0; _liveW = ww; _liveH = wh; _liveK = ww / (double)rw;

        var st = CurrentStyle();
        int hash = Hash(_liveBuf!, ww * wh * 4);
        bool same = hash == _lastHash;
        _lastHash = hash;
        if (same && _liveFrames > 0) { Interlocked.Exchange(ref _liveBusy, 0); return; }
        _liveFrames++;

        // ② 模糊 + 逐像素折射丢给线程池，此时窗口早已恢复“可被截屏”
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                BuildLevels(ww, wh, st.SoftRadius);
                RenderPanes(ui, geometryOnly: false);
            }
            catch { }
            finally { Interlocked.Exchange(ref _liveBusy, 0); }
        });
    }

    static int _lastHash, _liveFrames;
    static int _wgcTries;

    static void EnsureWgc()
    {
        if (WallpaperCapture.Running || _wgcTries > 6 || _hwnd == IntPtr.Zero) return;
        _wgcTries++;
        IntPtr bg = WallpaperCapture.FindBackgroundWindow(_hwnd);
        if (bg == IntPtr.Zero) return;
        WallpaperCapture.Start(bg);
    }

    /// <summary>把整窗帧里我们需要的那一块降采样到工作分辨率（2x2 盒式，够快也够平滑）。</summary>
    static unsafe void Downsample(byte[] src, int sw, int sh, int rx, int ry, int rw, int rh, int dw, int dh)
    {
        if (_liveBuf == null) return;
        fixed (byte* ps = src, pd = _liveBuf)
        {
            for (int y = 0; y < dh; y++)
            {
                int sy = ry + (int)((long)y * rh / dh);
                int sy2 = sy + 1 < sh ? sy + 1 : sy;
                byte* r0 = ps + (long)sy * sw * 4;
                byte* r1 = ps + (long)sy2 * sw * 4;
                byte* o = pd + (long)y * dw * 4;
                for (int x = 0; x < dw; x++)
                {
                    int sx = rx + (int)((long)x * rw / dw);
                    int sx2 = sx + 1 < sw ? sx + 1 : sx;
                    byte* a = r0 + sx * 4; byte* b = r0 + sx2 * 4;
                    byte* c = r1 + sx * 4; byte* d = r1 + sx2 * 4;
                    o[x * 4] = (byte)((a[0] + b[0] + c[0] + d[0]) >> 2);
                    o[x * 4 + 1] = (byte)((a[1] + b[1] + c[1] + d[1]) >> 2);
                    o[x * 4 + 2] = (byte)((a[2] + b[2] + c[2] + d[2]) >> 2);
                    o[x * 4 + 3] = 255;
                }
            }
        }
    }

    // ---- 壁纸动没动的探针（不需要排除自己，所以毫无副作用） ----
    static IntPtr _smdc, _sdib, _sold, _sbits;
    static readonly byte[] _sentinel = new byte[64 * 36 * 4];
    static int _sentinelHash;
    static int _sentinelMiss;

    /// <summary>在卡片区域之外取一条 64x36 的桌面样本；和上次一样就认为画面没动。</summary>
    static bool WallpaperMoved(int ax0, int ay0, int ax1, int ay1, int screenW, int screenH)
    {
        const int SW = 64, SH = 36;
        // 优先取卡片上方，取不到就取下方 / 左侧
        int sx = ax0 + 8, sy = ay0 - SH - 8;
        if (sy < 0) sy = ay1 + 8;
        if (sy + SH > screenH) { sy = ay0 + 8; sx = ax0 - SW - 8; }
        if (sx < 0 || sy < 0 || sx + SW > screenW || sy + SH > screenH) return true;   // 没地方放探针，照常截

        if (_sdib == IntPtr.Zero)
        {
            IntPtr screen = GetDC(IntPtr.Zero);
            _smdc = CreateCompatibleDC(screen);
            var bmi = new BITMAPINFO { biSize = 40, biWidth = SW, biHeight = -SH, biPlanes = 1, biBitCount = 32, biCompression = 0 };
            _sdib = CreateDIBSection(_smdc, ref bmi, 0, out _sbits, IntPtr.Zero, 0);
            _sold = SelectObject(_smdc, _sdib);
            ReleaseDC(IntPtr.Zero, screen);
            if (_sdib == IntPtr.Zero) return true;
        }
        bool ok;
        IntPtr sc = GetDC(IntPtr.Zero);
        try
        {
            SetStretchBltMode(_smdc, 1 /* COLORONCOLOR */);
            ok = StretchBlt(_smdc, 0, 0, SW, SH, sc, sx, sy, SW, SH, SRCCOPY);
            if (ok) Marshal.Copy(_sbits, _sentinel, 0, _sentinel.Length);
        }
        catch { ok = false; }
        finally { ReleaseDC(IntPtr.Zero, sc); }
        if (!ok) return true;

        int h = Hash(_sentinel, _sentinel.Length);
        if (h == _sentinelHash)
        {
            // 连续多帧没动也强制偶尔刷新一次，避免探针位置被窗口挡住导致永久误判
            if (++_sentinelMiss < 60) return false;
        }
        _sentinelMiss = 0;
        _sentinelHash = h;
        return true;
    }

    static unsafe int Hash(byte[] d, int len)
    {
        unchecked
        {
            uint h = 2166136261;
            fixed (byte* p = d) for (int i = 0; i < len; i += 61) { h ^= p[i]; h *= 16777619; }
            return (int)h;
        }
    }

    static void RenderPanes(Dispatcher ui, bool geometryOnly)
    {
        if (_softPx == null || _sharpPx == null) return;
        GlassPane[] list;
        lock (_panes) { list = _panes.ToArray(); }
        var st = CurrentStyle();
        foreach (var pane in list)
        {
            if (geometryOnly && !pane.Ready) continue;
            byte[]? dst = pane.RenderLive(_softPx, _sharpPx, _liveW, _liveH, _liveX0, _liveY0, _liveK, st);
            if (dst == null) continue;
            int pw = pane.OutW, ph = pane.OutH, len = dst.Length;
            var copy = pane.StageBuffer(len);
            Buffer.BlockCopy(dst, 0, copy, 0, len);
            ui.BeginInvoke(new Action(() => pane.PushFrame(copy, pw, ph)));
        }
    }

    /// <summary>缓冲按需扩容；截屏 DIB 尺寸严格等于本次区域，这样能一次性拷回内存。</summary>
    static bool EnsureLive(int ww, int wh)
    {
        int need = ww * wh * 4;
        if (_liveBuf == null || _liveCap < need)
        {
            int cw = ((ww + 63) / 64) * 64, ch = ((wh + 63) / 64) * 64;
            int n = cw * ch * 4;
            _liveBuf = new byte[n]; _sharpPx = new byte[n]; _softPx = new byte[n]; _tmpPx = new byte[n];
            _liveCap = n;
        }
        if (_ldib != IntPtr.Zero && _dibW == ww && _dibH == wh) return _lbits != IntPtr.Zero;
        ReleaseDib();
        IntPtr screen = GetDC(IntPtr.Zero);
        _lmdc = CreateCompatibleDC(screen);
        var bmi = new BITMAPINFO
        {
            biSize = 40, biWidth = ww, biHeight = -wh, biPlanes = 1, biBitCount = 32, biCompression = 0
        };
        _ldib = CreateDIBSection(_lmdc, ref bmi, 0, out _lbits, IntPtr.Zero, 0);
        _lold = SelectObject(_lmdc, _ldib);
        ReleaseDC(IntPtr.Zero, screen);
        _dibW = ww; _dibH = wh;
        return _ldib != IntPtr.Zero && _lbits != IntPtr.Zero;
    }

    static byte[]? _liveBuf;
    static int _liveCap;

    static void ReleaseDib()
    {
        if (_lmdc != IntPtr.Zero)
        {
            if (_lold != IntPtr.Zero) SelectObject(_lmdc, _lold);
            if (_ldib != IntPtr.Zero) DeleteObject(_ldib);
            DeleteDC(_lmdc);
        }
        _lmdc = _ldib = _lold = _lbits = IntPtr.Zero;
        _dibW = _dibH = 0;
    }

    static void ReleaseLive()
    {
        ReleaseDib();
        _liveBuf = _sharpPx = _softPx = _tmpPx = null;
        _liveCap = 0;
    }

    /// <summary>截一块屏幕区域到 _liveBuf。必须在 UI 线程调用（跨线程改显示亲和性不生效）。</summary>
    static bool Grab(int x0, int y0, int w, int h, int ww, int wh)
    {
        if (_liveBuf == null || _lmdc == IntPtr.Zero) return false;
        bool aff = false;
        try { aff = SetWindowDisplayAffinity(_hwnd, WDA_EXCLUDEFROMCAPTURE); } catch { }
        bool ok;
        IntPtr screen = GetDC(IntPtr.Zero);
        try
        {
            SetStretchBltMode(_lmdc, HALFTONE);
            SetBrushOrgEx(_lmdc, 0, 0, IntPtr.Zero);
            ok = StretchBlt(_lmdc, 0, 0, ww, wh, screen, x0, y0, w, h, SRCCOPY);
            if (ok) Marshal.Copy(_lbits, _liveBuf, 0, ww * wh * 4);
        }
        catch { ok = false; }
        finally
        {
            ReleaseDC(IntPtr.Zero, screen);
            if (aff)
            {
                try { SetWindowDisplayAffinity(_hwnd, 0); } catch { }
                // 还原后推 DWM 立刻重新合成一次，否则窗口会多“隐身”一帧：
                // 实测 30fps 截屏时，用户自己的截图里有一半帧看不到卡片。
                try { SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE); } catch { }
            }
        }
        return ok;
    }

    /// <summary>由刚截到的原始像素生成两级底图：sharp（轻提色）/ soft（毛玻璃）。</summary>
    static unsafe void BuildLevels(int ww, int wh, int softRadius)
    {
        if (_liveBuf == null || _sharpPx == null || _softPx == null) return;
        var rects = PaneRects(ww, wh);
        if (rects.Length > 0) { BuildLevelsRects(ww, wh, softRadius, rects); return; }
        int n = ww * wh * 4;
        fixed (byte* pSrc = _liveBuf, pSharp = _sharpPx)
        {
            // sharp：轻微提饱和 + 一点点提亮。整数定点运算，比 double 快 3~4 倍。
            // sat 1.10 -> 额外 26/256；亮度 +1/+2
            for (int i = 0; i < n; i += 4)
            {
                int bb = pSrc[i], gg = pSrc[i + 1], rr = pSrc[i + 2];
                int lum = (rr * 77 + gg * 150 + bb * 29) >> 8;
                int r2 = rr + (((rr - lum) * 26) >> 8) + 1;
                int g2 = gg + (((gg - lum) * 26) >> 8) + 1;
                int b2 = bb + (((bb - lum) * 26) >> 8) + 2;
                pSharp[i] = (byte)(b2 < 0 ? 0 : (b2 > 255 ? 255 : b2));
                pSharp[i + 1] = (byte)(g2 < 0 ? 0 : (g2 > 255 ? 255 : g2));
                pSharp[i + 2] = (byte)(r2 < 0 ? 0 : (r2 > 255 ? 255 : r2));
                pSharp[i + 3] = 255;
            }
        }
        Buffer.BlockCopy(_sharpPx, 0, _softPx, 0, n);
        if (softRadius >= 1 && _tmpPx != null)
        {
            BlurBox2(_softPx, _tmpPx, ww, wh, softRadius);
            BlurBox2(_softPx, _tmpPx, ww, wh, softRadius);
        }
    }

    /// <summary>各块玻璃在工作底图里覆盖的矩形（含折射余量）。</summary>
    static int[][] PaneRects(int ww, int wh)
    {
        GlassPane[] list;
        lock (_panes) { list = _panes.ToArray(); }
        var outp = new List<int[]>();
        foreach (var pane in list)
        {
            pane.Bounds(out int bx0, out int by0, out int bx1, out int by1);
            int x0 = (int)Math.Floor((bx0 - _liveX0) * _liveK) - 2;
            int y0 = (int)Math.Floor((by0 - _liveY0) * _liveK) - 2;
            int x1 = (int)Math.Ceiling((bx1 - _liveX0) * _liveK) + 2;
            int y1 = (int)Math.Ceiling((by1 - _liveY0) * _liveK) + 2;
            if (x0 < 0) x0 = 0;
            if (y0 < 0) y0 = 0;
            if (x1 > ww) x1 = ww;
            if (y1 > wh) y1 = wh;
            if (x1 - x0 > 2 && y1 - y0 > 2) outp.Add(new[] { x0, y0, x1, y1 });
        }
        return outp.ToArray();
    }

    static unsafe void BuildLevelsRects(int ww, int wh, int softRadius, int[][] rects)
    {
        if (_liveBuf == null || _sharpPx == null || _softPx == null) return;
        fixed (byte* pSrc = _liveBuf, pSharp = _sharpPx, pSoft = _softPx)
        {
            foreach (var rc in rects)
            {
                for (int y = rc[1]; y < rc[3]; y++)
                {
                    byte* sr = pSrc + (long)y * ww * 4;
                    byte* dr = pSharp + (long)y * ww * 4;
                    byte* fr = pSoft + (long)y * ww * 4;
                    for (int x = rc[0]; x < rc[2]; x++)
                    {
                        int i = x * 4;
                        int bb = sr[i], gg = sr[i + 1], rr = sr[i + 2];
                        int lum = (rr * 77 + gg * 150 + bb * 29) >> 8;
                        int r2 = rr + (((rr - lum) * 26) >> 8) + 1;
                        int g2 = gg + (((gg - lum) * 26) >> 8) + 1;
                        int b2 = bb + (((bb - lum) * 26) >> 8) + 2;
                        byte cb = (byte)(b2 < 0 ? 0 : (b2 > 255 ? 255 : b2));
                        byte cg = (byte)(g2 < 0 ? 0 : (g2 > 255 ? 255 : g2));
                        byte cr = (byte)(r2 < 0 ? 0 : (r2 > 255 ? 255 : r2));
                        dr[i] = cb; dr[i + 1] = cg; dr[i + 2] = cr; dr[i + 3] = 255;
                        fr[i] = cb; fr[i + 1] = cg; fr[i + 2] = cr; fr[i + 3] = 255;
                    }
                }
            }
        }
        if (softRadius < 1 || _tmpPx == null) return;
        foreach (var rc in rects)
        {
            BlurRect(_softPx, _tmpPx, ww, rc[0], rc[1], rc[2] - rc[0], rc[3] - rc[1], softRadius);
            BlurRect(_softPx, _tmpPx, ww, rc[0], rc[1], rc[2] - rc[0], rc[3] - rc[1], softRadius);
        }
    }

    /// <summary>只对底图的一个子矩形做可分离盒式模糊（边缘钳位）。</summary>
    static unsafe void BlurRect(byte[] data, byte[] tmp, int stride, int ox, int oy, int w, int h, int r)
    {
        fixed (byte* pd = data, pt = tmp)
        {
            int win = 2 * r + 1;
            // 横向
            for (int y = 0; y < h; y++)
            {
                byte* row = pd + (long)(oy + y) * stride * 4 + ox * 4;
                byte* outRow = pt + (long)(oy + y) * stride * 4 + ox * 4;
                int sb = 0, sg = 0, sr = 0;
                for (int i = -r; i <= r; i++)
                {
                    int x = i < 0 ? 0 : (i >= w ? w - 1 : i);
                    byte* p = row + x * 4;
                    sb += p[0]; sg += p[1]; sr += p[2];
                }
                for (int x = 0; x < w; x++)
                {
                    byte* o = outRow + x * 4;
                    o[0] = (byte)(sb / win); o[1] = (byte)(sg / win); o[2] = (byte)(sr / win); o[3] = 255;
                    int xa = x + r + 1; if (xa >= w) xa = w - 1;
                    int xb = x - r; if (xb < 0) xb = 0;
                    byte* pa = row + xa * 4, pb = row + xb * 4;
                    sb += pa[0] - pb[0]; sg += pa[1] - pb[1]; sr += pa[2] - pb[2];
                }
            }
            // 纵向
            for (int x = 0; x < w; x++)
            {
                byte* col = pt + (long)oy * stride * 4 + (ox + x) * 4;
                byte* outCol = pd + (long)oy * stride * 4 + (ox + x) * 4;
                int sb = 0, sg = 0, sr = 0;
                for (int i = -r; i <= r; i++)
                {
                    int y = i < 0 ? 0 : (i >= h ? h - 1 : i);
                    byte* p = col + (long)y * stride * 4;
                    sb += p[0]; sg += p[1]; sr += p[2];
                }
                for (int y = 0; y < h; y++)
                {
                    byte* o = outCol + (long)y * stride * 4;
                    o[0] = (byte)(sb / win); o[1] = (byte)(sg / win); o[2] = (byte)(sr / win); o[3] = 255;
                    int ya = y + r + 1; if (ya >= h) ya = h - 1;
                    int yb = y - r; if (yb < 0) yb = 0;
                    byte* pa = col + (long)ya * stride * 4, pb = col + (long)yb * stride * 4;
                    sb += pa[0] - pb[0]; sg += pa[1] - pb[1]; sr += pa[2] - pb[2];
                }
            }
        }
    }

    static byte[]? _tmpPx;

    static unsafe void BlurBox2(byte[] data, byte[] tmp, int w, int h, int r)
    {
        fixed (byte* pd = data, pt = tmp)
        {
            BoxH(pd, pt, w, h, r);
            BoxV(pt, pd, w, h, r);
        }
    }

    static unsafe void BoxH(byte* src, byte* dst, int w, int h, int r)
    {
        int win = 2 * r + 1;
        for (int y = 0; y < h; y++)
        {
            byte* row = src + (long)y * w * 4;
            byte* outRow = dst + (long)y * w * 4;
            int sb = 0, sg = 0, sr = 0;
            for (int i = -r; i <= r; i++)
            {
                int x = i < 0 ? 0 : (i >= w ? w - 1 : i);
                byte* p = row + x * 4;
                sb += p[0]; sg += p[1]; sr += p[2];
            }
            for (int x = 0; x < w; x++)
            {
                byte* o = outRow + x * 4;
                o[0] = (byte)(sb / win); o[1] = (byte)(sg / win); o[2] = (byte)(sr / win); o[3] = 255;
                int xa = x + r + 1; if (xa >= w) xa = w - 1;
                int xb = x - r; if (xb < 0) xb = 0;
                byte* pa = row + xa * 4, pb = row + xb * 4;
                sb += pa[0] - pb[0]; sg += pa[1] - pb[1]; sr += pa[2] - pb[2];
            }
        }
    }

    static unsafe void BoxV(byte* src, byte* dst, int w, int h, int r)
    {
        int win = 2 * r + 1;
        long stride = (long)w * 4;
        for (int x = 0; x < w; x++)
        {
            byte* col = src + x * 4;
            byte* outCol = dst + x * 4;
            int sb = 0, sg = 0, sr = 0;
            for (int i = -r; i <= r; i++)
            {
                int y = i < 0 ? 0 : (i >= h ? h - 1 : i);
                byte* p = col + y * stride;
                sb += p[0]; sg += p[1]; sr += p[2];
            }
            for (int y = 0; y < h; y++)
            {
                byte* o = outCol + y * stride;
                o[0] = (byte)(sb / win); o[1] = (byte)(sg / win); o[2] = (byte)(sr / win); o[3] = 255;
                int ya = y + r + 1; if (ya >= h) ya = h - 1;
                int yb = y - r; if (yb < 0) yb = 0;
                byte* pa = col + ya * stride, pb = col + yb * stride;
                sb += pa[0] - pb[0]; sg += pa[1] - pb[1]; sr += pa[2] - pb[2];
            }
        }
    }

    static byte Clamp(double x) => (byte)(x < 0 ? 0 : (x > 255 ? 255 : x));

    /// <summary>毛玻璃模糊半径（底图像素 = 物理像素 x LiveScale）。Bounds 的余量也要按它算。</summary>
    public static int SoftRadiusNow()
    {
        double blur = Math.Clamp(AppState.Data.Settings.CardBlur, 0, 20);
        double sigmaDip = 3.0 + blur * 2.2;
        return Math.Max(1, (int)Math.Round(sigmaDip * _dpi * LiveScale / 0.82));
    }

    /// <summary>「外观」设置 -> 玻璃材质。</summary>
    public static GlassStyle CurrentStyle()
    {
        var s = AppState.Data.Settings;
        double e = Math.Clamp(s.EdgeRefract, 0, 100);
        double blur = Math.Clamp(s.CardBlur, 0, 20);
        return new GlassStyle
        {
            // e = 0（默认）就是纯半透明毛玻璃：一点折射/色散/放大都没有
            Refract = e <= 0 ? 0 : 0.14 + e / 100.0 * 0.46,
            Dispersion = e <= 0 ? 0 : 0.06 + e / 100.0 * 0.10,
            Specular = 1.0,
            TintAlpha = 0,
            BlurMix = 1.0,
            SoftRadius = SoftRadiusNow(),
            Magnify = e <= 0 ? 0 : 0.02 + e / 100.0 * 0.07,
            // 「不透明度」= 薄纱浓度：越高越朦胧、字越好读；越低越透
            Veil = Math.Clamp(0.14 + s.CardOpacity / 100.0 * 0.52, 0, 0.80),
            Lift = 0.05,
        };
    }

    // ---------------- Layer 近似（菜单 / 弹层 / 设置预览） ----------------

    /// <summary>强制重新截一张整屏底图（菜单弹出时调用，保证底图不陈旧）。</summary>
    public static void RequestRefresh() => RefreshLayer();

    static int _layerBusy;
    static IntPtr _pmdc, _pdib, _pold, _pbits;
    static byte[]? _layerBuf, _layerBlur, _layerTmp;

    static void RefreshLayer()
    {
        var ui = _ui;
        if (_hwnd == IntPtr.Zero || ui == null) return;
        if (Interlocked.CompareExchange(ref _layerBusy, 1, 0) != 0) return;
        // 同样：截屏那一下必须在 UI 线程上做
        ui.BeginInvoke(new Action(() =>
        {
            try { GrabLayer(ui); }
            catch { }
            finally { Interlocked.Exchange(ref _layerBusy, 0); }
        }));
    }

    static void GrabLayer(Dispatcher ui)
    {
        int px = (int)Math.Round(_wDip * _dpi), py = (int)Math.Round(_hDip * _dpi);
        const double layerScale = 0.34;
        int ww = Math.Max(16, (int)(px * layerScale)), wh = Math.Max(16, (int)(py * layerScale));
        if (ww > LiveCapW || wh > LiveCapH) return;
        int n = ww * wh * 4;
        if (_layerBuf == null || _layerBuf.Length < n)
        {
            _layerBuf = new byte[n]; _layerBlur = new byte[n]; _layerTmp = new byte[n];
        }
        if (_pdib == IntPtr.Zero)
        {
            IntPtr screen = GetDC(IntPtr.Zero);
            _pmdc = CreateCompatibleDC(screen);
            var bmi = new BITMAPINFO { biSize = 40, biWidth = ww, biHeight = -wh, biPlanes = 1, biBitCount = 32, biCompression = 0 };
            _pdib = CreateDIBSection(_pmdc, ref bmi, 0, out _pbits, IntPtr.Zero, 0);
            _pold = SelectObject(_pmdc, _pdib);
            ReleaseDC(IntPtr.Zero, screen);
        }
        if (_pdib == IntPtr.Zero || _pbits == IntPtr.Zero) return;

        bool aff = false;
        try { aff = SetWindowDisplayAffinity(_hwnd, WDA_EXCLUDEFROMCAPTURE); } catch { }
        bool ok;
        IntPtr sc = GetDC(IntPtr.Zero);
        try
        {
            SetStretchBltMode(_pmdc, HALFTONE);
            SetBrushOrgEx(_pmdc, 0, 0, IntPtr.Zero);
            ok = StretchBlt(_pmdc, 0, 0, ww, wh, sc, 0, 0, px, py, SRCCOPY);
            if (ok) Marshal.Copy(_pbits, _layerBuf, 0, n);
        }
        catch { ok = false; }
        finally
        {
            ReleaseDC(IntPtr.Zero, sc);
            if (aff) { try { SetWindowDisplayAffinity(_hwnd, 0); } catch { } }
        }
        if (!ok) return;

        byte[] src = _layerBuf, blur = _layerBlur!, tmp = _layerTmp!;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            Buffer.BlockCopy(src, 0, blur, 0, n);
            BlurBox2(blur, tmp, ww, wh, 6);
            var clear = MakeImage(src, ww, wh);
            var blurImg = MakeImage(blur, ww, wh);
            ui.BeginInvoke(new Action(() => { Clear = clear; Blur = blurImg; Updated?.Invoke(); }));
        });
    }

    static BitmapSource MakeImage(byte[] buf, int w, int h)
    {
        var copy = new byte[buf.Length];
        Buffer.BlockCopy(buf, 0, copy, 0, copy.Length);
        var src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, copy, w * 4);
        src.Freeze();
        return src;
    }
}
