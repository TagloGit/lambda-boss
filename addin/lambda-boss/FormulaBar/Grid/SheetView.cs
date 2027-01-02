using LambdaBoss.Common;
using LambdaBoss.FormulaBar.Editor;
using LambdaBoss.FormulaBar.Evaluation;

namespace LambdaBoss.FormulaBar.OnSheet;

/// <summary>
///     A worksheet and the window showing it, as pointing needs them. Every COM object fetched is
///     released by <see cref="Dispose" />. Excel's thread only, one use at a time.
/// </summary>
internal sealed class SheetView : ISheetView, IDisposable
{
    private readonly List<object?> _fetched = new();
    private readonly dynamic _sheet;
    private readonly dynamic _window;

    public SheetView(object sheet, object window)
    {
        _sheet = sheet;
        _window = window;
    }

    /// <summary>Remembers a COM object for release.</summary>
    public T Keep<T>(T o)
    {
        _fetched.Add(o);
        return o;
    }

    public void Dispose()
    {
        for (var i = _fetched.Count - 1; i >= 0; i--)
            HiddenSheetEvaluator.Release(_fetched[i]);
        _fetched.Clear();
    }

    private dynamic Cell(int row, int column) =>
        Keep((object)((dynamic)Keep((object)_sheet.Cells))[row, column]);

    private dynamic Block(CellBox box) => Keep((object)_sheet.Range[CellNames.Address(box, false)]);

    public bool RowHidden(int row) => (bool)((dynamic)Keep((object)((dynamic)Keep((object)_sheet.Rows))[row])).Hidden;

    public bool ColumnHidden(int column) => (bool)((dynamic)Keep((object)((dynamic)Keep((object)_sheet.Columns))[column])).Hidden;

    public CellBox MergeOf(int row, int column)
    {
        dynamic cell = Cell(row, column);
        return cell.MergeCells is true ? BoxOf((object)Keep((object)cell.MergeArea)) : new CellBox(row, column, row, column);
    }

    public bool AnyMerged(CellBox block) => Block(block).MergeCells is not false; // null: some are

    public (int Row, int Column) Edge(int row, int column, int dr, int dc)
    {
        var direction = dr > 0 ? -4121 : dr < 0 ? -4162 : dc > 0 ? -4161 : -4159;
        dynamic edge = Keep((object)Cell(row, column).End[direction]);
        return ((int)edge.Row, (int)edge.Column);
    }

    // Excel's own page: what its scroll makes of it. At the sheet's edge it scrolls less than a
    // page, so there the pane's full rows or columns count, unless it went further (hidden rows).
    public int PageRows(int direction)
    {
        var full = Math.Max(1, Visible(ScrollPane()).Rows - 1);
        var before = (int)_window.ScrollRow;
        if (direction > 0)
            _window.LargeScroll(Down: 1);
        else
            _window.LargeScroll(Up: 1);
        var after = (int)_window.ScrollRow;
        if (direction < 0 && after == before && (bool)_window.FreezePanes)
            return 0; // nothing to scroll to: with frozen panes Excel then stays where it is
        var scrolled = Math.Max(1, Math.Abs(after - before));
        return direction > 0 || after > FirstFree.Row ? scrolled : Math.Max(full, scrolled);
    }

    public int PageColumns(int direction)
    {
        var full = Math.Max(1, Visible(ScrollPane()).Columns - 1);
        var before = (int)_window.ScrollColumn;
        if (direction > 0)
            _window.LargeScroll(ToRight: 1);
        else
            _window.LargeScroll(ToLeft: 1);
        var after = (int)_window.ScrollColumn;
        if (direction < 0 && after == before && (bool)_window.FreezePanes)
            return 0;
        var scrolled = Math.Max(1, Math.Abs(after - before));
        return direction > 0 || after > FirstFree.Column ? scrolled : Math.Max(full, scrolled);
    }

    public (int Row, int Column) FirstFree
    {
        get
        {
            if (!(bool)_window.FreezePanes)
                return (1, 1);
            var v = Visible(Pane(1));
            return (v.Top + (int)_window.SplitRow, v.Left + (int)_window.SplitColumn);
        }
    }

