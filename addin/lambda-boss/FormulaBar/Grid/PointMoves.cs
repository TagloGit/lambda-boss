using LambdaBoss.FormulaBar.Editor;

namespace LambdaBoss.FormulaBar.OnSheet;

/// <summary>A key that moves over the sheet.</summary>
internal enum PointKey
{
    Left,
    Right,
    Up,
    Down,
    PageUp,
    PageDown,
    PageLeft,
    PageRight,
    Home,
    End,

    /// <summary>Ctrl+Space: the whole columns.</summary>
    WholeColumns,

    /// <summary>Shift+Space: the whole rows.</summary>
    WholeRows,
    PreviousSheet,
    NextSheet
}

/// <summary>What the moves ask of the sheet.</summary>
internal interface ISheetView
{
    bool RowHidden(int row);
    bool ColumnHidden(int column);

    /// <summary>The cell's merged area, or the cell itself.</summary>
    CellBox MergeOf(int row, int column);

    /// <summary>Some of the block's cells are merged.</summary>
    bool AnyMerged(CellBox block);

    /// <summary>Where Ctrl+arrow goes from a cell.</summary>
    (int Row, int Column) Edge(int row, int column, int dr, int dc);

    /// <summary>Scrolls a page down (1) or up (-1) and says how many rows that is.</summary>
    int PageRows(int direction);

    /// <summary>Scrolls a page right (1) or left (-1) and says how many columns that is.</summary>
    int PageColumns(int direction);

    /// <summary>The first cell that isn't frozen: where Ctrl+Home goes.</summary>
    (int Row, int Column) FirstFree { get; }

    /// <summary>The last used cell: where Ctrl+End goes.</summary>
    (int Row, int Column) LastUsed(bool visible);
}

/// <summary>
///     The block being pointed at: from the anchor (the cell plain arrows move from) to the cursor
///     (the corner Shift moves).
/// </summary>
internal sealed record PointBlock(int AnchorRow, int AnchorColumn, int CursorRow, int CursorColumn, SheetRefKind Kind = SheetRefKind.Cells)
{
    public static PointBlock At(int row, int column) => new(row, column, row, column);

    /// <summary>In merged cells, the row and column they were gone into by: the next arrow carries on along it.</summary>
    public (int Row, int Column)? CameBy { get; init; }

    public CellBox Box => Kind switch
    {
        SheetRefKind.Columns => new CellBox(1, Math.Min(AnchorColumn, CursorColumn), EnterSteps.SheetRows, Math.Max(AnchorColumn, CursorColumn)),
        SheetRefKind.Rows => new CellBox(Math.Min(AnchorRow, CursorRow), 1, Math.Max(AnchorRow, CursorRow), EnterSteps.SheetColumns),
        _ => new CellBox(Math.Min(AnchorRow, CursorRow), Math.Min(AnchorColumn, CursorColumn),
            Math.Max(AnchorRow, CursorRow), Math.Max(AnchorColumn, CursorColumn))
    };
}

