using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LiuliIsle;

/// <summary>
/// 一块「液态玻璃」。把卡片背后**实时截取**的真实桌面画面，按圆角矩形的 SDF
/// 逐像素做 折射位移 + RGB 色散 + 渐进模糊 + 边缘高光 —— 和 iOS 26 / Kyant0 AndroidLiquidGlass
/// 同一套数学，只是跑在 CPU 上。
///
/// 关键：整张卡片（而不只是一圈边带）由同一次采样、同一个函数算出来，
/// 所以绝不会出现「内部和边框是两张图」的割裂感；中心用重模糊、边缘用轻模糊 + 折射位移，
/// 过渡是连续的，看起来就是一整块玻璃。
///
/// 几何单位：ScreenX/Y/W/H 是屏幕物理像素；输出位图按 OutScale 缩小一半再交给 WPF 放大，
/// 这样每帧的计算量只有 1/4，能跑到 30fps 以上 —— 动态壁纸也不会一卡一卡。
/// </summary>
public sealed class GlassPane
{
    /// <summary>输出位图相对屏幕物理像素的缩放（0.5 = 四分之一像素量）。</summary>
    public const double OutScale = 0.5;

    public double ScreenX, ScreenY, ScreenW, ScreenH;
    public double RadiusPx = 27;
    /// <summary>最近一次渲染是否成功（失败时卡片会退回矢量玻璃）。</summary>
    public bool Ready;

    byte[]? _dst;
    double[]? _colX;
    int _dw, _dh;
    bool _dirty = true;

    public GlassPane() { }

    public GlassPane(double x, double y, double w, double h, double radiusPx)
    {
        ScreenX = x; ScreenY = y; ScreenW = w; ScreenH = h; RadiusPx = radiusPx;
    }

    /// <summary>当前这张玻璃图是按哪个屏幕位置算出来的（用于拖动时判断是否需要补算）。</summary>
    public double RenderedX { get; private set; }
    public double RenderedY { get; private set; }

    public int OutW => _dw;
    public int OutH => _dh;

    /// <summary>这块玻璃需要的屏幕物理像素区域（含折射要采样的外侧余量）。</summary>
    public void Bounds(out int x0, out int y0, out int x1, out int y1)
    {
        double r = Math.Clamp(RadiusPx, 2, Math.Min(ScreenW, ScreenH) * 0.5);
        int lens = (int)Math.Ceiling(Math.Clamp(r * 1.25, 8, Math.Min(ScreenW, ScreenH) * 0.34));
        // 底图像素 -> 物理像素要除以 LiveScale(0.5)，两遍模糊reach≈2r
        int blurM = (int)Math.Ceiling(GlassBackdrop.SoftRadiusNow() * 4.4) + 4;
        int m = Math.Max(lens, blurM) + 6;
        x0 = (int)Math.Floor(ScreenX) - m;
        y0 = (int)Math.Floor(ScreenY) - m;
        x1 = (int)Math.Ceiling(ScreenX + ScreenW) + m;
        y1 = (int)Math.Ceiling(ScreenY + ScreenH) + m;
    }

    /// <summary>几何变了（拖动 / 缩放）。</summary>
    public void SetGeometry(double x, double y, double w, double h, double radiusPx)
    {
        bool same = Math.Abs(x - ScreenX) < 0.5 && Math.Abs(y - ScreenY) < 0.5
                    && Math.Abs(w - ScreenW) < 0.5 && Math.Abs(h - ScreenH) < 0.5
                    && Math.Abs(radiusPx - RadiusPx) < 0.5;
        ScreenX = x; ScreenY = y; ScreenW = w; ScreenH = h; RadiusPx = radiusPx;
        if (!same) Invalidate();
    }

    public void Invalidate()
    {
        _dirty = true;
        GlassBackdrop.RequestPanes();
    }

    /// <summary>UI 线程：换上一帧渲染好的玻璃。</summary>
    public ImageSource? Current { get; private set; }
    public event Action? Rendered;

