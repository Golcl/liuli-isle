using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace LiuliIsle;

/// <summary>
/// 桌面层窗口：只把「分组」以液态玻璃卡片的形式浮在真实桌面之上。
/// 窗口除卡片（以及临时出现的菜单 / 提示条）以外的区域完全透明（alpha = 0），
/// 系统会把这些区域的鼠标消息直接交给下面的桌面窗口 —— 桌面右键菜单、鼠标框选、
/// 拖动 / 重命名图标等一切原生功能都保持原样。桌面空白处普通左键拖动由系统原生画出选框、
/// 选中桌面图标，同时旁边的透明层同步点亮被框住的卡片，实现原生图标与卡片一起多选。
/// </summary>
public partial class DesktopWindow : Window
{
    readonly DispatcherTimer _styleTimer;
    readonly DispatcherTimer _shellWatch;
    readonly DispatcherTimer _rePin;
    readonly ItemDragHelper _itemDrag;
    readonly GlassMenuPresenter _menu;
    IntPtr _lastShell;

    ImageSource? _clear;
    ImageSource? _blur;

    // 卡片自由拖动（分组卡按住标题栏；「新建分组」卡整张都能拖）
    FrameworkElement? _dragCard;
    UIElement? _dragSurface;
    Point _dragStart;
    bool _draggingCard;
    readonly List<(FrameworkElement el, double x, double y)> _dragSet = new();   // 这次拖动带着一起走的卡片

    // 卡片选区（桌面左键框选）：选中的卡片带高亮，之后拖任意一张选中的卡 = 整组一起移动
    readonly HashSet<GroupCardControl> _selCards = new();
    IntPtr _hwnd;
    IntPtr _mouseHook;
    Native.LowLevelMouseProc? _mouseProc;
    bool _hookDown;                  // 正在跟随一次「桌面空白处左键按下」（全程放行给系统桌面，不吞消息）
    int _hookX, _hookY;              // 最近一次光标位置（屏幕物理像素）
    bool _marqueeOn;
    bool _marqueeMoved;
    Point _marqueeStart;
    HashSet<GroupCardControl>? _marqueeBaseCards;       // Ctrl+框选时保留原有选区
    HashSet<GroupCardControl>? _marqueeOriginalCards;   // Esc 取消时还原框选前选区
    DispatcherTimer? _marqueeTimer;
    List<Rect> _iconRects = new();
    long _iconRectsAt;
    DispatcherTimer? _iconRectsTimer;

    // 从系统桌面把图标拖到卡片上
    GroupCardControl? _dropHover;
    readonly List<FrameworkElement> _snapGuideElements = new();

