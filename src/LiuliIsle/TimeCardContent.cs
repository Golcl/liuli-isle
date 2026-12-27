using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace LiuliIsle;

/// <summary>
/// 时间卡片：左上日期信息 + 主时间（HH:mm）与独立秒数胶囊 + 当天进度。
/// 秒数不再作为小号后缀挂在基线上，而是成为与玻璃卡呼应的独立组件。
/// </summary>
public sealed class TimeCardContent : UserControl
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static readonly string[] Weekdays = { "星期日", "星期一", "星期二", "星期三", "星期四", "星期五", "星期六" };
    static readonly double[] PreferredSizes = { 64, 62, 60, 58, 56, 54, 52, 50, 48, 46, 44 };

    readonly LiuliGroup _group;
    readonly Grid _clockRoot = new();
    readonly RollingDigit _hourTens;
    readonly RollingDigit _hourOnes;
    readonly RollingDigit _minuteTens;
    readonly RollingDigit _minuteOnes;
    readonly RollingDigit _secondTens;
    readonly RollingDigit _secondOnes;
    readonly TextBlock _mainColon = new();
    readonly TextBlock _meridiemText = new();
    readonly Border _secondsCapsule = new();
    readonly TextBlock _dateText = new();
    readonly Grid _progressTrack = new();
    readonly Border _progressFill = new();
    readonly DispatcherTimer _timer;
    DateTime _lastSecond = DateTime.MinValue;

    public TimeCardContent(LiuliGroup group)
    {
        _group = group;
        Background = Brushes.Transparent;

        var root = _clockRoot;
        root.Margin = new Thickness(0);
        root.Background = Brushes.Transparent;
        root.VerticalAlignment = VerticalAlignment.Center;
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // 左上角辅助信息：只保留日期与星期。
        var dateRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(1, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        dateRow.Children.Add(new Border
        {
            Width = 6,
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = new LinearGradientBrush(
                Color.FromRgb(0x62, 0xC8, 0xFF), Color.FromRgb(0x0A, 0x84, 0xFF), 45),
        });

        var shadow = new DropShadowEffect
        {
            Color = Colors.Black,
            BlurRadius = 8,
            ShadowDepth = 1.5,
            Opacity = 0.48,
            Direction = 270,
        };
        _dateText.FontSize = 13.5;
        _dateText.FontWeight = FontWeights.Medium;
        _dateText.Foreground = new SolidColorBrush(Color.FromArgb(0xE8, 0xEB, 0xEB, 0xF5));
        _dateText.Effect = shadow;
        _dateText.TextTrimming = TextTrimming.CharacterEllipsis;
        dateRow.Children.Add(_dateText);
        Grid.SetRow(dateRow, 0);
        root.Children.Add(dateRow);

        var font = new FontFamily("Bahnschrift");
        var timeBrush = new SolidColorBrush(Color.FromRgb(0xFA, 0xFA, 0xFC));
        _hourTens = new RollingDigit(font, timeBrush, shadow, FontWeights.Medium);
        _hourOnes = new RollingDigit(font, timeBrush, shadow, FontWeights.Medium);
        _minuteTens = new RollingDigit(font, timeBrush, shadow, FontWeights.Medium);
        _minuteOnes = new RollingDigit(font, timeBrush, shadow, FontWeights.Medium);
        _secondTens = new RollingDigit(font, timeBrush, shadow, FontWeights.SemiBold);
        _secondOnes = new RollingDigit(font, timeBrush, shadow, FontWeights.SemiBold);

        _mainColon.Text = ":";
        _mainColon.FontFamily = font;
        _mainColon.FontWeight = FontWeights.Medium;
        _mainColon.Foreground = timeBrush;
        _mainColon.Effect = shadow;
        _mainColon.TextAlignment = TextAlignment.Center;
        _mainColon.HorizontalAlignment = HorizontalAlignment.Center;
        _mainColon.VerticalAlignment = VerticalAlignment.Center;
        _mainColon.IsHitTestVisible = false;

        var mainTime = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        mainTime.Children.Add(_hourTens);
        mainTime.Children.Add(_hourOnes);
        mainTime.Children.Add(_mainColon);
        mainTime.Children.Add(_minuteTens);
        mainTime.Children.Add(_minuteOnes);

        _meridiemText.FontSize = 13;
        _meridiemText.FontFamily = new FontFamily("Segoe UI");
        _meridiemText.FontWeight = FontWeights.SemiBold;
        _meridiemText.Foreground = new SolidColorBrush(Color.FromArgb(0xD0, 0xEB, 0xEB, 0xF5));
        _meridiemText.VerticalAlignment = VerticalAlignment.Bottom;
        _meridiemText.Effect = shadow;
        mainTime.Children.Add(_meridiemText);

        // 秒数胶囊：独立标签 + 两位秒数，和主时间拉开结构层次。
        var secondsDigits = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        secondsDigits.Children.Add(_secondTens);
        secondsDigits.Children.Add(_secondOnes);

        var secondsContent = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        secondsContent.Children.Add(new TextBlock
        {
            Text = "秒",
            FontSize = 10.5,
            FontWeight = FontWeights.Medium,
            Foreground = new SolidColorBrush(Color.FromArgb(0xB8, 0xEB, 0xEB, 0xF5)),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 1),
        });
        secondsContent.Children.Add(secondsDigits);

        _secondsCapsule.Child = secondsContent;
        _secondsCapsule.HorizontalAlignment = HorizontalAlignment.Center;
        _secondsCapsule.VerticalAlignment = VerticalAlignment.Center;
        _secondsCapsule.Margin = new Thickness(14, 0, 0, 0);
        _secondsCapsule.Padding = new Thickness(10, 4, 10, 5);
        _secondsCapsule.CornerRadius = new CornerRadius(14);
        _secondsCapsule.Background = new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
        _secondsCapsule.BorderBrush = new SolidColorBrush(Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF));
        _secondsCapsule.BorderThickness = new Thickness(1);
        _secondsCapsule.IsHitTestVisible = false;

        var clockCluster = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 9, 0, 0),
        };
        clockCluster.Children.Add(mainTime);
        clockCluster.Children.Add(_secondsCapsule);
        Grid.SetRow(clockCluster, 1);
        root.Children.Add(clockCluster);

        _progressTrack.Height = 3;
        _progressTrack.Margin = new Thickness(0, 11, 0, 0);
        _progressTrack.VerticalAlignment = VerticalAlignment.Center;
        _progressTrack.Background = new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
        _progressTrack.ClipToBounds = true;
        _progressTrack.SizeChanged += (_, _) => UpdateProgressWidth();

        _progressFill.HorizontalAlignment = HorizontalAlignment.Left;
        _progressFill.Height = 3;
        _progressFill.CornerRadius = new CornerRadius(1.5);
        _progressFill.Background = new LinearGradientBrush(
            Color.FromRgb(0x62, 0xC8, 0xFF), Color.FromRgb(0x0A, 0x84, 0xFF), 0);
        _progressTrack.Children.Add(_progressFill);
        Grid.SetRow(_progressTrack, 2);
        root.Children.Add(_progressTrack);

        Content = root;
        root.SizeChanged += (_, _) => UpdateScale(root.ActualWidth);
        // 先按默认内宽初始化一次滚轮尺寸，避免首次 Measure 时字号尚未配置导致高度被低估。
        UpdateScale(292 - 44);

        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(100),
        };
        _timer.Tick += (_, _) => Tick();

        Loaded += (_, _) =>
        {
            _group.PropertyChanged += OnGroupPropertyChanged;
            _timer.Start();
            UpdateTime(force: true);
        };
        Unloaded += (_, _) =>
        {
            _timer.Stop();
            _group.PropertyChanged -= OnGroupPropertyChanged;
        };
    }

    /// <summary>测量前同步确定数字字号，保证 DesiredSize.Height 与最终排版高度一致。</summary>
    protected override Size MeasureOverride(Size constraint)
    {
        double width = !double.IsInfinity(constraint.Width) && constraint.Width > 0
            ? constraint.Width
            : RootWidthFallback();
        UpdateScale(width);
        return base.MeasureOverride(constraint);
    }

    double RootWidthFallback() => ActualWidth > 0 ? ActualWidth : 292 - 44;

    void OnGroupPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(LiuliGroup.ClockUse24Hour) or nameof(LiuliGroup.ClockShowSeconds))
            UpdateTime(force: true);
    }

    void Tick() => UpdateTime(force: false);

    void UpdateTime(bool force)
    {
        var now = DateTime.Now;
        if (!force && now.Second == _lastSecond.Second && now.Date == _lastSecond.Date) return;
        _lastSecond = now;

        int hour = now.Hour;
        if (!_group.ClockUse24Hour)
        {
            hour %= 12;
            if (hour == 0) hour = 12;
        }

        // 自上而下滚轮：新数字从上方落入，旧数字向下滚出；进位时高位从右往左接力。
        bool animate = !force;
        _hourTens.Visibility = _group.ClockUse24Hour || hour >= 10 ? Visibility.Visible : Visibility.Collapsed;
        _hourTens.SetDigit(hour / 10, animate, 120);
        _hourOnes.SetDigit(hour % 10, animate, 80);
        _minuteTens.SetDigit(now.Minute / 10, animate, 40);
        _minuteOnes.SetDigit(now.Minute % 10, animate, 15);
        _secondTens.SetDigit(now.Second / 10, animate, 25);
        _secondOnes.SetDigit(now.Second % 10, animate, 0);
        _secondsCapsule.Visibility = _group.ClockShowSeconds ? Visibility.Visible : Visibility.Collapsed;

        _meridiemText.Text = now.ToString("tt", Inv).ToUpperInvariant();
        _meridiemText.Visibility = _group.ClockUse24Hour ? Visibility.Collapsed : Visibility.Visible;

        _dateText.Text = $"{now.Month}月{now.Day}日  {Weekdays[(int)now.DayOfWeek]}";
        _progressFill.Tag = now.TimeOfDay.TotalSeconds / 86400.0;
        UpdateProgressWidth();
        UpdateScale(_clockRoot.ActualWidth > 0 ? _clockRoot.ActualWidth : Math.Max(160, ActualWidth - 44));
    }

    void UpdateProgressWidth()
    {
        if (_progressFill.Tag is double fraction && _progressTrack.ActualWidth > 0)
            _progressFill.Width = Math.Max(3, _progressTrack.ActualWidth * fraction);
    }

    void UpdateScale(double rootWidth)
    {
        if (rootWidth <= 0) return;

        double mainSize = PreferredSizes[PreferredSizes.Length - 1];
        foreach (double candidate in PreferredSizes)
        {
            double mainWidth = 4 * candidate * 0.54 + (candidate * 0.23 - 3);
            if (!_group.ClockUse24Hour) mainWidth += 32;
            double capsuleWidth = EstimateCapsuleWidth(candidate);
            double total = mainWidth + (_group.ClockShowSeconds ? capsuleWidth + 14 : 0);
            if (total <= rootWidth - 2)
            {
                mainSize = candidate;
                break;
            }
        }

        double secondSize = Math.Round(mainSize * 0.48, 1);
        foreach (var digit in new[] { _hourTens, _hourOnes, _minuteTens, _minuteOnes })
            digit.Configure(mainSize);
        _secondTens.Configure(secondSize);
        _secondOnes.Configure(secondSize);

        _mainColon.FontSize = mainSize;
        _mainColon.Width = mainSize * 0.23;
        _mainColon.Margin = new Thickness(-1.5, 0, -1.5, 2);
        _meridiemText.Margin = new Thickness(7, 0, 0, mainSize * 0.16);
    }

    static double EstimateCapsuleWidth(double mainSize)
    {
        double secondSize = Math.Round(mainSize * 0.48, 1);
        return 2 * secondSize * 0.54 + 20;
    }

    /// <summary>单位数字滚轮：新数字自上而下落入，旧数字向下滚出。</summary>
    sealed class RollingDigit : Grid
    {
        readonly TextBlock _first;
        readonly TextBlock _second;
        readonly TranslateTransform _firstTf = new();
        readonly TranslateTransform _secondTf = new();
        TextBlock _active;
        double _travel = 60;

        public RollingDigit(FontFamily font, Brush foreground, Effect shadow, FontWeight weight)
        {
            ClipToBounds = true;
            IsHitTestVisible = false;
            HorizontalAlignment = HorizontalAlignment.Left;
            VerticalAlignment = VerticalAlignment.Bottom;
            _fontWeight = weight;
            _foreground = foreground;
            _shadow = shadow;
            _font = font;

            _first = MakeText(_firstTf);
            _second = MakeText(_secondTf);
            _second.Visibility = Visibility.Collapsed;
            _active = _first;
            Children.Add(_first);
            Children.Add(_second);
        }

        readonly FontWeight _fontWeight;
        readonly Brush _foreground;
        readonly Effect _shadow;
        readonly FontFamily _font;

        TextBlock MakeText(TranslateTransform tf)
            => new()
            {
                FontFamily = _font,
                FontWeight = _fontWeight,
                Foreground = _foreground,
                Effect = _shadow,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.None,
                RenderTransform = tf,
            };

        public void Configure(double fontSize)
        {
            Width = Math.Round(fontSize * 0.54, 1);
            Height = Math.Round(fontSize * 1.14, 1);
            _travel = Height;
            foreach (var child in Children.OfType<TextBlock>())
            {
                child.FontSize = fontSize;
                child.LineHeight = Height;
            }
        }

        public void SetDigit(int digit, bool animate, int delayMs)
        {
            string value = digit.ToString("0", CultureInfo.InvariantCulture);
            if (_active.Text == value) return;

            var old = _active;
            var next = ReferenceEquals(old, _first) ? _second : _first;
            var oldTf = ReferenceEquals(old, _first) ? _firstTf : _secondTf;
            var nextTf = ReferenceEquals(next, _first) ? _firstTf : _secondTf;
            _active = next;

            next.BeginAnimation(OpacityProperty, null);
            nextTf.BeginAnimation(TranslateTransform.YProperty, null);
            next.Text = value;

            if (!animate)
            {
                old.BeginAnimation(OpacityProperty, null);
                oldTf.BeginAnimation(TranslateTransform.YProperty, null);
                old.Opacity = 0;
                old.Visibility = Visibility.Collapsed;
                oldTf.Y = 0;
                next.Opacity = 1;
                nextTf.Y = 0;
                next.Visibility = Visibility.Visible;
                return;
            }

            old.Opacity = 1;
            oldTf.Y = 0;
            old.Visibility = Visibility.Visible;
            next.Opacity = 0;
            nextTf.Y = -_travel;
            next.Visibility = Visibility.Visible;

            var delay = TimeSpan.FromMilliseconds(delayMs);
            var rollDuration = TimeSpan.FromMilliseconds(370);
            var fadeDuration = TimeSpan.FromMilliseconds(240);

            old.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, fadeDuration)
            {
                BeginTime = delay,
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn },
            });
            oldTf.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, _travel, rollDuration)
            {
                BeginTime = delay,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
            });
            next.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, fadeDuration)
            {
                BeginTime = delay + TimeSpan.FromMilliseconds(40),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            });
            nextTf.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-_travel, 0, rollDuration)
            {
                BeginTime = delay,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });
        }
    }
}
