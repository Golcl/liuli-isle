using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace LiuliIsle;

public static class Motion
{
    public static void AnimateDelta(FrameworkElement element, Vector delta, double ms = 240)
    {
        var tf = new TranslateTransform(delta.X, delta.Y);
        element.RenderTransform = tf;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(ms);
        tf.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(0, duration) { EasingFunction = ease });
        tf.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(0, duration) { EasingFunction = ease });
    }

    public static void AnimatePosition(UIElement element, double toX, double toY, double ms,
        Action? completed = null)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(ms);
        double fromX = Canvas.GetLeft(element);
        double fromY = Canvas.GetTop(element);
        if (double.IsNaN(fromX)) fromX = toX;
        if (double.IsNaN(fromY)) fromY = toY;

        var anim = new DoubleAnimation(toX, duration) { EasingFunction = ease };
        var animY = new DoubleAnimation(toY, duration) { EasingFunction = ease };
        if (completed != null) animY.Completed += (_, _) => completed();
        element.BeginAnimation(Canvas.LeftProperty, anim);
        element.BeginAnimation(Canvas.TopProperty, animY);
    }
}

/// <summary>
/// 卡片拖拽排序：隐藏原卡片，浮动克隆跟随鼠标，实时按固定槽位换位并用 FLIP 动画移动其他卡片。
/// 卡片可以是任意 FrameworkElement（分组卡、也可以是把「新建分组」卡），只要 Attach 过就会被当成可拖拽的卡片。
/// </summary>
public class CardDragHelper
{
    readonly Panel _root;
    readonly Canvas _overlay;
    readonly WrapPanel _panel;
    readonly Func<FrameworkElement, FrameworkElement> _makeClone;
    readonly Action<IReadOnlyList<FrameworkElement>> _commitOrder;

    readonly HashSet<FrameworkElement> _cards = new();
    FrameworkElement? _card;
    UIElement? _surface;
    FrameworkElement? _clone;
    Point _start;
    Vector _grab;
    bool _tracking;
    bool _dragging;
    List<FrameworkElement> _order = new();
    List<FrameworkElement> _orderStart = new();
    List<UIElement> _extras = new();
    List<Rect> _slots = new();
    int _current;

    public bool IsDragging => _dragging;

    public CardDragHelper(Panel root, Canvas overlay, WrapPanel panel,
        Func<FrameworkElement, FrameworkElement> makeClone,
        Action<IReadOnlyList<FrameworkElement>> commitOrder)
    {
        _root = root;
        _overlay = overlay;
        _panel = panel;
        _makeClone = makeClone;
        _commitOrder = commitOrder;
    }

    /// <summary>分组卡片：拖拽把手是它的标题栏。</summary>
    public void Attach(GroupCardControl card) => Attach(card, card.DragSurface);