    // ---- 每帧上传：复用一张 WriteableBitmap + 3 个轮换缓冲 ----
    // 原来每帧都 new byte[360KB] + BitmapSource.Create + Freeze：
    // 60fps 就是 22MB/s 的大对象堆分配，GC 每隔一会儿卡一下 —— 这就是「一卡一卡」的来源之一。
    WriteableBitmap? _wb;
    int _wbW, _wbH;
    readonly byte[][] _stage = new byte[3][];
    int _stageIdx;

    internal byte[] StageBuffer(int len)
    {
        _stageIdx = (_stageIdx + 1) % 3;
        var b = _stage[_stageIdx];
        if (b == null || b.Length != len) { b = new byte[len]; _stage[_stageIdx] = b; }
        return b;
    }

    /// <summary>UI 线程：把这一帧写进常驻位图，不产生任何新对象。</summary>
    internal void PushFrame(byte[] px, int pw, int ph)
    {
        if (_wb == null || _wbW != pw || _wbH != ph)
        {
            _wb = new WriteableBitmap(pw, ph, 96, 96, PixelFormats.Bgra32, null);
            _wbW = pw; _wbH = ph;
        }
        int stride = _wb.BackBufferStride;
        _wb.Lock();
        try
        {
            if (stride == pw * 4) Marshal.Copy(px, 0, _wb.BackBuffer, pw * ph * 4);
            else for (int y = 0; y < ph; y++) Marshal.Copy(px, y * pw * 4, _wb.BackBuffer + y * stride, pw * 4);
            _wb.AddDirtyRect(new Int32Rect(0, 0, pw, ph));
        }
        finally { _wb.Unlock(); }
        ApplySource(_wb);
    }

    internal void ApplySource(ImageSource src)
    {
        Current = src;
        Ready = true;
        Rendered?.Invoke();
    }

    internal bool TakeDirty()
    {
        if (!_dirty) return false;
        _dirty = false;
        return true;
    }

