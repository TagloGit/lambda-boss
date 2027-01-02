using LambdaBoss.FormulaBar.Editor;

namespace LambdaBoss.FormulaBar.OnSheet;

/// <summary>The part of a range one pane shows, in screen pixels, and which of its edges are the range's own.</summary>
internal readonly record struct RangePiece(PixelRect Rect, bool Left, bool Top, bool Right, bool Bottom);

/// <summary>A pane of the window: the cells in view, and the pixels it may draw on.</summary>
internal readonly record struct PaneView(CellBox Visible, PixelRect Area);

/// <summary>Where a range's outline goes in each pane, cut off where the pane ends. Pure.</summary>
internal static class OutlineGeometry
{
    /// <param name="box">The range.</param>
    /// <param name="panes">The window's panes.</param>
    /// <param name="place">The pixels of a block of cells in the pane with this index (from 0).</param>
    public static IReadOnlyList<RangePiece> Pieces(CellBox box, IReadOnlyList<PaneView> panes, Func<int, CellBox, PixelRect> place)
    {
        var pieces = new List<RangePiece>();
        for (var i = 0; i < panes.Count; i++)
        {
            var (v, area) = panes[i];
            var seen = new CellBox(Math.Max(box.Top, v.Top), Math.Max(box.Left, v.Left), Math.Min(box.Bottom, v.Bottom), Math.Min(box.Right, v.Right));
            if (seen.Top > seen.Bottom || seen.Left > seen.Right)
                continue;
            var r = place(i, seen);
            var left = Math.Max(r.Left, area.Left);
            var top = Math.Max(r.Top, area.Top);
            var right = Math.Min(r.Right, area.Right);
            var bottom = Math.Min(r.Bottom, area.Bottom);
            if (right <= left || bottom <= top)
                continue;
            pieces.Add(new RangePiece(new PixelRect(left, top, right - left, bottom - top),
                seen.Left == box.Left, seen.Top == box.Top,
                seen.Right == box.Right && r.Right <= area.Right, seen.Bottom == box.Bottom && r.Bottom <= area.Bottom));
        }

        return pieces;
    }

    /// <summary>
    ///     Each pane's pixels: from its first cell to the next pane, or to the end of the cells' area.
    /// </summary>
    public static IReadOnlyList<PaneView> Panes(IReadOnlyList<(CellBox Visible, int Left, int Top)> panes, int right, int bottom) =>
        panes.Select(p =>
        {
            var r = panes.Where(o => o.Left > p.Left).Select(o => o.Left).DefaultIfEmpty(right).Min();
            var b = panes.Where(o => o.Top > p.Top).Select(o => o.Top).DefaultIfEmpty(bottom).Min();
            return new PaneView(p.Visible, new PixelRect(p.Left, p.Top, Math.Max(0, r - p.Left), Math.Max(0, b - p.Top)));
        }).ToList();
}