    public (int Row, int Column) LastUsed(bool visible)
    {
        // Not SpecialCells' last cell: that leaves out columns used only in hidden rows.
        var used = BoxOf((object)Keep((object)_sheet.UsedRange));
        var (row, column) = (used.Bottom, used.Right);
        if (!visible)
            return (row, column);
        while (row > used.Top && row > used.Bottom - EnterSteps.MaxSkip && RowHidden(row))
            row--;
        while (column > used.Left && column > used.Right - EnterSteps.MaxSkip && ColumnHidden(column))
            column--;
        return (row, column);
    }

    // ------------------------------------------------------------ panes

    public int PaneCount => (int)((dynamic)Keep((object)_window.Panes)).Count;

    public object Pane(int index) => Keep((object)((dynamic)Keep((object)_window.Panes)).Item(index));

    /// <summary>The pane that scrolls: the last one with frozen panes, else the active one.</summary>
    public object ScrollPane() => (bool)_window.FreezePanes ? Pane(PaneCount) : Keep((object)_window.ActivePane);

    /// <summary>The cells a pane shows, the last row and column perhaps only in part.</summary>
    public CellBox Visible(object pane) => BoxOf((object)Keep((object)((dynamic)pane).VisibleRange));

    /// <summary>A block's rectangle in screen pixels, as a pane places it.</summary>
    public PixelRect ScreenRect(object pane, CellBox box)
    {
        dynamic p = pane;
        dynamic range = Block(box);
        double left = range.Left;
        double top = range.Top;
        double width = range.Width;
        double height = range.Height;
        int x = AcrossAt(p, left);
        int y = DownAt(p, top);
        int x2 = AcrossAt(p, left + width);
        int y2 = DownAt(p, top + height);
        return new PixelRect(x, y, x2 - x, y2 - y);
    }

    /// <summary>The zoom and the display together.</summary>
    public double PixelsPerPoint(object pane) =>
        ((int)((dynamic)pane).PointsToScreenPixelsX(300) - (int)((dynamic)pane).PointsToScreenPixelsX(0)) / 300.0;
    // Excel turns whole points into pixels only; between two of them, in proportion.
    private static int AcrossAt(dynamic pane, double points)
    {
        var whole = (int)Math.Floor(points);
        int x = pane.PointsToScreenPixelsX(whole);
        return points - whole < 0.01 ? x : x + (int)Math.Round((points - whole) * ((int)pane.PointsToScreenPixelsX(whole + 1) - x));
    }

    private static int DownAt(dynamic pane, double points)
    {
        var whole = (int)Math.Floor(points);
        int y = pane.PointsToScreenPixelsY(whole);
        return points - whole < 0.01 ? y : y + (int)Math.Round((points - whole) * ((int)pane.PointsToScreenPixelsY(whole + 1) - y));
    }

    /// <summary>Where the window is scrolled and zoomed to: different when anything on it has moved.</summary>
    public string Position()
    {
        var at = $"{_window.Zoom} {_window.FreezePanes}";
        for (var i = 1; i <= PaneCount; i++)
        {
            dynamic pane = Pane(i);
            at += $" {pane.ScrollRow},{pane.ScrollColumn}";
        }

        return at;
    }

    /// <summary>The cells a name, a table part or a spill stands for, and their sheet; null when it is no range.</summary>
    public (string Book, string Sheet, IReadOnlyList<CellBox> Boxes)? RangeOf(string reference)
    {
        try
        {
            dynamic range = Keep((object)_sheet.Range[reference]);
            dynamic sheet = Keep((object)range.Worksheet);
            dynamic book = Keep((object)sheet.Parent);
            dynamic areas = Keep((object)range.Areas);
            var boxes = new List<CellBox>();
            for (var i = 1; i <= Math.Min((int)areas.Count, 20); i++)
                boxes.Add(BoxOf((object)Keep((object)areas.Item(i))));
            return ((string)book.Name, (string)sheet.Name, boxes);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return null; // a LET name, a function, a name half typed
        }
    }