    /// <summary>
    /// 逐像素渲染整张玻璃。
    /// soft / sharp 是同一次截屏得到的两级模糊底图（底图像素坐标 = (屏幕物理像素 - origin) * k）。
    /// </summary>
    internal unsafe byte[]? RenderLive(byte[] soft, byte[] sharp, int sw, int sh,
        double originX, double originY, double k, GlassStyle st)
    {
        RenderedX = ScreenX; RenderedY = ScreenY;
        const double os = OutScale;
        int w = Math.Max(2, (int)Math.Round(ScreenW * os));
        int h = Math.Max(2, (int)Math.Round(ScreenH * os));
        if (w > 2048 || h > 2048) return null;
        if (_dst == null || _dw != w || _dh != h)
        {
            _dst = new byte[w * h * 4];
            _dw = w; _dh = h;
        }
        byte[] dst = _dst;

        double hw = w * 0.5, hh = h * 0.5;
        double rad = Math.Clamp(RadiusPx * os, 1, Math.Min(hw, hh));
        // 折射带宽度跟着圆角走（iOS 的透镜就是圆角那一圈），不是整块卡片的 1/4，
        // 否则边缘会变成一圈很宽的「塑料框」。
        double band = Math.Clamp(rad * 1.25, 6, Math.Min(w, h) * 0.34);
        double refract = band * st.Refract;          // 最大位移（输出像素）
        double disp = st.Dispersion;
        double spec = st.Specular;
        double tintA = st.TintAlpha;
        double invOs = 1.0 / os;
        double magnify = st.Magnify;
        double invRad = 1.0 / rad;
        double invBand = 1.0 / band;

        // ★ 纯毛玻璃（不要折射）：整块就是「真实桌面 + 模糊 + 半透明薄纱」，
        //   不算法线、不算 SDF 弯折、不做色散、不画亮边 —— 又快又干净。
        bool frosted = st.Refract <= 0.0005 && magnify <= 0.0005;
        double veil = st.Veil, invVeil = 1 - veil, lift = st.Lift;
        const double veilR = 26, veilG = 26, veilB = 32;
        if (_colX == null || _colX.Length != w) _colX = new double[w];
        double baseX = (ScreenX - originX) * k, baseY = (ScreenY - originY) * k;
        if (frosted)
            for (int u = 0; u < w; u++) _colX[u] = baseX + (u + 0.5) * invOs * k;

        fixed (byte* pd = dst, pSoft = soft, pSharp = sharp)
        {
            for (int v = 0; v < h; v++)
            {
                double cy = v + 0.5 - hh;
                double ay = Math.Abs(cy);
                double dy0 = ay - (hh - rad);
                byte* row = pd + (long)v * w * 4;

                for (int u = 0; u < w; u++)
                {
                    double cx = u + 0.5 - hw;
                    double ax = Math.Abs(cx);
                    double dx0 = ax - (hw - rad);

                    double ox = dx0 > 0 ? dx0 : 0;
                    double oy = dy0 > 0 ? dy0 : 0;
                    // 绝大多数像素落在直边内侧，corner 恒为 0，省掉一次 sqrt
                    double corner = (ox == 0 && oy == 0) ? 0 : Math.Sqrt(ox * ox + oy * oy);
                    double side = dx0 > dy0 ? dx0 : dy0;
                    double sd = corner + (side < 0 ? side : 0) - rad;   // <0 在内部

                    // 圆角边缘做 1px 抗锯齿，卡片外完全透明（桌面照常点击穿透）
                    double aa = (0.5 - sd) * 1.4;
                    if (aa <= 0) { row[u * 4] = row[u * 4 + 1] = row[u * 4 + 2] = row[u * 4 + 3] = 0; continue; }
                    if (aa > 1) aa = 1;

                    if (frosted)
                    {
                        Pick3(pSoft, sw, sh, _colX[u], baseY + (v + 0.5) * invOs * k,
                            out double fr, out double fg, out double fb);
                        fr = fr * invVeil + veilR * veil;
                        fg = fg * invVeil + veilG * veil;
                        fb = fb * invVeil + veilB * veil;
                        fr += (255 - fr) * lift; fg += (255 - fg) * lift; fb += (255 - fb) * lift;
                        byte* fo = row + u * 4;
                        fo[0] = ClampB(fb); fo[1] = ClampB(fg); fo[2] = ClampB(fr);
                        fo[3] = (byte)(aa * 255);
                        continue;
                    }

                    // 外法线
                    double nx, ny;
                    if (dx0 > 0 || dy0 > 0)
                    {
                        if (corner < 1e-4) { nx = 0; ny = cy >= 0 ? 1 : -1; }
                        else { nx = dx0 > 0 ? ox / corner : 0; ny = dy0 > 0 ? oy / corner : 0; }
                    }
                    else if (dx0 > dy0) { nx = cx >= 0 ? 1 : -1; ny = 0; }
                    else { nx = 0; ny = cy >= 0 ? 1 : -1; }

                    // t：越靠边缘越接近 1
                    double t = 1 + sd * invBand;
                    if (t < 0) t = 0; else if (t > 1) t = 1;

                    // 折射曲线：先 smoothstep 再 pow≈2.5（对齐 LiquidGlassLens.metal 的
                    // t = smoothstep(1-rimWidth, 1, n); band = pow(t, 2.6)）。
                    // 关键是边缘处导数为 0：采样不会在边界折叠，边缘和内部天然连续。
                    double bend;
                    if (t <= 0) bend = 0;
                    else if (t >= 1) bend = 1;
                    else { double tt = t * t * (3 - 2 * t); bend = tt * tt * Math.Sqrt(tt); }
                    double d = bend * refract;

                    // 中心轻微放大（透镜的体积感）。用「按位置比例往中心拉」代替径向单位向量，
                    // 数学上等价于一个平滑的鱼眼缩放，而且省掉每像素一次 sqrt。
                    double ex = cx / hw, ey = cy / hh;
                    double nEll = ex * ex + ey * ey;
                    if (nEll > 1) nEll = 1;
                    double magK = magnify * 0.55 * (1 - nEll);

                    // ★ 采样一律往玻璃「内部」拉（-外法线 / -径向），和参考 shader 的
                    //   baseOffset = -dir * (magPull + edgeBend) 完全一致。
                    //   边缘看到的是玻璃下方内容被拉伸后的延续，而不是从卡片外面贴进来的另一张图 ——
                    //   这才是「内容和边框是一整块」的原因，之前向外采样正是那道割裂的来源。
                    double offX = -(nx * d + cx * magK);
                    double offY = -(ny * d + cy * magK);
                    double sxp = ScreenX + (u + 0.5) * invOs + offX * invOs;
                    double syp = ScreenY + (v + 0.5) * invOs + offY * invOs;
                    double bx = (sxp - originX) * k;
                    double by = (syp - originY) * k;

                    // 渐进模糊：整块以毛玻璃为主，只在最外那一圈稍微透一点，透镜才有锐度
                    double mix = st.BlurMix * (1 - 0.35 * Smooth(0.35, 1.0, t));
                    double r, g, b;
                    if (mix > 0.998)
                    {
                        // 中心区：sharp 采样完全用不上，直接只取 soft（省一半采样）
                        Pick3(pSoft, sw, sh, bx, by, out r, out g, out b);
                    }
                    else if (disp > 0.0005 && d > 0.4)
                    {
                        // 色散：红采样偏外一点、蓝偏内一点 -> 边缘一丝彩边（参考 ca = band*disp*0.5）
                        double ca = d * disp * invOs;
                        double rx = (sxp + nx * ca - originX) * k, ry = (syp + ny * ca - originY) * k;
                        double blx = (sxp - nx * ca - originX) * k, bly = (syp - ny * ca - originY) * k;
                        r = Pick(pSharp, sw, sh, rx, ry, 2);
                        g = Pick(pSharp, sw, sh, bx, by, 1);
                        b = Pick(pSharp, sw, sh, blx, bly, 0);
                    }
                    else Pick3(pSharp, sw, sh, bx, by, out r, out g, out b);

                    if (mix > 0.002 && mix <= 0.998)
                    {
                        Pick3(pSoft, sw, sh, bx, by, out double br, out double bg, out double bb);
                        double m = mix;
                        r += (br - r) * m; g += (bg - g) * m; b += (bb - b) * m;
                    }

                    // 边缘材质：只有一条极细的受光亮线，而且到最外沿要收掉
                    // （参考 rim = smoothstep(.90,.98,n) * (1-smoothstep(.995,1,n))，峰值仅 0.12）。
                    // 归一化到圆角半径，亮线宽度 ≈ 半径的 12%，绝不是一圈厚白泡沫。
                    double s = 0, thick = 0;
                    double eN = 1 + sd * invRad;
                    if (eN > 0.85)
                    {
                        if (eN > 1) eN = 1;
                        double topBias = 0.5 - 0.5 * ny;      // 光从上方来
                        double hi = Smooth(0.86, 0.985, eN) * (1 - Smooth(0.99, 1.0, eN));
                        s = hi * (0.075 + 0.075 * topBias) * spec;
                        thick = Smooth(0.99, 1.0, eN) * 0.05;  // 最外一丝暗线 = 玻璃厚度
                    }

                    double outR = r + (255 - r) * s - r * thick;
                    double outG = g + (255 - g) * s - g * thick;
                    double outB = b + (255 - b) * s - b * thick;
                    if (tintA > 0)
                    {
                        outR += (255 - outR) * tintA;
                        outG += (255 - outG) * tintA;
                        outB += (255 - outB) * tintA;
                    }

                    byte* o = row + u * 4;
                    o[0] = ClampB(outB);
                    o[1] = ClampB(outG);
                    o[2] = ClampB(outR);
                    o[3] = (byte)(aa * 255);
                }
            }
        }
        return dst;
    }

