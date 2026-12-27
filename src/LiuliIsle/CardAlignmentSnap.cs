using System.Windows;

namespace LiuliIsle;

/// <summary>一条智能对齐参考线（Vertical=true 为竖线，IsCenter=true 用虚线）。</summary>
internal readonly record struct CardSnapGuide(bool Vertical, double Position, double Start, double End, bool IsCenter);

/// <summary>纯几何计算：拖动边缘/中心吸附、缩放活动边吸附，以及参考线范围。</summary>
internal static class CardAlignmentSnap
{
    public const double Threshold = 6.0;
    const double MatchTolerance = 0.7;
    const double ScreenMargin = 8.0;

    sealed class RefLine
    {
        public double Pos;
        public bool Center;
        public Rect? Owner;
    }

    public static (double Dx, double Dy) DragOffset(Rect moving, IReadOnlyList<Rect> targets, double screenW, double screenH)
    {
        var xl = BuildLines(targets, true, screenW, screenH, useScreenMargin: true);
        var yl = BuildLines(targets, false, screenW, screenH, useScreenMargin: true);
        double dx = BestOffset(new[] { moving.X, moving.X + moving.Width / 2, moving.Right }, xl);
        double dy = BestOffset(new[] { moving.Y, moving.Y + moving.Height / 2, moving.Bottom }, yl);
        return (dx, dy);
    }

    public static List<CardSnapGuide> DragGuides(Rect actual, IReadOnlyList<Rect> targets, double screenW, double screenH)
    {
        var result = new List<CardSnapGuide>();
        var xl = BuildLines(targets, true, screenW, screenH, useScreenMargin: true);
        var yl = BuildLines(targets, false, screenW, screenH, useScreenMargin: true);

        foreach (double x in new[] { actual.X, actual.X + actual.Width / 2, actual.Right })
            MergeVertical(result, xl, x, actual, screenH);

        foreach (double y in new[] { actual.Y, actual.Y + actual.Height / 2, actual.Bottom })
            MergeHorizontal(result, yl, y, actual, screenW);

        return result;
    }

    public static (Rect Rect, List<CardSnapGuide> Guides) SnapResize(int edges, Rect raw,
        double minW, double minH, IReadOnlyList<Rect> targets, double screenW, double screenH)
    {
        // 缩放贴到屏幕物理边缘；拖动时贴屏幕内侧 8px 安全边距。
        var xl = BuildLines(targets, true, screenW, screenH, useScreenMargin: false);
        var yl = BuildLines(targets, false, screenW, screenH, useScreenMargin: false);

        double bestDx = 0, bestDxAbs = Threshold + 1;
        foreach (var line in xl)
        {
            if ((edges & 1) != 0)
            {
                double d = line.Pos - raw.X;
                if (Math.Abs(d) <= Threshold && Math.Abs(d) < bestDxAbs - 0.001
                    && raw.X + d >= 0 && raw.Width - d >= minW)
                {
                    bestDx = d;
                    bestDxAbs = Math.Abs(d);
                }
            }
            if ((edges & 2) != 0)
            {
                double d = line.Pos - raw.Right;
                if (Math.Abs(d) <= Threshold && Math.Abs(d) < bestDxAbs - 0.001
                    && raw.Right + d <= screenW && raw.Width + d >= minW)
                {
                    bestDx = d;
                    bestDxAbs = Math.Abs(d);
                }
            }
        }

        double bestDy = 0, bestDyAbs = Threshold + 1;
        foreach (var line in yl)
        {
            if ((edges & 4) != 0)
            {
                double d = line.Pos - raw.Y;
                if (Math.Abs(d) <= Threshold && Math.Abs(d) < bestDyAbs - 0.001
                    && raw.Y + d >= 0 && raw.Height - d >= minH)
                {
                    bestDy = d;
                    bestDyAbs = Math.Abs(d);
                }
            }
            if ((edges & 8) != 0)
            {
                double d = line.Pos - raw.Bottom;
                if (Math.Abs(d) <= Threshold && Math.Abs(d) < bestDyAbs - 0.001
                    && raw.Bottom + d <= screenH && raw.Height + d >= minH)
                {
                    bestDy = d;
                    bestDyAbs = Math.Abs(d);
                }
            }
        }

        double x = raw.X, y = raw.Y, w = raw.Width, h = raw.Height;
        if ((edges & 1) != 0) { x += bestDx; w -= bestDx; }
        else if ((edges & 2) != 0) w += bestDx;
        if ((edges & 4) != 0) { y += bestDy; h -= bestDy; }
        else if ((edges & 8) != 0) h += bestDy;

        var snapped = new Rect(x, y, w, h);
        var guides = new List<CardSnapGuide>();
        if ((edges & 1) != 0) MergeVertical(guides, xl, x, snapped, screenH);
        if ((edges & 2) != 0) MergeVertical(guides, xl, x + w, snapped, screenH);
        if ((edges & 4) != 0) MergeHorizontal(guides, yl, y, snapped, screenW);
        if ((edges & 8) != 0) MergeHorizontal(guides, yl, y + h, snapped, screenW);
        return (snapped, guides);
    }