/// <summary>Excel's Point mode keys on a block of cells, as measured in Excel (#543). Pure.</summary>
internal static class PointMoves
{
    public static PointBlock Apply(PointBlock at, PointKey key, bool ctrl, bool extend, ISheetView sheet)
    {
        switch (key)
        {
            case PointKey.WholeColumns:
                return at with { Kind = SheetRefKind.Columns };
            case PointKey.WholeRows:
                return at with { Kind = SheetRefKind.Rows };
        }

        // Plain moves start from the anchor, Shift moves the other corner.
        var row = extend ? at.CursorRow : at.CameBy?.Row ?? at.AnchorRow;
        var column = extend ? at.CursorColumn : at.CameBy?.Column ?? at.AnchorColumn;
        var (r, c) = key switch
        {
            PointKey.Left => Arrow(at, row, column, 0, -1, ctrl, extend, sheet),
            PointKey.Right => Arrow(at, row, column, 0, 1, ctrl, extend, sheet),
            PointKey.Up => Arrow(at, row, column, -1, 0, ctrl, extend, sheet),
            PointKey.Down => Arrow(at, row, column, 1, 0, ctrl, extend, sheet),
            PointKey.PageUp => (Landing(row - sheet.PageRows(-1), EnterSteps.SheetRows, sheet.RowHidden), column),
            PointKey.PageDown => (Landing(row + sheet.PageRows(1), EnterSteps.SheetRows, sheet.RowHidden), column),
            PointKey.PageLeft => (row, Landing(column - sheet.PageColumns(-1), EnterSteps.SheetColumns, sheet.ColumnHidden)),
            PointKey.PageRight => (row, Landing(column + sheet.PageColumns(1), EnterSteps.SheetColumns, sheet.ColumnHidden)),
            PointKey.Home => ctrl ? sheet.FirstFree : (row, sheet.FirstFree.Column),
            PointKey.End when ctrl => sheet.LastUsed(visible: !extend), // Shift takes the hidden ones in
            _ => (row, column)
        };
        if (extend)
            return at with { CursorRow = r, CursorColumn = c, CameBy = null };
        // Merged cells are their first cell: the others are empty.
        var into = sheet.MergeOf(r, c);
        return PointBlock.At(into.Top, into.Left) with { CameBy = (into.Top, into.Left) == (r, c) ? null : (r, c) };
    }

    private static (int Row, int Column) Arrow(PointBlock at, int row, int column, int dr, int dc, bool ctrl, bool extend, ISheetView sheet)
    {
        if (ctrl)
        {
            // Ctrl+Shift looks along the anchor's row or column, not the moving corner's.
            return extend
                ? dr != 0
                    ? (sheet.Edge(row, at.AnchorColumn, dr, 0).Row, column)
                    : (row, sheet.Edge(at.AnchorRow, column, 0, dc).Column)
                : sheet.Edge(row, column, dr, dc);
        }

        return EnterSteps.Next(row, column, dr, dc, sheet.MergeOf(row, column), sheet.RowHidden, sheet.ColumnHidden) ?? (row, column);
    }

    /// <summary>A page's landing row or column: inside the sheet, and not a hidden one.</summary>
    private static int Landing(int to, int last, Func<int, bool> hidden)
    {
        to = Math.Max(1, Math.Min(last, to));
        for (var i = to; i <= Math.Min(last, to + EnterSteps.MaxSkip); i++)
        {
            if (!hidden(i))
                return i;
        }

        return to;
    }

    /// <summary>
    ///     The block grown to hold every merged area it cuts, as Excel's selection grows. Looks only
    ///     along the edges, and not at very large blocks.
    /// </summary>
    public static CellBox WithMerges(CellBox box, ISheetView sheet)
    {
        const int MostCells = 2000;
        while ((long)(box.Rows + box.Columns) * 2 <= MostCells)
        {
            var grown = box;

            // Halves the strip until only merged cells are left: one question when there are none.
            void Take(CellBox strip)
            {
                if (!sheet.AnyMerged(strip))
                    return;
                if (strip.Rows == 1 && strip.Columns == 1)
                {
                    var m = sheet.MergeOf(strip.Top, strip.Left);
                    grown = new CellBox(Math.Min(grown.Top, m.Top), Math.Min(grown.Left, m.Left), Math.Max(grown.Bottom, m.Bottom), Math.Max(grown.Right, m.Right));
                }
                else if (strip.Rows > strip.Columns)
                {
                    var middle = (strip.Top + strip.Bottom) / 2;
                    Take(strip with { Bottom = middle });
                    Take(strip with { Top = middle + 1 });
                }
                else
                {
                    var middle = (strip.Left + strip.Right) / 2;
                    Take(strip with { Right = middle });
                    Take(strip with { Left = middle + 1 });
                }
            }

            if (!sheet.AnyMerged(box))
                break;
            Take(box with { Bottom = box.Top });
            Take(box with { Top = box.Bottom });
            Take(box with { Right = box.Left });
            Take(box with { Left = box.Right });

            if (grown == box)
                break;
            box = grown;
        }

        return box;
    }
}
