using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LiuliIsle;

public partial class GroupCardControl : UserControl
{
    public LiuliGroup Group { get; }
    public bool IsTimeCard => Group.CardType == "clock";
    public bool IsCalendarCard => Group.CardType == "calendar";
    public bool IsWidgetCard => Group.CardType != "group";

    readonly WrapPanel _iconWrap = new();
    readonly Canvas _iconCanvas = new() { IsHitTestVisible = false };
    readonly Grid _iconArea = new();
    readonly List<FrameworkElement> _cells = new();
    readonly Dictionary<LiuliItem, Border> _cellRoots = new();
    readonly HashSet<LiuliItem> _selected = new();
    LiuliItem? _anchor;
    readonly Grid _footer = new();
    readonly TextBlock _nameText = new();
    readonly TextBox _renameBox = new();
    readonly TextBlock _countText = new();
    readonly Button _moreButton = new();
    Border? _renameOverlay;
    Grid? _contentRoot;
    Border? _dropHighlight;
    Border? _caret;
    Border? _hint;          // 空分组的「把应用或文件拖到这里」占位框（铺满图标区，随卡片尺寸变化）

    // 鼠标框选
    Border? _band;
    bool _banding;
    bool _bandMoved;
    Point _bandStart;
    HashSet<LiuliItem>? _bandBase;

    static readonly Brush SelFill = Frozen(0x3C, 0x5A, 0xA9, 0xFF);
    static readonly Brush SelStroke = Frozen(0xE6, 0x9C, 0xD0, 0xFF);

    /// <summary>卡片内部是直接透出实时桌面，亮色壁纸上白字会飘——给文字加一层很淡的投影。</summary>
    static readonly System.Windows.Media.Effects.DropShadowEffect LabelShadow = MakeLabelShadow();
    static System.Windows.Media.Effects.DropShadowEffect MakeLabelShadow()
    {
        var e = new System.Windows.Media.Effects.DropShadowEffect
        {
            Color = Colors.Black, ShadowDepth = 1, BlurRadius = 6, Opacity = 0.55, Direction = 270,
        };
        e.Freeze();
        return e;
    }

    static Brush Frozen(byte a, byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        br.Freeze();
        return br;
    }

    /// <summary>按下了一个图标（大图标或迷你图标），由宿主的拖拽助手接管点击/拖动。</summary>
    public event Action<LiuliItem, FrameworkElement, int, bool>? TilePressed;
    /// <summary>右键了一个图标：显示系统原生的项目右键菜单。</summary>
    public event Action<LiuliItem, FrameworkElement>? TileMenuRequested;
    /// <summary>点击了 ⋯ 按钮。</summary>
    public event Action<LiuliGroup, UIElement>? MenuRequested;
    /// <summary>在本卡片里开始“改选区”的手势（框选 / 点选）时触发，宿主可借此清掉其它卡片的选中。</summary>
    public event Action<GroupCardControl>? SelectionGestureStarted;

    public FrameworkElement DragSurface => IsWidgetCard ? _iconArea : _footer;

    public GroupCardControl(LiuliGroup group)
    {
        Group = group;
        InitializeComponent();
        if (IsWidgetCard) Width = 292;
        BuildLayout();

        SizeChanged += (_, _) =>
        {
            UpdateSelRingRadius();
            UpdateContentMargin();
        };
        _moreButton.Click += (_, _) => MenuRequested?.Invoke(Group, _moreButton);
        _renameBox.KeyDown += OnRenameKey;
        _renameBox.LostFocus += (_, _) => CommitRename(true);
        _renameBox.LostKeyboardFocus += (_, _) => CommitRename(true);
        Render();
    }

