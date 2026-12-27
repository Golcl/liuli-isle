using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace LiuliIsle;

/// <summary>日历卡片的月份状态与类型名称辅助方法。</summary>
public static class CalendarCardState
{
    public static DateTime MonthOf(LiuliGroup group)
    {
        var today = DateTime.Today;
        int year = group.CalendarYear is >= 1 and <= 9999 ? group.CalendarYear.Value : today.Year;
        int month = group.CalendarMonth is >= 1 and <= 12 ? group.CalendarMonth.Value : today.Month;
        return new DateTime(year, month, 1);
    }

    public static bool IsCurrentMonth(LiuliGroup group) => MonthOf(group) == CurrentMonth();

    public static DateTime CurrentMonth()
    {
        var today = DateTime.Today;
        return new DateTime(today.Year, today.Month, 1);
    }

    public static void ShiftMonth(LiuliGroup group, int delta)
    {
        var target = MonthOf(group).AddMonths(delta);
        if (target.Year < 1900 || target.Year > 9999) return;
        group.CalendarYear = target.Year;
        group.CalendarMonth = target.Month;
    }

    public static void SetMonth(LiuliGroup group, DateTime? monthStart)
    {
        group.CalendarYear = monthStart?.Year;
        group.CalendarMonth = monthStart?.Month;
    }

    public static void ResetMonth(LiuliGroup group) => SetMonth(group, null);

    public static string TypeDisplayName(string cardType) => cardType switch
    {
        "clock" => "时间卡片",
        "calendar" => "日历卡片",
        _ => "卡片",
    };
}

/// <summary>
/// 日历卡片：支持「日 → 月 → 十年」三级点击钻取。
/// - 日视图：标题 2026年12月，‹ › 切月；点击标题进入月份视图。
/// - 月份视图：标题 2026年，4×4（当年 12 个月 + 次年 4 个淡色月份），‹ › 切年；点月份回到日视图；点标题进十年视图。
/// - 十年视图：标题 2020 - 2029，4×4（前后各补相邻年份淡色格），‹ › 切十年；点年份进入该年月份视图。
/// 三种视图内容区高度固定一致，切换时卡片不跳动。
/// </summary>
public sealed class CalendarCardContent : UserControl
{
    enum CalendarViewKind { Days, Months, Years }

    static readonly string[] WeekdayNames = { "一", "二", "三", "四", "五", "六", "日" };
    static readonly FontFamily DigitFont = new("Bahnschrift, Microsoft YaHei UI");
    static readonly DropShadowEffect TextShadow = MakeShadow(Colors.Black, 7, 1, 0.42);
    static readonly DropShadowEffect TodayGlassShadow = MakeSoftHalo();
    static readonly DropShadowEffect TodayTextShadow = MakeShadow(Colors.Black, 6, 1, 0.50);

    static readonly Brush DayBrush = FrozenBrush(0xEA, 0xEB, 0xEB, 0xF5);
    static readonly Brush WeekendBrush = FrozenBrush(0xB8, 0xC9, 0xE0, 0xFF);
    static readonly Brush AdjacentBrush = FrozenBrush(0x4D, 0xEB, 0xEB, 0xF5);
    static readonly Brush LunarBrush = FrozenBrush(0xA8, 0xC8, 0xDC, 0xFF);
    static readonly Brush LunarHeaderBrush = FrozenBrush(0xC8, 0x9C, 0xD4, 0xFF);
    static readonly Brush FestivalBrush = FrozenBrush(0xC8, 0x8F, 0xD4, 0xFF);
    static readonly Brush TodayLunarBrush = FrozenBrush(0xE8, 0xFF, 0xFF, 0xFF);
    static readonly Brush TitleActiveBrush = FrozenBrush(0xF5, 0xEB, 0xEB, 0xF5);
    static readonly Brush TitleStaticBrush = FrozenBrush(0xA6, 0xEB, 0xEB, 0xF5);
    static readonly Brush TodayBrush = Brushes.White;
    static readonly Brush TodayBackground = MakeTodayGlassBrush();
    static readonly Brush TodayBorderBrush = MakeTodayRimBrush();
    static readonly Brush HoverVeilBrush = FrozenBrush(0x2C, 0xFF, 0xFF, 0xFF);

