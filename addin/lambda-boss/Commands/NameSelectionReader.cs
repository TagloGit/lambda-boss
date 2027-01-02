using LambdaBoss.Common;

using Excel = Microsoft.Office.Interop.Excel;

namespace LambdaBoss.Commands;

/// <summary>
///     Reads a selection into a <see cref="NameSelection" /> (spec 0022). Excel's thread only.
///     Typed COM, with the dynamic-array properties (HasSpill, SpillParent, SpillingToRange) by name
///     through IDispatch, as the example check does.
/// </summary>
internal static class NameSelectionReader
{
    /// <summary>Columns looked at for data below the selection.</summary>
    private const int MaxBelowColumns = 64;

    /// <param name="forNaming">
    ///     True for Ctrl+Shift+N (Table and labels too); false for the guard, which needs only the
    ///     spill and the data below.
    /// </param>
    public static NameSelection Read(Excel.Range range, bool forNaming)
    {
        var ws = range.Worksheet;
        var areas = new List<CellRect>();
        foreach (Excel.Range a in range.Areas)
            areas.Add(new CellRect(a.Row, a.Column, a.Rows.Count, a.Columns.Count));

        var first = areas[0];
        var topLeft = Cell(ws, first.Row, first.Column);
        var bottomRight = first.IsCell ? null : Cell(ws, first.LastRow, first.LastColumn);

        var spill = SpillOf(topLeft) ?? (bottomRight is null ? null : SpillOf(bottomRight));
        var below = areas.Count == 1 && first.Rows >= 2 ? DataBelow(ws, first) : null;

        var selection = new NameSelection(ws.Name, areas.ToArray()) { Spill = spill, DataBelow = below };
        if (!forNaming)
            return selection;

        var table = TableOf(topLeft) ?? (bottomRight is null ? null : TableOf(bottomRight));
        var above = new List<object?>();
        for (var k = 1; k <= 6 && first.Row - k >= 1; k++)
        {
            object? value = Cell(ws, first.Row - k, first.Column).Value2;
            above.Add(value);
        }

        var inside = new List<object?>();
        for (var k = 0; first.Columns == 1 && first.Rows > 1 && k < Math.Min(4, first.Rows); k++)
        {
            object? value = Cell(ws, first.Row + k, first.Column).Value2;
            inside.Add(value);
        }

        object? left = null;
        if (first.Column > 1)
            left = Cell(ws, first.Row, first.Column - 1).Value2;
        return selection with { Table = table, Above = above, Inside = inside, Left = left };
    }

    private static Excel.Range Cell(Excel.Worksheet ws, int row, int column) => (Excel.Range)ws.Cells[row, column];

    private static CellRect RectOf(Excel.Range r) => new(r.Row, r.Column, r.Rows.Count, r.Columns.Count);

    /// <summary>The spill the cell is part of (its anchor's SpillingToRange), or null.</summary>
    internal static SelectionSpill? SpillOf(Excel.Range cell)
    {
        try
        {
            if (Com.Get(cell, "HasSpill") is not true)
                return null;
            if (Com.Get(cell, "SpillParent") is not Excel.Range parent)
                return null;
            if (Com.Get(parent, "SpillingToRange") is not Excel.Range spill)
                return null;
            return new SelectionSpill(RectOf(spill));
        }
        catch (Exception ex)
        {
            Logger.Info($"Names: spill read failed ({ex.GetBaseException().Message})");
            return null;
        }
    }

    private static TableInfo? TableOf(Excel.Range cell)
    {
        try
        {
            var lo = cell.ListObject;
            if (lo is null)
                return null;
            CellRect? header = lo.HeaderRowRange is Excel.Range h ? RectOf(h) : null;
            CellRect? body = lo.DataBodyRange is Excel.Range b ? RectOf(b) : null;
            CellRect? totals = lo.ShowTotals && lo.TotalsRowRange is Excel.Range t ? RectOf(t) : null;
            var cols = new List<TableColumnInfo>();
            foreach (Excel.ListColumn lc in lo.ListColumns)
                cols.Add(new TableColumnInfo(lc.Name, lc.Range.Column));
            return new TableInfo(lo.Name, header, body, totals, cols);
        }
        catch (Exception ex)
        {
            Logger.Info($"Names: Table read failed ({ex.GetBaseException().Message})");
            return null;
        }
    }

    /// <summary>
    ///     The data directly under the selection: for each of its columns with a value just below,
    ///     the last row of that unbroken run. Two block reads plus one End(xlDown) per such column.
    /// </summary>
    private static CellRect? DataBelow(Excel.Worksheet ws, CellRect r)
    {
        try
        {
            var row = r.LastRow + 1;
            if (row > CellRect.MaxRow)
                return null;
            var cols = Math.Min(r.Columns, MaxBelowColumns);
            var lastRowRead = Math.Min(row + 1, CellRect.MaxRow);
            object v = Com.Block(ws, row, r.Column, lastRowRead, r.Column + cols - 1).Value2;
            var last = 0;
            for (var c = 0; c < cols; c++)
            {
                if (IsEmpty(At(v, 0, c)))
                    continue;
                var end = row;
                if (lastRowRead > row && !IsEmpty(At(v, 1, c)))
                    end = Cell(ws, row, r.Column + c).End[Excel.XlDirection.xlDown].Row;
                last = Math.Max(last, end);
            }

            return last == 0 ? null : new CellRect(row, r.Column, last - row + 1, r.Columns);
        }
        catch (Exception ex)
        {
            Logger.Info($"Names: data-below read failed ({ex.GetBaseException().Message})");
            return null;
        }
    }

    private static object? At(object values, int row, int col)
    {
        if (values is object[,] arr)
        {
            var r = arr.GetLowerBound(0) + row;
            var c = arr.GetLowerBound(1) + col;
            return r <= arr.GetUpperBound(0) && c <= arr.GetUpperBound(1) ? arr[r, c] : null;
        }

        return row == 0 && col == 0 ? values : null;
    }

    private static bool IsEmpty(object? v) => v is null;

    /// <summary>The range's rectangle on screen in pixels, or null when Excel can't say. Excel's thread.</summary>
    internal static NativeMethods.Rect? ScreenRect(Excel.Application app, Excel.Range cell)
    {
        try
        {
            var pane = app.ActiveWindow.ActivePane;
            static double D(object o) => Convert.ToDouble(o, System.Globalization.CultureInfo.InvariantCulture);
            object left = cell.Left, top = cell.Top, width = cell.Width, height = cell.Height;
            double l = D(left), t = D(top), w = D(width), h = D(height);
            return new NativeMethods.Rect
            {
                Left = pane.PointsToScreenPixelsX((int)Math.Round(l)),
                Top = pane.PointsToScreenPixelsY((int)Math.Round(t)),
                Right = pane.PointsToScreenPixelsX((int)Math.Round(l + w)),
                Bottom = pane.PointsToScreenPixelsY((int)Math.Round(t + h))
            };
        }
        catch (Exception ex)
        {
            Logger.Info($"Names: cell position failed ({ex.GetBaseException().Message})");
            return null;
        }
    }
}
