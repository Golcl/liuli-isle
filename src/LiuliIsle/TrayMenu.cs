using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace LiuliIsle;

public sealed class TrayMenuItem
{
    public string? Glyph { get; init; }
    public string? Label { get; init; }
    public string? Badge { get; init; }
    public string? SubLabel { get; init; }
    public Action? Action { get; init; }
    public bool Separator { get; init; }
    public static TrayMenuItem Sep() => new() { Separator = true };
}

/// <summary>
/// 托盘右键菜单：深色圆角卡片 + 左侧图标列 + 分组分隔线（观感参考 Windows 11 深色菜单）。
/// 是一个无边框透明小窗：失焦 / Esc / 再点托盘图标即收起。
/// </summary>
public sealed class TrayMenu : Window
{
    const double ShadowPad = 10;

    static TrayMenu? _open;
    static long _dismissedAt;

    readonly ScaleTransform _scale = new(0.94, 0.94);
    readonly Border _panel;
    bool _closing;          // 已开始收尾：Close 会触发 Deactivated → Dismiss，要挡住重入，否则 WPF 抛「窗口关闭期间无法调用 Close」

    static SolidColorBrush Brush(byte a, byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        br.Freeze();
        return br;
    }

    static readonly Brush TextBrush = Brush(0xF2, 0xF5, 0xF5, 0xF7);
    static readonly Brush IconBrush = Brush(0xE6, 0xF5, 0xF5, 0xF7);
    static readonly Brush HoverBrush = Brush(0x24, 0xFF, 0xFF, 0xFF);
    static readonly Brush PressBrush = Brush(0x3D, 0xFF, 0xFF, 0xFF);

    /// <summary>托盘右键入口：没开就开，开着就收；刚因失焦收起时忽略这次点击（点托盘图标本身就是先失焦）。</summary>
    public static void Toggle(IReadOnlyList<TrayMenuItem> items)
    {
        if (_open != null) { _open.CloseOnce(); return; }
        if (Environment.TickCount64 - _dismissedAt < 300) return;
        new TrayMenu(items).ShowAtCursor();
    }

    TrayMenu(IReadOnlyList<TrayMenuItem> items)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        UseLayoutRounding = true;
        Opacity = 0;

        var uiFont = Application.Current.TryFindResource("UiFont") as FontFamily ?? new FontFamily("Segoe UI");
        var glyphFont = Application.Current.TryFindResource("Fluent") as FontFamily ?? new FontFamily("Segoe MDL2 Assets");

        var stack = new StackPanel { MinWidth = 148 };
        foreach (var item in items)
            stack.Children.Add(item.Separator ? BuildSeparator() : BuildItem(item, uiFont, glyphFont));

        _panel = new Border
        {
            Background = Brush(0xF5, 0x2A, 0x2A, 0x2E),
            BorderBrush = Brush(0x1F, 0xFF, 0xFF, 0xFF),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(3),
            Child = stack,
            Effect = new DropShadowEffect
            {
                BlurRadius = 16, ShadowDepth = 3, Direction = 270, Opacity = 0.40, Color = Colors.Black,
            },
            RenderTransform = _scale,
            RenderTransformOrigin = new Point(0.5, 1),
        };
        Content = new Grid { Margin = new Thickness(ShadowPad), Children = { _panel } };