    readonly LiuliGroup _group;
    readonly TextBlock _todaySolarText = new();
    readonly TextBlock _todayLunarText = new();
    readonly Button _titleButton = new();
    readonly TextBlock _monthTitle = new();
    readonly TextBlock _todayBadgeText = new();
    readonly Button _prevButton = new();
    readonly Button _nextButton = new();
    readonly Grid _weekRow = new();
    readonly Grid _daysGrid = new();
    readonly Grid _pickerGrid = new();
    readonly TextBlock[,] _dayTexts = new TextBlock[6, 7];
    readonly TextBlock[,] _lunarTexts = new TextBlock[6, 7];
    readonly Border[,] _dayCells = new Border[6, 7];
    readonly Border[,] _dayHoverVeils = new Border[6, 7];
    readonly Button[] _pickerButtons = new Button[16];
    readonly TextBlock[] _pickerTexts = new TextBlock[16];
    readonly TextBlock _footerText = new();
    readonly DispatcherTimer _timer;

    CalendarViewKind _view = CalendarViewKind.Days;
    int _viewYear = DateTime.Today.Year;
    int _decadeStart = (DateTime.Today.Year / 10) * 10;
    DateTime _lastToday = DateTime.MinValue;

    public CalendarCardContent(LiuliGroup group)
    {
        _group = group;
        Background = Brushes.Transparent;
        Margin = new Thickness(0, 2, 0, 0);

        var root = new Grid { Margin = new Thickness(0) };
        for (int i = 0; i < 5; i++) root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // ---------------- 第一行：公历星期 + 农历双行信息，右侧「今天」胶囊 ----------------
        var topInfo = new Grid { Margin = new Thickness(1, 0, 0, 0) };
        topInfo.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topInfo.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var infoRow = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        infoRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        infoRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var dot = new Border
        {
            Width = 6,
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Margin = new Thickness(0, 5.5, 8, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Background = new LinearGradientBrush(Color.FromRgb(0x62, 0xC8, 0xFF), Color.FromRgb(0x0A, 0x84, 0xFF), 45),
        };
        Grid.SetColumn(dot, 0);
        infoRow.Children.Add(dot);
        var infoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        _todaySolarText.FontSize = 12.5;
        _todaySolarText.FontWeight = FontWeights.SemiBold;
        _todaySolarText.LineHeight = 17;
        _todaySolarText.Foreground = TitleActiveBrush;
        _todaySolarText.Effect = TextShadow;
        _todaySolarText.TextTrimming = TextTrimming.CharacterEllipsis;
        infoStack.Children.Add(_todaySolarText);
        _todayLunarText.FontSize = 12;
        _todayLunarText.FontWeight = FontWeights.Medium;
        _todayLunarText.LineHeight = 16;
        _todayLunarText.Margin = new Thickness(0, 2, 0, 0);
        _todayLunarText.Foreground = LunarHeaderBrush;
        _todayLunarText.Effect = TextShadow;
        infoStack.Children.Add(_todayLunarText);
        Grid.SetColumn(infoStack, 1);
        infoRow.Children.Add(infoStack);
        topInfo.Children.Add(infoRow);
        var badge = new Button
        {
            Height = 24,
            Padding = new Thickness(9, 2, 9, 3),
            Cursor = Cursors.Hand,
            Focusable = false,
            ToolTip = "回到本月",
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Color.FromArgb(0x2E, 0x0A, 0x84, 0xFF)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x52, 0x62, 0xC8, 0xFF)),
            BorderThickness = new Thickness(1),
            Template = (ControlTemplate)XamlReader.Parse(PillButtonTemplateXaml),
            Content = _todayBadgeText,
        };
        ToolTipService.SetInitialShowDelay(badge, 220);
        AutomationProperties.SetAutomationId(badge, "CalendarTodayBadge");
        badge.Click += (_, e) =>
        {
            e.Handled = true;
            CalendarCardState.ResetMonth(_group);
            _view = CalendarViewKind.Days;
            RefreshView();
            AppState.NotifyGroups(Window.GetWindow(this));
        };
        _todayBadgeText.FontSize = 11;
        _todayBadgeText.FontWeight = FontWeights.Medium;
        _todayBadgeText.Foreground = FrozenBrush(0xFF, 0xDC, 0xEE, 0xFF);
        _todayBadgeText.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(badge, 1);
        topInfo.Children.Add(badge);
        Grid.SetRow(topInfo, 0);
        root.Children.Add(topInfo);