    static double BestOffset(IReadOnlyList<double> features, List<RefLine> lines)
    {
        double best = 0, bestAbs = Threshold + 1;
        foreach (double feature in features)
        {
            foreach (var line in lines)
            {
                double d = line.Pos - feature;
                double abs = Math.Abs(d);
                if (abs <= Threshold && abs < bestAbs - 0.001)
                {
                    best = d;
                    bestAbs = abs;
                }
            }
        }
        return best;
    }

    static List<RefLine> BuildLines(IEnumerable<Rect> targets, bool vertical,
        double screenW, double screenH, bool useScreenMargin)
    {
        var lines = new List<RefLine>();
        foreach (var r in targets)
        {
            double p0 = vertical ? r.X : r.Y;
            double len = vertical ? r.Width : r.Height;
            lines.Add(new RefLine { Pos = p0, Center = false, Owner = r });
            lines.Add(new RefLine { Pos = p0 + len / 2, Center = true, Owner = r });
            lines.Add(new RefLine { Pos = p0 + len, Center = false, Owner = r });
        }

        double span = vertical ? screenW : screenH;
        double near = useScreenMargin ? ScreenMargin : 0;
        lines.Add(new RefLine { Pos = near, Center = false });
        lines.Add(new RefLine { Pos = span / 2, Center = true });
        lines.Add(new RefLine { Pos = span - near, Center = false });
        return lines;
    }

    static void MergeVertical(List<CardSnapGuide> guides, List<RefLine> lines, double x,
        Rect card, double screenH)
    {
        var matches = lines.Where(l => Math.Abs(l.Pos - x) <= MatchTolerance).ToList();
        if (matches.Count == 0) return;

        double start = card.Y, end = card.Bottom;
        bool allCenter = true;
        foreach (var m in matches)
        {
            allCenter &= m.Center;
            if (m.Owner is Rect owner)
            {
                start = Math.Min(start, owner.Y);
                end = Math.Max(end, owner.Bottom);
            }
        }
        start = Math.Max(0, start - 12);
        end = Math.Min(screenH, end + 12);
        MergeInto(guides, new CardSnapGuide(true, x, start, end, allCenter));
    }

    static void MergeHorizontal(List<CardSnapGuide> guides, List<RefLine> lines, double y,
        Rect card, double screenW)
    {
        var matches = lines.Where(l => Math.Abs(l.Pos - y) <= MatchTolerance).ToList();
        if (matches.Count == 0) return;

        double start = card.X, end = card.Right;
        bool allCenter = true;
        foreach (var m in matches)
        {
            allCenter &= m.Center;
            if (m.Owner is Rect owner)
            {
                start = Math.Min(start, owner.X);
                end = Math.Max(end, owner.Right);
            }
        }
        start = Math.Max(0, start - 12);
        end = Math.Min(screenW, end + 12);
        MergeInto(guides, new CardSnapGuide(false, y, start, end, allCenter));
    }

    static void MergeInto(List<CardSnapGuide> guides, CardSnapGuide incoming)
    {
        for (int i = 0; i < guides.Count; i++)
        {
            var old = guides[i];
            if (old.Vertical != incoming.Vertical || Math.Abs(old.Position - incoming.Position) > 0.5) continue;
            guides[i] = old with
            {
                Start = Math.Min(old.Start, incoming.Start),
                End = Math.Max(old.End, incoming.End),
                IsCenter = old.IsCenter && incoming.IsCenter,
            };
            return;
        }
        guides.Add(incoming);
    }
}