    static double Smooth(double a, double b, double x)
    {
        double t = (x - a) / (b - a);
        if (t < 0) t = 0; else if (t > 1) t = 1;
        return t * t * (3 - 2 * t);
    }

    static byte ClampB(double x) => (byte)(x < 0 ? 0 : (x > 255 ? 255 : x));

    /// <summary>双线性一次取回 RGB。定点整数权重 + 调用方一次性 pin 好的指针，
    /// 比 double 权重 + 每次 fixed 快一倍以上（这是每帧最热的循环）。</summary>
    static unsafe void Pick3(byte* p, int sw, int sh, double x, double y,
        out double r, out double g, out double b)
    {
        if (x < 0) x = 0; else if (x > sw - 1.001) x = sw - 1.001;
        if (y < 0) y = 0; else if (y > sh - 1.001) y = sh - 1.001;
        int x0 = (int)x, y0 = (int)y;
        int fx = (int)((x - x0) * 256); if (fx > 255) fx = 255;
        int fy = (int)((y - y0) * 256); if (fy > 255) fy = 255;
        int x1 = x0 + 1 < sw ? x0 + 1 : x0;
        int y1 = y0 + 1 < sh ? y0 + 1 : y0;
        int ix = 256 - fx, iy = 256 - fy;
        int w00 = ix * iy, w01 = fx * iy, w10 = ix * fy, w11 = fx * fy;
        byte* ra = p + (long)y0 * sw * 4;
        byte* rb = p + (long)y1 * sw * 4;
        byte* a = ra + x0 * 4; byte* b2 = ra + x1 * 4;
        byte* c = rb + x0 * 4; byte* d = rb + x1 * 4;
        b = (a[0] * w00 + b2[0] * w01 + c[0] * w10 + d[0] * w11) >> 16;
        g = (a[1] * w00 + b2[1] * w01 + c[1] * w10 + d[1] * w11) >> 16;
        r = (a[2] * w00 + b2[2] * w01 + c[2] * w10 + d[2] * w11) >> 16;
    }