    /// <summary>The display's scaling alone; 1: 100%.</summary>
    public double DisplayScale(object pane) => PixelsPerPoint(pane) * 0.75 / ((double)_window.Zoom / 100);

    /// <summary>The cells of a selection in one piece, the only kind with a fill handle; else null.</summary>
    public CellBox? SelectedBox(object? selection)
    {
        Keep(selection);
        try
        {
            return selection is not null && ((dynamic)Keep((object)((dynamic)selection).Areas)).Count == 1 ? BoxOf(selection) : null;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            return null; // a picture or a chart
        }
    }

    /// <summary>Scrolls as little as brings the cell fully into view; frozen cells never scroll.</summary>
    public void Reveal(int row, int column, bool rows = true, bool columns = true)
    {
        var (freeRow, freeColumn) = FirstFree;
        var v = Visible(ScrollPane());
        if (rows && row >= freeRow)
        {
            var lastFull = Math.Max(v.Top, v.Bottom - 1);
            if (row < v.Top)
                _window.ScrollRow = row;
            else if (row > lastFull)
                _window.ScrollRow = Math.Min(row, v.Top + row - lastFull);
        }

        if (columns && column >= freeColumn)
        {
            var lastFull = Math.Max(v.Left, v.Right - 1);
            if (column < v.Left)
                _window.ScrollColumn = column;
            else if (column > lastFull)
                _window.ScrollColumn = Math.Min(column, v.Left + column - lastFull);
        }
    }

    public void Scroll(int rows, int columns)
    {
        if (rows != 0)
            _window.ScrollRow = Math.Max(1, (int)_window.ScrollRow + rows);
        if (columns != 0)
            _window.ScrollColumn = Math.Max(1, (int)_window.ScrollColumn + columns);
    }

    /// <summary>The cell at a screen point, when a pane really shows it there.</summary>
    public (int Row, int Column)? CellAt(int x, int y)
    {
        object? hit = Keep((object?)_window.RangeFromPoint(x, y));
        if (hit is null)
            return null;
        int row, column;
        try
        {
            row = ((dynamic)hit).Row;
            column = ((dynamic)hit).Column;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            return null; // a picture or a chart
        }

        for (var i = 1; i <= PaneCount; i++)
        {
            var v = Visible(Pane(i));
            if (row >= v.Top && row <= v.Bottom && column >= v.Left && column <= v.Right)
                return (row, column);
        }

        return null;
    }

    // ------------------------------------------------------------ names

    /// <summary>The table the block's first cell is in, or null.</summary>
    public TableShape? TableAt(CellBox box)
    {
        object? list = Keep((object?)Cell(box.Top, box.Left).ListObject);
        if (list is null)
            return null;
        dynamic table = list;
        var columns = (dynamic)Keep((object)table.ListColumns);
        int count = columns.Count;
        var names = new List<string>(count);
        for (var i = 1; i <= count; i++)
            names.Add((string)((dynamic)Keep((object)columns.Item(i))).Name);
        return new TableShape((string)table.Name, BoxOf((object)Keep((object)table.Range)),
            (bool)table.ShowHeaders, (bool)table.ShowTotals, names);
    }

    /// <summary>The block is exactly one formula's spill.</summary>
    public bool IsWholeSpill(CellBox box)
    {
        if (box.Rows == 1 && box.Columns == 1)
            return false;
        dynamic cell = Cell(box.Top, box.Left);
        return cell.HasSpill is true && (bool)cell.HasFormula
               && BoxOf((object)Keep((object)cell.SpillingToRange)) == box;
    }

    private CellBox BoxOf(object rangeObject)
    {
        dynamic range = rangeObject;
        int top = range.Row;
        int left = range.Column;
        int rows = ((dynamic)Keep((object)range.Rows)).Count;
        int columns = ((dynamic)Keep((object)range.Columns)).Count;
        return new CellBox(top, left, top + rows - 1, left + columns - 1);
    }

    /// <summary>Runs a read that may fail on an odd sheet; logs and gives null.</summary>
    public static T? Try<T>(string what, Func<T?> read) where T : class
    {
        try
        {
            return read();
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/" + what, ex);
            return null;
        }
    }
}