    /// <summary>把一张卡片挂成可拖拽：在 surface 上按住拖动即可换位置。</summary>
    public void Attach(FrameworkElement card, UIElement surface)
    {
        _cards.Add(card);
        surface.MouseLeftButtonDown += (s, e) =>
        {
            if (e.ChangedButton != MouseButton.Left || e.ClickCount != 1) return;
            if (FindAncestor<Button>(e.OriginalSource as DependencyObject) != null) return;
            if (card is GroupCardControl gcc && gcc.NameContainsRenameBox(e.OriginalSource as DependencyObject)) return;
            _card = card;
            _surface = surface;
            _start = e.GetPosition(_overlay);
            _tracking = true;
            surface.CaptureMouse();
        };
        surface.MouseMove += (s, e) =>
        {
            if (!_tracking || _card != card) return;
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                StopTracking();
                return;
            }
            var p = e.GetPosition(_overlay);
            if (!_dragging)
            {
                if ((p - _start).Length < 7) return;
                BeginDrag(p);
            }
            if (_dragging)
            {
                UpdateDrag(p);
                e.Handled = true;
            }
        };
        surface.MouseLeftButtonUp += (s, e) =>
        {
            if (_tracking) StopTracking();
            if (_dragging)
            {
                EndDrag(commit: true);
                e.Handled = true;   // 这一下是「拖完松手」，不算点击（卡片上的点击逻辑不会误触发）
            }
        };
        surface.LostMouseCapture += (s, e) =>
        {
            if (_tracking && !_dragging) _tracking = false;
        };
    }

    public void Reset()
    {
        if (_dragging) Cancel();
        _tracking = false;
        _card = null;
        _surface = null;
        _cards.Clear();
    }

    void StopTracking()
    {
        _tracking = false;
        if (_surface != null && _surface.IsMouseCaptured) _surface.ReleaseMouseCapture();
    }

    void BeginDrag(Point p)
    {
        if (_card == null) return;
        _dragging = true;
        _order = _panel.Children.OfType<FrameworkElement>().Where(c => _cards.Contains(c)).ToList();
        _orderStart = _order.ToList();
        _extras = _panel.Children.OfType<UIElement>().Where(c => !_cards.Contains(c)).ToList();
        _slots = _order
            .Select(c =>
            {
                var tl = c.TranslatePoint(new Point(0, 0), _overlay);
                return new Rect(tl, new Size(c.ActualWidth, c.ActualHeight));
            })
            .ToList();

        var rect = _slots[_order.IndexOf(_card)];
        _clone = _makeClone(_card);
        _clone.Width = _card.ActualWidth;
        _clone.Height = _card.ActualHeight;
        _clone.IsHitTestVisible = false;
        Canvas.SetLeft(_clone, rect.X);
        Canvas.SetTop(_clone, rect.Y);
        Panel.SetZIndex(_clone, 500);
        _overlay.Children.Add(_clone);

        _card.Opacity = 0;
        _grab = p - rect.TopLeft;
        _current = _order.IndexOf(_card);
        _root.Cursor = Cursors.SizeAll;
    }

    void UpdateDrag(Point p)
    {
        if (_clone == null) return;
        double x = p.X - _grab.X;
        double y = p.Y - _grab.Y;
        Canvas.SetLeft(_clone, x);
        Canvas.SetTop(_clone, y);

        var center = new Point(x + _clone.Width / 2, y + _clone.Height / 2);
        int idx = _slots.FindIndex(r => r.Contains(center));
        if (idx < 0) return;
        idx = Math.Clamp(idx, 0, _order.Count - 1);
        if (idx == _current) return;
        ReorderTo(idx);
    }

    void ReorderTo(int idx)
    {
        if (_card == null) return;
        var olds = _panel.Children.OfType<FrameworkElement>()
            .ToDictionary(c => c, c => c.TranslatePoint(new Point(0, 0), _panel));

        var list = _order.ToList();
        list.Remove(_card);
        list.Insert(idx, _card);
        _order = list;
        _current = idx;

        _panel.Children.Clear();
        foreach (var c in _order) _panel.Children.Add(c);
        foreach (var e in _extras) _panel.Children.Add(e);
        _panel.UpdateLayout();

        foreach (FrameworkElement child in _panel.Children.OfType<FrameworkElement>())
        {
            if (child == _card || !olds.TryGetValue(child, out var oldPos)) continue;
            var now = child.TranslatePoint(new Point(0, 0), _panel);
            var delta = oldPos - now;
            if (Math.Abs(delta.X) > 0.5 || Math.Abs(delta.Y) > 0.5)
                Motion.AnimateDelta(child, delta);
        }
    }

    void EndDrag(bool commit)
    {
        if (_card == null || _clone == null)
        {
            ResetVisualState();
            return;
        }
        if (!commit)
        {
            Cancel();
            return;
        }

        var target = _card.TranslatePoint(new Point(0, 0), _overlay);
        var clone = _clone;
        var card = _card;
        var order = _order.ToList();
        _dragging = false;
        _tracking = false;
        _card = null;
        _surface = null;
        _clone = null;
        _root.Cursor = null;

        Motion.AnimatePosition(clone, target.X, target.Y, 220, () =>
        {
            _overlay.Children.Remove(clone);
            card.Opacity = 1;
            card.RenderTransform = Transform.Identity;
        });

        _commitOrder(order);
    }

    public void Cancel()
    {
        if (!_dragging || _card == null || _clone == null)
        {
            ResetVisualState();
            return;
        }

        var card = _card;
        var clone = _clone;
        _dragging = false;
        _tracking = false;
        _card = null;
        _surface = null;
        _clone = null;
        _root.Cursor = null;

        // 恢复初始顺序
        var olds = _panel.Children.OfType<FrameworkElement>()
            .ToDictionary(c => c, c => c.TranslatePoint(new Point(0, 0), _panel));
        _panel.Children.Clear();
        foreach (var c in _orderStart) _panel.Children.Add(c);
        foreach (var e in _extras) _panel.Children.Add(e);
        _panel.UpdateLayout();
        foreach (FrameworkElement child in _panel.Children.OfType<FrameworkElement>())
        {
            if (!olds.TryGetValue(child, out var oldPos)) continue;
            var now = child.TranslatePoint(new Point(0, 0), _panel);
            var delta = oldPos - now;
            if (Math.Abs(delta.X) > 0.5 || Math.Abs(delta.Y) > 0.5)
                Motion.AnimateDelta(child, delta);
        }

        var target = card.TranslatePoint(new Point(0, 0), _overlay);
        Motion.AnimatePosition(clone, target.X, target.Y, 220, () =>
        {
            _overlay.Children.Remove(clone);
            card.Opacity = 1;
            card.RenderTransform = Transform.Identity;
        });
    }

    void ResetVisualState()
    {
        if (_card != null)
        {
            _card.Opacity = 1;
            _card.RenderTransform = Transform.Identity;
        }
        if (_clone != null) _overlay.Children.Remove(_clone);
        _dragging = false;
        _tracking = false;
        _card = null;
        _surface = null;
        _clone = null;
        _root.Cursor = null;
    }

    static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null && d is not T)
            d = VisualTreeHelper.GetParent(d);
        return d as T;
    }
}
