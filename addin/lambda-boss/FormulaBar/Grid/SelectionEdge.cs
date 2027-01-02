using LambdaBoss.FormulaBar.Editor;

namespace LambdaBoss.FormulaBar.OnSheet;

/// <summary>
///     Tells a press on the selection's fill handle or border, which fills or moves cells in Excel, from
///     one on the cell that lies under the same point. Pure.
/// </summary>
internal static class SelectionEdge
{
    private const double Border = 3;
    private const double Handle = 6;

    /// <param name="selection">In screen pixels.</param>
    /// <param name="scale">The display's alone: neither grows with the sheet's zoom.</param>
    public static bool IsOn(PixelRect selection, int x, int y, double scale)
    {
        var (right, bottom) = (selection.Right, selection.Bottom);
        if (Math.Abs(x - right) <= Handle * scale && Math.Abs(y - bottom) <= Handle * scale)
            return true;
        var near = Border * scale;
        bool Within(double by) => x >= selection.Left - by && x <= right + by && y >= selection.Top - by && y <= bottom + by;
        return Within(near) && !(x > selection.Left + near && x < right - near && y > selection.Top + near && y < bottom - near);
    }
}
