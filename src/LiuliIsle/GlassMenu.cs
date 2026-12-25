using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace LiuliIsle;

public sealed class GlassMenuItem
{
    public string? Label { get; init; }
    public Action? Action { get; init; }
    public bool Danger { get; init; }
    public bool Disabled { get; init; }
    public bool Separator { get; init; }
    public bool Header { get; init; }

    public static GlassMenuItem Sep() => new() { Separator = true };
    public static GlassMenuItem Head(string text) => new() { Label = text, Header = true };
}

/// <summary>窗口内玻璃菜单：毛玻璃卡片 + iOS 风格菜单项。</summary>
public sealed class GlassMenuPresenter
{
    readonly Window _window;
    readonly Grid _layer;
    readonly Func<(LiuliSettings settings, ImageSource? clear, ImageSource? blur)> _style;
    bool _open;

    public bool IsOpen => _open;

    public GlassMenuPresenter(Window window, Grid layer,
        Func<(LiuliSettings settings, ImageSource? clear, ImageSource? blur)> style)
    {
        _window = window;
        _layer = layer;
        _style = style;
    }

    public void Show(Point position, IReadOnlyList<GlassMenuItem> items)
    {
        Close();
        // 桌面卡片默认不再需要截图，这里为菜单单独补一张，避免菜单底图是开机时的旧画面
        GlassBackdrop.RequestRefresh();
        var (settings, clear, blur) = _style();

        var menu = new GlassCard { Width = 204, SnapsToDevicePixels = true };
        menu.ApplyMenu(settings, clear, blur);

        var stack = new StackPanel { Margin = new Thickness(5) };
        foreach (var item in items)
        {
            if (item.Separator)
            {
                stack.Children.Add(new Border
                {
                    Height = 1,
                    Background = (Brush)Application.Current.FindResource("Sep"),
                    Margin = new Thickness(10, 5, 10, 5),
                });
                continue;
            }

            if (item.Header)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = item.Label,
                    FontSize = 11.5,
                    Margin = new Thickness(12, 7, 10, 3),
                    Foreground = new SolidColorBrush(Color.FromArgb(0x9D, 0xEB, 0xEB, 0xF5)),
                });
                continue;
            }

            var button = new Button
            {
                Content = item.Label,
                Style = (Style)Application.Current.FindResource(
                    item.Danger ? "DangerGlassMenuItemButton" : "GlassMenuItemButton"),
                IsEnabled = !item.Disabled,
            };
            var action = item.Action;
            button.Click += (_, _) =>
            {
                Close();
                action?.Invoke();
            };
            stack.Children.Add(button);
        }
        menu.InnerContent = stack;

        var canvas = new Canvas();
        canvas.Children.Add(menu);

        var backdrop = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
        };
        backdrop.MouseLeftButtonDown += (_, e) => { Close(); e.Handled = true; };
        backdrop.MouseRightButtonDown += (_, e) => { Close(); e.Handled = true; };

        _layer.Children.Add(backdrop);
        _layer.Children.Add(canvas);

        menu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = menu.DesiredSize;
        double x = Math.Clamp(position.X, 8, Math.Max(8, _layer.ActualWidth - size.Width - 8));
        double y = Math.Clamp(position.Y, 8, Math.Max(8, _layer.ActualHeight - size.Height - 8));
        Canvas.SetLeft(menu, x);
        Canvas.SetTop(menu, y);

        var scale = new ScaleTransform(0.9, 0.9);
        menu.RenderTransformOrigin = new Point(0.5, 0.2);
        menu.RenderTransform = scale;
        menu.Opacity = 0;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        menu.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(1, TimeSpan.FromMilliseconds(140)));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(1, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(1, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });

        _open = true;
    }

    public void Close()
    {
        if (!_open)
        {
            _layer.Children.Clear();
            return;
        }
        _open = false;
        _layer.Children.Clear();
    }
}