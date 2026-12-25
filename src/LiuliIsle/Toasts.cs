using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace LiuliIsle;

public static class Toasts
{
    static readonly Dictionary<Panel, (Border toast, System.Windows.Threading.DispatcherTimer timer)> Active = new();

    public static void Show(Panel layer, string message, string? actionLabel = null, Action? action = null)
    {
        if (Active.TryGetValue(layer, out var old))
        {
            old.timer.Stop();
            layer.Children.Remove(old.toast);
            Active.Remove(layer);
        }

        var text = Ui.Text(message, 13.5);
        text.TextTrimming = TextTrimming.None;
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(text);

        Button? actionBtn = null;
        if (action != null && actionLabel != null)
        {
            actionBtn = new Button
            {
                Content = actionLabel,
                Style = (Style)Application.Current.FindResource("PlainButton"),
                Foreground = new SolidColorBrush(Color.FromRgb(0x0A, 0x84, 0xFF)),
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(14, 0, 0, 0),
                Padding = new Thickness(0),
            };
            panel.Children.Add(actionBtn);
        }

        var toast = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x1C, 0x1C, 0x1E)),
            CornerRadius = new CornerRadius(22),
            Padding = new Thickness(16, 10, 16, 10),
            Child = panel,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 96),
            RenderTransform = new TranslateTransform(0, 70),
            Opacity = 0,
            IsHitTestVisible = true,
        };
        toast.Effect = new System.Windows.Media.Effects.DropShadowEffect
        {
            BlurRadius = 30,
            ShadowDepth = 8,
            Opacity = 0.35,
            Color = Colors.Black,
        };
        layer.Children.Add(toast);

        var tf = (TranslateTransform)toast.RenderTransform;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        toast.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(1, TimeSpan.FromMilliseconds(180)));
        tf.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });

        var timer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(action == null ? 3200 : 6000),
        };
        void Hide()
        {
            timer.Stop();
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(200));
            fade.Completed += (_, _) =>
            {
                layer.Children.Remove(toast);
                if (Active.TryGetValue(layer, out var cur) && cur.toast == toast)
                    Active.Remove(layer);
            };
            toast.BeginAnimation(UIElement.OpacityProperty, fade);
        }
        timer.Tick += (_, _) => Hide();
        timer.Start();

        if (actionBtn != null)
            actionBtn.Click += (_, _) =>
            {
                Hide();
                action?.Invoke();
            };

        Active[layer] = (toast, timer);
    }
}