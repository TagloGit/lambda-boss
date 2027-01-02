namespace LambdaBoss.FormulaBar.Editor;

/// <summary>A screen rectangle in physical pixels (what Win32 gives and takes).</summary>
internal readonly record struct PixelRect(int Left, int Top, int Width, int Height)
{
    public int Right => Left + Width;
    public int Bottom => Top + Height;
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

/// <summary>
///     Where the docked overlay goes (spec 0023, P1): over the formula bar's <c>EXCEL&lt;</c> window,
///     as wide as it, at least as tall, and taller while editing a long formula (it grows downward,
///     over the sheet). Win32 rects are physical pixels and WPF lays out in DIPs: the scale is the
///     window's DPI over 96. Pure.
/// </summary>
internal static class OverlayGeometry
{
    /// <summary>Lines the overlay grows to while editing before it scrolls.</summary>
    public const int MaxEditLines = 15;

    /// <summary>DIPs to physical pixels, rounded up so content is never clipped.</summary>
    public static int ToPixels(double dips, double scale) => (int)Math.Ceiling(dips * scale - 0.001);

    /// <summary>Physical pixels to DIPs.</summary>
    public static double ToDips(int pixels, double scale) => scale <= 0 ? pixels : pixels / scale;

    /// <summary>
    ///     The rows <paramref name="lines" /> lines take, from the height the editor gives them: fewer when
    ///     some are folded away and, only when it wraps, more.
    /// </summary>
    public static int Rows(int lines, double height, double lineHeight, bool wrap)
    {
        if (!(height > 0) || !(lineHeight > 0))
            return lines;
        var rows = Math.Max(1, (int)Math.Ceiling(height / lineHeight - 0.01));
        return wrap ? rows : Math.Min(lines, rows);
    }

    /// <summary>
    ///     The editor's height in DIPs for <paramref name="lineCount"/> lines, capped at
    ///     <see cref="MaxEditLines"/>, plus the space the window adds around the text and the panels
    ///     under it (<paramref name="extraDips"/>).
    /// </summary>
    public static double ContentHeight(int lineCount, double lineHeight, double extraDips) =>
        Math.Max(1, Math.Min(lineCount, MaxEditLines)) * lineHeight + extraDips;

    /// <summary>
    ///     Where editing at the cell starts: the cell, widened to <paramref name="wantedWidth" />
    ///     and moved left if it would pass <paramref name="screenRight" />.
    /// </summary>
    public static PixelRect AtCell(PixelRect cell, int wantedWidth, int screenLeft, int screenRight)
    {
        var width = Math.Min(Math.Max(cell.Width, wantedWidth), Math.Max(1, screenRight - screenLeft));
        var left = Math.Max(screenLeft, Math.Min(cell.Left, screenRight - width));
        return new PixelRect(left, cell.Top, width, cell.Height);
    }

    /// <summary>Where the options window opens: under the bar, at its right end, inside <paramref name="area" />.</summary>
    public static PixelRect UnderBar(PixelRect bar, int width, int height, int gap, PixelRect area)
    {
        height = Math.Min(height, area.Height);
        var left = Math.Max(area.Left, Math.Min(bar.Right, area.Right) - width);
        var top = Math.Max(area.Top, Math.Min(bar.Bottom + gap, area.Bottom - height));
        return new PixelRect(left, top, width, height);
    }

    /// <summary>
    ///     The tops of the argument tip and the list under it: below the caret's line, or both above it when the
    ///     screen ends first. What would cover the message under the text goes below that. Null: no room without
    ///     covering it. A height of 0 is one that isn't shown.
    /// </summary>
    public static (int Tip, int List)? ByLine(int lineTop, int lineBottom, int tip, int list, int gap, PixelRect? message, PixelRect area)
    {
        int Clear(int top, int height) =>
            height > 0 && message is { } m && top < m.Bottom && top + height > m.Top ? m.Bottom + gap : top;

        var tipTop = Clear(lineBottom + gap, tip);
        var listTop = Clear(tip > 0 ? tipTop + tip + gap : lineBottom + gap, list);
        var end = list > 0 ? listTop + list : tipTop + tip;
        var above = lineTop - gap - (tip > 0 ? tip + gap : 0) - list;
        if (end > area.Bottom && above >= area.Top)
            return (lineTop - gap - tip, above);
        return end > area.Bottom && message is not null ? null : (tipTop, listTop);
    }

    /// <summary>
    ///     The docked overlay's rect: the bar's left, top and width, and the taller of the bar and
    ///     <paramref name="contentDips"/> (when growing), kept above <paramref name="screenBottom"/>.
    /// </summary>
    public static PixelRect Docked(PixelRect bar, double contentDips, double scale, bool grow, int screenBottom)
    {
        var height = bar.Height;
        if (grow)
        {
            height = Math.Max(height, ToPixels(contentDips, scale));
            if (screenBottom > bar.Top)
                height = Math.Min(height, Math.Max(bar.Height, screenBottom - bar.Top));
        }

        return new PixelRect(bar.Left, bar.Top, bar.Width, height);
    }

    /// <summary>
    ///     Where a box of this size goes by <paramref name="line" />: under it, or above it when there
    ///     is no room below and more above; moved left to stay inside <paramref name="area" />.
    /// </summary>
    public static PixelRect Near(PixelRect line, int width, int height, PixelRect area, int gap)
    {
        var left = Math.Max(area.Left, Math.Min(line.Left, area.Right - width));
        var below = line.Bottom + gap;
        var above = line.Top - gap - height;
        var top = below + height <= area.Bottom || line.Top - area.Top < area.Bottom - line.Bottom ? below : Math.Max(area.Top, above);
        return new PixelRect(left, top, width, height);
    }

    /// <summary>
    ///     A window moved to lie wholly on <paramref name="screen" />: over its edge, it would take the
    ///     scaling of the next screen once more of it is there.
    /// </summary>
    public static PixelRect Inside(PixelRect window, PixelRect screen) => window with
    {
        Left = Math.Max(screen.Left, Math.Min(window.Left, screen.Right - window.Width)),
        Top = Math.Max(screen.Top, Math.Min(window.Top, screen.Bottom - window.Height))
    };

    /// <summary>
    ///     Where a window of up to this size waits out of sight, yet nearer to <paramref name="screen" />
    ///     than to any other screen: Windows gives a window the scaling of the nearest one. Just below
    ///     the screen, or on another side when a screen is there; null when all four are taken.
    /// </summary>
    public static (int X, int Y)? Waiting(PixelRect screen, IEnumerable<PixelRect> screens, int width, int height)
    {
        // In the middle of the side: at its end, a taller screen beside this one would be as near.
        width = Math.Min(width, screen.Width / 2);
        height = Math.Min(height, screen.Height / 2);
        var x = screen.Left + (screen.Width - width) / 2;
        var y = screen.Top + (screen.Height - height) / 2;
        var sides = new[]
        {
            new PixelRect(x, screen.Bottom + 1, width, height),
            new PixelRect(x, screen.Top - 1 - height, width, height),
            new PixelRect(screen.Left - 1 - width, y, width, height),
            new PixelRect(screen.Right + 1, y, width, height)
        };
        foreach (var side in sides)
            if (!screens.Any(s => s.Left < side.Right && side.Left < s.Right && s.Top < side.Bottom && side.Top < s.Bottom))
                return (side.Left, side.Top);
        return null;
    }
}
