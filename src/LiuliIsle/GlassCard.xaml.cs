using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace LiuliIsle;

public partial class GlassCard : UserControl
{
    ImageSource? _clear;
    ImageSource? _blur;
    CardMode _mode = CardMode.Frosted;
    double _tintOpacity = 0.01;
    double _opacityPct = 1;
    double _radius = 18;
    double _shadow = 50;
    Point _lastPoint;
    Size _lastRoot;
    Size _lastSelf;
    bool _hooked;
    double _refract;   // 0 = 纯实时矢量玻璃；>0 = 启用截图折射带

    // ---- 真折射（逐像素）----
    GlassPane? _pane;
    double _wantX = -1e9, _wantY = -1e9, _wantW = -1e9, _wantH = -1e9, _wantR = -1e9;
    double _haveX, _haveY;          // 当前这张玻璃位图当初是按哪个屏幕位置渲染的

    public Color TintColor { get; set; } = Colors.White;

    // 透明玻璃：上下最亮的一条“水晶切边”
    static readonly Brush EdgeBright = FrozenEdge(new LinearGradientBrush(new GradientStopCollection
    {
        new GradientStop(Color.FromArgb(0xF8, 255, 255, 255), 0),
        new GradientStop(Color.FromArgb(0x96, 255, 255, 255), 0.06),
        new GradientStop(Color.FromArgb(0x2A, 255, 255, 255), 0.35),
        new GradientStop(Color.FromArgb(0x2E, 255, 255, 255), 0.65),
        new GradientStop(Color.FromArgb(0xA8, 255, 255, 255), 0.94),
        new GradientStop(Color.FromArgb(0xE8, 255, 255, 255), 1),
    }, new Point(0, 0), new Point(0, 1)));

    // 毛玻璃：很淡的一圈轮廓
    static readonly Brush EdgeSoft = FrozenEdge(new LinearGradientBrush(new GradientStopCollection
    {
        new GradientStop(Color.FromArgb(0x38, 255, 255, 255), 0),
        new GradientStop(Color.FromArgb(0x1C, 255, 255, 255), 0.35),
        new GradientStop(Color.FromArgb(0x1C, 255, 255, 255), 0.65),
        new GradientStop(Color.FromArgb(0x2A, 255, 255, 255), 1),
    }, new Point(0, 0), new Point(0, 1)));

    static Brush FrozenEdge(Brush b) { b.Freeze(); return b; }

    /// <summary>桌面卡片用逐像素折射的玻璃；菜单、弹层、设置预览用图层近似。</summary>
    public bool UseLiquidPane { get; set; }

    public GlassCard()
    {
        InitializeComponent();
        SizeChanged += (_, _) => { ApplyRadius(); UpdateClip(); UpdateBackdrop(); };
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        MouseEnter += (_, _) => AnimateShine(1.0);
        MouseLeave += (_, _) => AnimateShine(0.0);
    }

    /// <summary>卡片内容。GlassCard 自身的视觉树固定为玻璃分层，内容通过 InnerContent 注入。</summary>
    public object? InnerContent
    {
        get => ContentHost.Content;
        set => ContentHost.Content = value;
    }

    public void ApplyAppearance(LiuliSettings s, ImageSource? clear, ImageSource? blur)
    {
        _clear = clear;
        _blur = blur;
        TintColor = Colors.White;
        _mode = (CardMode)s.CardBg;
        _opacityPct = Math.Clamp(s.CardOpacity, 1, 95);
        _tintOpacity = clear == null
            ? Math.Clamp(0.05 + s.CardOpacity / 100.0 * 0.50, 0.0, 0.95)
            : Math.Clamp(s.CardOpacity / 100.0, 0.0, 1.0);
        _refract = Math.Clamp(s.EdgeRefract, 0, 100);
        _radius = Math.Clamp(s.CardRadius, 4, 48);
        _shadow = Math.Clamp(s.CardShadow, 0, 100);
        SyncPane();
        Apply();
    }