        Deactivated += (_, _) => Dismiss();
        PreviewMouseDown += (_, e) =>
        {
            // 点在面板外面 → 收起（正常运行由鼠标钩子兜底；这里是窗口范围内兜底）
            if (!IsInsidePanel(e)) { e.Handled = true; Dismiss(); }
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Dismiss(); e.Handled = true; }
        };
    }

    bool IsInsidePanel(MouseButtonEventArgs e)
    {
        if (_panel.ActualWidth <= 0) return false;
        var p = e.GetPosition(_panel);
        return p.X >= 0 && p.Y >= 0 && p.X <= _panel.ActualWidth && p.Y <= _panel.ActualHeight;
    }

    FrameworkElement BuildItem(TrayMenuItem item, FontFamily uiFont, FontFamily glyphFont)
    {
        var rightStack = new StackPanel { Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var labelRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        labelRow.Children.Add(new TextBlock
        {
            Text = item.Label, FontFamily = uiFont, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Foreground = TextBrush,
        });
        if (!string.IsNullOrEmpty(item.Badge))
        {
            labelRow.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 0.5, 5, 0.5), Margin = new Thickness(8, 0, 0, 0),
                Background = Brush(0x33, 0xF5, 0x9E, 0x3C), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = item.Badge, FontFamily = uiFont, FontSize = 10, Foreground = Brush(0xFF, 0xF8, 0xA8, 0x5A) },
            });
        }
        rightStack.Children.Add(labelRow);
        if (!string.IsNullOrEmpty(item.SubLabel))
        {
            rightStack.Children.Add(new TextBlock
            {
                Text = item.SubLabel, FontFamily = uiFont, FontSize = 11,
                Margin = new Thickness(0, 2, 0, 0), Foreground = Brush(0xA0, 0xB4, 0xC0, 0xD0),
            });
        }

        var grid = new Grid { VerticalAlignment = VerticalAlignment.Center };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var glyphTb = new TextBlock
        {
            Text = item.Glyph, FontFamily = glyphFont, FontSize = 12.5, Width = 16,
            TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = IconBrush,
        };
        grid.Children.Add(glyphTb);
        Grid.SetColumn(rightStack, 1);
        grid.Children.Add(rightStack);

        var row = new Border
        {
            Height = item.SubLabel != null ? 42 : 26,
            CornerRadius = new CornerRadius(5),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            Padding = new Thickness(9, 0, 14, 0),
            Child = grid,
        };
        row.MouseEnter += (_, _) => row.Background = HoverBrush;
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        row.MouseLeftButtonDown += (_, _) => row.Background = PressBrush;
        row.MouseLeftButtonUp += (_, _) =>
        {
            var action = item.Action;
            CloseOnce();
            action?.Invoke();
        };
        return row;
    }

    static FrameworkElement BuildSeparator() => new Border
    {
        Height = 1,
        Margin = new Thickness(7, 3, 7, 3),
        Background = Brush(0x14, 0xFF, 0xFF, 0xFF),
    };

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        int ex = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
        Native.SetWindowLong(hwnd, Native.GWL_EXSTYLE, ex | Native.WS_EX_TOOLWINDOW);   // 不进 Alt+Tab
    }

    void ShowAtCursor()
    {
        _open = this;
        Show();               // 此时 Opacity=0：先显示量出实际尺寸，再挪到光标旁并淡入
        UpdateLayout();
        PlaceAtCursor();
        // 托盘点击时窗口不一定抢得到前台（系统有前台锁），Deactivated 不可靠；
        // 改挂全局鼠标钩子：点到菜单面板外的任何地方就收起（像系统菜单一样）。
        HookMouse();

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
        _scale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(0.94, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
        _scale.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(0.94, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
    }

    void PlaceAtCursor()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        double dpi = Native.GetDpiForWindow(hwnd) / 96.0;
        if (dpi <= 0) dpi = 1;

        var cursor = System.Windows.Forms.Cursor.Position;                        // 物理像素
        var wa = System.Windows.Forms.Screen.FromPoint(cursor).WorkingArea;

        int wpx = (int)Math.Ceiling(ActualWidth * dpi);
        int hpx = (int)Math.Ceiling(ActualHeight * dpi);
        int pad = (int)Math.Round(ShadowPad * dpi);

        // 面板（不含阴影留白）右下角贴光标：底边落在光标上方、右缘和光标对齐
        int x = cursor.X - wpx + pad;
        int y = cursor.Y - hpx + pad;
        x = Math.Clamp(x, wa.Left - pad, Math.Max(wa.Left - pad, wa.Right - wpx + pad));
        y = Math.Clamp(y, wa.Top - pad, Math.Max(wa.Top - pad, wa.Bottom - hpx + pad));

        Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0,
            Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    // ---------------- 全局鼠标钩子：点菜单外面就收起 ----------------

    const int WH_MOUSE_LL = 14;
    const int WM_LBUTTONDOWN = 0x0201, WM_RBUTTONDOWN = 0x0204, WM_MBUTTONDOWN = 0x0207, WM_XBUTTONDOWN = 0x020B;

    delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct MSLLHOOKSTRUCT { public int X, Y; public uint MouseData, Flags, Time; public IntPtr ExtraInfo; }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    IntPtr _mouseHook;
    LowLevelMouseProc? _mouseProc;

    void HookMouse()
    {
        if (_mouseHook != IntPtr.Zero) return;
        _mouseProc = MouseHookProc;
        _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, IntPtr.Zero, 0);
    }

    void UnhookMouse()
    {
        if (_mouseHook != IntPtr.Zero) { UnhookWindowsHookEx(_mouseHook); _mouseHook = IntPtr.Zero; }
        _mouseProc = null;
    }

    IntPtr MouseHookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = wParam.ToInt32();
            if (msg == WM_LBUTTONDOWN || msg == WM_RBUTTONDOWN || msg == WM_MBUTTONDOWN || msg == WM_XBUTTONDOWN)
            {
                var info = System.Runtime.InteropServices.Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                if (!HitPanel(info.X, info.Y))
                {
                    // 钩子回调里不能直接关窗，投递回 UI 线程
                    _ = Dispatcher.BeginInvoke(new Action(Dismiss));
                }
            }
        }
        return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    /// <summary>屏幕坐标（物理像素）是否落在菜单面板内（窗口去掉阴影留白后的那圈）。</summary>
    bool HitPanel(int x, int y)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return false;
        if (!GetWindowRect(hwnd, out var r)) return false;
        double dpi = Native.GetDpiForWindow(hwnd) / 96.0;
        if (dpi <= 0) dpi = 1;
        int pad = (int)Math.Round(ShadowPad * dpi);
        return x >= r.Left + pad && x <= r.Right - pad && y >= r.Top + pad && y <= r.Bottom - pad;
    }

    void CloseOnce()
    {
        if (_closing) return;
        _closing = true;
        Close();
    }

    void Dismiss()
    {
        if (_closing) return;
        _dismissedAt = Environment.TickCount64;
        CloseOnce();
    }

    protected override void OnClosed(EventArgs e)
    {
        UnhookMouse();
        if (_open == this) _open = null;
        base.OnClosed(e);
    }
}
