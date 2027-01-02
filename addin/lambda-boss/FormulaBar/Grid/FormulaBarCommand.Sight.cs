using System.Runtime.InteropServices;

using ExcelDna.Integration;

using LambdaBoss.Common;
using LambdaBoss.FormulaBar;
using LambdaBoss.FormulaBar.Editor;
using LambdaBoss.FormulaBar.Evaluation;
using LambdaBoss.FormulaBar.OnSheet;

namespace LambdaBoss.Commands;

/// <summary>
///     While the editor is open, a timer on Excel's thread looks where the formula's ranges are on the
///     sheet, and again when the sheet is scrolled, zoomed or switched. Typing is on the editor's
///     thread and never waits for it.
/// </summary>
internal static partial class FormulaBarCommand
{
    private const int SightMs = 60;

    private static UIntPtr _sightTimer;
    private static PointTimerProc? _sightTimerProc; // kept alive while the timer runs
    private static SightRequest? _seenRequest;
    private static string _seenPosition = "";
    private static int _namedEdit;
    private static readonly Dictionary<string, (string Book, string Sheet, IReadOnlyList<CellBox> Boxes)?> Named = new();

    /// <summary>Window thread: an edit began; watch the sheet until it ends.</summary>
    internal static void WatchSheet() =>
        ExcelAsyncUtil.QueueAsMacro(() =>
        {
            if (_sightTimer != UIntPtr.Zero || !_started || !FormulaBarOverlay.EditingAnyThread)
                return;
            _seenRequest = null;
            _sightTimerProc = OnSightTimer;
            _sightTimer = SetPointTimer(IntPtr.Zero, UIntPtr.Zero, SightMs, _sightTimerProc);
        });

    private static void StopWatching()
    {
        if (_sightTimer != UIntPtr.Zero)
            KillPointTimer(IntPtr.Zero, _sightTimer);
        _sightTimer = UIntPtr.Zero;
        _seenRequest = null;
        Named.Clear();
    }

    private static void OnSightTimer(IntPtr hwnd, uint msg, UIntPtr id, uint time)
    {
        try
        {
            if (!_started || _app is null || !FormulaBarOverlay.EditingAnyThread)
            {
                StopWatching();
                return;
            }

            if (RangeOutlines.RequestAnyThread is { } request && FormulaBarKeyHook.IsExcelReady() && ExcelGate.Allows("the sheet's outlines"))
                Look(request);
        }
        catch (COMException)
        {
            // Ready, but recalculating: it takes no calls. The next tick looks.
        }
        catch (Exception ex)
        {
            StopWatching(); // once, not every 60 ms
            Logger.Error("FormulaBar/outlines", ex);
        }
    }

    private static void Look(SightRequest request)
    {
        object? window = null;
        object? sheet = null;
        object? book = null;
        try
        {
            window = (object?)((dynamic)_app!).ActiveWindow;
            sheet = window is null ? null : (object?)((dynamic)window).ActiveSheet;
            if (window is null || sheet is null)
                return;
            book = (object)((dynamic)sheet).Parent;
            string bookName = ((dynamic)book).Name;
            string sheetName = ((dynamic)sheet).Name;
            var main = new IntPtr((int)((dynamic)window).Hwnd);
            var area = CellsArea(main);
            using var view = new SheetView(sheet, window);
            string position;
            try
            {
                position = $"{bookName}|{sheetName}|{main}|{area}|{view.Position()}";
            }
            catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
            {
                position = ""; // a chart sheet: no cells
            }

            if (ReferenceEquals(request, _seenRequest) && position == _seenPosition)
                return;
            _seenRequest = request;
            _seenPosition = position;
            var sight = position.Length == 0 || area.IsEmpty
                ? new SheetSight(request.Edit, main, bookName, sheetName, area, new Dictionary<string, IReadOnlyList<RangePiece>?>())
                : SightOf(request, view, main, bookName, sheetName, area);
            Post(o => o.Outlines?.OnSight(sight));
        }
        finally
        {
            HiddenSheetEvaluator.Release(book);
            HiddenSheetEvaluator.Release(sheet);
            HiddenSheetEvaluator.Release(window);
        }
    }

    private static SheetSight SightOf(SightRequest request, SheetView view, IntPtr main, string book, string sheet, PixelRect area)
    {
        var comPanes = Enumerable.Range(1, view.PaneCount).Select(view.Pane).ToList();
        var starts = comPanes.Select(p =>
        {
            var v = view.Visible(p);
            var first = view.ScreenRect(p, new CellBox(v.Top, v.Left, v.Top, v.Left));
            return (v, first.Left, first.Top);
        }).ToList();
        var panes = OutlineGeometry.Panes(starts, area.Right, area.Bottom);
        IReadOnlyList<RangePiece> Pieces(CellBox box) =>
            OutlineGeometry.Pieces(box, panes, (i, b) => view.ScreenRect(comPanes[i], b));

        var ranges = new Dictionary<string, IReadOnlyList<RangePiece>?>();
        foreach (var r in request.References)
        {
            var key = RangeColours.KeyOf(r);
            if (ranges.ContainsKey(key))
                continue;
            ranges[key] = BoxesOn(r, request, view, book, sheet) is { } boxes ? boxes.SelectMany(Pieces).ToList() : null;
        }

        return new SheetSight(request.Edit, main, book, sheet, panes.Count == 0 ? area : Around(panes, area), ranges);
    }