    /// <summary>毛玻璃菜单。</summary>
    public void ApplyMenu(LiuliSettings s, ImageSource? clear, ImageSource? blur)
    {
        _clear = clear;
        _blur = blur;
        _mode = CardMode.Frosted;
        _radius = 18;
        _shadow = 55;
        TintColor = Color.FromRgb(0x2C, 0x2C, 0x30);
        _tintOpacity = 0.88;
        SyncPane();
        Apply();
    }

    /// <summary>底部弹层（组内项目）。</summary>
    public void ApplySheet(LiuliSettings s, ImageSource? clear, ImageSource? blur)
    {
        _clear = clear;
        _blur = blur;
        _mode = CardMode.Frosted;
        _radius = 28;
        _shadow = 60;
        TintColor = Color.FromRgb(0x2C, 0x2C, 0x30);
        _tintOpacity = 0.80;
        SyncPane();
        Apply();
    }

    public void RefreshBackdrops(ImageSource? clear, ImageSource? blur)
    {
        _clear = clear;
        _blur = blur;
        SyncPane();
        Apply();
    }

    void SyncPane()
    {
        bool want = UseLiquidPane && _mode == CardMode.Frosted;
        if (want)
        {
            if (_pane == null)
            {
                _pane = new GlassPane();
                _pane.Rendered += OnPaneRendered;
                GlassBackdrop.Register(_pane);
                GlassBackdrop.AddLiveUser();
                SetFrameTracking(true);
            }
        }
        else if (_pane != null)
        {
            _pane.Rendered -= OnPaneRendered;
            GlassBackdrop.Unregister(_pane);
            GlassBackdrop.RemoveLiveUser();
            _pane = null;
            SetFrameTracking(false);
        }
    }

    void OnPaneRendered()
    {
        if (_pane?.Current == null) return;
        WallImage.Source = _pane.Current;
        WallImage.Width = Math.Max(1, ActualWidth);
        WallImage.Height = Math.Max(1, ActualHeight);
        _haveX = _wantX; _haveY = _wantY;
        WallHost.Visibility = Visibility.Visible;
        WallOffset.X = 0;
        WallOffset.Y = 0;
        // 整块玻璃（中心 + 边缘）都由同一次逐像素渲染给出，叠加层必须全部让位，
        // 否则又会变成“糊 + 白雾”，也会重新出现内容和边框两张皮。
        TintLayer.Background = Brushes.Transparent;
        TintLayer.Opacity = 0;
        BaseTintLayer.Background = Brushes.Transparent;
        GlowLayer.Visibility = Visibility.Collapsed;
        SpecularLayer.Visibility = Visibility.Collapsed;
        InnerEdgeLayer.Visibility = Visibility.Collapsed;
        ShineLayer.Visibility = Visibility.Visible;
        ShineLayer.BorderBrush = EdgeSoft;
        ShineLayer.BorderThickness = new Thickness(1);
        SetRim(false);

        // 渲染期间几何又变了（拖动中）：立刻补算，保证最后停下来的那一帧对得上
        // 输出位图是半分辨率的，比较时必须换算回屏幕像素，
        // 否则这里永远判定“几何又变了” -> 无限重算（实测 CPU 220%）。
        double wantOutW = Math.Round(_pane.ScreenW * GlassPane.OutScale);
        double wantOutH = Math.Round(_pane.ScreenH * GlassPane.OutScale);
        if (Math.Abs(_pane.RenderedX - _pane.ScreenX) > 0.5 || Math.Abs(_pane.RenderedY - _pane.ScreenY) > 0.5
            || Math.Abs(_pane.OutW - wantOutW) > 0.5 || Math.Abs(_pane.OutH - wantOutH) > 0.5
            || Math.Abs(_pane.RadiusPx - _wantR) > 0.5)
            _pane.Invalidate();
    }