    public DesktopWindow()
    {
        InitializeComponent();
        Left = 0;
        Top = 0;
        Width = SystemParameters.PrimaryScreenWidth;
        Height = SystemParameters.PrimaryScreenHeight;

        SourceInitialized += OnSourceInitialized;
        Loaded += (_, _) =>
        {
            FitToMonitor();
            ApplyStyle();
            RefreshIconRectsIfStale();
        };
        SizeChanged += (_, _) => ScheduleStyle();

        AppState.GroupsChanged += OnGroupsChanged;
        AppState.StyleChanged += OnStyleChanged;

        _styleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
        _styleTimer.Tick += (_, _) => { _styleTimer.Stop(); ApplyStyle(); };

        // Win+D 会把桌面层抬到我们的窗口之上，这里持续贴回壁纸上层
        _shellWatch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _shellWatch.Tick += (_, _) => WatchShell();

        _rePin = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _rePin.Tick += (_, _) => RepinToDesktop();

        _itemDrag = new ItemDragHelper(Overlay, () => CardsCanvas.Children.OfType<GroupCardControl>(),
            OnItemTileClicked, OnItemDropped, ReorderItems);

        _menu = new GlassMenuPresenter(this, MenuLayer,
            () => (AppState.Data.Settings, _clear, _blur));

        PreviewKeyDown += OnPreviewKeyDown;
        // 卡片内部很多按下事件都会标成 Handled（图标点选 / 卡片内框选 / 标题栏拖动），
        // 用 handledEventsToo 在隧道阶段统一拦截：点到改名框外面就先把改名提交掉。
        AddHandler(PreviewMouseDownEvent, new MouseButtonEventHandler((_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left) return;
            if (HasActiveRename() && !IsRenameBoxSource(e.OriginalSource as DependencyObject))
                CommitAllRenames(true);
        }), handledEventsToo: true);
        Deactivated += (_, _) => CommitAllRenames(true);
        GlassBackdrop.Updated += OnGlassBackdropUpdated;
        GlassBackdrop.PauseWhen = () => _itemDrag.IsDragging;
        DragOver += OnExternalDragOver;
        DragLeave += (_, _) => ClearDropHover();
        Drop += OnExternalDrop;
    }

    // ---------------- 桌面层级与 DPI ----------------

    /// <summary>SystemParameters 在逐显示器缩放下可能返回物理像素，这里按监视器 DPI 换算成 DIP。</summary>
    void FitToMonitor()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            var monitor = Native.MonitorFromWindow(hwnd, 1 /* MONITOR_DEFAULTTOPRIMARY */);
            var info = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
            if (!Native.GetMonitorInfo(monitor, ref info)) return;

            uint dpi = Native.GetDpiForWindow(hwnd);
            double scale = dpi == 0 ? 1.0 : dpi / 96.0;
            var rc = info.rcMonitor;
            Left = rc.Left / scale;
            Top = rc.Top / scale;
            Width = (rc.Right - rc.Left) / scale;
            Height = (rc.Bottom - rc.Top) / scale;
        }
        catch { }
    }

    void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        int ex = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
        Native.SetWindowLong(hwnd, Native.GWL_EXSTYLE, ex | Native.WS_EX_TOOLWINDOW);
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
        _hwnd = hwnd;
        HookDesktopMouse();
        // 桌面图标边界缓存：定时在正常消息循环里刷新（绝不在鼠标钩子里做跨进程读取）
        _iconRectsTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(1200) };
        _iconRectsTimer.Tick += (_, _) => { if (IsLoaded && _hwnd != IntPtr.Zero) RefreshIconRectsIfStale(); };
        _iconRectsTimer.Start();

        Native.SetWindowPos(hwnd, InsertAboveShell(), 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);

        _lastShell = Native.GetShellWindow();
        _shellWatch.Start();
        _rePin.Start();
    }

    /// <summary>插到“桌面 Shell 上面那个窗口”的后面，即紧贴桌面之上、普通窗口之下。</summary>
    static IntPtr InsertAboveShell()
    {
        var shell = Native.GetShellWindow();
        if (shell == IntPtr.Zero) return IntPtr.Zero; // HWND_TOP
        var above = Native.GetWindow(shell, 3 /* GW_HWNDPREV */);
        return above != IntPtr.Zero ? above : IntPtr.Zero;
    }

    /// <summary>把窗口贴回桌面层上方（资源管理器重启 / Win+D 后恢复）。</summary>
    void RepinToDesktop()
    {
        if (!IsLoaded) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        Native.SetWindowPos(hwnd, InsertAboveShell(), 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    void WatchShell()
    {
        var shell = Native.GetShellWindow();
        if (shell == _lastShell || shell == IntPtr.Zero) return;
        _lastShell = shell;
        RepinToDesktop();
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_WINDOWPOSCHANGING = 0x0046;
        if (msg == WM_WINDOWPOSCHANGING)
        {
            var wp = Marshal.PtrToStructure<Native.WINDOWPOS>(lParam);
            if ((wp.flags & Native.SWP_NOZORDER) == 0)
            {
                wp.hwndInsertAfter = InsertAboveShell();
                Marshal.StructureToPtr(wp, lParam, false);
            }
        }
        return IntPtr.Zero;
    }

    protected override void OnClosed(EventArgs e)
    {
        ClearSnapGuides();
        UnhookDesktopMouse();
        _marqueeTimer?.Stop();
        _iconRectsTimer?.Stop();
        _styleTimer.Stop();
        _shellWatch.Stop();
        _rePin.Stop();
        GlassBackdrop.Updated -= OnGlassBackdropUpdated;
        GlassBackdrop.Stop();
        base.OnClosed(e);
    }

    // ---------------- 壁纸取样与外观 ----------------

    void ScheduleStyle()
    {
        _styleTimer.Stop();
        _styleTimer.Start();
    }

    void OnStyleChanged(object? source, EventArgs e) => ScheduleStyle();

    void OnGroupsChanged(object? source, EventArgs e)
    {
        if (source == this) return;
        RenderCards();
    }

    void ApplyStyle()
    {
        if (!IsLoaded) return;
        RegenerateBackdrops();
        RenderCards();
    }

    /// <summary>
    /// 卡片底图：优先用「实时截取的当前桌面」（动态壁纸 / 壁纸引擎也能对上），
    /// 截屏不可用时才退回按壁纸文件渲染。
    /// </summary>
    void RegenerateBackdrops()
    {
        if (!IsLoaded || ActualWidth < 10 || ActualHeight < 10) return;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var hwnd = new WindowInteropHelper(this).Handle;
        GlassBackdrop.Attach(hwnd, ActualWidth, ActualHeight, dpi);
        if (GlassBackdrop.HasCapture)
        {
            _clear = GlassBackdrop.Clear;
            _blur = GlassBackdrop.Blur;
            return;
        }
        var s = AppState.Data.Settings;
        var tint = Color.FromArgb(0xA6, 0x18, 0x18, 0x1E);
        _clear = WallpaperRenderer.Render(AppState.WallpaperImage, ActualWidth, ActualHeight, 0, dpi,
            vignette: false, overlay: tint);
        _blur = WallpaperRenderer.Render(AppState.WallpaperImage, ActualWidth, ActualHeight,
            Math.Max(0.2, s.CardBlur), dpi, vignette: false, overlay: tint);
    }

    /// <summary>后台每隔 1 秒多重新截一次桌面，壁纸变了（含动态壁纸）卡片底图跟着变。</summary>
    void OnGlassBackdropUpdated()
    {
        if (!IsLoaded || !GlassBackdrop.HasCapture) return;
        _clear = GlassBackdrop.Clear;
        _blur = GlassBackdrop.Blur;
        foreach (var child in CardsCanvas.Children)
        {
            if (child is GroupCardControl gc) gc.RefreshBackdrops(_clear, _blur);
            else if (child is GlassCard g) g.RefreshBackdrops(_clear, _blur);
        }
    }

    // ---------------- 卡片渲染与摆放 ----------------

    const double DefaultCardWidth = 236;
    const double MinCardWidth = 168;
    const double MinCardHeight = 130;
    const double MinTimeCardWidth = 220;
    const double MinTimeCardHeight = 138;

    GroupCardControl NewStyledCard(LiuliGroup group)
    {
        var card = new GroupCardControl(group)
        {
            Width = group.DeskW is double w && w >= MinCardWidth ? w : DefaultWidthFor(group),
        };
        if (group.DeskH is double h && h >= MinCardHeight)
        {
            // 拖边框设的高度只当“至少这么高”：之后加了图标 / 名字换行变多时自动长高，绝不把图标裁掉
            card.Height = Math.Max(h, Math.Ceiling(MeasureCardHeight(card)));
        }
        card.ApplyAppearance(AppState.Data.Settings, _clear, _blur);
        return card;
    }

    static double DefaultWidthFor(LiuliGroup group) => group.CardType != "group" ? 292 : DefaultCardWidth;

    const double DefaultTop = 36;
    const double DefaultRight = 44;
    const double DefaultGap = 16;

    void RenderCards()
    {
        if (_draggingCard || _resizeCard != null) return;
        CardsCanvas.Children.Clear();
        _selCards.Clear();
        _dropHover = null;
        var settings = AppState.Data.Settings;
        double w = ActualWidth > 10 ? ActualWidth : SystemParameters.PrimaryScreenWidth;
        double h = ActualHeight > 10 ? ActualHeight : SystemParameters.PrimaryScreenHeight;

        // 默认槽位（没保存过位置的卡片）：屏幕右侧从上往下排，一列放不下就换到左边一列。
        // 高度按卡片实际高度累加，卡片调高/调宽后也不会互相重叠。
        double slotRight = w - DefaultRight;
        // 「＋ 新建分组」按钮默认钉在右上角，分组卡的默认槽位从它下面开始排，免得叠在一起
        double slotTop = settings.PlusCard ? PlusDefaultTop + PlusIconSize + 16 : DefaultTop;
        double slotBottom = h - 16;
        Point TakeSlot(double cardW, double cardH)
        {
            if (slotTop > DefaultTop && slotTop + cardH > slotBottom)
            {
                slotTop = DefaultTop;
                slotRight -= DefaultCardWidth + DefaultGap;
            }
            var p = new Point(Math.Max(8, slotRight - cardW), slotTop);
            slotTop += Math.Ceiling(cardH) + DefaultGap;
            return p;
        }

        foreach (var group in AppState.Data.Groups)
        {
            var card = NewStyledCard(group);
            AttachCard(card);
            CardsCanvas.Children.Add(card);
            double ch = MeasureCardHeight(card);
            Point pos;
            if (group.DeskX is double gx && group.DeskY is double gy)
                pos = new Point(Math.Clamp(gx, 8, Math.Max(8, w - card.Width - 8)), Math.Clamp(gy, 8, Math.Max(8, h - ch - 4)));
            else
                pos = TakeSlot(card.Width, ch);
            Canvas.SetLeft(card, pos.X);
            Canvas.SetTop(card, pos.Y);
        }

        if (settings.PlusCard)
        {
            var plus = BuildPlusCard();
            // 整张卡都能按住拖动；先挂拖拽再挂点击：真拖动了的话松开那一下会被吃掉，不会误触发菜单
            AttachDragCore(plus, plus, null);
            plus.MouseLeftButtonUp += (_, e) => { if (!e.Handled) CreateGroup(); };
            CardsCanvas.Children.Add(plus);
            // 默认位置：桌面右上角；拖过之后就按保存的位置（PlusDeskX / PlusDeskY）
            Point pos;
            if (settings.PlusDeskX is double px && settings.PlusDeskY is double py)
                pos = new Point(Math.Clamp(px, 8, Math.Max(8, w - plus.Width - 8)), Math.Clamp(py, 8, Math.Max(8, h - plus.Height - 4)));
            else
                pos = new Point(Math.Max(8, w - plus.Width - PlusDefaultRight), PlusDefaultTop);
            Canvas.SetLeft(plus, pos.X);
            Canvas.SetTop(plus, pos.Y);
        }
    }

    /// <summary>卡片在当前宽度下的实际高度（用于默认槽位、位置夹紧）。</summary>
    static double MeasureCardHeight(FrameworkElement card)
    {
        double width = double.IsNaN(card.Width) ? DefaultCardWidth : card.Width;
        double keep = card.Height;
        if (!double.IsNaN(keep)) card.Height = double.NaN;   // 量的是内容自身需要多高，不受固定高度影响
        card.Measure(new Size(width, double.PositiveInfinity));
        double ch = card.DesiredSize.Height;
        if (!double.IsNaN(keep)) card.Height = keep;
        card.InvalidateMeasure();
        return ch > 10 ? ch : 196;
    }
    void AttachCard(GroupCardControl card)
    {
        card.TilePressed += (item, tile, clicks, mini) =>
            _itemDrag.OnTilePressed(card, item, tile, clicks, mini);
        card.TileMenuRequested += (item, _) => ShowItemShellMenu(item);
        card.MenuRequested += (_, target) => ShowCardMenu(card, target);
        card.SelectionGestureStarted += OnCardSelectionGesture;
        AttachCardResize(card);
        card.MouseRightButtonUp += (_, e) =>
        {
            _menu.Show(e.GetPosition(MenuLayer), CardMenuItems(card));
            e.Handled = true;
        };
        AttachCardDrag(card);
    }

    const double PlusIconSize = 52;        // 桌面「新建分组」按钮的边长
    const double PlusDefaultRight = 20;    // 没拖过时默认贴在桌面右上角
    const double PlusDefaultTop = 20;

    /// <summary>
    /// 桌面上的「新建分组」：跟分组卡同一套液态玻璃样式的小方块，中间一个「＋」；
    /// 不显示文字（悬停用 Tooltip 提示），默认贴在桌面右上角，整块按住可以拖到任意位置。
    /// </summary>
    FrameworkElement BuildPlusCard()
    {
        var glass = new GlassCard
        {
            Width = PlusIconSize,
            Height = PlusIconSize,
            Cursor = Cursors.Hand,
            UseLiquidPane = true,
            ToolTip = "新建分组",
        };
        glass.ApplyAppearance(AppState.Data.Settings, _clear, _blur);
        ToolTipService.SetInitialShowDelay(glass, 260);

        // 「＋」用两条圆头白杠画（不依赖字体），带一点投影，亮壁纸上也压得住
        var glyph = new Grid
        {
            Width = 20,
            Height = 20,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        var shadow = new DropShadowEffect { Color = Colors.Black, BlurRadius = 7, ShadowDepth = 1, Opacity = 0.45, Direction = 270 };
        glyph.Children.Add(new Border
        {
            Width = 20, Height = 3, CornerRadius = new CornerRadius(1.5),
            Background = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Effect = shadow,
        });
        glyph.Children.Add(new Border
        {
            Width = 3, Height = 20, CornerRadius = new CornerRadius(1.5),
            Background = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, Effect = shadow,
        });
        glass.InnerContent = glyph;
        return glass;
    }

    void CreateGroup()
    {
        var group = new LiuliGroup { Name = "新建分组" };
        AppState.Data.Groups.Add(group);
        AppState.NotifyGroups(this);
        RenderCards();
        var card = CardsCanvas.Children.OfType<GroupCardControl>()
            .FirstOrDefault(c => c.Group == group);
        card?.BeginRename();
    }

    // ---------------- 拖卡片边框调整大小 ----------------

    // 边框热区宽度（靠边这么多像素内按下就是拖边框）
    const double ResizeZone = 9;

    GroupCardControl? _resizeCard;
    int _resizeEdges;                  // 1=左 2=右 4=上 8=下
    Point _resizeStart;
    double _rsLeft, _rsTop, _rsW, _rsH;

    static int ResizeEdgesAt(FrameworkElement card, Point p)
    {
        double w = card.ActualWidth, h = card.ActualHeight;
        if (w < 20 || h < 20) return 0;
        return (p.X <= ResizeZone ? 1 : 0)
             | (p.X >= w - ResizeZone ? 2 : 0)
             | (p.Y <= ResizeZone ? 4 : 0)
             | (p.Y >= h - ResizeZone ? 8 : 0);
    }

    static Cursor? ResizeCursorFor(int edges) => edges switch
    {
        1 or 2 => Cursors.SizeWE,
        4 or 8 => Cursors.SizeNS,
        (1 | 4) or (2 | 8) => Cursors.SizeNWSE,
        (2 | 4) or (1 | 8) => Cursors.SizeNESW,
        _ => null,
    };

    void UpdateResizeCursor(GroupCardControl card, Point p)
    {
        var cur = ResizeCursorFor(ResizeEdgesAt(card, p));
        if (!ReferenceEquals(card.Cursor, cur)) card.Cursor = cur;
    }

    void AttachCardResize(GroupCardControl card)
    {
        // 用 Preview（隧道）事件：先于图标区框选、瓷砖点击等子元素拿到鼠标，边框热区永远优先
        card.PreviewMouseMove += (_, e) =>
        {
            if (_resizeCard == card) { OnResizeMove(e); return; }
            if (_resizeCard != null || _draggingCard || _itemDrag.IsDragging) return;
            if (e.LeftButton == MouseButtonState.Pressed) return;
            UpdateResizeCursor(card, e.GetPosition(card));
        };
        card.MouseLeave += (_, _) =>
        {
            if (_resizeCard == null && card.Cursor != null) card.Cursor = null;
        };
        card.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left || e.ClickCount != 1) return;
            if (_resizeCard != null || _draggingCard || _itemDrag.IsDragging) return;
            int edges = ResizeEdgesAt(card, e.GetPosition(card));
            if (edges == 0) return;

            _resizeCard = card;
            _resizeEdges = edges;
            _resizeStart = e.GetPosition(CardsCanvas);
            _rsLeft = Canvas.GetLeft(card); if (double.IsNaN(_rsLeft)) _rsLeft = 0;
            _rsTop = Canvas.GetTop(card); if (double.IsNaN(_rsTop)) _rsTop = 0;
            _rsW = card.ActualWidth;
            _rsH = card.ActualHeight;
            card.Width = _rsW;
            card.Height = _rsH;
            var cur = ResizeCursorFor(edges);
            card.Cursor = cur;
            Mouse.OverrideCursor = cur;
            card.CaptureMouse();
            e.Handled = true;
        };
        card.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (_resizeCard != card) return;
            EndResize(true);
            e.Handled = true;
        };
        card.LostMouseCapture += (_, _) =>
        {
            if (_resizeCard == card) EndResize(true);
        };
    }

    void OnResizeMove(MouseEventArgs e)
    {
        var card = _resizeCard;
        if (card == null) return;
        if (e.LeftButton != MouseButtonState.Pressed) { EndResize(true); return; }

        var p = e.GetPosition(CardsCanvas);
        double dx = p.X - _resizeStart.X, dy = p.Y - _resizeStart.Y;
        double screenW = ActualWidth > 10 ? ActualWidth : _rsLeft + _rsW;
        double screenH = ActualHeight > 10 ? ActualHeight : _rsTop + _rsH;
        double minW = card.IsWidgetCard ? MinTimeCardWidth : MinCardWidth;
        double minH = card.IsWidgetCard ? MinTimeCardHeight : MinCardHeight;
        var r = ComputeResize(_resizeEdges, _rsLeft, _rsTop, _rsW, _rsH, dx, dy, screenW, screenH, minW, minH);

        List<CardSnapGuide> guides = new();
        if (SnapGuidesActive)
        {
            (r, guides) = CardAlignmentSnap.SnapResize(_resizeEdges, r, minW, minH,
                CollectSnapTargetRects(card), screenW, screenH);
        }

        Canvas.SetLeft(card, r.Left);
        Canvas.SetTop(card, r.Top);
        card.Width = r.Width;
        card.Height = r.Height;
        RenderSnapGuides(guides);
        e.Handled = true;
    }

    /// <summary>按拖动的边计算新矩形：最小 168×130，左/上不出屏，右/下不出屏。</summary>
    internal static Rect ComputeResize(int edges, double left, double top, double w, double h,
        double dx, double dy, double screenW, double screenH,
        double minW = MinCardWidth, double minH = MinCardHeight)
    {
        double l = left, t = top;
        if ((edges & 1) != 0) { l = left + dx; w = w - dx; }        // 拖左边
        if ((edges & 2) != 0) w = w + dx;                            // 拖右边
        if ((edges & 4) != 0) { t = top + dy; h = h - dy; }          // 拖上边
        if ((edges & 8) != 0) h = h + dy;                            // 拖下边

        // 最小尺寸：拖左/上边时固定对边，只把左边/上边顶回去
        if (w < minW) { if ((edges & 1) != 0) l -= minW - w; w = minW; }
        if (h < minH) { if ((edges & 4) != 0) t -= minH - h; h = minH; }

        // 左/上边界：固定对边往回缩
        if (l < 0) { if ((edges & 1) != 0) w += l; l = 0; }
        if (t < 0) { if ((edges & 4) != 0) h += t; t = 0; }
        if (w < minW) w = minW;
        if (h < minH) h = minH;

        // 右/下边界
        if (l + w > screenW) w = Math.Max(minW, screenW - l);
        if (t + h > screenH) h = Math.Max(minH, screenH - t);

        return new Rect(l, t, w, h);
    }

    void EndResize(bool commit)
    {
        var card = _resizeCard;
        if (card == null) return;
        ClearSnapGuides();
        _resizeCard = null;
        if (card.IsMouseCaptured) card.ReleaseMouseCapture();
        Mouse.OverrideCursor = null;
        card.Cursor = null;
        var group = card.Group;

        if (!commit)
        {
            // 取消：恢复原尺寸和位置
            Canvas.SetLeft(card, _rsLeft);
            Canvas.SetTop(card, _rsTop);
            card.Width = group.DeskW is double pw && pw >= MinCardWidth ? pw : DefaultWidthFor(group);
            if (group.DeskH is double ph && ph >= MinCardHeight) card.Height = ph; else card.Height = double.NaN;
            return;
        }

        // 拖一下没怎么变就别当成调整过尺寸（保持“高度自适应”）
        bool changed = Math.Abs(card.Width - _rsW) > 1.5 || Math.Abs(card.Height - _rsH) > 1.5;
        if (!changed)
        {
            card.Width = group.DeskW is double ow && ow >= MinCardWidth ? ow : DefaultWidthFor(group);
            if (group.DeskH is double oh && oh >= MinCardHeight) card.Height = oh; else card.Height = double.NaN;
        }
        else
        {
            // 拖小了也不会把图标裁掉：高度不低于内容实际需要的高度
            double natural = Math.Ceiling(MeasureCardHeight(card));
            if (card.Height < natural) card.Height = natural;
            group.DeskW = Math.Round(card.Width);
            group.DeskH = Math.Round(card.Height);
        }
        group.DeskX = Canvas.GetLeft(card);
        group.DeskY = Canvas.GetTop(card);
        AppState.NotifyGroups(this);
    }

    // ---------------- 卡片拖动（自由摆放 / 多选后整组一起拖） ----------------

    void AttachCardDrag(GroupCardControl card)
        => AttachDragCore(card, card.DragSurface, src => card.NameContainsRenameBox(src));

    static double LeftOf(FrameworkElement el) { var v = Canvas.GetLeft(el); return double.IsNaN(v) ? 0 : v; }
    static double TopOf(FrameworkElement el) { var v = Canvas.GetTop(el); return double.IsNaN(v) ? 0 : v; }

    /// <summary>按住 surface 拖动 card 在桌面上自由摆放。inRenameBox 不为 null 时，落在改名框里的按下不算拖动。</summary>
    void AttachDragCore(FrameworkElement card, UIElement surface, Func<DependencyObject?, bool>? inRenameBox)
    {
        surface.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left || e.ClickCount != 1) return;
            if (FindAncestor<Button>(e.OriginalSource as DependencyObject) != null) return;
            if (inRenameBox != null && inRenameBox(e.OriginalSource as DependencyObject)) return;
            if (_dragCard != null) return;

            _dragCard = card;
            _dragSurface = surface;
            _dragStart = e.GetPosition(CardsCanvas);
            _draggingCard = false;

            // 多选：按在选中的卡片上 → 选中的卡片整组一起拖；
            // 按在没选中的卡片（或者「＋ 新建分组」）上 → 先取消多选，只拖这一张。
            _dragSet.Clear();
            if (card is GroupCardControl gc && _selCards.Contains(gc) && _selCards.Count > 1)
            {
                foreach (var c in _selCards) _dragSet.Add((c, LeftOf(c), TopOf(c)));
            }
            else
            {
                if (_selCards.Count > 0) ClearCardSelection();
                _dragSet.Add((card, LeftOf(card), TopOf(card)));
            }

            surface.CaptureMouse();
            e.Handled = true;
        };
        surface.MouseMove += (_, e) =>
        {
            if (_dragCard != card) return;
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                EndCardDrag(true);
                return;
            }
            var p = e.GetPosition(CardsCanvas);
            if (!_draggingCard)
            {
                var d = p - _dragStart;
                if (Math.Abs(d.X) < 6 && Math.Abs(d.Y) < 6) return;
                _draggingCard = true;
                foreach (var it in _dragSet)
                {
                    Panel.SetZIndex(it.el, 800);
                    it.el.Opacity = 0.94;
                }
            }
            double sw = ActualWidth > 10 ? ActualWidth : SystemParameters.PrimaryScreenWidth;
            double sh = ActualHeight > 10 ? ActualHeight : SystemParameters.PrimaryScreenHeight;
            double dx = p.X - _dragStart.X, dy = p.Y - _dragStart.Y;
            ClampDragDelta(sw, sh, ref dx, ref dy);
            if (SnapGuidesActive)
            {
                var proposed = DragBoundsAt(dx, dy);
                var (sdx, sdy) = CardAlignmentSnap.DragOffset(proposed,
                    CollectSnapTargetRects(), sw, sh);
                dx += sdx;
                dy += sdy;
                ClampDragDelta(sw, sh, ref dx, ref dy);
            }
            foreach (var it in _dragSet)
            {
                Canvas.SetLeft(it.el, it.x + dx);
                Canvas.SetTop(it.el, it.y + dy);
            }
            if (SnapGuidesActive)
                RenderSnapGuides(CardAlignmentSnap.DragGuides(DragBoundsAt(dx, dy),
                    CollectSnapTargetRects(), sw, sh));
            else
                ClearSnapGuides();
            e.Handled = true;
        };
        surface.MouseLeftButtonUp += (_, e) =>
        {
            if (_dragCard != card) return;
            bool wasDragging = _draggingCard;
            bool collapse = !wasDragging && card is GroupCardControl g && _selCards.Count > 1 && _selCards.Contains(g);
            EndCardDrag(true);
            if (wasDragging) e.Handled = true;   // 只有真的拖了才吃掉这次松开（否则算一次点击，比如「新建分组」）
            else if (collapse) SetCardSelection(new[] { (GroupCardControl)card });   // 在多选里点了某一张卡：回到只选它
        };
        surface.LostMouseCapture += (_, _) =>
        {
            if (_dragCard == card) EndCardDrag(_draggingCard);
        };
    }

    /// <summary>把整组卡片的位移夹在屏幕内：保持选中卡片之间的相对位置，碰到边就一起停。</summary>
    void ClampDragDelta(double sw, double sh, ref double dx, ref double dy)
    {
        double minX = double.MaxValue, maxR = double.MinValue, minY = double.MaxValue, maxB = double.MinValue;
        foreach (var it in _dragSet)
        {
            double w = it.el.ActualWidth, h = it.el.ActualHeight;
            minX = Math.Min(minX, it.x);
            maxR = Math.Max(maxR, it.x + w);
            minY = Math.Min(minY, it.y);
            maxB = Math.Max(maxB, it.y + h);
        }
        double loX = 8 - minX, hiX = Math.Max(loX, sw - 8 - maxR);
        double loY = 8 - minY, hiY = Math.Max(loY, sh - 8 - maxB);
        dx = Math.Clamp(dx, loX, hiX);
        dy = Math.Clamp(dy, loY, hiY);
    }

    void EndCardDrag(bool commit)
    {
        var card = _dragCard;
        if (card == null) return;
        ClearSnapGuides();
        bool wasDragging = _draggingCard;
        _dragCard = null;
        _draggingCard = false;
        var surface = _dragSurface;
        _dragSurface = null;
        if (surface != null && surface.IsMouseCaptured) surface.ReleaseMouseCapture();

        foreach (var it in _dragSet)
        {
            it.el.Opacity = 1;
            Panel.SetZIndex(it.el, 0);
        }

        if (!wasDragging)
        {
            _dragSet.Clear();
            return;
        }

        if (commit)
        {
            bool groups = false, plus = false;
            foreach (var it in _dragSet)
            {
                if (it.el is GroupCardControl gc)
                {
                    gc.Group.DeskX = Canvas.GetLeft(gc);
                    gc.Group.DeskY = Canvas.GetTop(gc);
                    groups = true;
                }
                else
                {
                    // 「新建分组」卡的位置记在设置里（null = 没拖过，继续用默认槽位）
                    AppState.Data.Settings.PlusDeskX = Canvas.GetLeft(it.el);
                    AppState.Data.Settings.PlusDeskY = Canvas.GetTop(it.el);
                    plus = true;
                }
            }
            if (plus) AppState.SaveSoon();
            if (groups) AppState.NotifyGroups(this);
        }
        else
        {
            foreach (var it in _dragSet)
            {
                Canvas.SetLeft(it.el, it.x);
                Canvas.SetTop(it.el, it.y);
            }
        }
        _dragSet.Clear();
    }

    // ---------------- 智能对齐参考线 ----------------

    bool SnapGuidesActive
        => AppState.Data.Settings.CardSnapGuides && !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);

    Rect DragBoundsAt(double dx, double dy)
    {
        double left = double.MaxValue, top = double.MaxValue;
        double right = double.MinValue, bottom = double.MinValue;
        foreach (var it in _dragSet)
        {
            double x = it.x + dx, y = it.y + dy;
            double w = it.el.ActualWidth, h = it.el.ActualHeight;
            left = Math.Min(left, x);
            top = Math.Min(top, y);
            right = Math.Max(right, x + w);
            bottom = Math.Max(bottom, y + h);
        }
        return new Rect(left, top, Math.Max(1, right - left), Math.Max(1, bottom - top));
    }

    List<Rect> CollectSnapTargetRects(FrameworkElement? resizeCard = null)
    {
        var rects = new List<Rect>();
        foreach (var el in CardsCanvas.Children.OfType<FrameworkElement>())
        {
            if (resizeCard != null && ReferenceEquals(el, resizeCard)) continue;
            if (_dragSet.Any(d => ReferenceEquals(d.el, el))) continue;
            if (el.ActualWidth < 2 || el.ActualHeight < 2) continue;
            rects.Add(new Rect(LeftOf(el), TopOf(el), el.ActualWidth, el.ActualHeight));
        }
        return rects;
    }

    static readonly Brush SnapHaloBrush = FrozenSnapBrush(0xB8, 0x08, 0x18, 0x2A);
    static readonly Brush SnapLineBrush = FrozenSnapBrush(0xFF, 0x45, 0xA3, 0xFF);

    static Brush FrozenSnapBrush(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    void RenderSnapGuides(IEnumerable<CardSnapGuide> guides)
    {
        ClearSnapGuides();
        foreach (var g in guides)
        {
            _snapGuideElements.Add(AddGuideLine(g, SnapHaloBrush, 4, 0, isHalo: true));
            _snapGuideElements.Add(AddGuideLine(g, SnapLineBrush, 1.4, 1, isHalo: false));
        }
    }

    Line AddGuideLine(CardSnapGuide guide, Brush brush, double thickness, double zOffset, bool isHalo)
    {
        var line = new Line
        {
            Stroke = brush,
            StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            SnapsToDevicePixels = true,
            IsHitTestVisible = false,
        };
        if (!isHalo && guide.IsCenter)
            line.StrokeDashArray = new DoubleCollection { 4, 4 };

        if (guide.Vertical)
        {
            line.X1 = line.X2 = Math.Round(guide.Position, 1);
            line.Y1 = guide.Start;
            line.Y2 = guide.End;
        }
        else
        {
            line.Y1 = line.Y2 = Math.Round(guide.Position, 1);
            line.X1 = guide.Start;
            line.X2 = guide.End;
        }
        Panel.SetZIndex(line, 700 + (int)zOffset);
        Overlay.Children.Add(line);
        return line;
    }

    void ClearSnapGuides()
    {
        foreach (var el in _snapGuideElements) Overlay.Children.Remove(el);
        _snapGuideElements.Clear();
    }

    // ---------------- 桌面左键框选卡片（与系统原生图标框选并行）/ 外部点击提交改名 ----------------
    //
    // 普通左键按在桌面空白处时绝不吞掉鼠标消息：系统桌面照常画原生选框、选中框里的应用 / 文件图标。
    // 这里只在旁边「旁观」这次左键按下的起止坐标和拖动轨迹，实时把被框住的分组 / 卡片点亮为选中态。
    // 松开时系统提交图标选中，我们提交卡片选区（按住 Ctrl 可叠加选择，按 Esc 由系统和我们各自还原选区）。
    // 同一个钩子还负责捕捉「点在桌面空白处 / 其它窗口上」的鼠标按下：用来提交正在进行的改名
    // （透明区域鼠标落进资源管理器进程，WPF 的 LostFocus / PreviewMouseLeftButtonDown 收不到）。

    void HookDesktopMouse()
    {
        if (_mouseHook != IntPtr.Zero) return;
        _mouseProc = DesktopMouseHook;
        _mouseHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _mouseProc, IntPtr.Zero, 0);
    }

    void UnhookDesktopMouse()
    {
        if (_mouseHook != IntPtr.Zero) { Native.UnhookWindowsHookEx(_mouseHook); _mouseHook = IntPtr.Zero; }
        _mouseProc = null;
    }

    IntPtr DesktopMouseHook(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = wParam.ToInt32();
            if (msg == Native.WM_LBUTTONDOWN || msg == Native.WM_RBUTTONDOWN)
            {
                var info = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
                if (_hookDown || _marqueeOn) { _hookDown = false; EndMarquee(true); }   // 上一次的松开没收到：先把上次收尾
                Point local = ToCanvasPoint(info.X, info.Y);
                if (IsPointInAnyRenameBox(local))
                    return Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);   // 点在改名框里：继续编辑/定位光标
                if (HasActiveRename())
                    Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => CommitAllRenames(true)));
                if (msg != Native.WM_LBUTTONDOWN)
                    return Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
                if (CanStartMarquee(info.X, info.Y))
                {
                    _hookDown = true;
                    _hookX = info.X;
                    _hookY = info.Y;
                    Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(BeginMarquee));
                }
            }
            else if (_hookDown && msg == Native.WM_MOUSEMOVE)
            {
                // 只记录位置并放行：系统桌面需要原始鼠标移动来画原生选框。
                var info = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
                _hookX = info.X;
                _hookY = info.Y;
            }
            else if (_hookDown && msg == Native.WM_LBUTTONUP)
            {
                var info = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
                _hookX = info.X;
                _hookY = info.Y;
                _hookDown = false;
                Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => EndMarquee(true)));
                // 松开也必须放行：让系统桌面收到松开、完成并保留原生图标的选中状态。
            }
        }
        return Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    /// <summary>这次左键按下能不能由我们在旁同步框选卡片（只跟随桌面空白处左键，按下本身始终交给系统）。</summary>
    bool CanStartMarquee(int px, int py)
    {
        if (!IsLoaded || _hwnd == IntPtr.Zero) return false;
        if (_resizeCard != null || _draggingCard || _itemDrag.IsDragging || _marqueeOn || _hookDown) return false;
        if (HasActiveRename()) return false;

        // 桌面右键菜单开着的时候不接管：这一下左键是去「把菜单关掉」的
        if (IsShellMenuOpen()) return false;

        IntPtr hit = Native.WindowFromPoint(new Native.POINT { X = px, Y = py });
        if (hit == IntPtr.Zero) return false;
        if (Native.GetAncestor(hit, Native.GA_ROOT) == _hwnd) return false;   // 卡片 / 菜单 / 提示条：交给窗口自己处理

        // 只在桌面层窗口覆盖的那块屏幕上跟随（其它显示器上的桌面保持系统原样）
        double scale = Native.GetDpiForWindow(_hwnd) / 96.0;
        if (scale <= 0) scale = 1;
        if (px < Left * scale || px >= (Left + Width) * scale || py < Top * scale || py >= (Top + Height) * scale) return false;

        // 只接管桌面（SysListView32 / SHELLDLL_DefView / Progman / WorkerW）
        string cls = Native.ClassName(hit);
        if (cls != "SysListView32" && cls != "SHELLDLL_DefView" && cls != "Progman" && cls != "WorkerW") return false;

        // 点在桌面图标上：交给系统（桌面图标还能正常点选、拖动）。
        // 图标格子由定时器维护的缓存给出——鼠标钩子里绝不能做 COM 调用（会 RPC_E_CANTCALLOUT）。
        foreach (var r in _iconRects)
            if (px >= r.Left && px < r.Right && py >= r.Top && py < r.Bottom) return false;
        return true;
    }

    /// <summary>
    /// 是否有弹出菜单开着：Win11 的桌面 / 文件右键菜单宿主类是 XamlExplorerHostIslandWindow_*，
    /// 经典 Win32 菜单是 #32768。菜单开着时左键点空白处要先让菜单自己收到、把自己关掉。
    /// </summary>
    static bool IsShellMenuOpen()
    {
        IntPtr fg = Native.GetForegroundWindow();
        if (fg != IntPtr.Zero)
        {
            string c = Native.ClassName(fg);
            if (c == "#32768" || c.StartsWith("XamlExplorerHostIslandWindow", StringComparison.Ordinal)) return true;
        }
        IntPtr classic = Native.FindWindow("#32768", null);
        return classic != IntPtr.Zero && Native.IsWindowVisible(classic);
    }

    void RefreshIconRectsIfStale()
    {
        long now = Environment.TickCount64;
        if (_iconRectsAt != 0 && now - _iconRectsAt < 1000) return;
        _iconRectsAt = now;
        try
        {
            var fresh = DesktopIconLayout.ScreenIconRects();
            if (fresh != null) _iconRects = fresh;      // null = 这次没测到（拿不到桌面视图），保留上一次的结果
        }
        catch { }
    }

    /// <summary>物理像素（屏幕坐标）→ 窗口内 DIP（= CardsCanvas 坐标）。</summary>
    Point ToCanvasPoint(int px, int py)
    {
        double scale = Native.GetDpiForWindow(_hwnd) / 96.0;
        if (scale <= 0) scale = 1;
        return new Point(px / scale - Left, py / scale - Top);
    }

    void BeginMarquee()
    {
        if (_marqueeOn || !IsLoaded) return;
        _marqueeOn = true;
        _marqueeMoved = false;
        _marqueeStart = ToCanvasPoint(_hookX, _hookY);
        var existing = new HashSet<GroupCardControl>(_selCards);
        _marqueeOriginalCards = existing;
        _marqueeBaseCards = (Native.GetAsyncKeyState(Native.VK_CONTROL) & 0x8000) != 0 ? new HashSet<GroupCardControl>(existing) : null;
        if (_marqueeTimer == null)
        {
            _marqueeTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };
            _marqueeTimer.Tick += (_, _) => OnMarqueeTick();
        }
        _marqueeTimer.Start();
    }

    void OnMarqueeTick()
    {
        if (!_marqueeOn) { _marqueeTimer?.Stop(); return; }

        // 按了 Esc → 取消这次框选（保留原来的选区）
        if ((Native.GetAsyncKeyState(Native.VK_ESCAPE) & 0x8000) != 0) { _hookDown = false; EndMarquee(false); return; }

        var p = ToCanvasPoint(_hookX, _hookY);
        var rect = new Rect(_marqueeStart, p);
        if (!_marqueeMoved && rect.Width < 4 && rect.Height < 4) return;
        _marqueeMoved = true;
        ApplyMarqueeSelection(rect);
    }

    void ApplyMarqueeSelection(Rect rect)
    {
        var now = new List<GroupCardControl>();
        if (_marqueeBaseCards != null) now.AddRange(_marqueeBaseCards);
        foreach (var c in CardsCanvas.Children.OfType<GroupCardControl>())
        {
            var r = new Rect(LeftOf(c), TopOf(c), c.ActualWidth, c.ActualHeight);
            if (r.IntersectsWith(rect) && !now.Contains(c)) now.Add(c);
        }
        SetCardSelection(now);
    }

    void EndMarquee(bool commit)
    {
        if (!_marqueeOn) return;
        _marqueeOn = false;
        _marqueeTimer?.Stop();
        _hookDown = false;
        if (!commit)
        {
            // Esc：撤销这次框选，还原框选前的卡片选区（系统桌面同时还原原生图标选区）
            SetCardSelection(_marqueeOriginalCards ?? Enumerable.Empty<GroupCardControl>());
        }
        else if (!_marqueeMoved)
        {
            // 快速拉框可能在定时器触发前就已松开：收尾时按最终起止点再算一次
            var finalRect = new Rect(_marqueeStart, ToCanvasPoint(_hookX, _hookY));
            if (finalRect.Width >= 4 || finalRect.Height >= 4)
            {
                ApplyMarqueeSelection(finalRect);
                if (_selCards.Count >= 2)
                    Toasts.Show(ToastLayer, $"已选中 {_selCards.Count} 张卡片 · 按住任意一张选中卡片拖动，即可整组移动");
            }
            else
                ClearCardSelection();  // 只是点了一下桌面空白处：取消卡片的选中
        }
        else if (_selCards.Count >= 2)
            Toasts.Show(ToastLayer, $"已选中 {_selCards.Count} 张卡片 · 按住任意一张选中卡片拖动，即可整组移动");
        _marqueeMoved = false;
        _marqueeBaseCards = null;
        _marqueeOriginalCards = null;
    }

    bool HasActiveRename() => CardsCanvas.Children.OfType<GroupCardControl>().Any(c => c.IsRenaming);

    bool IsRenameBoxSource(DependencyObject? source) =>
        CardsCanvas.Children.OfType<GroupCardControl>().Any(c => c.NameContainsRenameBox(source));

    bool IsPointInAnyRenameBox(Point windowPoint)
    {
        foreach (var c in CardsCanvas.Children.OfType<GroupCardControl>())
        {
            if (!c.IsRenaming) continue;
            Point local = Root.TranslatePoint(windowPoint, c);
            if (c.IsPointInRenameBox(local)) return true;
        }
        return false;
    }

    void CommitAllRenames(bool ok)
    {
        foreach (var c in CardsCanvas.Children.OfType<GroupCardControl>().ToList())
            if (c.IsRenaming)
                c.CommitRenameFromOutside(ok);
    }

    /// <summary>设置「卡片选区」（桌面框选的结果）。</summary>
    void SetCardSelection(IEnumerable<GroupCardControl> cards)
    {
        var want = new HashSet<GroupCardControl>(cards);
        foreach (var c in _selCards)
            if (!want.Contains(c)) c.SetCardSelected(false);
        foreach (var c in want) c.SetCardSelected(true);
        _selCards.Clear();
        foreach (var c in want) _selCards.Add(c);
    }

    void ClearCardSelection()
    {
        if (_selCards.Count == 0) return;
        foreach (var c in _selCards) c.SetCardSelected(false);
        _selCards.Clear();
    }
    // ---------------- 分组菜单 ----------------

    List<GlassMenuItem> CardMenuItems(GroupCardControl card)
    {
        var group = card.Group;
        var peers = AppState.Data.Groups
            .Where(g => (g.CardType == "group") == (group.CardType == "group")).ToList();
        int idx = peers.IndexOf(group);
        if (card.IsTimeCard)
        {
            return new List<GlassMenuItem>
            {
                GlassMenuItem.Head("时间显示"),
                new() { Label = (group.ClockUse24Hour ? "✓ " : "") + "24 小时制", Action = () => ToggleClock24Hour(group) },
                new() { Label = (group.ClockShowSeconds ? "✓ " : "") + "显示秒数", Action = () => ToggleClockSeconds(group) },
                GlassMenuItem.Sep(),
                new() { Label = "恢复默认大小", Disabled = group.DeskW == null && group.DeskH == null, Action = () => ResetCardSize(group) },
                new() { Label = "上移", Disabled = idx <= 0, Action = () => MoveGroup(group, -1) },
                new() { Label = "下移", Disabled = idx < 0 || idx >= peers.Count - 1, Action = () => MoveGroup(group, 1) },
                GlassMenuItem.Sep(),
                new() { Label = "删除时间卡片", Danger = true, Action = () => DeleteGroup(group) },
            };
        }
        if (card.IsCalendarCard)
        {
            return new List<GlassMenuItem>
            {
                GlassMenuItem.Head("日历浏览"),
                new() { Label = "上一月", Action = () => ChangeCalendarMonth(group, -1) },
                new() { Label = "回到本月", Disabled = CalendarCardState.IsCurrentMonth(group), Action = () => ResetCalendarMonth(group) },
                new() { Label = "下一月", Action = () => ChangeCalendarMonth(group, 1) },
                GlassMenuItem.Sep(),
                new() { Label = (group.CalendarShowAdjacentDays ? "✓ " : "") + "显示相邻月份日期", Action = () => ToggleCalendarAdjacentDays(group) },
                GlassMenuItem.Sep(),
                new() { Label = "恢复默认大小", Disabled = group.DeskW == null && group.DeskH == null, Action = () => ResetCardSize(group) },
                new() { Label = "上移", Disabled = idx <= 0, Action = () => MoveGroup(group, -1) },
                new() { Label = "下移", Disabled = idx < 0 || idx >= peers.Count - 1, Action = () => MoveGroup(group, 1) },
                GlassMenuItem.Sep(),
                new() { Label = "删除日历卡片", Danger = true, Action = () => DeleteGroup(group) },
            };
        }
        return new List<GlassMenuItem>
        {
            new() { Label = "重命名", Action = card.BeginRename },
            new() { Label = "添加项目…", Action = () => AddItemsViaDialog(group) },
            new() { Label = "恢复默认大小", Disabled = group.DeskW == null && group.DeskH == null, Action = () => ResetCardSize(group) },
            GlassMenuItem.Sep(),
            new() { Label = "上移", Disabled = idx <= 0, Action = () => MoveGroup(group, -1) },
            new() { Label = "下移", Disabled = idx < 0 || idx >= peers.Count - 1, Action = () => MoveGroup(group, 1) },
            GlassMenuItem.Sep(),
            new() { Label = "删除分组", Danger = true, Action = () => DeleteGroup(group) },
        };
    }

    void ToggleClock24Hour(LiuliGroup group)
    {
        AppState.Data.Settings.ClockUse24Hour = !group.ClockUse24Hour;
        foreach (var clock in AppState.Data.Groups.Where(g => g.CardType == "clock"))
            clock.ClockUse24Hour = AppState.Data.Settings.ClockUse24Hour;
        AppState.NotifyGroups(this);
        RenderCards();
    }

    void ToggleClockSeconds(LiuliGroup group)
    {
        AppState.Data.Settings.ClockShowSeconds = !group.ClockShowSeconds;
        foreach (var clock in AppState.Data.Groups.Where(g => g.CardType == "clock"))
            clock.ClockShowSeconds = AppState.Data.Settings.ClockShowSeconds;
        AppState.NotifyGroups(this);
        RenderCards();
    }

    void ChangeCalendarMonth(LiuliGroup group, int delta)
    {
        CalendarCardState.ShiftMonth(group, delta);
        AppState.NotifyGroups(this);
        RenderCards();
    }

    void ResetCalendarMonth(LiuliGroup group)
    {
        CalendarCardState.ResetMonth(group);
        AppState.NotifyGroups(this);
        RenderCards();
    }

    void ToggleCalendarAdjacentDays(LiuliGroup group)
    {
        AppState.Data.Settings.CalendarShowAdjacentDays = !group.CalendarShowAdjacentDays;
        foreach (var cal in AppState.Data.Groups.Where(g => g.CardType == "calendar"))
            cal.CalendarShowAdjacentDays = AppState.Data.Settings.CalendarShowAdjacentDays;
        AppState.NotifyGroups(this);
        RenderCards();
    }

    /// <summary>清掉拖边框调整过的尺寸，回到默认宽度 + 高度自适应。</summary>
    void ResetCardSize(LiuliGroup group)
    {
        group.DeskW = null;
        group.DeskH = null;
        RenderCards();
        AppState.NotifyGroups(this);
    }

    void ShowCardMenu(GroupCardControl card, UIElement target)
    {
        var pos = target.TranslatePoint(new Point(0, target.RenderSize.Height + 4), MenuLayer);
        _menu.Show(pos, CardMenuItems(card));
    }

    void MoveGroup(LiuliGroup group, int direction)
    {
        bool isGroup = group.CardType == "group";
        var all = AppState.Data.Groups.ToList();
        var slots = new List<int>();
        for (int i = 0; i < all.Count; i++)
            if ((all[i].CardType == "group") == isGroup) slots.Add(i);
        var peers = slots.Select(i => all[i]).ToList();
        int idx = peers.IndexOf(group), j = idx + direction;
        if (idx < 0 || j < 0 || j >= peers.Count) return;
        (peers[idx], peers[j]) = (peers[j], peers[idx]);
        for (int k = 0; k < slots.Count; k++) all[slots[k]] = peers[k];
        AppState.Data.Groups.Clear();
        foreach (var item in all) AppState.Data.Groups.Add(item);
        RenderCards();
        AppState.NotifyGroups(this);
    }

    void DeleteGroup(LiuliGroup group)
    {
        var list = AppState.Data.Groups;
        int index = list.IndexOf(group);
        if (index < 0) return;

        list.RemoveAt(index);
        RenderCards();
        AppState.NotifyGroups(this);

        string kind = group.CardType == "group" ? "分组" : CalendarCardState.TypeDisplayName(group.CardType);
        Toasts.Show(ToastLayer, $"已删除{kind}「{group.Name}」", "撤销", () =>
        {
            list.Insert(Math.Min(index, list.Count), group);
            RenderCards();
            AppState.NotifyGroups(this);
            Toasts.Show(ToastLayer, $"已恢复「{group.Name}」");
        });
    }

    /// <summary>把系统文件选择框选中的项目加入分组（也可以直接把桌面图标拖到卡片上）。</summary>
    void AddItemsViaDialog(LiuliGroup group)
    {
        var picked = GroupAdd.PickFiles();
        if (picked.Count == 0) return;
        var fresh = GroupAdd.Add(group, picked);
        if (fresh.Count == 0)
        {
            Toasts.Show(ToastLayer, "这些项目已经在分组里了");
            return;
        }
        string name = group.Name;
        AppState.NotifyGroups(this);
        RenderCards();
        Toasts.Show(ToastLayer, fresh.Count == 1
            ? $"已把「{fresh[0].Name}」加入「{name}」"
            : $"已把 {fresh.Count} 个项目加入「{name}」");
    }

    // ---------------- 打开项目 / 卡片内图标拖拽 ----------------

    void OnItemTileClicked(GroupCardControl card, LiuliItem item, int clicks, bool mini)
    {
        if (AppState.Data.Settings.SingleOpen || clicks >= 2) OpenItem(item);
    }

    void OnItemDropped(IReadOnlyList<LiuliItem> items, LiuliGroup from, LiuliGroup? to, Point dropPoint)
    {
        MoveItemsToGroup(items, from, to);
    }

    /// <summary>把（选中的）一批项目移到另一个分组；to 为 null 表示移出分组（回到桌面）。</summary>
    void MoveItemsToGroup(IReadOnlyList<LiuliItem> items, LiuliGroup from, LiuliGroup? to)
    {
        if (to == from || (to != null && to.CardType != "group") || items.Count == 0) return;
        int n = 0;
        foreach (var item in items)
        {
            if (!from.Items.Remove(item)) continue;
            to?.Items.Add(item);
            n++;
        }
        if (n == 0) return;

        AppState.NotifyGroups(this);
        RenderCards();
        if (to != null)
            Toasts.Show(ToastLayer, n == 1
                ? $"已把「{items[0].Name}」移到「{to.Name}」"
                : $"已把 {n} 个项目移到「{to.Name}」");
        else
            // 桌面图标本身一直留在系统桌面上，拖出卡片即移出分组
            Toasts.Show(ToastLayer, n == 1 ? $"已把「{items[0].Name}」移出分组" : $"已把 {n} 个项目移出分组");
    }

    void ReorderItems(LiuliGroup group, IReadOnlyList<LiuliItem> items, int boundary)
    {
        if (!GroupOrder.MoveItems(group, items, boundary)) return;
        AppState.NotifyGroups(this);
        RenderCards();
        // 多选整体重排后这些图标仍保持选中；单个图标拖动只是换位置，不留下选中效果
        if (items.Count > 1)
            CardsCanvas.Children.OfType<GroupCardControl>().FirstOrDefault(c => c.Group == group)?.SelectItems(items);
    }

    /// <summary>某张卡片开始改选区（点选 / 框选）时，清掉其它卡片的选中。</summary>
    void OnCardSelectionGesture(GroupCardControl card)
    {
        foreach (var c in CardsCanvas.Children.OfType<GroupCardControl>())
            if (!ReferenceEquals(c, card) && c.SelectionCount > 0) c.ClearSelection();
    }

    bool ClearAllSelections()
    {
        bool any = false;
        foreach (var c in CardsCanvas.Children.OfType<GroupCardControl>())
        {
            if (c.SelectionCount == 0) continue;
            c.ClearSelection();
            any = true;
        }
        return any;
    }

    void OpenItem(LiuliItem item)
    {
        if (ShellDesktop.Open(item.Path)) return;
        try
        {
            if (!item.Path.StartsWith("::", StringComparison.Ordinal) &&
                !File.Exists(item.Path) && !Directory.Exists(item.Path))
            {
                Toasts.Show(ToastLayer, $"找不到「{item.Name}」，可能已被移动或删除");
                return;
            }
            Process.Start(new ProcessStartInfo(item.Path) { UseShellExecute = true });
        }
        catch
        {
            Toasts.Show(ToastLayer, $"无法打开「{item.Name}」");
        }
    }

    /// <summary>弹出与资源管理器桌面一致的系统右键菜单。</summary>
    void ShowItemShellMenu(LiuliItem item)
    {
        var screen = PointToScreen(Mouse.GetPosition(this));
        ShellContextMenu.Show(new WindowInteropHelper(this).Handle, item.Path, screen);
    }

    // ---------------- 从系统桌面把图标拖到卡片上 ----------------

    void OnExternalDragOver(object sender, DragEventArgs e)
    {
        GroupCardControl? card = null;
        try { card = HitCardAt(e.GetPosition(CardsCanvas)); } catch { }

        if (card == null || !ShellDrop.CanAccept(e.Data))
        {
            ClearDropHover();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        if (!ReferenceEquals(card, _dropHover))
        {
            ClearDropHover();
            _dropHover = card;
            card.SetDropHighlight(true);
        }

        var allowed = e.AllowedEffects;
        var want = DragDropEffects.Copy;
        if ((allowed & want) == 0) want = allowed & DragDropEffects.Link;
        if (want == 0) want = DragDropEffects.None;
        e.Effects = want;
        e.Handled = true;
    }

    void ClearDropHover()
    {
        _dropHover?.SetDropHighlight(false);
        _dropHover = null;
    }

    void OnExternalDrop(object sender, DragEventArgs e)
    {
        GroupCardControl? card = null;
        try { card = HitCardAt(e.GetPosition(CardsCanvas)); } catch { }
        ClearDropHover();
        e.Handled = true;

        if (card == null)
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        var items = ShellDrop.Read(e.Data);
        var fresh = GroupAdd.Add(card.Group, items);
        if (fresh.Count == 0)
        {
            e.Effects = DragDropEffects.None;
            if (items.Count > 0) Toasts.Show(ToastLayer, "这些项目已经在分组里了");
            return;
        }

        e.Effects = DragDropEffects.Copy;
        string name = card.Group.Name;
        AppState.NotifyGroups(this);
        RenderCards();
        Toasts.Show(ToastLayer, fresh.Count == 1
            ? $"已把「{fresh[0].Name}」加入「{name}」"
            : $"已把 {fresh.Count} 个项目加入「{name}」");
    }

    GroupCardControl? HitCardAt(Point p)
    {
        var children = CardsCanvas.Children;
        for (int i = children.Count - 1; i >= 0; i--)
        {
            if (children[i] is not GroupCardControl card) continue;
            if (card.IsWidgetCard) continue;
            if (card.ActualWidth < 2 || card.ActualHeight < 2) continue;
            var topLeft = card.TranslatePoint(new Point(0, 0), CardsCanvas);
            if (new Rect(topLeft, new Size(card.ActualWidth, card.ActualHeight)).Contains(p)) return card;
        }
        return null;
    }

    // ---------------- 键盘 ----------------

    void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        if (_menu.IsOpen)
        {
            _menu.Close();
            e.Handled = true;
        }
        else if (_draggingCard)
        {
            EndCardDrag(false);
            e.Handled = true;
        }
        else if (_resizeCard != null)
        {
            EndResize(false);
            e.Handled = true;
        }
        else if (_itemDrag.IsDragging)
        {
            _itemDrag.Cancel();
            e.Handled = true;
        }
        else if (_selCards.Count > 0)
        {
            ClearCardSelection();
            e.Handled = true;
        }
        else if (ClearAllSelections())
        {
            e.Handled = true;
        }
    }

    static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null && d is not T)
            d = VisualTreeHelper.GetParent(d);
        return d as T;
    }
}
