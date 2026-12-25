using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace LiuliIsle;

public static class Ui
{
    public static FrameworkElement Tile(LiuliItem item, double size)
    {
        var icon = item.Icon ??= ShellDesktop.GetIconForPath(item.Path);
        if (icon == null && !item.Path.StartsWith("::", StringComparison.Ordinal))
            icon = item.Icon = IconCache.Get(item.Path, item.Kind);
        var border = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size * 0.26),
            Background = Brushes.Transparent,
            Cursor = System.Windows.Input.Cursors.Hand,
            RenderTransformOrigin = new Point(0.5, 0.5),
        };
        var scale = new ScaleTransform(1, 1);
        border.RenderTransform = scale;

        if (icon != null)
        {
            border.Child = new Image
            {
                Source = icon,
                Width = size * 0.80,
                Height = size * 0.80,
                Stretch = Stretch.Uniform,
                SnapsToDevicePixels = true,
            };
        }
        else
        {
            border.Background = new LinearGradientBrush(
                Color.FromRgb(0x62, 0xC8, 0xFF), Color.FromRgb(0x0A, 0x6B, 0xFF), 45);
            border.Child = new TextBlock
            {
                Text = string.IsNullOrEmpty(item.Name) ? "?" : item.Name[..1],
                Foreground = Brushes.White,
                FontSize = size * 0.4,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }

        ToolTipService.SetToolTip(border, item.Name);
        border.MouseEnter += (_, _) =>
        {
            animate(scale, ScaleTransform.ScaleXProperty, 1.07);
            animate(scale, ScaleTransform.ScaleYProperty, 1.07);
        };
        border.MouseLeave += (_, _) =>
        {
            animate(scale, ScaleTransform.ScaleXProperty, 1.0);
            animate(scale, ScaleTransform.ScaleYProperty, 1.0);
        };
        return border;

        static void animate(System.Windows.Media.Animation.IAnimatable target,
            DependencyProperty prop, double to)
        {
            var anim = new DoubleAnimation(to, TimeSpan.FromMilliseconds(120))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            };
            target.BeginAnimation(prop, anim);
        }
    }

    public static readonly FontFamily UiFont = new("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI, Microsoft YaHei");

    public static TextBlock Text(string text, double size, bool secondary = false, FontWeight? weight = null)
        => new()
        {
            Text = text,
            FontSize = size,
            FontFamily = UiFont,
            FontWeight = weight ?? FontWeights.Normal,
            Foreground = secondary
                ? new SolidColorBrush(Color.FromArgb(0x9D, 0xEB, 0xEB, 0xF5))
                : new SolidColorBrush(Color.FromRgb(0xF5, 0xF5, 0xF7)),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };

    public static Border Pill(Color color)
    {
        var border = new Border
        {
            Background = new SolidColorBrush(color),
            CornerRadius = new CornerRadius(4),
        };
        border.Effect = new System.Windows.Media.Effects.DropShadowEffect
        {
            BlurRadius = 6 * 2,
            ShadowDepth = 0,
            Opacity = 0,
        };
        return border;
    }
}