        // ---------------- 第二行：月份/年份标题按钮 + ‹ › 切月/切年按钮 ----------------
        var header = new Grid { Margin = new Thickness(1, 10, 0, 10) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _monthTitle.FontSize = 15.5;
        _monthTitle.FontWeight = FontWeights.SemiBold;
        _monthTitle.Foreground = TitleActiveBrush;
        _monthTitle.Effect = TextShadow;
        _monthTitle.VerticalAlignment = VerticalAlignment.Center;
        _monthTitle.TextTrimming = TextTrimming.CharacterEllipsis;
        _titleButton.Padding = new Thickness(4, 2, 6, 2);
        _titleButton.Margin = new Thickness(-4, 0, 0, 0);
        _titleButton.Cursor = Cursors.Hand;
        _titleButton.Focusable = false;
        _titleButton.HorizontalAlignment = HorizontalAlignment.Left;
        _titleButton.HorizontalContentAlignment = HorizontalAlignment.Left;
        _titleButton.Template = (ControlTemplate)XamlReader.Parse(TitleButtonTemplateXaml);
        _titleButton.Content = _monthTitle;
        AutomationProperties.SetAutomationId(_titleButton, "CalendarTitleSwitch");
        ToolTipService.SetInitialShowDelay(_titleButton, 220);
        _titleButton.Click += (_, e) =>
        {
            e.Handled = true;
            if (_view == CalendarViewKind.Days)
            {
                _viewYear = CalendarCardState.MonthOf(_group).Year;
                _view = CalendarViewKind.Months;
            }
            else if (_view == CalendarViewKind.Months)
            {
                _decadeStart = DecadeStartOf(_viewYear);
                _view = CalendarViewKind.Years;
            }
            RefreshView();
        };
        header.Children.Add(_titleButton);
        var navGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ConfigureStepButton(_prevButton, true, "CalendarPrevMonth");
        ConfigureStepButton(_nextButton, false, "CalendarNextMonth");
        _prevButton.Margin = new Thickness(0, 0, 4, 0);
        _nextButton.Margin = new Thickness(0, 0, 0, 0);
        _prevButton.Click += (_, e) => { e.Handled = true; NavigateStep(-1); };
        _nextButton.Click += (_, e) => { e.Handled = true; NavigateStep(1); };
        navGroup.Children.Add(_prevButton);
        navGroup.Children.Add(_nextButton);
        Grid.SetColumn(navGroup, 1);
        header.Children.Add(navGroup);
        Grid.SetRow(header, 1);
        root.Children.Add(header);
        // ---------------- 星期表头（切到月/年时透明化占位，保持总高度不变） ----------------
        _weekRow.Margin = new Thickness(0, 0, 0, 3);
        _weekRow.Height = 20;
        _weekRow.IsHitTestVisible = false;
        for (int col = 0; col < 7; col++)
        {
            _weekRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var label = new TextBlock
            {
                Text = WeekdayNames[col],
                FontSize = 11.5,
                FontWeight = FontWeights.Medium,
                Foreground = col >= 5 ? FrozenBrush(0x88, 0xB8, 0xD8, 0xFF) : FrozenBrush(0x9D, 0xEB, 0xEB, 0xF5),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(label, col);
            _weekRow.Children.Add(label);
        }
        Grid.SetRow(_weekRow, 2);
        root.Children.Add(_weekRow);

        // ---------------- 中部内容：日网格 6×42 = 252，选择网格 4×63 = 252 ----------------
        for (int row = 0; row < 6; row++)
            _daysGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(42) });
        for (int col = 0; col < 7; col++)
            _daysGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int row = 0; row < 6; row++)
        {
            for (int col = 0; col < 7; col++)
            {
                var text = new TextBlock
                {
                    FontFamily = DigitFont,
                    FontSize = 12.5,
                    LineHeight = 15,
                    FontWeight = FontWeights.Medium,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Effect = TextShadow,
                    IsHitTestVisible = false,
                };
                var lunarText = new TextBlock
                {
                    FontSize = 9.5,
                    LineHeight = 11,
                    Margin = new Thickness(0, 0, 0, 0),
                    FontWeight = FontWeights.Medium,
                    Foreground = LunarBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    IsHitTestVisible = false,
                };
                var cellContent = new Grid { VerticalAlignment = VerticalAlignment.Center };
                cellContent.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                cellContent.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                cellContent.Children.Add(text);
                Grid.SetRow(lunarText, 1);
                cellContent.Children.Add(lunarText);
                var hoverVeil = new Border
                {
                    Background = HoverVeilBrush,
                    CornerRadius = new CornerRadius(7),
                    Opacity = 0,
                    IsHitTestVisible = false,
                };
                var cellWrap = new Grid();
                cellWrap.Children.Add(cellContent);
                cellWrap.Children.Add(hoverVeil);
                var cell = new Border
                {
                    Height = 38,
                    Margin = new Thickness(1.4, 2, 1.4, 2),
                    CornerRadius = new CornerRadius(8),
                    Background = Brushes.Transparent,
                    Child = cellWrap,
                    IsHitTestVisible = true,
                };
                var capturedVeil = hoverVeil;
                cell.MouseEnter += (_, _) => AnimateDayHover(capturedVeil, 1, 110);
                cell.MouseLeave += (_, _) => AnimateDayHover(capturedVeil, 0, 150);
                Grid.SetRow(cell, row);
                Grid.SetColumn(cell, col);
                _daysGrid.Children.Add(cell);
                _dayCells[row, col] = cell;
                _dayHoverVeils[row, col] = hoverVeil;
                _dayTexts[row, col] = text;
                _lunarTexts[row, col] = lunarText;
            }
        }
        Grid.SetRow(_daysGrid, 3);
        root.Children.Add(_daysGrid);

        for (int row = 0; row < 4; row++)
            _pickerGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(63) });
        for (int col = 0; col < 4; col++)
            _pickerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i < 16; i++)
        {
            var text = new TextBlock
            {
                FontFamily = DigitFont,
                FontSize = 13,
                FontWeight = FontWeights.Medium,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Effect = TextShadow,
                IsHitTestVisible = false,
            };
            var btn = new Button
            {
                Height = 40,
                Margin = new Thickness(3, 11.5, 3, 11.5),
                Padding = new Thickness(2),
                Cursor = Cursors.Hand,
                Focusable = false,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Template = (ControlTemplate)XamlReader.Parse(PickerButtonTemplateXaml),
                Content = text,
            };
            AutomationProperties.SetAutomationId(btn, $"CalendarPicker{i}");
            int index = i;
            btn.Click += (_, e) => { e.Handled = true; OnPickerCellClick(index); };
            Grid.SetRow(btn, i / 4);
            Grid.SetColumn(btn, i % 4);
            _pickerGrid.Children.Add(btn);
            _pickerButtons[i] = btn;
            _pickerTexts[i] = text;
        }
        Grid.SetRow(_pickerGrid, 3);
        _pickerGrid.Visibility = Visibility.Collapsed;
        root.Children.Add(_pickerGrid);
        // ---------------- 底部提示 ----------------
        var footer = new Grid { Margin = new Thickness(1, 8, 1, 0) };
        footer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        footer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        footer.Children.Add(new Border
        {
            Height = 1,
            Background = new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF)),
        });
        _footerText.FontSize = 11;
        _footerText.Foreground = FrozenBrush(0xA6, 0xEB, 0xEB, 0xF5);
        _footerText.Margin = new Thickness(0, 6, 0, 0);
        _footerText.Effect = TextShadow;
        Grid.SetRow(_footerText, 1);
        footer.Children.Add(_footerText);
        Grid.SetRow(footer, 4);
        root.Children.Add(footer);

        Content = root;

        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(30) };
        _timer.Tick += (_, _) => { if (DateTime.Today != _lastToday) RefreshView(); };
        Loaded += (_, _) =>
        {
            _group.PropertyChanged += OnGroupPropertyChanged;
            _timer.Start();
            RefreshView();
        };
        Unloaded += (_, _) =>
        {
            _timer.Stop();
            _group.PropertyChanged -= OnGroupPropertyChanged;
        };
        RefreshView();
    }

    void ConfigureStepButton(Button btn, bool left, string automationId)
    {
        btn.Width = 24;
        btn.Height = 24;
        btn.Style = (Style)Application.Current.FindResource("StepBtn");
        btn.Content = MakeChevron(left);
        ToolTipService.SetInitialShowDelay(btn, 220);
        AutomationProperties.SetAutomationId(btn, automationId);
    }

    void OnGroupPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(LiuliGroup.CalendarYear) or nameof(LiuliGroup.CalendarMonth)
            or nameof(LiuliGroup.CalendarShowAdjacentDays))
            RefreshView();
    }

    void NavigateStep(int direction)
    {
        if (_view == CalendarViewKind.Days)
        {
            ShiftMonthAndSync(direction);
            return;
        }
        if (_view == CalendarViewKind.Months)
            _viewYear = Math.Clamp(_viewYear + direction, 1900, 9999);
        else
            _decadeStart = Math.Clamp(_decadeStart + direction * 10, 1900, 9990);
        RefreshView();
    }

    void OnPickerCellClick(int index)
    {
        if (_view == CalendarViewKind.Months)
        {
            int targetYear = index < 12 ? _viewYear : _viewYear + 1;
            int targetMonth = (index % 12) + 1;
            _group.CalendarYear = targetYear;
            _group.CalendarMonth = targetMonth;
            _view = CalendarViewKind.Days;
            RefreshView();
            AppState.NotifyGroups(Window.GetWindow(this));
        }
        else if (_view == CalendarViewKind.Years)
        {
            int targetYear = Math.Clamp(_decadeStart - 2 + index, 1900, 9999);
            _viewYear = targetYear;
            _view = CalendarViewKind.Months;
            RefreshView();
        }
    }

    void RefreshView()
    {
        var today = DateTime.Today;
        _lastToday = today;
        _todayBadgeText.Text = $"今天 {today.Day}";
        _todaySolarText.Text = ChineseCalendarHelper.FormatSolarWithWeekday(today);
        _todayLunarText.Text = ChineseCalendarHelper.GetLunarFullText(today);
        _weekRow.Opacity = _view == CalendarViewKind.Days ? 1 : 0;
        _daysGrid.Visibility = _view == CalendarViewKind.Days ? Visibility.Visible : Visibility.Collapsed;
        _pickerGrid.Visibility = _view == CalendarViewKind.Days ? Visibility.Collapsed : Visibility.Visible;
        if (_view != CalendarViewKind.Days)
        {
            foreach (var veil in _dayHoverVeils)
            {
                veil.BeginAnimation(OpacityProperty, null);
                veil.Opacity = 0;
            }
        }

        switch (_view)
        {
            case CalendarViewKind.Days:
                _titleButton.Cursor = Cursors.Hand;
                _monthTitle.Foreground = TitleActiveBrush;
                _titleButton.ToolTip = "选择月份";
                _prevButton.ToolTip = "上一月";
                _nextButton.ToolTip = "下一月";
                AutomationProperties.SetName(_prevButton, "上一月");
                AutomationProperties.SetName(_nextButton, "下一月");
                RefreshDaysView(today);
                break;
            case CalendarViewKind.Months:
                _titleButton.Cursor = Cursors.Hand;
                _monthTitle.Foreground = TitleActiveBrush;
                _monthTitle.Text = $"{_viewYear}年";
                _titleButton.ToolTip = "选择年份";
                _prevButton.ToolTip = "上一年";
                _nextButton.ToolTip = "下一年";
                AutomationProperties.SetName(_prevButton, "上一年");
                AutomationProperties.SetName(_nextButton, "下一年");
                RefreshMonthsView(today);
                break;
            default:
                _titleButton.Cursor = Cursors.Arrow;
                _monthTitle.Foreground = TitleStaticBrush;
                _monthTitle.Text = $"{_decadeStart} - {_decadeStart + 9}";
                _titleButton.ToolTip = null;
                _prevButton.ToolTip = "上一个十年";
                _nextButton.ToolTip = "下一个十年";
                AutomationProperties.SetName(_prevButton, "上一个十年");
                AutomationProperties.SetName(_nextButton, "下一个十年");
                RefreshYearsView(today);
                break;
        }
        AutomationProperties.SetName(_titleButton, _monthTitle.Text);
    }

    void RefreshDaysView(DateTime today)
    {
        var monthStart = CalendarCardState.MonthOf(_group);
        int year = monthStart.Year, month = monthStart.Month;
        int daysInMonth = DateTime.DaysInMonth(year, month);
        bool isCurrentMonth = monthStart == CalendarCardState.CurrentMonth();
        _monthTitle.Text = $"{year}年{month}月";

        int leading = ((int)monthStart.DayOfWeek + 6) % 7;
        var firstCellDate = monthStart.AddDays(-leading);
        for (int row = 0; row < 6; row++)
        {
            for (int col = 0; col < 7; col++)
            {
                var date = firstCellDate.AddDays(row * 7 + col);
                bool inMonth = date.Month == month && date.Year == year;
                bool isToday = date == today;
                bool isWeekend = col >= 5;
                var cell = _dayCells[row, col];
                var text = _dayTexts[row, col];
                var lunarText = _lunarTexts[row, col];
                bool showCellInfo = inMonth || _group.CalendarShowAdjacentDays;
                bool isSpecial = false;
                string subLabel = showCellInfo ? ChineseCalendarHelper.GetDaySubLabel(date, out isSpecial) : "";
                text.Text = showCellInfo ? date.Day.ToString(CultureInfo.InvariantCulture) : "";
                lunarText.Text = subLabel;
                cell.Height = 38;
                cell.Margin = isToday ? new Thickness(1.2, 2, 1.2, 2) : new Thickness(1.4, 2, 1.4, 2);
                cell.CornerRadius = new CornerRadius(isToday ? 19 : 8);
                _dayHoverVeils[row, col].CornerRadius = new CornerRadius(isToday ? 18 : 7);
                Panel.SetZIndex(cell, isToday ? 10 : 0);
                if (isToday)
                {
                    cell.Background = TodayBackground;
                    cell.BorderBrush = TodayBorderBrush;
                    cell.BorderThickness = new Thickness(1);
                    cell.Effect = TodayGlassShadow;
                    text.Foreground = TodayBrush;
                    text.FontWeight = FontWeights.Bold;
                    text.FontSize = 13;
                    lunarText.Foreground = TodayLunarBrush;
                    text.Effect = TodayTextShadow;
                    lunarText.Effect = TodayTextShadow;
                }
                else
                {
                    cell.Background = Brushes.Transparent;
                    cell.BorderBrush = null;
                    cell.BorderThickness = new Thickness(0);
                    cell.Effect = null;
                    text.Foreground = !inMonth ? AdjacentBrush : isWeekend ? WeekendBrush : DayBrush;
                    text.FontWeight = FontWeights.Medium;
                    text.FontSize = 12.5;
                    lunarText.Foreground = !inMonth ? AdjacentBrush : isSpecial ? FestivalBrush : LunarBrush;
                    text.Effect = TextShadow;
                    lunarText.Effect = null;
                }
            }
        }
        if (isCurrentMonth)
        {
            int remaining = Math.Max(0, daysInMonth - today.Day);
            int weekOfYear = ISOWeek.GetWeekOfYear(today);
            _footerText.Text = remaining > 0
                ? $"本月剩余 {remaining} 天  ·  今年第 {weekOfYear} 周"
                : $"本月最后一天  ·  今年第 {weekOfYear} 周";
        }
        else
        {
            int offsetMonths = (year - today.Year) * 12 + (month - today.Month);
            string relative = offsetMonths == 1 ? "下个月" : offsetMonths == -1 ? "上个月" : $"{month} 月";
            _footerText.Text = $"{relative}  ·  共 {daysInMonth} 天";
        }
    }

    void RefreshMonthsView(DateTime today)
    {
        for (int i = 0; i < 16; i++)
        {
            int year = i < 12 ? _viewYear : _viewYear + 1;
            int month = (i % 12) + 1;
            bool inYear = year == _viewYear;
            bool isTodayMonth = year == today.Year && month == today.Month;
            ConfigurePickerCell(i, $"{month}月", inYear, isTodayMonth, 13);
        }
        _footerText.Text = "点击月份切换  ·  左右箭头切换年份";
    }

    void RefreshYearsView(DateTime today)
    {
        for (int i = 0; i < 16; i++)
        {
            int year = _decadeStart - 2 + i;
            bool inDecade = year >= _decadeStart && year < _decadeStart + 10;
            bool isCurrentYear = year == today.Year;
            ConfigurePickerCell(i, year.ToString(CultureInfo.InvariantCulture), inDecade, isCurrentYear, 13.5);
        }
        _footerText.Text = "点击年份选择  ·  左右箭头切换十年";
    }

    void ConfigurePickerCell(int i, string label, bool inRange, bool highlight, double fontSize)
    {
        var cell = _pickerButtons[i];
        var text = _pickerTexts[i];
        text.Text = label;
        text.FontSize = fontSize;
        text.Foreground = highlight ? TodayBrush : inRange ? DayBrush : AdjacentBrush;
        text.FontWeight = highlight ? FontWeights.SemiBold : FontWeights.Medium;
        AutomationProperties.SetName(cell, label);

        cell.Background = highlight ? TodayBackground : Brushes.Transparent;
        cell.BorderBrush = highlight ? TodayBorderBrush : null;
        cell.BorderThickness = highlight ? new Thickness(1) : new Thickness(0);
        cell.Effect = highlight ? TodayGlassShadow : null;
    }

    static int DecadeStartOf(int year) => Math.Clamp((int)Math.Floor(year / 10.0) * 10, 1900, 9990);

    static void AnimateDayHover(Border veil, double targetOpacity, int durationMs)
    {
        veil.BeginAnimation(OpacityProperty, new DoubleAnimation(targetOpacity, TimeSpan.FromMilliseconds(durationMs))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
        });
    }

    void ShiftMonthAndSync(int delta)
    {
        CalendarCardState.ShiftMonth(_group, delta);
        AppState.NotifyGroups(Window.GetWindow(this));
    }

    static Path MakeChevron(bool left) => new()
    {
        Data = Geometry.Parse(left ? "M 9.6 3.8 L 5.4 8 L 9.6 12.2" : "M 6.4 3.8 L 10.6 8 L 6.4 12.2"),
        Stroke = FrozenBrush(0xEA, 0xF2, 0xF6, 0xFF),
        StrokeThickness = 1.65,
        StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round,
        StrokeLineJoin = PenLineJoin.Round,
        Width = 16,
        Height = 16,
        Stretch = Stretch.None,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        IsHitTestVisible = false,
    };

    static DropShadowEffect MakeShadow(Color color, double blur, double depth, double opacity)
    {
        var effect = new DropShadowEffect { Color = color, BlurRadius = blur, ShadowDepth = depth, Opacity = opacity, Direction = 270 };
        effect.Freeze();
        return effect;
    }

    static DropShadowEffect MakeSoftHalo()
    {
        var effect = new DropShadowEffect
        {
            Color = Color.FromRgb(0xB8, 0xEA, 0xFF), BlurRadius = 11, ShadowDepth = 0, Opacity = 0.34, Direction = 270,
        };
        effect.Freeze();
        return effect;
    }

    static SolidColorBrush FrozenBrush(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    static LinearGradientBrush MakeTodayGlassBrush()
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
        };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x62, 0xDC, 0xF0, 0xFF), 0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x3C, 0xB8, 0xE2, 0xFF), 0.45));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x50, 0xCC, 0xEB, 0xFF), 1));
        brush.Freeze();
        return brush;
    }

    static LinearGradientBrush MakeTodayRimBrush()
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
        };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF), 0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x7A, 0xFF, 0xFF, 0xFF), 0.48));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0xA8, 0xFF, 0xFF, 0xFF), 1));
        brush.Freeze();
        return brush;
    }

    const string TitleButtonTemplateXaml = @"
<ControlTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation"" xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"" TargetType=""Button"">
  <Border x:Name=""bd"" Background=""Transparent"" CornerRadius=""6"">
    <ContentPresenter HorizontalAlignment=""Left"" VerticalAlignment=""Center"" Margin=""{TemplateBinding Padding}""/>
  </Border>
  <ControlTemplate.Triggers>
    <Trigger Property=""IsMouseOver"" Value=""True"">
      <Setter TargetName=""bd"" Property=""Background"" Value=""#1AFFFFFF""/>
    </Trigger>
    <Trigger Property=""IsPressed"" Value=""True"">
      <Setter TargetName=""bd"" Property=""Background"" Value=""#2EFFFFFF""/>
    </Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>";

    const string PickerButtonTemplateXaml = @"
<ControlTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation"" xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"" TargetType=""Button"">
  <Border x:Name=""bd""
          Background=""{TemplateBinding Background}""
          BorderBrush=""{TemplateBinding BorderBrush}""
          BorderThickness=""{TemplateBinding BorderThickness}""
          CornerRadius=""18"">
    <Grid>
      <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center"" Margin=""{TemplateBinding Padding}""/>
      <Border x:Name=""veil"" Background=""#2CFFFFFF"" Opacity=""0"" CornerRadius=""17"" IsHitTestVisible=""False""/>
    </Grid>
  </Border>
  <ControlTemplate.Triggers>
    <Trigger Property=""IsMouseOver"" Value=""True"">
      <Trigger.EnterActions>
        <BeginStoryboard>
          <Storyboard>
            <DoubleAnimation Storyboard.TargetName=""veil"" Storyboard.TargetProperty=""Opacity"" To=""1"" Duration=""0:0:0.12""/>
          </Storyboard>
        </BeginStoryboard>
      </Trigger.EnterActions>
      <Trigger.ExitActions>
        <BeginStoryboard>
          <Storyboard>
            <DoubleAnimation Storyboard.TargetName=""veil"" Storyboard.TargetProperty=""Opacity"" To=""0"" Duration=""0:0:0.16""/>
          </Storyboard>
        </BeginStoryboard>
      </Trigger.ExitActions>
    </Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>";

    const string PillButtonTemplateXaml = @"
<ControlTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation"" xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"" TargetType=""Button"">
  <Border x:Name=""bd""
          Background=""{TemplateBinding Background}""
          BorderBrush=""{TemplateBinding BorderBrush}""
          BorderThickness=""{TemplateBinding BorderThickness}""
          CornerRadius=""11"" Opacity=""0.88"">
    <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center"" Margin=""{TemplateBinding Padding}""/>
  </Border>
  <ControlTemplate.Triggers>
    <Trigger Property=""IsMouseOver"" Value=""True"">
      <Setter TargetName=""bd"" Property=""Opacity"" Value=""1""/>
    </Trigger>
    <Trigger Property=""IsPressed"" Value=""True"">
      <Setter TargetName=""bd"" Property=""Opacity"" Value=""0.74""/>
    </Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>";
}
