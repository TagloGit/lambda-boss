using LambdaBoss.FormulaBar.Editor;

namespace LambdaBoss.FormulaBar.OnSheet;

/// <summary>
///     Tells a press on the selection's fill handle or border, which fills or moves cells in Excel, from
///     one on the cell that lies under the same point. Pure.
/// </summary>
internal static class SelectionEdge
{
    private const double Border = 3;

    // Seen in Excel: it still answered 3 pixels from the corner, and no longer at 6. Between, nobody has looked.
    private const double Handle = 5;
    private const double SureHandle = 3;

    /// <param name="selection">In screen pixels.</param>
    /// <param name="cell">The cell under the point: no more than a quarter of it, from its edge, counts.</param>
    /// <param name="scale">The display's alone: neither grows with the sheet's zoom.</param>
    public static bool IsOn(PixelRect selection, PixelRect cell, int x, int y, double scale)
    {
        bool IsNear(double distance, double reach, int size) => Math.Abs(distance) <= Math.Min(reach * scale, size / 4.0);
        bool NearX(int edge, double reach) => IsNear(x - edge, reach, cell.Width);
        bool NearY(int edge, double reach) => IsNear(y - edge, reach, cell.Height);

        if (NearX(selection.Right, Handle) && NearY(selection.Bottom, Handle))
            return true;
        var inX = (x >= selection.Left && x <= selection.Right) || NearX(selection.Left, Border) || NearX(selection.Right, Border);
        var inY = (y >= selection.Top && y <= selection.Bottom) || NearY(selection.Top, Border) || NearY(selection.Bottom, Border);
        return (inY && (NearX(selection.Left, Border) || NearX(selection.Right, Border)))
               || (inX && (NearY(selection.Top, Border) || NearY(selection.Bottom, Border)));
    }

    /// <summary>On the fill handle for sure, so that a double click there can be made again. Else see <see cref="IsOn" />.</summary>
    public static bool IsOnHandle(PixelRect selection, PixelRect cell, int x, int y, double scale) =>
        Math.Abs(x - selection.Right) <= Math.Min(SureHandle * scale, cell.Width / 4.0)
        && Math.Abs(y - selection.Bottom) <= Math.Min(SureHandle * scale, cell.Height / 4.0);

    /// <summary>
    ///     What a pane shows of a block, and one cell more where it goes on, so its edge isn't taken to be
    ///     there; null: nothing. Excel isn't asked where the millionth row would be.
    /// </summary>
    public static CellBox? Shown(CellBox pane, CellBox block)
    {
        if (block.Bottom < pane.Top || block.Top > pane.Bottom || block.Right < pane.Left || block.Left > pane.Right)
            return null;
        return new CellBox(Math.Max(block.Top, pane.Top - 1), Math.Max(block.Left, pane.Left - 1),
            Math.Min(block.Bottom, pane.Bottom + 1), Math.Min(block.Right, pane.Right + 1));
    }
}