    /// <summary>
    /// 有效圆角：按卡片尺寸走（约短边 11%，上限 30），
    /// 取「设置值」与「按尺寸算出的值」中更大者，卡片越大越圆润。
    /// </summary>
    double EffectiveRadius()
    {
        double bySize = Math.Min(30, Math.Min(ActualWidth, ActualHeight) * 0.11);
        return Math.Clamp(Math.Max(_radius, bySize), 4, 48);
    }

    /// <summary>当前实际生效的圆角（含尺寸自适应），供内容安全边距和选中框保持一致。</summary>
    internal double CurrentRadius => EffectiveRadius();

    void ApplyRadius()
    {
        // 边缘进光的三层描边是按大卡片调的：小按钮（比如桌面的「＋ 新建分组」）要按比例收窄，
        // 否则三层光会糊满整块，看起来就是一团白雾。
        double k = Math.Clamp(Math.Min(ActualWidth, ActualHeight) / 160, 0.22, 1);
        RimGlow1.BorderThickness = new Thickness(3 * k);
        RimGlow2.BorderThickness = new Thickness(7 * k);
        RimGlow3.BorderThickness = new Thickness(12 * k);

        CornerRadius rc = new(EffectiveRadius());
        ShadowBorder.CornerRadius = rc;
        ShineLayer.CornerRadius = rc;
        ShadeLayer.CornerRadius = rc;
        GlowLayer.CornerRadius = rc;
        InnerEdgeLayer.CornerRadius = new CornerRadius(Math.Max(2, rc.TopLeft - 2));
        SpecularLayer.CornerRadius = rc;
        BaseTintLayer.CornerRadius = rc;
        RimGlow1.CornerRadius = rc;
        RimGlow2.CornerRadius = rc;
        RimGlow3.CornerRadius = rc;
        ChromaFringe.CornerRadius = new CornerRadius(Math.Max(1, rc.TopLeft - 1.6));
        UpdateShadowClip(rc.TopLeft);
    }