    /// <summary>The cells' pixels, without the headers.</summary>
    private static PixelRect Around(IReadOnlyList<PaneView> panes, PixelRect area)
    {
        var left = panes.Min(p => p.Area.Left);
        var top = panes.Min(p => p.Area.Top);
        return new PixelRect(left, top, Math.Max(0, area.Right - left), Math.Max(0, area.Bottom - top));
    }

    /// <summary>The cells a reference stands for, when they are on the sheet on view; else null.</summary>
    private static IReadOnlyList<CellBox>? BoxesOn(SheetRef r, SightRequest request, SheetView view, string book, string sheet)
    {
        if (r.Kind != SheetRefKind.Named && !r.Spill)
            return RangeColours.IsOn(r, request.Source, book, sheet) ? new[] { CellNames.Box(r) } : null;
        if (r.Spill && !RangeColours.IsOn(r, request.Source, book, sheet))
            return null;

        if (_namedEdit != request.Edit)
        {
            _namedEdit = request.Edit;
            Named.Clear();
        }

        // Asked once an edit: Excel answers "no such range" with an exception, which is slow.
        var key = RangeColours.KeyOf(r);
        if (!Named.TryGetValue(key, out var found))
            Named[key] = found = FindNamed(r, request.Source, view);
        return found is { } f && string.Equals(f.Book, book, StringComparison.OrdinalIgnoreCase)
                              && string.Equals(f.Sheet, sheet, StringComparison.OrdinalIgnoreCase)
            ? f.Boxes
            : null;
    }

    private static (string Book, string Sheet, IReadOnlyList<CellBox> Boxes)? FindNamed(SheetRef r, SourceCell source, SheetView view)
    {
        if (r.Spill)
            return view.RangeOf(r.Address + "#");
        var (text, thisRow) = TableReference.WithoutRow(r.Address);
        var (row, column) = CellNames.Parse(source.Address);
        if (text.Length == 0 || text[0] == '[')
        {
            // No table named: the one the formula is in.
            object? ownSheet = null;
            try
            {
                ownSheet = (object)((dynamic)_app!).Workbooks[source.Workbook].Worksheets[source.Sheet];
                using var ownView = new SheetView(ownSheet, new object());
                var table = ownView.TableAt(new CellBox(row, column, row, column));
                if (table is null && column > 1)
                    table = ownView.TableAt(new CellBox(row, column - 1, row, column - 1)); // just right of it counts
                if (table is null)
                    return null;
                text = table.Name + text;
            }
            finally
            {
                HiddenSheetEvaluator.Release(ownSheet);
            }
        }

        if (view.RangeOf(r.Prefix + text) is not { } found)
            return null;
        if (!thisRow)
            return found;
        var inRow = found.Boxes.Where(b => row >= b.Top && row <= b.Bottom).Select(b => new CellBox(row, b.Left, row, b.Right)).ToList();
        return inRow.Count == 0 || found.Sheet != source.Sheet ? null : (found.Book, found.Sheet, inRow);
    }

    /// <summary>The grid window less its scroll bars and sheet tabs (the headers are still in it).</summary>
    private static PixelRect CellsArea(IntPtr main)
    {
        var grid = FindGrid(main);
        if (FormulaBarNative.RectOf(grid) is not { } r)
            return default;
        var right = r.Right;
        var bottom = r.Bottom;
        for (var bar = IntPtr.Zero; (bar = FormulaBarNative.FindWindowEx(grid, bar, "NUIScrollbar", null)) != IntPtr.Zero;)
        {
            if (!FormulaBarNative.IsWindowVisible(bar) || FormulaBarNative.RectOf(bar) is not { IsEmpty: false } b)
                continue;
            if (b.Height > b.Width)
            {
                right = Math.Min(right, b.Left);
                bottom = Math.Min(bottom, b.Bottom - 3); // the tabs start a little above the bar's end
            }
            else
            {
                bottom = Math.Min(bottom, b.Top);
            }
        }

        return new PixelRect(r.Left, r.Top, Math.Max(0, right - r.Left), Math.Max(0, bottom - r.Top));
    }

    private static IntPtr FindGrid(IntPtr main)
    {
        var desk = FormulaBarNative.FindWindowEx(main, IntPtr.Zero, "XLDESK", null);
        return desk == IntPtr.Zero ? IntPtr.Zero : FormulaBarNative.FindWindowEx(desk, IntPtr.Zero, FormulaBarNative.SheetGridClass, null);
    }
}
