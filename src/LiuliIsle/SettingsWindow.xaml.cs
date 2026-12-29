using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Automation;
using System.Windows.Threading;

namespace LiuliIsle;

public partial class SettingsWindow : Window
{
    ImageSource? _clear;
    ImageSource? _blur;
    readonly DispatcherTimer _bgTimer;
    readonly DispatcherTimer _resizeTimer;
    bool _bgStale;
    Size _bgLastSize = new(0, 0);
    readonly CardDragHelper _drag;
    readonly ItemDragHelper _itemDrag;
    readonly GlassMenuPresenter _menu;
    readonly List<GlassCard> _glassCards = new();
    GroupCardControl? _dropHover;
    bool _uiLock;

    GlassCard _previewGlass = null!;
    Border _glassGroup = null!;
    bool _navReady;

    SegmentedControl _cardBgSeg = null!;
    Slider _cardOpacityS = null!, _cardBlurS = null!, _cardRadiusS = null!, _cardShadowS = null!;
    Slider _edgeRefractS = null!;
    Slider _glassRateS = null!;
    TextBlock _glassRateV = null!;
    TextBlock _edgeRefractV = null!;
    TextBlock _cardOpacityV = null!, _cardBlurV = null!, _cardRadiusV = null!, _cardShadowV = null!;
    Grid _cardOpacityRow = null!, _cardBlurRow = null!;
    ToggleButton _swAuto = null!, _swPlus = null!, _swSingle = null!, _swAutoUpdate = null!;
    Button? _btnCheckUpdate;
    ToggleButton _swCardSnap = null!;
    GroupCardControl? _clockPreviewCard;
    GroupCardControl? _calendarPreviewCard;
    DateTime? _calendarPreviewMonth;
    ToggleButton _swTaskbar = null!;
    Slider _taskbarBlurS = null!, _taskbarTintS = null!, _taskbarRadiusS = null!;
    TextBlock _taskbarBlurV = null!, _taskbarTintV = null!, _taskbarRadiusV = null!;
    Grid _taskbarBlurRow = null!, _taskbarOpacityRow = null!, _taskbarRadiusRow = null!;

