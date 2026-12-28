using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace LiuliIsle;

/// <summary>
/// 「有新的版本发布」玻璃更新弹窗：
/// 顶部图标 + 标题/新版本号、中间更新说明、底部「下载并重启更新 / 稍后再说」。
/// 也可切到单按钮的消息模式（检查更新结果 / 错误提示）。
/// </summary>
public sealed class UpdateWindow : Window
{
    static UpdateWindow? _current;

    readonly UpdateInfo? _info;
    readonly Border _notesBox;
    readonly TextBlock _notesText;
    readonly TextBlock _subtitleText;
    readonly Border _progressArea;
    readonly ProgressBar _progressBar;
    readonly TextBlock _progressText;
    readonly TextBlock _statusText;
    readonly Button _primaryBtn;
    readonly Button _secondaryBtn;
    readonly Grid _buttonsGrid;
    readonly FontFamily _font;
    Grid _shell = null!;

    static Brush B(byte a, byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        br.Freeze();
        return br;
    }

    public static void ShowFor(UpdateInfo info)
    {
        CloseCurrent();
        var w = new UpdateWindow(info);
        _current = w;
        w.Closed += (_, _) => { if (ReferenceEquals(_current, w)) _current = null; };
        w.Show();
        w.Activate();
    }

    public static void ShowMessage(string title, string detail)
    {
        CloseCurrent();
        var w = new UpdateWindow(title, detail);
        _current = w;
        w.Closed += (_, _) => { if (ReferenceEquals(_current, w)) _current = null; };
        w.Show();
        w.Activate();
    }

    static void CloseCurrent()
    {
        if (_current == null) return;
        try { _current.Close(); } catch { }
        _current = null;
    }