    void BuildLayout()
    {
        // 四周留白比图标之间的间隔明显更大（左右 20、上 18、下 12），图标不会贴着卡片边
        // 标题栏放在顶部：第 0 行 = 标题栏(Auto)，第 1 行 = 图标区(Star)
        var root = new Grid
        {
            Margin = IsWidgetCard ? new Thickness(22, 15, 22, 14) : new Thickness(20, 12, 20, 16),
        };
        _contentRoot = root;
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _iconArea.Background = Brushes.Transparent;
        if (IsTimeCard)
        {
            var timeContent = new TimeCardContent(Group);
            _iconArea.Children.Add(timeContent);
        }
        else if (IsCalendarCard)
        {
            var calendarContent = new CalendarCardContent(Group);
            _iconArea.Children.Add(calendarContent);
        }
        else
        {
            _iconWrap.Margin = new Thickness(0, 10, 0, 0);   // 标题栏在上，间距挪到图标区上方
            _iconWrap.HorizontalAlignment = HorizontalAlignment.Center;   // 图标网格水平居中：每行不满时左右留白对称
            _iconArea.Children.Add(_iconWrap);
            _iconArea.Children.Add(_iconCanvas);
        }
        Grid.SetRow(_iconArea, IsWidgetCard ? 0 : 1);
        Grid.SetRowSpan(_iconArea, IsWidgetCard ? 2 : 1);
        root.Children.Add(_iconArea);

        if (!IsWidgetCard)
        {
            _iconArea.MouseLeftButtonDown += OnAreaMouseDown;
            _iconArea.MouseMove += OnAreaMouseMove;
            _iconArea.MouseLeftButtonUp += OnAreaMouseUp;
            _iconArea.LostMouseCapture += (_, _) => EndBand();
        }

        _footer.Cursor = Cursors.SizeAll;
        _footer.Background = Brushes.Transparent;
        _footer.ColumnDefinitions.Add(new ColumnDefinition());
        _footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetRow(_footer, 0);

        _nameText.FontSize = 15;
        _nameText.Effect = LabelShadow;
        _nameText.FontWeight = FontWeights.SemiBold;
        _nameText.VerticalAlignment = VerticalAlignment.Center;
        _nameText.TextTrimming = TextTrimming.CharacterEllipsis;
        _footer.Children.Add(_nameText);

        _renameBox.FontSize = 15;
        _renameBox.FontWeight = FontWeights.SemiBold;
        _renameBox.Background = new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
        _renameBox.MaxLength = 12;
        _renameBox.Padding = new Thickness(6, 1, 6, 1);
        _renameBox.Visibility = Visibility.Collapsed;

        _countText.FontSize = 12.5;
        _countText.Effect = LabelShadow;
        // 内部全透明后，计数直接压在壁纸上，亮壁纸时 0x9D 会看不清 -> 提到 0xD8（仍比标题细，靠字号区分主次）
        _countText.Foreground = new SolidColorBrush(Color.FromArgb(0xD8, 0xEB, 0xEB, 0xF5));
        _countText.VerticalAlignment = VerticalAlignment.Center;
        _countText.Margin = new Thickness(8, 0, 6, 0);
        Grid.SetColumn(_countText, 1);
        _footer.Children.Add(_countText);

        _moreButton.Style = (Style)Application.Current.FindResource("MoreButton");
        _moreButton.Content = "⋯";
        _moreButton.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_moreButton, 2);
        _footer.Children.Add(_moreButton);

        root.Children.Add(_footer);
        if (IsWidgetCard)
            _footer.Visibility = Visibility.Collapsed;

