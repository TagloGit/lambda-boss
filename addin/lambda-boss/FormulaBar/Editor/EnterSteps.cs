namespace LambdaBoss.FormulaBar.Editor;

/// <summary>A block of cells by its first and last row and column (1-based).</summary>
internal readonly record struct CellBox(int Top, int Left, int Bottom, int Right)
{
    public int Rows => Bottom - Top + 1;

    public int Columns => Right - Left + 1;
}

/// <summary>
///     Where Excel's Enter goes after the overlay writes a cell (spec 0023, Keys). Pure: hidden rows
///     and columns are asked of the caller.
/// </summary>
internal static class EnterSteps
{
    /// <summary>Hidden rows or columns stepped over at most; beyond that the selection stays.</summary>
    public const int MaxSkip = 5000;

    public const int SheetRows = 1048576;
    public const int SheetColumns = 16384;

    /// <summary>
    ///     The cell one step of (<paramref name="dr" />, <paramref name="dc" />) from the cell at
    ///     <paramref name="row" />, <paramref name="column" />, stepping from the edge of its merged
    ///     area <paramref name="merge" /> (the cell itself when not merged) and over hidden rows (a
    ///     vertical step) or hidden columns (a horizontal one). Null at the sheet's edge, or when only
    ///     hidden ones lie ahead within <see cref="MaxSkip" />: the selection stays.
    /// </summary>
    public static (int Row, int Column)? Next(int row, int column, int dr, int dc, CellBox merge,
        Func<int, bool> rowHidden, Func<int, bool> columnHidden, int maxRow = SheetRows, int maxColumn = SheetColumns)
    {
        if (dr == 0 && dc == 0)
            return null;
        var r = dr > 0 ? merge.Bottom + 1 : dr < 0 ? merge.Top - 1 : row;
        var c = dc > 0 ? merge.Right + 1 : dc < 0 ? merge.Left - 1 : column;
        for (var i = 0; i < MaxSkip; i++)
        {
            if (r < 1 || c < 1 || r > maxRow || c > maxColumn)
                return null;
            if (dr != 0 ? !rowHidden(r) : !columnHidden(c))
                return (r, c);
            r += dr;
            c += dc;
        }

        return null;
    }

    /// <summary>
    ///     Enter inside a selected block, as Excel: the next cell of the block in Enter's direction,
    ///     down the columns for a vertical step (across the rows for a horizontal one), wrapping round,
    ///     backwards for a negative step, over hidden cells. Null when no other visible cell is in it.
    /// </summary>
    public static (int Row, int Column)? NextInSelection(int row, int column, int dr, int dc, CellBox selection,
        Func<int, int, bool> hidden)
    {
        if (dr == 0 && dc == 0)
            return null;
        if (row < selection.Top || row > selection.Bottom || column < selection.Left || column > selection.Right)
            return null;
        var vertical = dr != 0;
        var forward = dr > 0 || dc > 0;
        long h = selection.Rows;
        long w = selection.Columns;
        var n = h * w;
        if (n < 2)
            return null;
        long index = vertical
            ? (column - selection.Left) * h + (row - selection.Top)
            : (row - selection.Top) * w + (column - selection.Left);
        var limit = Math.Min(n - 1, MaxSkip);
        for (var i = 0; i < limit; i++)
        {
            index = ((index + (forward ? 1 : -1)) % n + n) % n;
            var (r, c) = vertical
                ? (selection.Top + (int)(index % h), selection.Left + (int)(index / h))
                : (selection.Top + (int)(index / w), selection.Left + (int)(index % w));
            if (!hidden(r, c))
                return (r, c);
        }

        return null;
    }
}