    UpdateWindow(UpdateInfo info)
    {
        _info = info;
        _font = FontResource();
        InitChrome("琉璃岛 · 版本更新");

        var root = BuildShell(out _, out _subtitleText);
        _subtitleText.Text = $"请更新到新版本 {info.VersionText}";

        _notesText = new TextBlock
        {
            Text = info.Notes,
            FontFamily = _font,
            FontSize = 12.5,
            LineHeight = 23,
            TextWrapping = TextWrapping.Wrap,
            Foreground = B(0xE0, 0xD8, 0xE2, 0xEE),
        };
        _notesBox = new Border
        {
            Margin = new Thickness(0, 18, 0, 0),
            CornerRadius = new CornerRadius(9),
            Background = B(0x14, 0xFF, 0xFF, 0xFF),
            BorderBrush = B(0x14, 0xFF, 0xFF, 0xFF),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 10, 14, 10),
            MinHeight = 104,
            MaxHeight = 168,
            Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _notesText },
        };
        root.Children.Add(_notesBox);

        (_progressArea, _progressBar, _progressText) = BuildProgressArea();
        root.Children.Add(_progressArea);
        _statusText = new TextBlock
        {
            FontFamily = _font, FontSize = 12, Margin = new Thickness(0, 12, 0, 0),
            Foreground = B(0xFF, 0xF5, 0xB8, 0x6A), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed,
        };
        root.Children.Add(_statusText);

        (_buttonsGrid, _primaryBtn, _secondaryBtn) = BuildButtons();
        _primaryBtn.Content = "下载并重启更新";
        _secondaryBtn.Content = "稍后再说";
        _primaryBtn.Click += async (_, _) => await DownloadAndRestartAsync();
        _secondaryBtn.Click += (_, _) => { UpdateService.SnoozeForSession(info.Tag); Close(); };
        root.Children.Add(_buttonsGrid);

        Content = _shell;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && _primaryBtn.IsEnabled) { UpdateService.SnoozeForSession(info.Tag); Close(); e.Handled = true; } };
    }

    UpdateWindow(string title, string detail)
    {
        _font = FontResource();
        InitChrome("琉璃岛 · 检查更新");

        var root = BuildShell(out var headerStack, out _subtitleText);
        ((TextBlock)headerStack.Children[0]).Text = title;
        _subtitleText.Visibility = Visibility.Collapsed;

        _notesText = new TextBlock
        {
            Text = detail,
            FontFamily = _font, FontSize = 13, LineHeight = 23, TextWrapping = TextWrapping.Wrap,
            Foreground = B(0xEA, 0xD8, 0xE2, 0xEE),
        };
        _notesBox = new Border
        {
            Margin = new Thickness(0, 18, 0, 0),
            CornerRadius = new CornerRadius(9),
            Background = B(0x12, 0xFF, 0xFF, 0xFF),
            Padding = new Thickness(14, 12, 14, 12),
            MinHeight = 64,
            Child = _notesText,
        };
        root.Children.Add(_notesBox);

        (_progressArea, _progressBar, _progressText) = BuildProgressArea();
        _progressArea.Visibility = Visibility.Collapsed;
        root.Children.Add(_progressArea);

        _statusText = new TextBlock { Visibility = Visibility.Collapsed };
        root.Children.Add(_statusText);

        (_buttonsGrid, _primaryBtn, _secondaryBtn) = BuildButtons();
        _secondaryBtn.Visibility = Visibility.Collapsed;
        Grid.SetColumnSpan(_primaryBtn, 2);
        _primaryBtn.Content = "知道了";
        _primaryBtn.Click += (_, _) => Close();
        root.Children.Add(_buttonsGrid);

        Content = _shell;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } };
    }

    static FontFamily FontResource()
        => Application.Current.TryFindResource("UiFont") as FontFamily ?? new FontFamily("Microsoft YaHei UI");

    void InitChrome(string title)
    {
        Title = title;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Width = 456;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        UseLayoutRounding = true;
        Opacity = 0;
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int ex = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
            Native.SetWindowLong(hwnd, Native.GWL_EXSTYLE, ex | Native.WS_EX_TOOLWINDOW);
        };
        Loaded += (_, _) => BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(1, TimeSpan.FromMilliseconds(180)));
    }

    StackPanel BuildShell(out StackPanel headerStack, out TextBlock subtitleText)
    {
        var panel = new Border
        {
            CornerRadius = new CornerRadius(14),
            Background = new LinearGradientBrush(Color.FromArgb(0xF6, 0x24, 0x28, 0x33), Color.FromArgb(0xF6, 0x1A, 0x1E, 0x27), 90),
            BorderBrush = B(0x2E, 0xFF, 0xFF, 0xFF),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(24, 22, 24, 22),
            Effect = new DropShadowEffect { BlurRadius = 26, ShadowDepth = 6, Direction = 270, Opacity = 0.45, Color = Colors.Black },
        };

        var topGrid = new Grid();
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var iconBox = new Border
        {
            Width = 48, Height = 48, CornerRadius = new CornerRadius(13),
            Background = new LinearGradientBrush(Color.FromArgb(0xFF, 0x3E, 0xA6, 0xFF), Color.FromArgb(0xFF, 0x0A, 0x6B, 0xFF), 45),
            Effect = new DropShadowEffect { Color = Color.FromRgb(0x0A, 0x6B, 0xFF), BlurRadius = 14, ShadowDepth = 0, Opacity = 0.45 },
            VerticalAlignment = VerticalAlignment.Center,
        };
        iconBox.Child = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M4.5 16.5c-1.5 1.26-2 5-2 5s3.74-.5 5-2c.71-.84.7-2.13-.09-2.91a2.18 2.18 0 0 0-2.91-.09z M12 15l-3-3a22 22 0 0 1 2-3.95A12.88 12.88 0 0 1 22 2c0 2.72-.78 7.5-6 11a22.35 22.35 0 0 1-4 2z M9 12H4s.55-3.03 2-4c1.62-1.08 5 0 5 0 M12 15v5s3.03-.55 4-2c1.08-1.62 0-5 0-5"),
            Stroke = Brushes.White,
            StrokeThickness = 1.6,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Width = 26, Height = 26, Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        topGrid.Children.Add(iconBox);

        headerStack = new StackPanel { Margin = new Thickness(14, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        headerStack.Children.Add(new TextBlock
        {
            Text = "有新的版本发布", FontFamily = _font, FontSize = 18.5, FontWeight = FontWeights.SemiBold,
            Foreground = B(0xFF, 0xF4, 0xF7, 0xFC),
        });
        subtitleText = new TextBlock
        {
            Text = "", FontFamily = _font, FontSize = 12.5, Margin = new Thickness(0, 4, 0, 0),
            Foreground = B(0xFF, 0xAE, 0xB9, 0xCB),
        };
        headerStack.Children.Add(subtitleText);
        Grid.SetColumn(headerStack, 1);
        topGrid.Children.Add(headerStack);

        var closeBtn = new Button
        {
            Content = new TextBlock { Text = "X", FontFamily = _font, FontSize = 13, FontWeight = FontWeights.Medium },
            Width = 28, Height = 28, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Top,
            Foreground = B(0xCC, 0xB8, 0xC2, 0xD0), Style = MakeFlatIconButtonStyle(),
        };
        closeBtn.Click += (_, _) => Close();
        Grid.SetColumn(closeBtn, 2);
        topGrid.Children.Add(closeBtn);

        var root = new StackPanel { Children = { topGrid } };
        panel.Child = root;
        _shell = new Grid { Margin = new Thickness(14), Children = { panel } };
        return root;
    }

    (Border area, ProgressBar bar, TextBlock label) BuildProgressArea()
    {
        var bar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 6, Margin = new Thickness(0, 0, 0, 8), Style = MakeProgressBarStyle() };
        var label = new TextBlock { FontFamily = _font, FontSize = 11.5, Foreground = B(0xFF, 0xA8, 0xBE, 0xE8) };
        var sp = new StackPanel { Children = { bar, label } };
        return (new Border { Margin = new Thickness(0, 14, 0, 0), Visibility = Visibility.Collapsed, Child = sp }, bar, label);
    }

    (Grid grid, Button primary, Button secondary) BuildButtons()
    {
        var g = new Grid { Margin = new Thickness(0, 20, 0, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var p = new Button { FontFamily = _font, Style = MakeButtonStyle(true), HorizontalAlignment = HorizontalAlignment.Stretch };
        var s = new Button { FontFamily = _font, Style = MakeButtonStyle(false), Margin = new Thickness(12, 0, 0, 0) };
        Grid.SetColumn(p, 0);
        Grid.SetColumn(s, 1);
        g.Children.Add(p);
        g.Children.Add(s);
        return (g, p, s);
    }

    static Style MakeFlatIconButtonStyle()
    {
        var st = new Style(typeof(Button));
        st.Setters.Add(new Setter(BackgroundProperty, Brushes.Transparent));
        var tpl = new ControlTemplate(typeof(Button));
        var bd = new FrameworkElementFactory(typeof(Border));
        bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        bd.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        tpl.VisualTree = bd;
        st.Setters.Add(new Setter(TemplateProperty, tpl));
        return st;
    }

    static Style MakeButtonStyle(bool primary)
    {
        var st = new Style(typeof(Button));
        st.Setters.Add(new Setter(BackgroundProperty, primary ? B(0xFF, 0x0A, 0x6B, 0xFF) : B(0x1F, 0xFF, 0xFF, 0xFF)));
        st.Setters.Add(new Setter(ForegroundProperty, primary ? Brushes.White : B(0xFF, 0xE4, 0xEA, 0xF5)));
        st.Setters.Add(new Setter(HeightProperty, 40.0));
        st.Setters.Add(new Setter(FontSizeProperty, 13.5));
        st.Setters.Add(new Setter(FontWeightProperty, FontWeights.Medium));
        st.Setters.Add(new Setter(CursorProperty, Cursors.Hand));

        var tpl = new ControlTemplate(typeof(Button));
        var bd = new FrameworkElementFactory(typeof(Border));
        bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        cp.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        bd.AppendChild(cp);
        tpl.VisualTree = bd;
        st.Setters.Add(new Setter(TemplateProperty, tpl));

        var hoverTrig = new Trigger { Property = IsMouseOverProperty, Value = true };
        hoverTrig.Setters.Add(new Setter(BackgroundProperty, primary ? B(0xFF, 0x2A, 0x82, 0xFF) : B(0x30, 0xFF, 0xFF, 0xFF)));
        st.Triggers.Add(hoverTrig);
        var disabledTrig = new Trigger { Property = IsEnabledProperty, Value = false };
        disabledTrig.Setters.Add(new Setter(OpacityProperty, 0.55));
        st.Triggers.Add(disabledTrig);
        return st;
    }

    static Style MakeProgressBarStyle()
    {
        var st = new Style(typeof(ProgressBar));
        st.Setters.Add(new Setter(BackgroundProperty, B(0x26, 0xFF, 0xFF, 0xFF)));
        st.Setters.Add(new Setter(ForegroundProperty, B(0xFF, 0x2A, 0xA0, 0xFF)));
        var tpl = new ControlTemplate(typeof(ProgressBar));
        var root = new FrameworkElementFactory(typeof(Border));
        root.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
        root.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        root.SetValue(Border.ClipToBoundsProperty, true);
        var inner = new FrameworkElementFactory(typeof(Border)) { Name = "PART_Indicator" };
        inner.SetValue(Border.HorizontalAlignmentProperty, HorizontalAlignment.Left);
        inner.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
        inner.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(ForegroundProperty));
        root.AppendChild(inner);
        tpl.VisualTree = root;
        st.Setters.Add(new Setter(TemplateProperty, tpl));
        return st;
    }

    async System.Threading.Tasks.Task DownloadAndRestartAsync()
    {
        if (_info == null) return;
        _primaryBtn.IsEnabled = false;
        _secondaryBtn.IsEnabled = false;
        _progressArea.Visibility = Visibility.Visible;
        _statusText.Visibility = Visibility.Collapsed;
        _progressBar.Value = 0;
        _progressText.Text = "正在下载安装包… 0%";
        _primaryBtn.Content = "下载中…";

        var progress = new Progress<DownloadProgress>(d =>
        {
            double p = d.TotalBytes > 0 ? Math.Clamp(d.DoneBytes / (double)d.TotalBytes, 0, 1) : 0;
            _progressBar.Value = p * 100;
            double doneMb = d.DoneBytes / 1048576.0;
            double totalMb = d.TotalBytes / 1048576.0;
            double speedMb = d.BytesPerSecond / 1048576.0;
            string speedText = speedMb >= 0.1 ? $"{speedMb:F2} MB/s" : $"{d.BytesPerSecond / 1024.0:F0} KB/s";
            string mb = totalMb > 0 ? $"{doneMb:F1} / {totalMb:F1} MB" : $"{doneMb:F1} MB";
            _progressText.Text = totalMb > 0
                ? $"正在下载安装包… {(int)Math.Round(p * 100)}% · {speedText} · {mb}"
                : $"正在下载安装包… {(int)Math.Round(p * 100)}%";
        });

        try
        {
            string file = await UpdateService.DownloadInstallerAsync(_info, progress, System.Threading.CancellationToken.None);
            _progressText.Text = "下载完成，正在重启琉璃岛完成更新…";
            UpdateService.StartSilentUpdate(file);
            App.ExitApp();
        }
        catch (Exception ex)
        {
            _primaryBtn.IsEnabled = true;
            _secondaryBtn.IsEnabled = true;
            _primaryBtn.Content = "重新下载并更新";
            _statusText.Text = "下载失败：" + ex.Message;
            _statusText.Visibility = Visibility.Visible;
        }
    }
}
