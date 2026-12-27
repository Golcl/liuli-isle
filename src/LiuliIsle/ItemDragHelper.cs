using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace LiuliIsle;

/// <summary>
/// 分组内图标拖拽：
///   · 单选拖动：拖到其他分组松开即移动；拖回自己分组按落点重排；拖到空白处移出分组；
///   · 多选（Ctrl / Shift 点选、鼠标框选）：按住选区里任意一项即可整体拖动（整体移到其他分组 / 整体重排 / 整体移出）；
///   · 未拖动的按下-松开视为点击（打开项目）；Ctrl / Shift 点击只改选区不打开。
/// </summary>
public sealed class ItemDragHelper
{
    readonly Canvas _overlay;
    readonly Func<IEnumerable<GroupCardControl>> _cards;
    readonly Action<GroupCardControl, LiuliItem, int, bool> _clicked;
    readonly Action<IReadOnlyList<LiuliItem>, LiuliGroup, LiuliGroup?, Point> _moved;
    readonly Action<LiuliGroup, IReadOnlyList<LiuliItem>, int> _reordered;

    GroupCardControl? _card;
    LiuliItem? _item;
    FrameworkElement? _tile;
    Point _start;
    Point _last;
    int _clicks;
    bool _mini;
    bool _suppressClick;          // Ctrl / Shift 点击：只更新选区，不当作“打开”
    bool _dragging;
    readonly List<LiuliItem> _dragItems = new();
    readonly List<(FrameworkElement El, double Dx, double Dy)> _clones = new();
    GroupCardControl? _hover;
    (int boundary, Rect cell, bool after)? _dropTarget;

    public bool IsDragging => _dragging;

    public ItemDragHelper(Canvas overlay, Func<IEnumerable<GroupCardControl>> cards,
        Action<GroupCardControl, LiuliItem, int, bool> clicked,
        Action<IReadOnlyList<LiuliItem>, LiuliGroup, LiuliGroup?, Point> moved,
        Action<LiuliGroup, IReadOnlyList<LiuliItem>, int> reordered)
    {
        _overlay = overlay;
        _cards = cards;
        _clicked = clicked;
        _moved = moved;
        _reordered = reordered;
    }

    public void OnTilePressed(GroupCardControl card, LiuliItem item, FrameworkElement tile, int clickCount, bool mini)
    {
        if (_dragging) return;
        ResetState();
        _card = card;
        _item = item;
        _tile = tile;
        _clicks = clickCount;
        _mini = mini;
        _start = Mouse.GetPosition(_overlay);

        // 同一时间只选一张卡片里的图标：别的卡片还有选区就清掉
        foreach (var c in _cards())
            if (!ReferenceEquals(c, card) && c.SelectionCount > 0) c.ClearSelection();

        var mods = Keyboard.Modifiers;
        if ((mods & ModifierKeys.Control) != 0)
        {
            card.ToggleSelection(item);              // Ctrl：加选 / 取消选中
            _suppressClick = true;
        }
        else if ((mods & ModifierKeys.Shift) != 0)
        {
            card.SelectRangeTo(item);                // Shift：从上次点击的那项连续选到这项
            _suppressClick = true;
        }
        else if (!card.IsSelected(item))
        {
            // 普通点击（不是多选）：不显示选中效果；卡片里原来有多选的话顺手清掉，拖起来也只拖这一个
            if (card.SelectionCount > 0) card.ClearSelection();
        }
        // 否则是按在已多选的某一项上：先保留选区（可能要整体拖动），松开时若没有拖动再清掉

        tile.CaptureMouse();
        tile.MouseMove += OnMove;
        tile.MouseLeftButtonUp += OnUp;
        tile.LostMouseCapture += OnLost;
    }

    void OnMove(object sender, MouseEventArgs e)
    {
        if (_tile == null) return;
        var p = e.GetPosition(_overlay);
        if (!_dragging)
        {
            var d = p - _start;
            if (Math.Abs(d.X) < 6 && Math.Abs(d.Y) < 6) return;
            BeginDrag(p);
        }
        UpdateDrag(p);
        e.Handled = true;
    }

