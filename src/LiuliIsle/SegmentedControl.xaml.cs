using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace LiuliIsle;

public partial class SegmentedControl : UserControl
{
    readonly List<Button> _buttons = new();
    public event Action<int>? SelectionChanged;
    public int SelectedIndex { get; private set; }

    bool _compact;

    public SegmentedControl()
    {
        InitializeComponent();
        Loaded += (_, _) => UpdatePill(false);
        SizeChanged += (_, _) => UpdatePill(false);
    }

    public void Init(string[] items, int selected, bool compact = false, Action<int>? onChanged = null)
    {
        _compact = compact;
        if (onChanged != null) SelectionChanged += onChanged;
        Host.Height = compact ? 28 : 32;
        Host.CornerRadius = new CornerRadius(compact ? 8 : 11);
        Pill.CornerRadius = new CornerRadius(compact ? 7 : 9);

        ButtonsPanel.Children.Clear();
        ButtonsPanel.ColumnDefinitions.Clear();
        _buttons.Clear();

        for (int i = 0; i < items.Length; i++)
        {
            ButtonsPanel.ColumnDefinitions.Add(new ColumnDefinition());
            var button = new Button
            {
                Content = items[i],
                Style = (Style)Application.Current.FindResource("SegButton"),
                FontSize = compact ? 12 : 13,
                Padding = new Thickness(compact ? 10 : 14, 0, compact ? 10 : 14, 0),
            };
            var index = i;
            button.Click += (_, _) => Select(index, true);
            Grid.SetColumn(button, i);
            ButtonsPanel.Children.Add(button);
            _buttons.Add(button);
        }

        SelectedIndex = Math.Clamp(selected, 0, Math.Max(0, items.Length - 1));
        RefreshStyles();
        Dispatcher.BeginInvoke(() => UpdatePill(false));
    }

    public void Select(int index, bool fire)
    {
        if (index < 0 || index >= _buttons.Count) return;
        SelectedIndex = index;
        RefreshStyles();
        UpdatePill(true);
        if (fire) SelectionChanged?.Invoke(index);
    }

    void RefreshStyles()
    {
        for (int i = 0; i < _buttons.Count; i++)
            _buttons[i].FontWeight = i == SelectedIndex ? FontWeights.SemiBold : FontWeights.Normal;
    }

    void UpdatePill(bool animate)
    {
        if (_buttons.Count == 0 || SelectedIndex >= _buttons.Count) return;
        var button = _buttons[SelectedIndex];
        if (button.ActualWidth <= 0) return;

        Point pos;
        try { pos = button.TranslatePoint(new Point(0, 0), Host); }
        catch { return; }

        double targetX = pos.X;
        double targetW = button.ActualWidth;

        if (!animate)
        {
            Pill.Width = targetW;
            PillTf.X = targetX;
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(220);
        Pill.BeginAnimation(WidthProperty,
            new DoubleAnimation(targetW, duration) { EasingFunction = ease });
        PillTf.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(targetX, duration) { EasingFunction = ease });
    }
}