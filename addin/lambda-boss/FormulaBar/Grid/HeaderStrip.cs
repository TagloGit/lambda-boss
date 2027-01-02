namespace LambdaBoss.FormulaBar.OnSheet;

/// <summary>
///     Tells the row numbers and column letters from the outline strips beside them (grouped rows or
///     columns), which Excel gives no way to ask about. Sizes measured in Excel: the headers grow with the zoom, and
///     a strip is at least 40 pixels. Pure.
/// </summary>
internal static class HeaderStrip
{
    private const int LeastStrip = 15;

    /// <param name="before">Pixels from the window's edge to the first cell.</param>
    /// <param name="from">Pixels from the window's edge to the click.</param>
    /// <param name="lastRow">The last row number shown, or 0 for the column letters.</param>
    /// <param name="unit">Screen pixels for one pixel at 100% zoom.</param>
    public static bool IsOutline(int before, int from, int lastRow, double unit)
    {
        var header = (lastRow == 0 ? 35 : 20 + 7.5 * Math.Max(3, lastRow.ToString().Length)) * unit + 4;
        return before > header + LeastStrip && from < before - header;
    }
}
