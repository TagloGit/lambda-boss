using LambdaBoss.Common;

namespace LambdaBoss.UI.Theming;

/// <summary>Where a window goes so that the cells it is about stay in view.</summary>
internal static class ClearPlace
{
    /// <summary>
    ///     The place nearest to where the window would go that covers none of the cells, or only keeps
    ///     clear of the active one when there is no such place; where it would go when there is neither.
    /// </summary>
    /// <param name="sheet">The grid: a window above the cells stays off the ribbon and the formula bar.</param>
    /// <param name="work">The screen without the taskbar.</param>
    public static (int Left, int Top) Choose(int width, int height, (int Left, int Top) start, NativeMethods.Rect? active,
        IReadOnlyList<NativeMethods.Rect> cells, NativeMethods.Rect sheet, NativeMethods.Rect work, int gap)
    {
        // A block that fills much of the sheet can't be kept clear of, and nor can what is scrolled away.
        var seen = cells.Select(c => Visible(c, sheet)).Where(c => c is { Width: > 0, Height: > 0 })
            .Where(c => (double)c.Width * c.Height < 0.4 * sheet.Width * sheet.Height).ToList();
        var own = active is { } a && Visible(a, sheet) is { Width: > 0, Height: > 0 } shown ? new[] { shown } : Array.Empty<NativeMethods.Rect>();
        return Clear(seen.Concat(own).ToList()) ?? Clear(own) ?? start;

        (int, int)? Clear(IReadOnlyList<NativeMethods.Rect> keep)
        {
            if (keep.Count == 0 || !keep.Any(c => Covers(start, c)))
                return keep.Count == 0 ? null : start;
            var lefts = new[] { start.Left }.Concat(keep.SelectMany(c => new[] { c.Right + gap, c.Left - gap - width }));
            var tops = new[] { start.Top }.Concat(keep.SelectMany(c => new[] { c.Bottom + gap, c.Top - gap - height })).ToList();
            var best = lefts.SelectMany(l => tops.Select(t => (Left: l, Top: t)))
                .Where(p => Inside(p) && !keep.Any(c => Covers(p, c)))
                .OrderBy(p => Math.Abs(p.Left - start.Left) + Math.Abs(p.Top - start.Top)).Take(1).ToList();
            return best.Count == 0 ? null : best[0];
        }

        bool Inside((int Left, int Top) p) =>
            p.Left >= Math.Max(sheet.Left, work.Left) && p.Left + width <= Math.Min(sheet.Right + gap * 2, work.Right)
            && p.Top >= Math.Max(sheet.Top, work.Top) && p.Top + height <= work.Bottom;

        bool Covers((int Left, int Top) p, NativeMethods.Rect r) =>
            p.Left < r.Right && p.Left + width > r.Left && p.Top < r.Bottom && p.Top + height > r.Top;
    }

    private static NativeMethods.Rect Visible(NativeMethods.Rect r, NativeMethods.Rect sheet) => new()
    {
        Left = Math.Max(r.Left, sheet.Left), Top = Math.Max(r.Top, sheet.Top),
        Right = Math.Min(r.Right, sheet.Right), Bottom = Math.Min(r.Bottom, sheet.Bottom)
    };

    /// <summary>
    ///     A gather's cells as a few blocks: the single cells of one row as one, from the first to the
    ///     last, as asking Excel where each of them is would be slow.
    /// </summary>
    public static IReadOnlyList<(int Row, int Column, int LastRow, int LastColumn)> Blocks(IEnumerable<FormulaRef> sources, string sheet)
    {
        var here = sources.Where(s => !s.Start.IsExternal && string.Equals(s.Start.Sheet, sheet, StringComparison.OrdinalIgnoreCase)).ToList();
        var singles = here.Where(s => !s.IsRange).GroupBy(s => s.Start.Row)
            .Select(g => (g.Key, g.Min(s => s.Start.Column), g.Key, g.Max(s => s.Start.Column)));
        var ranges = here.Where(s => s.IsRange).Select(s => (s.Start.Row, s.Start.Column, s.End!.Row, s.End.Column));
        return singles.Concat(ranges).Distinct().Take(12).ToList();
    }
}
