using LambdaBoss.Common;

namespace LambdaBoss.UI;

/// <summary>Where the example check's panel goes: on screen, and clear of the cells it talks about.</summary>
internal static class ToastPlace
{
    private const int Gap = 12;

    /// <param name="written">The filled cells, as far as they are on screen.</param>
    /// <param name="source">The cell whose value was typed, when there is one.</param>
    public static (int Left, int Top) Choose(int width, int height, NativeMethods.Rect written, NativeMethods.Rect? source,
        NativeMethods.Rect excel, NativeMethods.Rect work)
    {
        var beside = source is { } s && s.Top <= written.Bottom && s.Bottom >= written.Top;
        int left = beside ? Math.Min(written.Left, source!.Value.Left) : written.Left,
            top = beside ? Math.Min(written.Top, source!.Value.Top) : written.Top,
            right = beside ? Math.Max(written.Right, source!.Value.Right) : written.Right;

        // A fill low on the screen, or one that starts above it, still has room beside it.
        top = Math.Max(work.Top, Math.Min(top, work.Bottom - height));
        int lowest = Math.Min(excel.Bottom, work.Bottom) - height - 60;
        var places = new[]
        {
            (Left: right + Gap, Top: top), (left - width - Gap, top),
            // No room on either side: low down, away from the row it names, on the side that is free.
            (left, lowest), (excel.Left + Gap, lowest), (excel.Right - width - 40, lowest)
        };
        bool Inside((int Left, int Top) p) => p.Left >= Math.Max(excel.Left, work.Left) && p.Left + width <= Math.Min(excel.Right, work.Right)
                                              && p.Top >= work.Top && p.Top + height <= work.Bottom;
        bool Covers((int Left, int Top) p, NativeMethods.Rect r) =>
            p.Left < r.Right && p.Left + width > r.Left && p.Top < r.Bottom && p.Top + height > r.Top;

        foreach (var p in places)
            if (Inside(p) && !Covers(p, written) && !(source is { } at && Covers(p, at)))
                return p;
        foreach (var p in places)
            if (Inside(p) && !(source is { } at && Covers(p, at)))
                return p;
        return (Math.Max(work.Left, Math.Min(right + Gap, work.Right - width)), Math.Max(work.Top, Math.Min(top, work.Bottom - height)));
    }
}