    /// <summary>双线性取一个通道（坐标已是底图像素，越界钳边）。</summary>
    static unsafe double Pick(byte* p, int sw, int sh, double x, double y, int ch)
    {
        if (x < 0) x = 0; else if (x > sw - 1.001) x = sw - 1.001;
        if (y < 0) y = 0; else if (y > sh - 1.001) y = sh - 1.001;
        int x0 = (int)x, y0 = (int)y;
        int fx = (int)((x - x0) * 256); if (fx > 255) fx = 255;
        int fy = (int)((y - y0) * 256); if (fy > 255) fy = 255;
        int x1 = x0 + 1 < sw ? x0 + 1 : x0;
        int y1 = y0 + 1 < sh ? y0 + 1 : y0;
        int ix = 256 - fx, iy = 256 - fy;
        int r0 = y0 * sw * 4, r1 = y1 * sw * 4;
        int a = p[r0 + x0 * 4 + ch], b = p[r0 + x1 * 4 + ch];
        int c = p[r1 + x0 * 4 + ch], d = p[r1 + x1 * 4 + ch];
        return ((a * ix + b * fx) * iy + (c * ix + d * fx) * fy) >> 16;
    }
}

/// <summary>一块玻璃的材质参数（由「外观」设置换算而来）。</summary>
public struct GlassStyle
{
    public double Refract;      // 折射强度（相对折射带宽度）
    public double Dispersion;   // 色散
    public double Specular;     // 边缘高光
    public double TintAlpha;    // 白雾
    public double BlurMix;      // 中心区用重模糊底图的权重（0=全清晰，1=全模糊）
    public int SoftRadius;      // 毛玻璃模糊半径（底图像素）
    public double Magnify;      // 中心放大（鱼眼），0 = 关
    public double Veil;         // 半透明朦胧：暗色薄纱权重（0..1）
    public double Lift;         // 薄纱之上再抬一点白，玻璃才「亮」得起来
}