    void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragging)
        {
            FinishDrag(commit: true);
            e.Handled = true;
            return;
        }

        var card = _card;
        var item = _item;
        int clicks = _clicks;
        bool mini = _mini;
        bool suppress = _suppressClick;
        Detach();
        ResetState();
        if (card == null || item == null || suppress) return;

        // 在多选里的某一项上点了一下（没拖动）：结束多选，清掉选中效果
        if (card.IsSelected(item) && card.SelectionCount > 1) card.ClearSelection();
        _clicked(card, item, clicks, mini);
    }

    void OnLost(object sender, MouseEventArgs e)
    {
        if (_dragging) FinishDrag(commit: false);
        else
        {
            Detach();
            ResetState();
        }
    }

    public void Cancel()
    {
        if (_dragging) FinishDrag(commit: false);
        else
        {
            Detach();
            ResetState();
        }
    }

    const double CloneSize = 66;

    void BeginDrag(Point p)
    {
        if (_item == null || _card == null) return;
        _dragging = true;
        _last = p;

        // 拖哪些：按在选区里的图标上 → 整个选区一起拖；否则只有按住的这一个
        var card = _card;
        _dragItems.Clear();
        if (card.IsSelected(_item) && card.SelectionCount > 1)
            _dragItems.AddRange(card.SelectedItemsInOrder());
        else
            _dragItems.Add(_item);

        foreach (var it in _dragItems) card.SetItemDimmed(it, true);

        // 拖拽残影：多个时错位叠放 + 数量角标
        int n = _dragItems.Count;
        int shown = Math.Min(n, 5);
        for (int i = 0; i < shown; i++)
        {
            var clone = Ui.Tile(_dragItems[i], CloneSize);
            clone.IsHitTestVisible = false;
            clone.Effect = new DropShadowEffect
            {
                BlurRadius = 18,
                ShadowDepth = 5,
                Opacity = 0.45,
                Color = Colors.Black,
            };
            Panel.SetZIndex(clone, 400 + i);
            _overlay.Children.Add(clone);
            _clones.Add((clone, i * 9, -i * 9));
        }
        if (n > 1)
        {
            var badge = new Border
            {
                CornerRadius = new CornerRadius(11),
                Background = new SolidColorBrush(Color.FromRgb(0x0A, 0x84, 0xFF)),
                BorderBrush = Brushes.White,
                BorderThickness = new Thickness(1.5),
                Height = 22,
                MinWidth = 24,
                Padding = new Thickness(5, 0, 5, 0),
                IsHitTestVisible = false,
                Child = new TextBlock
                {
                    Text = n.ToString(),
                    Foreground = Brushes.White,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            Panel.SetZIndex(badge, 420);
            _overlay.Children.Add(badge);
            _clones.Add((badge, (shown - 1) * 9 + 40, -(shown - 1) * 9 - 14));
        }

        UpdateDrag(p);
    }

    void UpdateDrag(Point p)
    {
        _last = p;
        foreach (var (el, dx, dy) in _clones)
        {
            Canvas.SetLeft(el, p.X - CloneSize / 2 + dx);
            Canvas.SetTop(el, p.Y - CloneSize / 2 + dy);
        }

        GroupCardControl? hover = null;
        Point local = default;
        foreach (var card in _cards().Where(c => !c.IsWidgetCard))
        {
            var topLeft = card.TranslatePoint(new Point(0, 0), _overlay);
            var rect = new Rect(topLeft, new Size(card.ActualWidth, card.ActualHeight));
            if (!rect.Contains(p)) continue;
            hover = card;
            local = new Point(p.X - topLeft.X, p.Y - topLeft.Y);
            break;
        }

        // 悬停在自己所在卡片上：显示块内插入位置
        var dropTarget = hover != null && hover == _card ? hover.GetDropTarget(local) : null;

        if (hover != _hover || dropTarget != _dropTarget)
        {
            _hover?.SetDropHighlight(false);
            _hover?.ShowDropCaret(null);
            _hover = hover;
            _dropTarget = dropTarget;
            if (_hover != null)
            {
                if (_hover == _card) _hover.ShowDropCaret(dropTarget);
                else _hover.SetDropHighlight(true);
            }
        }
    }

    void FinishDrag(bool commit)
    {
        var sourceCard = _card;
        var source = _card?.Group;
        var items = _dragItems.ToList();
        var hover = _hover;
        var dropTarget = _dropTarget;
        var dropPoint = _last;

        foreach (var (el, _, _) in _clones) _overlay.Children.Remove(el);
        _clones.Clear();
        _hover?.SetDropHighlight(false);
        _hover?.ShowDropCaret(null);
        if (sourceCard != null) foreach (var it in items) sourceCard.SetItemDimmed(it, false);

        Detach();
        _hover = null;
        _dropTarget = null;
        _dragging = false;
        ResetState();

        if (!commit || source == null || sourceCard == null || items.Count == 0) return;

        if (hover == sourceCard)
        {
            // 拖回原分组内部：按插入位置整体重排
            if (dropTarget is { } dt) _reordered(source, items, dt.boundary);
            return;
        }

        var target = hover?.Group;
        if (target != source) _moved(items, source, target, dropPoint);
    }

    void Detach()
    {
        if (_tile == null) return;
        _tile.MouseMove -= OnMove;
        _tile.MouseLeftButtonUp -= OnUp;
        _tile.LostMouseCapture -= OnLost;
        if (_tile.IsMouseCaptured) _tile.ReleaseMouseCapture();
    }

    void ResetState()
    {
        _card = null;
        _item = null;
        _tile = null;
        _clicks = 0;
        _mini = false;
        _suppressClick = false;
        _dragItems.Clear();
    }
}

/// <summary>分组内项目顺序的辅助操作。</summary>
public static class GroupOrder
{
    /// <summary>
    /// 把一组（选中的）项目整体挪到 boundary 边界（0..Count，表示“插到第 boundary 项之前”）。
    /// 返回是否真的改变了顺序。
    /// </summary>
    public static bool MoveItems(LiuliGroup group, IReadOnlyList<LiuliItem> items, int boundary)
    {
        if (items == null || items.Count == 0) return false;
        var idx = new List<int>();
        foreach (var it in items)
        {
            int i = group.Items.IndexOf(it);
            if (i >= 0) idx.Add(i);
        }
        if (idx.Count == 0) return false;
        idx.Sort();

        int insertAt = boundary - idx.Count(i => i < boundary);
        bool same = true;
        for (int k = 0; k < idx.Count; k++)
            if (idx[k] != insertAt + k) { same = false; break; }
        if (same) return false;

        var moving = idx.Select(i => group.Items[i]).ToList();
        for (int k = idx.Count - 1; k >= 0; k--) group.Items.RemoveAt(idx[k]);
        insertAt = Math.Clamp(insertAt, 0, group.Items.Count);
        for (int k = 0; k < moving.Count; k++) group.Items.Insert(insertAt + k, moving[k]);
        return true;
    }
}