    /// <summary>投影只保留卡片外侧：裁剪区 = 大矩形 减去 卡片圆角矩形。</summary>
    void UpdateShadowClip(double r)
    {
        if (ActualWidth < 1 || ActualHeight < 1) { ShadowHost.Clip = null; return; }
        var outer = new RectangleGeometry(new Rect(-300, -300, ActualWidth + 600, ActualHeight + 600));
        var inner = new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight), r, r);
        var clip = Geometry.Combine(outer, inner, GeometryCombineMode.Exclude, null);
        clip.Freeze();
        ShadowHost.Clip = clip;
    }

    void Apply()
    {
        ApplyRadius();
        switch (_mode)
        {
            case CardMode.Solid:
                TintLayer.Background = new SolidColorBrush(Color.FromRgb(0x2C, 0x2C, 0x2E));
                TintLayer.Opacity = 1;
                WallHost.Visibility = Visibility.Collapsed;
                BaseTintLayer.Background = Brushes.Transparent;
                GlowLayer.Visibility = Visibility.Collapsed;
                InnerEdgeLayer.Visibility = Visibility.Collapsed;
                SpecularLayer.Visibility = Visibility.Collapsed;
                ShineLayer.BorderThickness = new Thickness(0);
                SetRim(false);
                SpecularLayer.Opacity = 1;
                break;
            case CardMode.Clear:
            case CardMode.Frosted:
                if (UseLiquidPane && _pane == null)
                {
                    // ── 实时矢量玻璃（默认）──────────────────────────────
                    // 内部一个像素都不画：直接透出真实桌面，和壁纸引擎同步刷新，
                    // 不可能卡顿、也不可能出现“内容和边框两张图”。
                    // 玻璃感全部由矢量层给出：薄雾 + 边缘三层进光 + 亮线 + 色散。
                    WallHost.Visibility = Visibility.Collapsed;
                    BaseTintLayer.Background = Brushes.Transparent;
                    TintLayer.Background = Brushes.White;
                    // 1% 时 ≈ 0.0055，肉眼就是全透明；往上拉才逐渐起白雾
                    TintLayer.Opacity = Math.Clamp(_opacityPct / 100.0 * 0.55, 0, 0.6);
                    GlowLayer.Visibility = Visibility.Collapsed;
                    SpecularLayer.Visibility = Visibility.Collapsed;
                    SetRim(true);
                    InnerEdgeLayer.Visibility = Visibility.Visible;
                    ShineLayer.Visibility = Visibility.Visible;
                    ShineLayer.BorderBrush = EdgeBright;
                    ShineLayer.BorderThickness = new Thickness(1.2);
                }
                else if (_pane != null)
                {
                    // ── 实时逐像素液态玻璃：整张卡片一帧算完，不留任何矢量叠加 ──
                    TintLayer.Background = Brushes.Transparent;
                    TintLayer.Opacity = 0;
                    BaseTintLayer.Background = Brushes.Transparent;
                    GlowLayer.Visibility = Visibility.Collapsed;
                    SpecularLayer.Visibility = Visibility.Collapsed;
                    SpecularLayer.Opacity = 1;
                    SetRim(false);
                    InnerEdgeLayer.Visibility = Visibility.Collapsed;
                    ShineLayer.Visibility = Visibility.Visible;
                    ShineLayer.BorderBrush = EdgeSoft;
                    ShineLayer.BorderThickness = new Thickness(1);
                    WallHost.Visibility = _pane.Current != null ? Visibility.Visible : Visibility.Collapsed;
                }
                else
                {
                    // ── 菜单 / 弹层 / 设置预览：沿用整屏底图近似 ──────────
                    SetRim(true, wide: false);
                    SpecularLayer.Opacity = 1;
                    GlowLayer.Visibility = Visibility.Visible;
                    InnerEdgeLayer.Visibility = Visibility.Visible;
                    TintLayer.Background = new SolidColorBrush(TintColor);
                    TintLayer.Opacity = _tintOpacity;
                    ShineLayer.Visibility = Visibility.Visible;
                    ShineLayer.BorderThickness = new Thickness(1.5);
                    if (_clear != null)
                    {
                        WallHost.Visibility = Visibility.Visible;
                        BaseTintLayer.Background = Brushes.Transparent;
                    }
                    else
                    {
                        WallHost.Visibility = Visibility.Collapsed;
                        BaseTintLayer.Background = new SolidColorBrush(Color.FromArgb(0x2E, 0x10, 0x10, 0x14));
                    }
                }
                break;
        }

        double opacity = _shadow == 0 ? 0 : 0.05 + _shadow / 100.0 * 0.45;
        ShadowBorder.Effect = new DropShadowEffect
        {
            Color = Colors.Black,
            Direction = 90,
            ShadowDepth = 4 + _shadow * 0.06,
            BlurRadius = 26 + _shadow * 0.34,
            Opacity = opacity,
            RenderingBias = RenderingBias.Performance,
        };

        UpdateClip();
        UpdateBackdrop(force: true);


        SyncPane();
    }

    /// <summary>边缘进光层。wide=false 只留最里面那圈细光（菜单、预览这种小面板用）。</summary>
    void SetRim(bool on, bool wide = true)
    {
        var v = on ? Visibility.Visible : Visibility.Collapsed;
        RimGlow1.Visibility = v;
        ChromaFringe.Visibility = v;
        RimGlow2.Visibility = on && wide ? Visibility.Visible : Visibility.Collapsed;
        RimGlow3.Visibility = on && wide ? Visibility.Visible : Visibility.Collapsed;
    }

    void AnimateShine(double to)
    {
        ShadeLayer.BeginAnimation(OpacityProperty,
            new DoubleAnimation(to, TimeSpan.FromMilliseconds(150)));
    }

    void UpdateClip()
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        double r = EffectiveRadius();
        GlassHost.Clip = new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight), r, r);
    }

    void OnLoaded(object sender, RoutedEventArgs e)
    {
        SyncPane();
        SetFrameTracking(_pane != null);
        UpdateBackdrop(force: true);
    }

    /// <summary>只有“截图折射”模式才需要逐帧跟随窗口位置；实时矢量模式不挂任何每帧回调。</summary>
    void SetFrameTracking(bool on)
    {
        if (on && !_hooked)
        {
            CompositionTarget.Rendering += OnRendering;
            _hooked = true;
        }
        else if (!on && _hooked)
        {
            CompositionTarget.Rendering -= OnRendering;
            _hooked = false;
        }
    }

    void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_hooked)
        {
            CompositionTarget.Rendering -= OnRendering;
            _hooked = false;
        }
        if (_pane != null)
        {
            _pane.Rendered -= OnPaneRendered;
            GlassBackdrop.Unregister(_pane);
            GlassBackdrop.RemoveLiveUser();
            _pane = null;
        }
    }

    void OnRendering(object? sender, EventArgs e) => UpdateBackdrop();

    void UpdateBackdrop(bool force = false)
    {
        if (ActualWidth < 1 || ActualHeight < 1) return;
        if (UseLiquidPane && _pane == null) return;   // 实时矢量玻璃：没有要逐帧同步的截图

        if (_pane != null)
        {
            double dpi = 1;
            try { dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip; } catch { }
            Point sp;
            try { sp = PointToScreen(new Point(0, 0)); } catch { sp = new Point(-1, -1); }
            if (sp.X < -1) return;

            double w = ActualWidth * dpi, h = ActualHeight * dpi;
            double rr = EffectiveRadius() * dpi;
            bool moved = force || Math.Abs(sp.X - _wantX) > 0.5 || Math.Abs(sp.Y - _wantY) > 0.5
                         || Math.Abs(w - _wantW) > 0.5 || Math.Abs(h - _wantH) > 0.5
                         || Math.Abs(rr - _wantR) > 0.5;
            if (moved)
            {
                _wantX = sp.X; _wantY = sp.Y; _wantW = w; _wantH = h; _wantR = rr;
                _pane.SetGeometry(sp.X, sp.Y, w, h, rr);
            }
            var frame = _pane.Current;
            if (frame != null)
            {
                if (!ReferenceEquals(WallImage.Source, frame))
                {
                    WallImage.Source = frame;
                    WallImage.Width = Math.Max(1, ActualWidth);
                    WallImage.Height = Math.Max(1, ActualHeight);
                    WallHost.Visibility = Visibility.Visible;
                            }
                WallOffset.X = 0;
                WallOffset.Y = 0;
                return;
            }
            // 第一帧还没算出来：保持透明（内部本来就该直接透出实时桌面），
            // 绝不退回整屏图层——之前“内容和边框割裂”就是这个补偿+回退造成的。
            return;
        }

        LayeredBackdrop(force);
    }

    /// <summary>图层近似（菜单 / 弹层 / 没有截屏像素时的退路）。</summary>
    void LayeredBackdrop(bool force)
    {
        var root = Window.GetWindow(this)?.Content as FrameworkElement;
        if (root == null) return;

        var image = _mode == CardMode.Frosted ? _blur ?? _clear : _clear;
        if (image == null)
        {
            WallHost.Visibility = Visibility.Collapsed;
            return;
        }
        if (_mode != CardMode.Solid) WallHost.Visibility = Visibility.Visible;
        if (WallImage.Source != image) WallImage.Source = image;

        Point p;
        try { p = TransformToAncestor(root).Transform(new Point(0, 0)); }
        catch { return; }
        var rootSize = new Size(root.ActualWidth, root.ActualHeight);

        var self = new Size(ActualWidth, ActualHeight);
        if (!force && p == _lastPoint && rootSize == _lastRoot && self == _lastSelf) return;
        _lastPoint = p;
        _lastRoot = rootSize;
        _lastSelf = self;

        const double lens = 1.02;
        WallImage.Width = Math.Max(1, rootSize.Width * lens);
        WallImage.Height = Math.Max(1, rootSize.Height * lens);
        WallOffset.X = ActualWidth * 0.5 * (1 - lens) - p.X * lens;
        WallOffset.Y = ActualHeight * 0.5 * (1 - lens) - p.Y * lens;
    }
}