    public SettingsWindow()
    {
        InitializeComponent();
        // 无边框窗口：圆角/边框色交给 DWM，并把最大化限制在工作区内（否则会盖住任务栏）
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.StyleWindowFrame(hwnd, rounded: true, FrameBorder);
            if (HwndSource.FromHwnd(hwnd) is HwndSource src) src.AddHook(WndProc);
        };
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Maximized && !_isMaximized)
            {
                // 系统入口（贴靠 / Win+↑ 等）触发的最大化：切回普通态，改用我们自己的「钉到工作区」
                WindowState = WindowState.Normal;
                Dispatcher.BeginInvoke(new Action(MaximizeToWorkArea), DispatcherPriority.Background);
                return;
            }
            SyncMaximizeChrome();
        };

        _bgTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _bgTimer.Tick += (_, _) => { _bgTimer.Stop(); RegenerateBlur(); };

        // 拖动边框 / 最大化时 SizeChanged 是连发的，而重算底图要在 UI 线程上
        // 把整张壁纸模糊两遍 —— 必须防抖，否则窗口直接“假死”。
        _resizeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        _resizeTimer.Tick += (_, _) => { _resizeTimer.Stop(); RegenerateBackgrounds(force: true); };

        _drag = new CardDragHelper(Root, DragLayer, ManagerCards, CloneCard, CommitCardOrder);

        _itemDrag = new ItemDragHelper(DragLayer, () => ManagerCards.Children.OfType<GroupCardControl>(),
            OnItemTileClicked, OnItemDropped, ReorderItems);

        _menu = new GlassMenuPresenter(this, MenuLayer,
            () => (AppState.Data.Settings, _clear, _blur));


        AppState.GroupsChanged += OnGroupsChanged;
        AppState.StyleChanged += OnStyleChanged;
        GlassBackdrop.Updated += OnGlassBackdropUpdated;

        SizeChanged += (_, _) =>
        {
            // 最大化之后被贴靠 / 拖边改了尺寸：就不算最大化了，按钮图标切回「最大化」
            if (_isMaximized && WindowState == WindowState.Normal && !IsOnWorkArea())
            {
                _isMaximized = false;
                SyncMaximizeChrome();
            }
            if (!IsVisible) { _bgStale = true; return; }
            _resizeTimer.Stop();
            _resizeTimer.Start();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && _bgStale) { _bgStale = false; RegenerateBackgrounds(force: true); }
        };
        Loaded += (_, _) =>
        {
            RegenerateBackgrounds();
            RenderManagerCards();
            PushSettingsToUi();
            RefreshPreview();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (_menu.IsOpen) { _menu.Close(); e.Handled = true; }
            else if (_itemDrag.IsDragging) { _itemDrag.Cancel(); e.Handled = true; }
            else if (_drag.IsDragging) { _drag.Cancel(); e.Handled = true; }
            else if (ClearAllSelections()) { e.Handled = true; }
        };

        DragOver += OnExternalDragOver;
        DragLeave += (_, _) => ClearDropHover();
        Drop += OnExternalDrop;

        BuildAppearancePage();
        BuildGeneralPage();

        UpdateService.Changed += RefreshUpdateUi;
        Closed += (_, _) => UpdateService.Changed -= RefreshUpdateUi;
        RefreshUpdateUi();

        _navReady = true;
        OnTabChanged(Math.Clamp(AppState.Data.Settings.ManagerTab, 0, 3));
    }


    void OnNavChecked(object sender, RoutedEventArgs e)
    {
        if (!_navReady) return;
        if (sender is System.Windows.Controls.RadioButton rb && rb.Tag is string tag)
            OnTabChanged(int.Parse(tag));
    }

    void OnTabChanged(int index)
    {
        PageGroups.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        PageCards.Visibility = index == 3 ? Visibility.Visible : Visibility.Collapsed;
        PageAppearance.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        PageGeneral.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;

        // 侧栏选中态跟着走（外部直接切页时也不会出现「页面是外观、高亮还在分组」）
        _uiLock = true;
        NavGroups.IsChecked = index == 0;
        NavCards.IsChecked = index == 3;
        NavAppearance.IsChecked = index == 1;
        NavGeneral.IsChecked = index == 2;
        _uiLock = false;

        if (AppState.Data.Settings.ManagerTab != index)
        {
            AppState.Data.Settings.ManagerTab = index;
            AppState.SaveSoon();
        }
    }

    static bool IsGroupEntry(LiuliGroup g) => g.CardType == "group";

    // ---------------- 分组页 + 独立卡片页 ----------------

    GroupCardControl NewStyledCard(LiuliGroup group)
    {
        var card = new GroupCardControl(group)
        {
            Margin = new Thickness(0, 0, 16, 16),
        };
        if (group.DeskW is double w && w >= 168) card.Width = w;
        if (group.DeskH is double h && h >= 130) card.Height = h;
        card.ApplyAppearance(AppState.Data.Settings, _clear, _blur);
        return card;
    }

    void RenderManagerCards()
    {
        RenderGroupEntries();
        RenderWidgetEntries();
    }

    void RenderGroupEntries()
    {
        _drag.Reset();
        ManagerCards.Children.Clear();

        var groups = AppState.Data.Groups.Where(IsGroupEntry).ToList();
        var settings = AppState.Data.Settings;
        int plusSlot = settings.PlusCard
            ? Math.Clamp(settings.PlusCardSlot < 0 ? groups.Count : settings.PlusCardSlot, 0, groups.Count)
            : -1;

        for (int i = 0; i <= groups.Count; i++)
        {
            if (i == plusSlot) ManagerCards.Children.Add(BuildPlusCard());
            if (i == groups.Count) break;

            var card = NewStyledCard(groups[i]);
            AttachManagerCardEvents(card, withItems: true);
            ManagerCards.Children.Add(card);
            _drag.Attach(card);
        }
    }

    void RenderWidgetEntries()
    {
        WidgetCards.Children.Clear();
        var s = AppState.Data.Settings;
        _clockPreviewCard = NewCatalogPreviewCard(new LiuliGroup
        {
            Name = "时间",
            CardType = "clock",
            ClockUse24Hour = s.ClockUse24Hour,
            ClockShowSeconds = s.ClockShowSeconds,
        });

        var activeCalendar = AppState.Data.Groups.FirstOrDefault(g => g.CardType == "calendar");
        if (activeCalendar != null)
            _calendarPreviewMonth = CalendarCardState.MonthOf(activeCalendar) == CalendarCardState.CurrentMonth()
                ? null : CalendarCardState.MonthOf(activeCalendar);
        var calendarPreviewMonth = activeCalendar != null
            ? (activeCalendar.CalendarYear is int y && activeCalendar.CalendarMonth is int m ? new DateTime(y, m, 1) : (DateTime?)null)
            : _calendarPreviewMonth;
        _calendarPreviewCard = NewCatalogPreviewCard(new LiuliGroup
        {
            Name = "日历",
            CardType = "calendar",
            CalendarYear = calendarPreviewMonth?.Year,
            CalendarMonth = calendarPreviewMonth?.Month,
            CalendarShowAdjacentDays = activeCalendar?.CalendarShowAdjacentDays ?? s.CalendarShowAdjacentDays,
        });

        WidgetCards.Children.Add(BuildCardOptionTile("clock", _clockPreviewCard));
        WidgetCards.Children.Add(BuildCardOptionTile("calendar", _calendarPreviewCard));
    }

    GroupCardControl NewCatalogPreviewCard(LiuliGroup model)
    {
        var card = new GroupCardControl(model)
        {
            Width = 282,
            HorizontalAlignment = HorizontalAlignment.Center,
            IsHitTestVisible = false,
        };
        card.ApplyAppearance(AppState.Data.Settings, _clear, _blur);
        return card;
    }

    static bool IsCardTypeEnabled(string cardType) => AppState.Data.Groups.Any(g => g.CardType == cardType);

    /// <summary>卡片目录中的单个功能卡选项：整卡或开关切换桌面显示，右键预览调整设置。</summary>
    FrameworkElement BuildCardOptionTile(string cardType, GroupCardControl preview)
    {
        bool isClock = cardType == "clock";
        string title = CalendarCardState.TypeDisplayName(cardType);
        bool enabled = IsCardTypeEnabled(cardType);
        var tile = new Border
        {
            Width = 316,
            Margin = new Thickness(0, 0, 14, 16),
            Padding = new Thickness(14),
            CornerRadius = new CornerRadius(20),
            BorderThickness = new Thickness(1.4),
            VerticalAlignment = VerticalAlignment.Top,
            Cursor = Cursors.Hand,
            Focusable = true,
        };
        AutomationProperties.SetName(tile, title);
        AutomationProperties.SetAutomationId(tile, isClock ? "TimeCardOption" : "CalendarCardOption");

        void UpdateChrome(bool hover)
        {
            tile.BorderBrush = new SolidColorBrush(enabled
                ? Color.FromRgb(0x0A, 0x84, 0xFF)
                : Color.FromArgb(hover ? (byte)0x55 : (byte)0x2E, 0xFF, 0xFF, 0xFF));
            tile.Background = new SolidColorBrush(enabled
                ? Color.FromArgb(hover ? (byte)0x2E : (byte)0x22, 0x0A, 0x84, 0xFF)
                : Color.FromArgb(hover ? (byte)0x68 : (byte)0x50, 0x1E, 0x1E, 0x26));
            tile.Effect = enabled
                ? new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = Color.FromRgb(0x0A, 0x84, 0xFF), BlurRadius = 22, ShadowDepth = 0, Opacity = 0.18,
                }
                : null;
        }
        UpdateChrome(false);

        var content = new Grid();
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.Children.Add(preview);

        var footer = new Grid { Margin = new Thickness(2, 15, 2, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var textStack = new StackPanel();
        textStack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 15.5,
            FontWeight = FontWeights.SemiBold,
        });
        var statusRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 5, 0, 0),
        };
        statusRow.Children.Add(new Border
        {
            Width = 7,
            Height = 7,
            CornerRadius = new CornerRadius(3.5),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(enabled ? Color.FromRgb(0x30, 0xD1, 0x58) : Color.FromArgb(0x66, 0xEB, 0xEB, 0xF5)),
        });
        statusRow.Children.Add(new TextBlock
        {
            Text = enabled ? "已显示在桌面" : "未显示在桌面",
            FontSize = 12,
            Style = (Style)FindResource("Label2Text"),
        });
        textStack.Children.Add(statusRow);
        footer.Children.Add(textStack);

        var sw = MakeSwitch(enabled, on => SetCardTypeSelected(cardType, on));
        sw.Margin = new Thickness(14, 0, 0, 0);
        sw.Click += (_, e) => e.Handled = true;
        AutomationProperties.SetName(sw, title + "开关");
        AutomationProperties.SetAutomationId(sw, isClock ? "TimeCardToggle" : "CalendarCardToggle");
        Grid.SetColumn(sw, 1);
        footer.Children.Add(sw);

        Grid.SetRow(footer, 1);
        content.Children.Add(footer);
        tile.Child = content;

        tile.MouseLeftButtonUp += (_, e) =>
        {
            if (e.Handled) return;
            SetCardTypeSelected(cardType, !IsCardTypeEnabled(cardType));
            e.Handled = true;
        };
        tile.KeyDown += (_, e) =>
        {
            if (e.OriginalSource == tile && (e.Key == Key.Enter || e.Key == Key.Space))
            {
                SetCardTypeSelected(cardType, !IsCardTypeEnabled(cardType));
                e.Handled = true;
            }
        };
        tile.MouseEnter += (_, _) => UpdateChrome(true);
        tile.MouseLeave += (_, _) => UpdateChrome(false);
        tile.MouseRightButtonUp += (_, e) =>
        {
            var items = isClock ? TimeCardFormatMenuItems(preview.Group) : CalendarFormatMenuItems(preview.Group);
            _menu.Show(e.GetPosition(MenuLayer), items);
            e.Handled = true;
        };
        return tile;
    }

    void AttachManagerCardEvents(GroupCardControl card, bool withItems)
    {
        if (withItems)
        {
            card.TilePressed += (item, tile, clicks, mini) =>
                _itemDrag.OnTilePressed(card, item, tile, clicks, mini);
            card.TileMenuRequested += (item, _) => ShowItemShellMenu(item);
        }
        card.MenuRequested += (_, target) => ShowCardMenu(card, target);
        card.SelectionGestureStarted += OnCardSelectionGesture;
        card.MouseRightButtonUp += (_, e) =>
        {
            _menu.Show(e.GetPosition(MenuLayer), CardMenuItems(card));
            e.Handled = true;
        };
    }

    FrameworkElement CloneCard(FrameworkElement card)
        => card is GroupCardControl gc ? NewStyledCard(gc.Group) : CreatePlusCardVisual("新建分组");

    void CommitCardOrder(IReadOnlyList<FrameworkElement> order)
    {
        var groups = new List<LiuliGroup>();
        int plusSlot = -1;
        foreach (var el in order)
        {
            if (el is GroupCardControl c && IsGroupEntry(c.Group)) groups.Add(c.Group);
            else if (el is GlassCard) plusSlot = groups.Count;
        }
        if (plusSlot >= 0) AppState.Data.Settings.PlusCardSlot = plusSlot;
        AppState.ApplyGroupOrder(BuildMergedOrder(groups, groupPage: true), this);
    }

    /// <summary>只重排当前页面对应类型的槽位，保留另一类型在总列表中的位置，绝不丢项。</summary>
    List<LiuliGroup> BuildMergedOrder(IReadOnlyList<LiuliGroup> ordered, bool groupPage)
    {
        var result = AppState.Data.Groups.ToList();
        var slots = new List<int>();
        for (int i = 0; i < result.Count; i++)
            if ((IsGroupEntry(result[i])) == groupPage) slots.Add(i);

        if (slots.Count != ordered.Count) return result;
        for (int i = 0; i < slots.Count; i++) result[slots[i]] = ordered[i];
        return result;
    }

    FrameworkElement BuildPlusCard()
    {
        var glass = CreatePlusCardVisual("新建分组");
        _drag.Attach(glass, glass);
        glass.MouseLeftButtonUp += (_, e) =>
        {
            if (!e.Handled && !_drag.IsDragging) CreateGroup();
        };
        return glass;
    }

    GlassCard CreatePlusCardVisual(string label, double width = 224, double height = 196)
    {
        var glass = new GlassCard
        {
            Width = width,
            Height = height,
            Margin = new Thickness(0, 0, 16, 16),
            Cursor = Cursors.Hand,
        };
        glass.ApplyAppearance(AppState.Data.Settings, _clear, _blur);

        var stack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var circle = new Border
        {
            Width = 44,
            Height = 44,
            CornerRadius = new CornerRadius(22),
            Background = new SolidColorBrush(Color.FromRgb(0x0A, 0x84, 0xFF)),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new TextBlock
            {
                Text = "+",
                FontSize = 24,
                FontWeight = FontWeights.Light,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        var text = Ui.Text(label, 13.5, secondary: true);
        text.HorizontalAlignment = HorizontalAlignment.Center;
        text.Margin = new Thickness(0, 10, 0, 0);
        stack.Children.Add(circle);
        stack.Children.Add(text);
        glass.InnerContent = stack;
        return glass;
    }

    void CreateGroup()
    {
        var group = new LiuliGroup { Name = "新建分组" };
        AppState.Data.Groups.Add(group);
        RenderManagerCards();
        AppState.NotifyGroups(this);
        var card = ManagerCards.Children.OfType<GroupCardControl>()
            .FirstOrDefault(c => c.Group == group);
        card?.BeginRename();
    }

    void SetCardTypeSelected(string cardType, bool enable)
    {
        if (enable == IsCardTypeEnabled(cardType))
        {
            RenderWidgetEntries();
            return;
        }

        if (enable)
        {
            var s = AppState.Data.Settings;
            var item = new LiuliGroup
            {
                Name = cardType == "clock" ? "时间" : "日历",
                CardType = cardType,
            };
            if (cardType == "clock")
            {
                item.ClockUse24Hour = s.ClockUse24Hour;
                item.ClockShowSeconds = s.ClockShowSeconds;
            }
            else if (cardType == "calendar")
            {
                item.CalendarYear = _calendarPreviewMonth?.Year;
                item.CalendarMonth = _calendarPreviewMonth?.Month;
                item.CalendarShowAdjacentDays = s.CalendarShowAdjacentDays;
            }
            AppState.Data.Groups.Add(item);
        }
        else
        {
            foreach (var existing in AppState.Data.Groups.Where(g => g.CardType == cardType).ToList())
                AppState.Data.Groups.Remove(existing);
        }

        RenderWidgetEntries();
        AppState.NotifyGroups(this);
        string name = CalendarCardState.TypeDisplayName(cardType);
        Toasts.Show(ToastLayer, enable ? $"已在桌面显示{name}" : $"已从桌面移除{name}");
    }

    void OnAddGroupClick(object sender, RoutedEventArgs e) => CreateGroup();

    List<GlassMenuItem> CardMenuItems(GroupCardControl card)
    {
        var g = card.Group;
        var peers = AppState.Data.Groups.Where(IsGroupEntry).ToList();
        int idx = peers.IndexOf(g);
        return new List<GlassMenuItem>
        {
            new() { Label = "重命名", Action = card.BeginRename },
            new() { Label = "添加项目…", Action = () => AddItemsViaDialog(g) },
            GlassMenuItem.Sep(),
            new() { Label = "上移", Disabled = idx <= 0, Action = () => MoveGroup(g, -1) },
            new() { Label = "下移", Disabled = idx < 0 || idx >= peers.Count - 1, Action = () => MoveGroup(g, 1) },
            GlassMenuItem.Sep(),
            new() { Label = "删除分组", Danger = true, Action = () => DeleteGroup(g) },
        };
    }

    List<GlassMenuItem> TimeCardFormatMenuItems(LiuliGroup g) => new()
    {
        GlassMenuItem.Head("时间显示"),
        new() { Label = (g.ClockUse24Hour ? "✓ " : "") + "24 小时制", Action = () => ToggleClock24Hour(g) },
        new() { Label = (g.ClockShowSeconds ? "✓ " : "") + "显示秒数", Action = () => ToggleClockSeconds(g) },
    };

    void ToggleClock24Hour(LiuliGroup group)
    {
        ApplyClockPreferences(!group.ClockUse24Hour, group.ClockShowSeconds);
    }

    void ToggleClockSeconds(LiuliGroup group)
    {
        ApplyClockPreferences(group.ClockUse24Hour, !group.ClockShowSeconds);
    }

    void ApplyClockPreferences(bool use24Hour, bool showSeconds)
    {
        var s = AppState.Data.Settings;
        s.ClockUse24Hour = use24Hour;
        s.ClockShowSeconds = showSeconds;
        foreach (var clock in AppState.Data.Groups.Where(g => g.CardType == "clock"))
        {
            clock.ClockUse24Hour = use24Hour;
            clock.ClockShowSeconds = showSeconds;
        }
        RenderWidgetEntries();
        AppState.NotifyGroups(this);
    }

    List<GlassMenuItem> CalendarFormatMenuItems(LiuliGroup g)
    {
        var browsing = CalendarCardState.MonthOf(g);
        bool isCurrent = CalendarCardState.IsCurrentMonth(g);
        return new List<GlassMenuItem>
        {
            GlassMenuItem.Head("日历浏览"),
            new() { Label = "上一月", Action = () => ApplyCalendarBrowseMonth(browsing.AddMonths(-1)) },
            new() { Label = "回到本月", Disabled = isCurrent, Action = () => ApplyCalendarBrowseMonth(null) },
            new() { Label = "下一月", Action = () => ApplyCalendarBrowseMonth(browsing.AddMonths(1)) },
            GlassMenuItem.Sep(),
            new() { Label = (g.CalendarShowAdjacentDays ? "✓ " : "") + "显示相邻月份日期", Action = () => ApplyCalendarAdjacentPreference(!g.CalendarShowAdjacentDays) },
        };
    }

    void ApplyCalendarBrowseMonth(DateTime? monthStart)
    {
        if (monthStart is { Year: < 1900 } or { Year: > 9999 }) return;
        _calendarPreviewMonth = monthStart;
        foreach (var cal in AppState.Data.Groups.Where(g => g.CardType == "calendar"))
            CalendarCardState.SetMonth(cal, monthStart);
        RenderWidgetEntries();
        AppState.NotifyGroups(this);
    }

    void ApplyCalendarAdjacentPreference(bool showAdjacent)
    {
        AppState.Data.Settings.CalendarShowAdjacentDays = showAdjacent;
        foreach (var cal in AppState.Data.Groups.Where(g => g.CardType == "calendar"))
            cal.CalendarShowAdjacentDays = showAdjacent;
        RenderWidgetEntries();
        AppState.NotifyGroups(this);
    }

    void ShowCardMenu(GroupCardControl card, UIElement target)
    {
        var pos = target.TranslatePoint(new Point(0, target.RenderSize.Height + 4), MenuLayer);
        _menu.Show(pos, CardMenuItems(card));
    }

    void MoveGroup(LiuliGroup group, int direction)
    {
        var peers = AppState.Data.Groups.Where(IsGroupEntry).ToList();
        int idx = peers.IndexOf(group), j = idx + direction;
        if (idx < 0 || j < 0 || j >= peers.Count) return;
        (peers[idx], peers[j]) = (peers[j], peers[idx]);

        var panel = ManagerCards;
        var olds = panel.Children.OfType<GroupCardControl>()
            .ToDictionary(c => c.Group.Id, c => c.TranslatePoint(new Point(0, 0), panel));

        var merged = BuildMergedOrder(peers, groupPage: true);
        AppState.Data.Groups.Clear();
        foreach (var g in merged) AppState.Data.Groups.Add(g);
        RenderManagerCards();
        panel.UpdateLayout();
        foreach (var c in panel.Children.OfType<GroupCardControl>())
        {
            if (!olds.TryGetValue(c.Group.Id, out var oldPos)) continue;
            var now = c.TranslatePoint(new Point(0, 0), panel);
            var delta = oldPos - now;
            if (Math.Abs(delta.X) > 0.5 || Math.Abs(delta.Y) > 0.5)
                Motion.AnimateDelta(c, delta);
        }
        AppState.NotifyGroups(this);
    }

    void DeleteGroup(LiuliGroup group)
    {
        var list = AppState.Data.Groups;
        int index = list.IndexOf(group);
        if (index < 0) return;

        // 桌面图标本身一直在系统桌面上，删除分组只是移除分类，不会动桌面
        list.RemoveAt(index);
        RenderManagerCards();
        AppState.NotifyGroups(this);

            string kind = group.CardType == "group" ? "分组" : CalendarCardState.TypeDisplayName(group.CardType);
        Toasts.Show(ToastLayer, $"已删除{kind}「{group.Name}」", "撤销", () =>
        {
            list.Insert(Math.Min(index, list.Count), group);
            RenderManagerCards();
            AppState.NotifyGroups(this);
            Toasts.Show(ToastLayer, $"已恢复「{group.Name}」");
        });
    }

    // ---------------- 分组弹层 ----------------

    /// <summary>弹出与资源管理器桌面一致的系统右键菜单。</summary>
    void ShowItemShellMenu(LiuliItem item)
    {
        var screen = PointToScreen(Mouse.GetPosition(this));
        ShellContextMenu.Show(new WindowInteropHelper(this).Handle, item.Path, screen);
    }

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
        RenderManagerCards();
        if (to != null)
            Toasts.Show(ToastLayer, n == 1
                ? $"已把「{items[0].Name}」移到「{to.Name}」"
                : $"已把 {n} 个项目移到「{to.Name}」");
        else
            // 桌面图标本身一直在系统桌面上，拖出卡片只是移出分组
            Toasts.Show(ToastLayer, n == 1 ? $"已把「{items[0].Name}」移出分组" : $"已把 {n} 个项目移出分组");
    }

    /// <summary>某张卡片开始改选区（点选 / 框选）时，清掉其它卡片的选中。</summary>
    void OnCardSelectionGesture(GroupCardControl card)
    {
        foreach (var c in ManagerCards.Children.OfType<GroupCardControl>())
            if (!ReferenceEquals(c, card) && c.SelectionCount > 0) c.ClearSelection();
    }

    bool ClearAllSelections()
    {
        bool any = false;
        foreach (var c in ManagerCards.Children.OfType<GroupCardControl>())
        {
            if (c.SelectionCount == 0) continue;
            c.ClearSelection();
            any = true;
        }
        return any;
    }

    void AddItemsViaDialog(LiuliGroup group)
    {
        var picked = GroupAdd.PickFiles(this);
        if (picked.Count == 0) return;
        var fresh = GroupAdd.Add(group, picked);
        if (fresh.Count == 0)
        {
            Toasts.Show(ToastLayer, "这些项目已经在分组里了");
            return;
        }
        string name = group.Name;
        RenderManagerCards();
        AppState.NotifyGroups(this);
        Toasts.Show(ToastLayer, fresh.Count == 1
            ? $"已把「{fresh[0].Name}」加入「{name}」"
            : $"已把 {fresh.Count} 个项目加入「{name}」");
    }

    void ReorderItems(LiuliGroup group, IReadOnlyList<LiuliItem> items, int boundary)
    {
        if (!GroupOrder.MoveItems(group, items, boundary)) return;
        AppState.NotifyGroups(this);
        RenderManagerCards();
        // 重排后这些图标仍保持选中
        ManagerCards.Children.OfType<GroupCardControl>().FirstOrDefault(c => c.Group == group)?.SelectItems(items);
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

    void OnGroupsChanged(object? source, EventArgs e)
    {
        if (source == this) return;
        RenderManagerCards();
        RefreshPreview();
    }

    void OnStyleChanged(object? source, EventArgs e)
    {
        if (source == this) return;
        PushSettingsToUi();
        ApplyLocalStyle();
    }

    // ---------------- 从桌面 / 资源管理器拖入项目 ----------------

    GroupCardControl? HitCardAt(Point p)
    {
        var children = ManagerCards.Children;
        for (int i = children.Count - 1; i >= 0; i--)
        {
            if (children[i] is not GroupCardControl card) continue;
            if (card.IsWidgetCard) continue;
            if (card.ActualWidth < 2 || card.ActualHeight < 2) continue;
            var tl = card.TranslatePoint(new Point(0, 0), ManagerCards);
            if (new Rect(tl, new Size(card.ActualWidth, card.ActualHeight)).Contains(p)) return card;
        }
        return null;
    }

    void ClearDropHover()
    {
        _dropHover?.SetDropHighlight(false);
        _dropHover = null;
    }

    void OnExternalDragOver(object sender, DragEventArgs e)
    {
        GroupCardControl? card = null;
        try { card = HitCardAt(e.GetPosition(ManagerCards)); } catch { }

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

    void OnExternalDrop(object sender, DragEventArgs e)
    {
        GroupCardControl? card = null;
        try { card = HitCardAt(e.GetPosition(ManagerCards)); } catch { }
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
        RenderManagerCards();
        AppState.NotifyGroups(this);
        RefreshPreview();
        Toasts.Show(ToastLayer, fresh.Count == 1
            ? $"已把「{fresh[0].Name}」加入「{name}」"
            : $"已把 {fresh.Count} 个项目加入「{name}」");
    }

    // ---------------- 标题栏 ----------------

    void OnTitleBarDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        var d = e.OriginalSource as DependencyObject;
        while (d != null)
        {
            if (d is Button) return;
            d = VisualTreeHelper.GetParent(d);
        }
        if (e.ClickCount == 2) { ToggleMaximize(); return; }
        DragMove();
    }

    // #3C3C46（0x00BBGGRR）：Win11 默认会给无边框窗口画一条很亮的顶边，压成这个色就“消失”了
    const uint FrameBorder = 0x00463C3C;

    /// <summary>是不是我们自己「最大化」出来的（此时 WindowState 仍然是 Normal）。</summary>
    bool _isMaximized;
    Native.RECT _restoreRect;

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_GETMINMAXINFO)
        {
            // 改完不拦截：接着让 WPF 自己的处理跑一遍，它会把 MinWidth/MinHeight 换算成 ptMinTrackSize 写回去
            Native.ConstrainMaximizeToWorkArea(hwnd, lParam);
            return IntPtr.Zero;
        }
        if (msg == 0x0084 && _isMaximized)
        {
            // WM_NCHITTEST：我们自己的最大化状态下，四边不再响应当拖拽缩放（跟系统最大化的行为一致）
            handled = true;
            return (IntPtr)1; // HTCLIENT
        }
        if (msg == 0x0112) // WM_SYSCOMMAND
        {
            // 任务栏右键「最大化」/ Win+↑ 也走我们自己的最大化（系统那套在副屏上会把窗口撑错尺寸）
            int cmd = (int)(wParam.ToInt64() & 0xFFF0);
            if (cmd == 0xF030) { MaximizeToWorkArea(); handled = true; }          // SC_MAXIMIZE
            else if (cmd == 0xF120 && _isMaximized) { RestoreDown(); handled = true; } // SC_RESTORE
        }
        return IntPtr.Zero;
    }

    void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    void OnToggleMaximize(object sender, RoutedEventArgs e) => ToggleMaximize();

    void ToggleMaximize()
    {
        if (_isMaximized) RestoreDown();
        else if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;
        else MaximizeToWorkArea();
    }

    /// <summary>
    /// 最大化 = 把窗口矩形直接钉到当前显示器的工作区（物理像素）。
    /// WindowChrome 已经把 10px 非客户区收掉了（窗口矩形 == 客户区），所以钉完就是严丝合缝、不盖任务栏。
    /// 不走 WindowState.Maximized：系统的最大化在副屏上会算错尺寸（4K 副屏上被撑到 5120 宽，右上角按钮直接飞出屏幕）。
    /// </summary>
    public void MaximizeToWorkArea()
    {
        if (_isMaximized) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        if (!Native.GetWindowRect(hwnd, out var cur)) return;
        if (!Native.TryGetWorkArea(hwnd, out var work)) return;

        _restoreRect = cur;
        _isMaximized = true;
        Native.SetWindowPos(hwnd, IntPtr.Zero, work.Left, work.Top,
            work.Right - work.Left, work.Bottom - work.Top,
            Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        SyncMaximizeChrome();
    }

    /// <summary>窗口矩形是不是正好等于当前显示器的工作区。</summary>
    bool IsOnWorkArea()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !Native.GetWindowRect(hwnd, out var r)) return false;
        if (!Native.TryGetWorkArea(hwnd, out var w)) return false;
        return r.Left == w.Left && r.Top == w.Top && r.Right == w.Right && r.Bottom == w.Bottom;
    }

    void RestoreDown()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        _isMaximized = false;
        var r = _restoreRect;
        if (r.Right - r.Left >= 200 && r.Bottom - r.Top >= 200)
            Native.SetWindowPos(hwnd, IntPtr.Zero, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top,
                Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        SyncMaximizeChrome();
    }

    /// <summary>最大化时去掉圆角、把图标切成「还原」，并重新压一次边框色。</summary>
    void SyncMaximizeChrome()
    {
        bool max = _isMaximized || WindowState == WindowState.Maximized;
        if (MaxGlyph != null) MaxGlyph.Text = max ? "\uE923" : "\uE922";
        if (MaxBtn != null) MaxBtn.ToolTip = max ? "向下还原" : "最大化";
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
            Native.StyleWindowFrame(hwnd, rounded: !max, max ? Native.DWMWA_COLOR_NONE : FrameBorder);
    }

    void OnClose(object sender, RoutedEventArgs e) => Hide();

    // 平时「关闭」只是隐藏（点右上角 X 走 OnClose）；Alt+F4 之类的系统关闭也一并挡掉，改成隐藏。
    // 只有程序退出时（App.ExitApp → ForceClose）才真的把窗口关掉。
    bool _allowClose;

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnClosing(e);
    }

    /// <summary>真正关闭窗口（退出程序时用）。</summary>
    public void ForceClose()
    {
        _allowClose = true;
        Close();
    }

    // ---------------- 外观：背景生成 ----------------

    /// <summary>取样底的最大边长（物理像素）。再大也只会糊掉，白白卡 UI 线程。</summary>
    const double BgMaxEdge = 900;

    void RegenerateBackgrounds(bool force = false)
    {
        if (!IsLoaded || ActualWidth < 10 || ActualHeight < 10) return;
        if (!IsVisible) { _bgStale = true; return; }
        var size = new Size(ActualWidth, ActualHeight);
        if (!force && size == _bgLastSize) return;
        _bgLastSize = size;

        var s = AppState.Data.Settings;

        if (GlassBackdrop.HasCapture)
        {
            _clear = GlassBackdrop.Clear;
            _blur = GlassBackdrop.Blur;
        }
        else
        {
            // 预览台面自己取壁纸即可；窗口本体是实色面板，不再叠一层糊掉的桌面
            var (w, h) = BgExtent(size);
            var tint = Color.FromArgb(0x66, 0x14, 0x14, 0x18);
            _clear = WallpaperRenderer.Render(AppState.WallpaperImage, w, h, 10, 1,
                vignette: false, overlay: tint);
            _blur = WallpaperRenderer.Render(AppState.WallpaperImage, w, h,
                10 + Math.Max(0.2, s.CardBlur), 1, vignette: false, overlay: tint);
        }
        if (AppState.WallpaperImage != null)
        {
            ManagerBg.ImageSource = AppState.WallpaperImage;
            WidgetBg.ImageSource = AppState.WallpaperImage;
        }

        RefreshGlassCards();
        RefreshManagerCards();
        RefreshPreview();
    }

    /// <summary>把底图尺寸压到最大 900 物理像素，按窗口宽高比缩放。</summary>
    static (double, double) BgExtent(Size size)
    {
        double scale = Math.Min(1, BgMaxEdge / Math.Max(size.Width, size.Height));
        return (Math.Max(64, size.Width * scale), Math.Max(64, size.Height * scale));
    }

    void RegenerateBlur()
    {
        if (!IsLoaded || ActualWidth < 10) return;
        if (GlassBackdrop.HasCapture)
        {
            // 模糊度滑杆变了：让底图服务在后台重新生成（完成后触发 Updated → OnGlassBackdropUpdated 刷新）
            GlassBackdrop.RequestRefresh();
            return;
        }
        var (w, h) = BgExtent(new Size(ActualWidth, ActualHeight));
        var tint = Color.FromArgb(0x66, 0x14, 0x14, 0x18);
        _blur = WallpaperRenderer.Render(AppState.WallpaperImage, w, h,
            10 + Math.Max(0.2, AppState.Data.Settings.CardBlur), 1, vignette: false, overlay: tint);
        RefreshGlassCards();
        RefreshManagerCards();
    }

    /// <summary>后台重新截取桌面后：跟着换底图（设置面板里也实时保持和桌面一致）。</summary>
    void OnGlassBackdropUpdated()
    {
        if (!IsLoaded || !IsVisible || !GlassBackdrop.HasCapture) return;
        _clear = GlassBackdrop.Clear;
        _blur = GlassBackdrop.Blur;
        RefreshGlassCards();
        RefreshManagerCards();
    }

    void RefreshGlassCards()
    {
        foreach (var g in _glassCards)
            g.ApplyAppearance(AppState.Data.Settings, _clear, _blur);
    }

    void RefreshManagerCards()
    {
        foreach (var child in ManagerCards.Children)
        {
            switch (child)
            {
                case GroupCardControl c:
                    c.ApplyAppearance(AppState.Data.Settings, _clear, _blur);
                    break;
                case GlassCard g:
                    g.ApplyAppearance(AppState.Data.Settings, _clear, _blur);
                    break;
            }
        }
        _clockPreviewCard?.ApplyAppearance(AppState.Data.Settings, _clear, _blur);
        _calendarPreviewCard?.ApplyAppearance(AppState.Data.Settings, _clear, _blur);
    }

    // ---------------- 外观页 ----------------

    void BuildAppearancePage()
    {
        var s = AppState.Data.Settings;
        AppearanceStack.Children.Clear();
        _glassCards.Clear();

        AppearanceStack.Children.Add(PageHead("外观", "桌面分组卡片的样式，改动立刻在桌面上生效"));
        AppearanceStack.Children.Add(BuildPreviewStage());
        AppearanceStack.Children.Add(SectionHead("卡片样式"));

        var styleGroup = NewGroup(out var styleStack);
        _cardBgSeg = MakeSeg(new[] { "默认", "透明", "毛玻璃" }, s.CardBg, i =>
        {
            s.CardBg = i;
            StyleEdited();
        });
        AddRow(styleStack, "背景效果", _cardBgSeg);

        (_cardOpacityS, _cardOpacityV) = MakeSlider(0, 95, s.CardOpacity);
        _cardOpacityS.ValueChanged += (_, e) =>
        {
            if (_uiLock) return;
            s.CardOpacity = Math.Round(e.NewValue);
            _cardOpacityV.Text = $"{(int)s.CardOpacity}%";
            StyleEdited();
        };
        _cardOpacityRow = AddRow(styleStack, "白雾浓度", SliderRow(_cardOpacityS, _cardOpacityV),
            "0 = 完全透出桌面，越高越朦胧");

        (_cardRadiusS, _cardRadiusV) = MakeSlider(4, 48, s.CardRadius);
        _cardRadiusS.ValueChanged += (_, e) =>
        {
            if (_uiLock) return;
            s.CardRadius = Math.Round(e.NewValue);
            _cardRadiusV.Text = $"{(int)s.CardRadius}";
            StyleEdited();
        };
        AddRow(styleStack, "圆角大小", SliderRow(_cardRadiusS, _cardRadiusV));

        (_cardShadowS, _cardShadowV) = MakeSlider(0, 100, s.CardShadow);
        _cardShadowS.ValueChanged += (_, e) =>
        {
            if (_uiLock) return;
            s.CardShadow = Math.Round(e.NewValue);
            _cardShadowV.Text = $"{(int)s.CardShadow}%";
            StyleEdited();
        };
        AddRow(styleStack, "阴影强度", SliderRow(_cardShadowS, _cardShadowV));
        AppearanceStack.Children.Add(styleGroup);

        AppearanceStack.Children.Add(SectionHead("毛玻璃参数", "仅「背景效果 = 毛玻璃」时生效"));
        var glassGroup = NewGroup(out var glassStack);
        _glassGroup = glassGroup;

        (_cardBlurS, _cardBlurV) = MakeSlider(0, 20, s.CardBlur);
        _cardBlurS.ValueChanged += (_, e) =>
        {
            if (_uiLock) return;
            s.CardBlur = Math.Round(e.NewValue);
            _cardBlurV.Text = $"{(int)s.CardBlur}";
            StyleEdited();
        };
        _cardBlurRow = AddRow(glassStack, "模糊度", SliderRow(_cardBlurS, _cardBlurV));

        (_edgeRefractS, _edgeRefractV) = MakeSlider(0, 100, s.EdgeRefract);
        _edgeRefractS.ValueChanged += (_, e) =>
        {
            if (_uiLock) return;
            s.EdgeRefract = Math.Round(e.NewValue);
            _edgeRefractV.Text = $"{(int)s.EdgeRefract}%";
            StyleEdited();
        };
        AddRow(glassStack, "边缘折射", SliderRow(_edgeRefractS, _edgeRefractV), "0 = 关闭，调大才有 iOS 那种边缘弯折");

        (_glassRateS, _glassRateV) = MakeSlider(40, 1000, s.GlassRate);
        _glassRateS.SmallChange = 20;
        _glassRateS.LargeChange = 40;
        _glassRateS.ValueChanged += (_, e) =>
        {
            if (_uiLock) return;
            s.GlassRate = (int)Math.Round(e.NewValue / 20) * 20;
            _glassRateV.Text = $"{s.GlassRate} ms";
            StyleEdited();
        };
        AddRow(glassStack, "刷新间隔", SliderRow(_glassRateS, _glassRateV), "越小越跟手，越大越容易被截图拍到");
        AppearanceStack.Children.Add(glassGroup);

        AppearanceStack.Children.Add(SectionHead("任务栏", "改动约 0.2 秒后生效；不改按钮与右键菜单，退出时还原"));
        var taskbarGroup = NewGroup(out var taskbarStack);
        _swTaskbar = MakeSwitch(s.TaskbarGlass, v =>
        {
            s.TaskbarGlass = v;
            TaskbarEdited();
        });
        AddRow(taskbarStack, "启用任务栏模糊", _swTaskbar, "任务栏背景变成和桌面分组一样的玻璃卡片：圆角、白色细边、透出模糊的壁纸");

        (_taskbarBlurS, _taskbarBlurV) = MakeSlider(0, 40, s.TaskbarBlur);
        _taskbarBlurS.ValueChanged += (_, e) =>
        {
            if (_uiLock) return;
            s.TaskbarBlur = Math.Round(e.NewValue);
            _taskbarBlurV.Text = $"{(int)s.TaskbarBlur}";
            TaskbarEdited();
        };
        _taskbarBlurRow = AddRow(taskbarStack, "模糊强度", SliderRow(_taskbarBlurS, _taskbarBlurV),
            "0 = 完全清晰不模糊，数值越大背后的壁纸越朦胧");

        (_taskbarTintS, _taskbarTintV) = MakeSlider(0, 160, s.TaskbarTint);
        _taskbarTintS.ValueChanged += (_, e) =>
        {
            if (_uiLock) return;
            s.TaskbarTint = Math.Round(e.NewValue);
            _taskbarTintV.Text = $"{(int)Math.Round(s.TaskbarTint * 100.0 / 255)}%";
            TaskbarEdited();
        };
        _taskbarOpacityRow = AddRow(taskbarStack, "磨砂浓度", SliderRow(_taskbarTintS, _taskbarTintV),
            "玻璃上那层白色薄雾的浓度；越低越通透，越高越朦胧");

        (_taskbarRadiusS, _taskbarRadiusV) = MakeSlider(0, 30, s.TaskbarRadius);
        _taskbarRadiusS.ValueChanged += (_, e) =>
        {
            if (_uiLock) return;
            s.TaskbarRadius = Math.Round(e.NewValue);
            _taskbarRadiusV.Text = $"{(int)s.TaskbarRadius}";
            TaskbarEdited();
        };
        _taskbarRadiusRow = AddRow(taskbarStack, "圆角大小", SliderRow(_taskbarRadiusS, _taskbarRadiusV),
            "0 = 直角，越大越圆；超过任务栏一半高度（约 22）就变成胶囊形");
        AppearanceStack.Children.Add(taskbarGroup);

        AppearanceStack.Children.Add(NewActionCard("恢复默认配置", ResetDefaults));
    }

    /// <summary>预览台面：里面那张卡用的就是桌面同一套绘制代码，不是示意图。</summary>
    Border BuildPreviewStage()
    {
        var stage = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderBrush = (Brush)FindResource("GroupBorder"),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Height = 216,
        };
        if (AppState.WallpaperImage != null)
            stage.Background = new ImageBrush(AppState.WallpaperImage)
            {
                Stretch = Stretch.UniformToFill,
                Opacity = 0.55,
            };
        else
            stage.Background = new SolidColorBrush(Color.FromRgb(0x24, 0x24, 0x2A));

        var host = new Grid();
        host.Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(0x40, 0x12, 0x12, 0x16)) });

        _previewGlass = new GlassCard
        {
            UseLiquidPane = true,
            Width = 272,
            Height = 158,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 16),
        };
        _previewGlass.ApplyAppearance(AppState.Data.Settings, _clear, _blur);
        _glassCards.Add(_previewGlass);
        host.Children.Add(_previewGlass);
        stage.Child = host;
        return stage;
    }

    void StyleEdited()
    {
        if (_uiLock) return;
        AppState.NotifyStyle(this);
        ApplyLocalStyle();
    }

    void TaskbarEdited()
    {
        if (_uiLock) return;
        AppState.SaveSoon();
        TaskbarGlass.Apply(AppState.Data.Settings);
        UpdateTaskbarStates();
    }

    void UpdateTaskbarStates()
    {
        if (_taskbarBlurRow == null || _taskbarOpacityRow == null || _taskbarRadiusRow == null) return;
        bool on = AppState.Data.Settings.TaskbarGlass;
        foreach (var row in new[] { _taskbarBlurRow, _taskbarOpacityRow, _taskbarRadiusRow })
        {
            row.IsEnabled = on;
            row.Opacity = on ? 1 : 0.42;
        }
    }

    void ApplyLocalStyle()
    {
        RefreshGlassCards();
        RefreshManagerCards();
        RefreshPreview();
        UpdateEnabledStates();
        _bgTimer.Stop();
        _bgTimer.Start();
    }

    void UpdateEnabledStates()
    {
        var s = AppState.Data.Settings;
        bool glass = s.CardBg == 2;
        if (_glassGroup != null)
        {
            _glassGroup.IsEnabled = glass;
            _glassGroup.Opacity = glass ? 1 : 0.42;
        }
        bool veil = s.CardBg != 0;
        if (_cardOpacityRow != null)
        {
            _cardOpacityRow.IsEnabled = veil;
            _cardOpacityRow.Opacity = veil ? 1 : 0.42;
        }
        UpdateTaskbarStates();
    }

    void PushSettingsToUi()
    {
        var s = AppState.Data.Settings;
        _uiLock = true;
        _cardBgSeg.Select(s.CardBg, false);
        _cardOpacityS.Value = Math.Max(_cardOpacityS.Minimum, s.CardOpacity);
        _cardBlurS.Value = s.CardBlur;
        _edgeRefractS.Value = s.EdgeRefract;
        _glassRateS.Value = s.GlassRate;
        _cardRadiusS.Value = s.CardRadius;
        _cardShadowS.Value = s.CardShadow;
        if (_swAuto != null)
        {
            _swAuto.IsChecked = s.AutoStart;
            _swPlus.IsChecked = s.PlusCard;
            _swSingle.IsChecked = s.SingleOpen;
            _swCardSnap.IsChecked = s.CardSnapGuides;
            if (_swAutoUpdate != null) _swAutoUpdate.IsChecked = s.AutoCheckUpdate;
        }
        if (_swTaskbar != null)
        {
            _swTaskbar.IsChecked = s.TaskbarGlass;
            _taskbarBlurS.Value = Math.Clamp(s.TaskbarBlur, _taskbarBlurS.Minimum, _taskbarBlurS.Maximum);
            _taskbarTintS.Value = Math.Clamp(s.TaskbarTint, _taskbarTintS.Minimum, _taskbarTintS.Maximum);
            _taskbarRadiusS.Value = Math.Clamp(s.TaskbarRadius, _taskbarRadiusS.Minimum, _taskbarRadiusS.Maximum);
        }
        _uiLock = false;

        _cardOpacityV.Text = $"{(int)s.CardOpacity}%";
        _cardBlurV.Text = $"{(int)s.CardBlur}";
        _edgeRefractV.Text = $"{(int)s.EdgeRefract}%";
        _glassRateV.Text = $"{s.GlassRate} ms";
        _cardRadiusV.Text = $"{(int)s.CardRadius}";
        _cardShadowV.Text = $"{(int)s.CardShadow}%";
        if (_taskbarBlurV != null)
        {
            _taskbarBlurV.Text = $"{(int)Math.Round(s.TaskbarBlur)}";
            _taskbarTintV.Text = $"{(int)Math.Round(s.TaskbarTint * 100.0 / 255)}%";
            _taskbarRadiusV.Text = $"{(int)Math.Round(s.TaskbarRadius)}";
        }
        UpdateEnabledStates();
    }

    void ResetDefaults()
    {
        var s = AppState.Data.Settings;
        s.CardBg = 1; s.CardOpacity = 1; s.CardBlur = 6; s.CardRadius = 18;
        s.CardShadow = 50; s.EdgeRefract = 0; s.GlassRate = 120;
        s.TaskbarGlass = true; s.TaskbarBlur = 8; s.TaskbarTint = 16; s.TaskbarRadius = 18;
        PushSettingsToUi();
        AppState.NotifyStyle(this);
        TaskbarGlass.Apply(s);
        ApplyLocalStyle();
        Toasts.Show(ToastLayer, "已恢复默认配置");
    }

    // ---------------- 外观：预览内容 ----------------

    void RefreshPreview()
    {
        if (_previewGlass == null) return;
        _previewGlass.ApplyAppearance(AppState.Data.Settings, _clear, _blur);

        var pad = new StackPanel { Margin = new Thickness(15, 13, 15, 13) };
        var grid = new UniformGrid { Columns = 4 };

        var firstGroup = AppState.Data.Groups.FirstOrDefault(g => g.CardType == "group");
        IEnumerable<LiuliItem> items = firstGroup?.Items is { Count: > 0 } first
            ? first
            : AppState.Data.FreeItems;
        int shown = 0;
        foreach (var item in items)
        {
            if (shown >= 4) break;
            var tile = Ui.Tile(item, 40);
            tile.HorizontalAlignment = HorizontalAlignment.Center;
            tile.Margin = new Thickness(2, 0, 2, 0);
            grid.Children.Add(tile);
            shown++;
        }
        while (shown < 4)
        {
            var ph = new Border
            {
                Width = 40,
                Height = 40,
                CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(2, 0, 2, 0),
            };
            grid.Children.Add(ph);
            shown++;
        }

        pad.Children.Add(grid);
        var label = Ui.Text(firstGroup?.Name ?? "新建分组", 12.5);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.Margin = new Thickness(0, 10, 0, 0);
        pad.Children.Add(label);
        _previewGlass.InnerContent = pad;
    }

    // ---------------- 通用页 ----------------

    void BuildGeneralPage()
    {
        var s = AppState.Data.Settings;
        GeneralStack.Children.Clear();
        GeneralStack.Children.Add(PageHead("通用", ""));

        var startup = NewGroup(out var startupStack);
        _swAuto = MakeSwitch(s.AutoStart, v =>
        {
            s.AutoStart = v;
            AutoStart.Apply(v);
            AppState.NotifyStyle(this);
        });
        AddRow(startupStack, "开机自动启动", _swAuto, "登录 Windows 后自动接管桌面");
        GeneralStack.Children.Add(startup);

        var updateGroup = NewGroup(out var updateStack);
        _swAutoUpdate = MakeSwitch(s.AutoCheckUpdate, v =>
        {
            s.AutoCheckUpdate = v;
            AppState.NotifyStyle(this);
        });
        AddRow(updateStack, "自动检查新版本", _swAutoUpdate, "启动后自动检测 GitHub 上的最新版本，有新版本时弹窗提醒");
        _btnCheckUpdate = new Button
        {
            Content = "检查更新",
            Style = (Style)FindResource("HeaderCardButton"),
            Background = new SolidColorBrush(Color.FromArgb(0xD9, 0x0A, 0x84, 0xFF)),
        };
        _btnCheckUpdate.Click += (_, _) => UpdateService.CheckFromUser();
        AddRow(updateStack, "版本更新", _btnCheckUpdate, "从 GitHub Release 获取安装包，下载后自动重启完成升级");
        GeneralStack.Children.Add(updateGroup);

        var desktop = NewGroup(out var desktopStack);
        _swPlus = MakeSwitch(s.PlusCard, v =>
        {
            s.PlusCard = v;
            AppState.NotifyStyle(this);
            RenderManagerCards();
        });
        AddRow(desktopStack, "显示桌面「＋ 新建分组」按钮", _swPlus, "默认在桌面右上角，可拖到任意位置；关闭后仍可在右键菜单新建分组");

        _swCardSnap = MakeSwitch(s.CardSnapGuides, v =>
        {
            s.CardSnapGuides = v;
            AppState.NotifyStyle(this);
        });
        AddRow(desktopStack, "拖动时智能对齐", _swCardSnap,
            "移动或缩放卡片时吸附其它卡片的边缘与中心，并显示参考线；按住 Alt 可临时关闭");

        _swSingle = MakeSwitch(s.SingleOpen, v =>
        {
            s.SingleOpen = v;
            AppState.NotifyStyle(this);
        });
        AddRow(desktopStack, "单击打开项目", _swSingle, "关闭后改为双击打开，与 Windows 习惯一致");
        GeneralStack.Children.Add(desktop);

        var about = NewGroup(out var aboutStack);
        AddRow(aboutStack, "版本", ValueText("v" + UpdateService.CurrentVersionText));
        AddRow(aboutStack, "配置位置", ValueText(Paths.DataFile));
        GeneralStack.Children.Add(about);

        var exit = new Button
        {
            Content = "退出琉璃岛",
            Style = (Style)FindResource("RowAction"),
            Foreground = (Brush)FindResource("Red"),
        };
        exit.Click += (_, _) => App.ExitApp();
        var exitGroup = NewGroup(out var exitStack);
        exitStack.Children.Add(exit);
        GeneralStack.Children.Add(exitGroup);

        GeneralStack.Children.Add(SectionFoot("退出后恢复系统桌面图标，并把任务栏还原为系统原生样式。"));
    }

    void RefreshUpdateUi()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(RefreshUpdateUi)); return; }
        if (SidebarUpdateBadge != null)
            SidebarUpdateBadge.Visibility = UpdateService.Latest != null ? Visibility.Visible : Visibility.Collapsed;
        if (SidebarUpdateSub != null)
        {
            SidebarUpdateSub.Text = UpdateService.Latest != null ? $"发现新版本 v{UpdateService.Latest.VersionText}"
                : UpdateService.IsChecking ? "正在检查更新…"
                : !string.IsNullOrEmpty(UpdateService.StatusText) ? UpdateService.StatusText : "点击检查新版本";
        }
        if (FootVersion != null) FootVersion.Text = $"v{UpdateService.CurrentVersionText} · 琉璃岛";
        if (_btnCheckUpdate != null) _btnCheckUpdate.Content = UpdateService.IsChecking ? "检查中…" : "检查更新";
    }

    void OnSidebarUpdateClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        UpdateService.CheckFromUser();
        e.Handled = true;
    }

    void OnSidebarUpdateEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (SidebarUpdateCard != null) SidebarUpdateCard.Background = new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
    }

    void OnSidebarUpdateLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (SidebarUpdateCard != null) SidebarUpdateCard.Background = Brushes.Transparent;
    }

    static TextBlock ValueText(string text)
    {
        var tb = Ui.Text(text, 13, secondary: true);
        tb.TextTrimming = TextTrimming.None;
        return tb;
    }

    // ---------------- 通用 UI 构建 ----------------

    static FrameworkElement PageHead(string title, string subtitle)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 20) };
        stack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)Application.Current.FindResource("Label"),
        });
        if (!string.IsNullOrEmpty(subtitle))
        {
            stack.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 12.5,
                Margin = new Thickness(0, 5, 0, 0),
                Style = (Style)Application.Current.FindResource("Label2Text"),
            });
        }
        return stack;
    }

    FrameworkElement SectionHead(string text, string? note = null)
    {
        var grid = new Grid { Margin = new Thickness(2, 18, 2, 8) };
        grid.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)FindResource("Label"),
        });
        if (note != null)
        {
            var n = new TextBlock
            {
                Text = note,
                FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Style = (Style)FindResource("Label2Text"),
            };
            grid.Children.Add(n);
        }
        return grid;
    }

    static TextBlock SectionFoot(string text)
    {
        var tb = Ui.Text(text, 11.5, secondary: true);
        tb.TextWrapping = TextWrapping.Wrap;
        tb.Margin = new Thickness(2, 8, 2, 2);
        tb.TextTrimming = TextTrimming.None;
        return tb;
    }

    /// <summary>
    /// 一组设置的容器。注意：设置面板的外壳**不再套用桌面卡片的玻璃样式**，
    /// 否则每个分组上都会出现那条亮切边和三圈进光带，看着像套了两层框。
    /// </summary>
    Border NewGroup(out StackPanel body)
    {
        var stack = new StackPanel();
        var border = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = (Brush)FindResource("GroupBg"),
            BorderBrush = (Brush)FindResource("GroupBorder"),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 14),
            Child = stack,
        };
        body = stack;
        return border;
    }

    Border NewActionCard(string label, Action onClick)
    {
        var border = NewGroup(out var stack);
        var button = new Button
        {
            Content = label,
            Style = (Style)FindResource("RowAction"),
        };
        button.Click += (_, _) => onClick();
        stack.Children.Add(button);
        return border;
    }

    Grid AddRow(StackPanel stack, string label, FrameworkElement control, string? sub = null)
    {
        if (stack.Children.Count > 0)
            stack.Children.Add(new Border
            {
                Height = 1,
                Background = (Brush)FindResource("Sep"),
                Margin = new Thickness(16, 0, 0, 0),
            });

        var grid = new Grid { MinHeight = 54 };
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 6, 10, 6) };
        labels.Children.Add(Ui.Text(label, 14));
        if (sub != null)
        {
            var s = Ui.Text(sub, 11.5, secondary: true);
            s.Margin = new Thickness(0, 3, 0, 0);
            s.TextTrimming = TextTrimming.None;
            labels.Children.Add(s);
        }
        grid.Children.Add(labels);

        control.VerticalAlignment = VerticalAlignment.Center;
        control.HorizontalAlignment = HorizontalAlignment.Right;
        control.Margin = new Thickness(8, 0, 16, 0);
        grid.Children.Add(control);
        stack.Children.Add(grid);
        return grid;
    }

    static FrameworkElement SliderRow(Slider slider, TextBlock value)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(StepButton(slider, -1));
        slider.Margin = new Thickness(8, 0, 8, 0);
        panel.Children.Add(slider);
        panel.Children.Add(StepButton(slider, +1));
        value.Width = 52;
        value.TextAlignment = TextAlignment.Right;
        value.Margin = new Thickness(12, 0, 0, 0);
        panel.Children.Add(value);
        return panel;
    }

    /// <summary>
    /// 滑块两边的「−」「＋」按钮：点一下走一档。
    /// 步长 = 滑块自己的 SmallChange（只有「刷新间隔」设了 20 ms），没设过的滑块默认 0.1 → 按 1 走。
    /// 直接改 Slider.Value，所以照常触发 ValueChanged → 存设置 → 刷新预览，和拖滑块走同一条路。
    /// </summary>
    static Button StepButton(Slider slider, int dir)
    {
        var btn = new Button
        {
            Style = (Style)Application.Current.FindResource("StepBtn"),
            Content = new TextBlock
            {
                Text = dir < 0 ? "\uE738" : "\uE710",   // Segoe MDL2 Assets：Remove / Add
                FontFamily = (FontFamily)Application.Current.FindResource("Fluent"),
                FontSize = 9.5,
                VerticalAlignment = VerticalAlignment.Center,
            },
            ToolTip = dir < 0 ? "减一档" : "加一档",
        };
        btn.Click += (_, _) =>
        {
            double step = slider.SmallChange >= 1 ? slider.SmallChange : 1;
            slider.Value = Math.Clamp(slider.Value + dir * step, slider.Minimum, slider.Maximum);
        };
        return btn;
    }

    (Slider, TextBlock) MakeSlider(double min, double max, double value)
    {
        var slider = new Slider
        {
            Minimum = min,
            Maximum = max,
            Value = Math.Clamp(value, min, max),
            Width = 176,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var text = Ui.Text("", 12.5, secondary: true);
        return (slider, text);
    }

    SegmentedControl MakeSeg(string[] items, int selected, Action<int> onChanged)
    {
        var seg = new SegmentedControl { VerticalAlignment = VerticalAlignment.Center };
        seg.Init(items, selected, compact: true, onChanged);
        return seg;
    }

    ToggleButton MakeSwitch(bool value, Action<bool> onChanged)
    {
        var sw = new ToggleButton
        {
            Style = (Style)FindResource("Switch"),
            IsChecked = value,
            VerticalAlignment = VerticalAlignment.Center,
        };
        sw.Checked += (_, _) => { if (!_uiLock) onChanged(true); };
        sw.Unchecked += (_, _) => { if (!_uiLock) onChanged(false); };
        return sw;
    }
}