        _renameOverlay = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x22, 0x26, 0x2E)),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(2),
            Child = _renameBox,
            Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Top,
        };
        Grid.SetRow(_renameOverlay, 0);
        Grid.SetRowSpan(_renameOverlay, 2);
        Panel.SetZIndex(_renameOverlay, 20);
        root.Children.Add(_renameOverlay);

        _dropHighlight = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x7A, 0xB8, 0xFF)),
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(16),
            Margin = new Thickness(1),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        Grid.SetRowSpan(_dropHighlight, 2);
        Panel.SetZIndex(_dropHighlight, 50);
        root.Children.Add(_dropHighlight);

        Glass.UseLiquidPane = true;
        Glass.InnerContent = root;
    }

    public void SetDropHighlight(bool on)
    {
        if (_dropHighlight != null)
            _dropHighlight.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------------- 桌面上的「卡片选中」状态（桌面左键框选 / 多选后整组拖动） ----------------

    /// <summary>这张卡片当前是不是被桌面框选选中了。</summary>
    public bool IsCardSelected { get; private set; }

    public void SetCardSelected(bool on)
    {
        if (IsCardSelected == on) return;
        IsCardSelected = on;
        CardSelRing.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>选中高亮环的圆角跟玻璃卡片的有效圆角保持一致。</summary>
    void UpdateSelRingRadius()
    {
        double r = Glass.CurrentRadius;
        CardSelRing.CornerRadius = new CornerRadius(r);
    }

    /// <summary>
    /// 圆角随尺寸增大时，圆角对角弧点会向外移动；同步微调内边距，
    /// 让标题 / 时间卡日期相对圆角弧线的位置保持一致。以 18px 圆角时的现有留白为基准。
    /// </summary>
    void UpdateContentMargin()
    {
        if (_contentRoot == null) return;
        const double arcFactor = 0.2928932188134524; // 1 - √2 / 2
        double delta = (Glass.CurrentRadius - 18.0) * arcFactor;
        var margin = IsWidgetCard
            ? new Thickness(Math.Max(16, 22 + delta), Math.Max(10, 15 + delta),
                Math.Max(16, 22 + delta), Math.Max(10, 14 + delta))
            : new Thickness(Math.Max(14, 20 + delta), Math.Max(8, 12 + delta),
                Math.Max(14, 20 + delta), Math.Max(10, 16 + delta));
        if (_contentRoot.Margin != margin) _contentRoot.Margin = margin;
    }

    // ---------------- 选区（Ctrl / Shift 点选、鼠标框选） ----------------

    public int SelectionCount => _selected.Count;

    public bool IsSelected(LiuliItem item) => _selected.Contains(item);

    /// <summary>按分组内顺序返回当前选中的项目。</summary>
    public List<LiuliItem> SelectedItemsInOrder() => Group.Items.Where(_selected.Contains).ToList();

    public void ClearSelection()
    {
        _anchor = null;
        if (_selected.Count == 0) return;
        _selected.Clear();
        RefreshSelectionVisuals();
    }

    public void SelectSingle(LiuliItem item)
    {
        _anchor = item;
        if (_selected.Count == 1 && _selected.Contains(item)) return;
        _selected.Clear();
        _selected.Add(item);
        RefreshSelectionVisuals();
    }

    public void SelectItems(IEnumerable<LiuliItem> items)
    {
        _selected.Clear();
        foreach (var it in items)
            if (Group.Items.Contains(it)) _selected.Add(it);
        _anchor = _selected.Count > 0 ? Group.Items.LastOrDefault(_selected.Contains) : null;
        RefreshSelectionVisuals();
    }

    public void ToggleSelection(LiuliItem item)
    {
        _anchor = item;
        if (!_selected.Add(item)) _selected.Remove(item);
        RefreshSelectionVisuals();
    }

    /// <summary>Shift 点击：从上次点击的那项到这一项连续选中。</summary>
    public void SelectRangeTo(LiuliItem item)
    {
        int b = Group.Items.IndexOf(item);
        if (b < 0) return;
        int a = _anchor != null ? Group.Items.IndexOf(_anchor) : -1;
        if (a < 0) { a = b; _anchor = item; }
        if (a > b) (a, b) = (b, a);
        _selected.Clear();
        for (int i = a; i <= b; i++) _selected.Add(Group.Items[i]);
        RefreshSelectionVisuals();
    }

    void RefreshSelectionVisuals()
    {
        foreach (var kv in _cellRoots)
        {
            bool sel = _selected.Contains(kv.Key);
            kv.Value.Background = sel ? SelFill : Brushes.Transparent;
            kv.Value.BorderBrush = sel ? SelStroke : Brushes.Transparent;
        }
    }

    /// <summary>拖动时把图标变淡。</summary>
    public void SetItemDimmed(LiuliItem item, bool dim)
    {
        if (_cellRoots.TryGetValue(item, out var cell)) cell.Opacity = dim ? 0.35 : 1;
    }

    // ---------------- 鼠标框选（在卡片图标区的空白处按住拖动） ----------------

    void OnAreaMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.ClickCount != 1) return;
        _banding = true;
        _bandMoved = false;
        _bandStart = e.GetPosition(this);
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        _bandBase = ctrl ? new HashSet<LiuliItem>(_selected) : null;

        SelectionGestureStarted?.Invoke(this);
        if (!ctrl)
        {
            // 点在空白处：先清掉本卡片的选区（等同于点空白取消选中）
            _anchor = null;
            if (_selected.Count > 0) { _selected.Clear(); RefreshSelectionVisuals(); }
        }

        _iconArea.CaptureMouse();
        e.Handled = true;
    }

    void OnAreaMouseMove(object sender, MouseEventArgs e)
    {
        if (!_banding) return;
        if (e.LeftButton != MouseButtonState.Pressed) { EndBand(); return; }

        var p = e.GetPosition(this);
        var rect = new Rect(_bandStart, p);
        if (!_bandMoved && rect.Width < 4 && rect.Height < 4) return;
        _bandMoved = true;
        ShowBand(rect);

        var now = new HashSet<LiuliItem>();
        if (_bandBase != null) now.UnionWith(_bandBase);
        for (int i = 0; i < _cells.Count && i < Group.Items.Count; i++)
            if (BoundsOf(_cells[i]).IntersectsWith(rect)) now.Add(Group.Items[i]);
        if (!now.SetEquals(_selected))
        {
            _selected.Clear();
            _selected.UnionWith(now);
            RefreshSelectionVisuals();
        }
        e.Handled = true;
    }

    void OnAreaMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_banding) return;
        EndBand();
        e.Handled = true;
    }

    void EndBand()
    {
        if (!_banding) return;
        _banding = false;
        if (_iconArea.IsMouseCaptured) _iconArea.ReleaseMouseCapture();
        if (_band != null) _band.Visibility = Visibility.Collapsed;
        if (_bandMoved && _selected.Count > 0)
            _anchor = Group.Items.LastOrDefault(_selected.Contains);   // 方便随后继续 Shift 点击
        _bandMoved = false;
        _bandBase = null;
    }

    void ShowBand(Rect rect)     // rect 为相对本控件（this）的坐标
    {
        if (_band == null)
        {
            _band = new Border
            {
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(Color.FromArgb(0x30, 0x7A, 0xB8, 0xFF)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0xDD, 0x9C, 0xD0, 0xFF)),
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false,
            };
            Panel.SetZIndex(_band, 45);
            _iconCanvas.Children.Add(_band);
        }
        var origin = _iconCanvas.TranslatePoint(new Point(0, 0), this);
        Canvas.SetLeft(_band, rect.X - origin.X);
        Canvas.SetTop(_band, rect.Y - origin.Y);
        _band.Width = rect.Width;
        _band.Height = rect.Height;
        _band.Visibility = Visibility.Visible;
    }

    // ---------------- 拖放落点 ----------------

    /// <summary>拖拽到本卡片内部时，计算插入位置（boundary 为项目间边界 0..N）。</summary>
    public (int boundary, Rect cell, bool after)? GetDropTarget(Point pointInCard)
    {
        if (_cells.Count == 0) return null;
        var area = BoundsOf(_iconWrap);
        if (!area.Contains(pointInCard)) return null;

        int best = -1;
        double bestDist = double.MaxValue;
        Rect bestRect = default;
        for (int i = 0; i < _cells.Count; i++)
        {
            var rect = BoundsOf(_cells[i]);
            var center = new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
            double dist = (pointInCard - center).Length;
            if (dist < bestDist)
            {
                bestDist = dist;
                best = i;
                bestRect = rect;
            }
        }
        if (best < 0) return null;

        bool after = pointInCard.X >= bestRect.X + bestRect.Width / 2;
        return (best + (after ? 1 : 0), bestRect, after);
    }

    /// <summary>显示块内拖拽的插入指示线。</summary>
    public void ShowDropCaret((int boundary, Rect cell, bool after)? target)
    {
        if (_caret == null) return;
        if (target is not { } t)
        {
            _caret.Visibility = Visibility.Collapsed;
            return;
        }
        var origin = _iconCanvas.TranslatePoint(new Point(0, 0), this);
        double x = (t.after ? t.cell.Right + 1 : t.cell.Left - 3) - origin.X;
        double y = t.cell.Top - origin.Y;
        Canvas.SetLeft(_caret, x);
        Canvas.SetTop(_caret, y + 2);
        _caret.Height = Math.Max(18, t.cell.Height - 4);
        _caret.Visibility = Visibility.Visible;
    }

    Rect BoundsOf(UIElement el)
    {
        var topLeft = el.TranslatePoint(new Point(0, 0), this);
        return new Rect(topLeft, new Size(el.RenderSize.Width, el.RenderSize.Height));
    }

    public void ApplyAppearance(LiuliSettings s, ImageSource? clear, ImageSource? blur)
    {
        Glass.ApplyAppearance(s, clear, blur);
        UpdateContentMargin();
        if (_dropHighlight != null)
            _dropHighlight.CornerRadius = new CornerRadius(Math.Max(4, s.CardRadius - 3));
        UpdateSelRingRadius();
    }

    public void RefreshBackdrops(ImageSource? clear, ImageSource? blur)
        => Glass.RefreshBackdrops(clear, blur);

    public bool NameContainsRenameBox(DependencyObject? source)
    {
        if (_renameBox.Visibility != Visibility.Visible) return false;
        var d = source;
        while (d != null)
        {
            if (d == _renameBox) return true;
            d = VisualTreeHelper.GetParent(d);
        }
        return false;
    }

    public void Render()
    {
        _nameText.Text = Group.Name;
        if (IsWidgetCard) return;
        _countText.Text = $"{Group.Items.Count} 项";
        BuildIcons();
    }

    void BuildIcons()
    {
        _iconWrap.Children.Clear();
        _iconCanvas.Children.Clear();
        if (_hint != null) { _iconArea.Children.Remove(_hint); _hint = null; }
        _cells.Clear();
        _cellRoots.Clear();
        _caret = null;
        _band = null;
        _banding = false;

        if (_selected.Count > 0) _selected.RemoveWhere(it => !Group.Items.Contains(it));
        if (_anchor != null && !Group.Items.Contains(_anchor)) _anchor = null;

        if (Group.Items.Count == 0)
        {
            var hintText = Ui.Text("把应用或文件拖到这里", 12, secondary: true);
            hintText.HorizontalAlignment = HorizontalAlignment.Center;
            hintText.VerticalAlignment = VerticalAlignment.Center;
            hintText.TextTrimming = TextTrimming.None;
            // 占位框铺满整个图标区：卡片被拉宽 / 拉高时跟着一起变大变小（上边距与图标区一致）
            _hint = new Border
            {
                CornerRadius = new CornerRadius(14),
                Background = new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255)),
                Child = hintText,
                Padding = new Thickness(8),
                Margin = new Thickness(0, 10, 0, 0),
                MinHeight = 72,                              // 默认（自动高度）时和原来的 28+28 内边距一样高
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                IsHitTestVisible = false,                    // 不挡住空白处框选 / 拖放
            };
            _iconArea.Children.Insert(0, _hint);
            return;
        }

        foreach (var item in Group.Items)
        {
            var cell = MakeCell(item);
            _cells.Add(cell);
            _iconWrap.Children.Add(cell);
        }

        _caret = new Border
        {
            Width = 2.5,
            CornerRadius = new CornerRadius(1.25),
            Background = new SolidColorBrush(Color.FromRgb(0x7A, 0xB8, 0xFF)),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        Panel.SetZIndex(_caret, 40);
        _iconCanvas.Children.Add(_caret);

        RefreshSelectionVisuals();
    }

    // 图标格子尺寸：磁贴 56、图案占磁贴 80%（无底框，图标直接浮在玻璃上）、名字最多两行（超出用省略号）。
    // 每格 64 = 左右内边距 2.5×2 + 选中边框 1.2×2 + 磁贴 56（内容区 56.6 ≥ 56，磁贴不会被裁），
    // 图标与图标之间间隔 8，卡片边到图标 ≈ 22~24，明显大于间隔。
    const double TileSize = 56;
    const double CellW = 64;
    const double StackW = 56;
    const double NameFontSize = 11.5;
    const double NameMaxHeight = 32;

    FrameworkElement MakeCell(LiuliItem item)
    {
        var stack = new StackPanel
        {
            Width = StackW,
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent,
        };
        var tile = Ui.Tile(item, TileSize);
        tile.HorizontalAlignment = HorizontalAlignment.Center;
        stack.Children.Add(tile);

        var name = Ui.Text(item.Name, NameFontSize);
        name.Effect = LabelShadow;
        // 必须给 TextBlock 明确宽度：居中时自动宽度会被压成“最长单词”的宽度，导致提前换行 / 省略
        name.Width = StackW;
        name.TextAlignment = TextAlignment.Center;
        name.TextWrapping = TextWrapping.Wrap;
        name.MaxHeight = NameMaxHeight;
        name.Margin = new Thickness(0, 4, 0, 0);
        stack.Children.Add(name);

        // 选中高亮框（底 + 边框）：宽度比 64 的占位格窄 4px（60）并且居中，
        // 相邻两格的高亮框之间就自然留出 4px 的缝，不会紧贴着挤成一片。
        var sel = new Border
        {
            Width = CellW - 4,
            HorizontalAlignment = HorizontalAlignment.Center,
            CornerRadius = new CornerRadius(11),
            BorderThickness = new Thickness(1.2),
            BorderBrush = Brushes.Transparent,
            Background = Brushes.Transparent,
            Child = stack,
        };
        _cellRoots[item] = sel;

        // 占位格：宽度仍是 64（每行几列、列距都不变），底部留 4px 当行间距
        var cell = new Border
        {
            Width = CellW,
            Margin = new Thickness(0, 0, 0, 4),
            Background = Brushes.Transparent,
            Child = sel,
        };

        stack.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left) return;
            TilePressed?.Invoke(item, stack, e.ClickCount, false);
            e.Handled = true;
        };
        stack.MouseRightButtonUp += (_, e) =>
        {
            TileMenuRequested?.Invoke(item, stack);
            e.Handled = true;
        };
        return cell;
    }

    public void BeginRename()
    {
        _renameBox.Text = Group.Name;
        _nameText.Visibility = Visibility.Collapsed;
        _renameBox.Visibility = Visibility.Visible;
        if (_renameOverlay != null) _renameOverlay.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(() =>
        {
            _renameBox.Focus();
            _renameBox.SelectAll();
        });
    }

    public bool IsRenaming => _renameBox.Visibility == Visibility.Visible;

    public void CommitRenameFromOutside(bool ok = true) => CommitRename(ok);

    /// <summary>判断卡片内某个局部坐标是否落在正在显示的改名输入框里。</summary>
    public bool IsPointInRenameBox(Point localPoint)
    {
        if (!IsRenaming) return false;
        Point p = TranslatePoint(localPoint, _renameBox);
        return new Rect(0, 0, _renameBox.ActualWidth, _renameBox.ActualHeight).Contains(p);
    }

    void OnRenameKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            CommitRename(true);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CommitRename(false);
        }
    }

    void CommitRename(bool ok)
    {
        if (_renameBox.Visibility != Visibility.Visible) return;
        var value = _renameBox.Text.Trim();
        _renameBox.Visibility = Visibility.Collapsed;
        if (_renameBox.IsMouseCaptured) _renameBox.ReleaseMouseCapture();
        if (Keyboard.FocusedElement == _renameBox) Keyboard.ClearFocus();
        if (_renameOverlay != null) _renameOverlay.Visibility = Visibility.Collapsed;
        if (!IsWidgetCard) _nameText.Visibility = Visibility.Visible;
        if (ok && value.Length > 0 && value != Group.Name)
        {
            Group.Name = value;
            _nameText.Text = value;
            AppState.NotifyGroups(Window.GetWindow(this));
        }
    }
}
