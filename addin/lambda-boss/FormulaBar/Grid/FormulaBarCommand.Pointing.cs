using System.Runtime.InteropServices;
using System.Windows.Threading;

using ExcelDna.Integration;

using LambdaBoss.Common;
using LambdaBoss.FormulaBar;
using LambdaBoss.FormulaBar.Editor;
using LambdaBoss.FormulaBar.Evaluation;
using LambdaBoss.FormulaBar.OnSheet;
using LambdaBoss.FormulaBar.Undo;

namespace LambdaBoss.Commands;

/// <summary>
///     Pointing at cells while the editor is open, by key and by mouse, as Excel's own Point mode does
///     it (spec 0023). Everything here runs on Excel's thread; the text is the editor's
///     (<see cref="GridPointing" />).
/// </summary>
internal static partial class FormulaBarCommand
{
    private const int XlSheetVisible = -1;
    private const int XlGenerateTableRefStruct = 1;

    /// <summary>What is being pointed at now: blocks on one sheet, the last of them moving.</summary>
    private sealed record Pointed(string Book, string Sheet, IReadOnlyList<CellBox> Fixed, PointBlock Block);

    private static Pointed? _point;
    private static int _pointEdit;

    /// <summary>The sheet was switched in this edit: Excel names the sheet from then on, also the edited cell's own.</summary>
    private static bool _sheetSwitched;

    private static bool _dragging;
    private static bool _dragEnding;
    private static bool _dragRows;
    private static bool _dragColumns;
    private static IntPtr _dragGrid;
    private static UIntPtr _dragTimer;
    private static PointTimerProc? _dragTimerProc; // kept alive while the timer runs
    private static (int Row, int Column)? _dragCell;

    /// <summary>What to do after the commit an arrow or a click on the sheet asked for.</summary>
    private static volatile PointedMove? _afterPointedCommit;

    /// <param name="Make">Gets the written cell.</param>
    /// <param name="Window">Excel's window it leads to, which then has the keyboard; zero: the one the edit began in.</param>
    private sealed record PointedMove(Action<object> Make, IntPtr Window);

    private static string? _lastPointed;
    private static bool _isComingBack;

    /// <summary>Forgets the last edit's pointing when a new edit has begun.</summary>
    private static void FreshPointing()
    {
        if (_pointEdit == GridPointing.EditNumberAnyThread)
            return;
        _pointEdit = GridPointing.EditNumberAnyThread;
        _point = null;
        _sheetSwitched = false;
    }

    /// <summary>Window thread: sends a pointing key to Excel; the answer comes back to the editor.</summary>
    internal static void SendPointKey(PointRequest request) =>
        ExcelAsyncUtil.QueueAsMacro(() =>
        {
            string? reference = null;
            try
            {
                if (!request.Cancelled && ExcelGate.Allows("a pointing key") && FormulaBarOverlay.EditSourceAnyThread is { } source)
                {
                    FreshPointing();
                    if (request.Key is PointKey.NextSheet or PointKey.PreviousSheet)
                        StepSheet(request.Key == PointKey.NextSheet ? 1 : -1);
                    else
                        reference = PointByKey(request, source);
                }
            }
            catch (Exception ex)
            {
                Logger.Error("FormulaBar/point key", ex);
            }
            finally
            {
                request.Finish(reference);
                Post(o => o.Pointing?.OnAnswered(request));
            }
        });

    private static string? PointByKey(PointRequest request, SourceCell source)
    {
        dynamic app = _app!;
        object? window = null;
        object? sheet = null;
        object? book = null;
        try
        {
            window = (object?)app.ActiveWindow;
            sheet = (object?)app.ActiveSheet;
            if (window is null || sheet is null)
                return null;
            book = (object)((dynamic)sheet).Parent;
            string bookName = ((dynamic)book).Name;
            string sheetName = ((dynamic)sheet).Name;
            using var view = new SheetView(sheet, window);

            var at = request.Live && _point is { } p && p.Book == bookName && p.Sheet == sheetName ? p.Block : null;
            if (at is null)
            {
                // From the edited cell; on another sheet, from the first cell in view, as Excel does.
                if (bookName == source.Workbook && sheetName == source.Sheet)
                {
                    var (row, column) = CellNames.Parse(source.Address);
                    at = PointBlock.At(row, column);
                }
                else
                {
                    var seen = view.Visible(view.ScrollPane());
                    at = PointBlock.At(seen.Top, seen.Left);
                }
            }

            var block = PointMoves.Apply(at, request.Key, request.Ctrl, request.Extend, view);
            _point = new Pointed(bookName, sheetName, Array.Empty<CellBox>(), block);
            view.Reveal(block.CursorRow, block.CursorColumn, block.Kind != SheetRefKind.Columns, block.Kind != SheetRefKind.Rows);
            return ReferenceTo(_point, view, source);
        }
        finally
        {
            HiddenSheetEvaluator.Release(book);
            HiddenSheetEvaluator.Release(sheet);
            HiddenSheetEvaluator.Release(window);
        }
    }

    /// <summary>The reference as Excel writes it: a table's columns, a whole spill, another sheet or workbook.</summary>
    private static string ReferenceTo(Pointed point, SheetView view, SourceCell source)
    {
        var sameBook = string.Equals(point.Book, source.Workbook, StringComparison.OrdinalIgnoreCase);
        var sameSheet = sameBook && string.Equals(point.Sheet, source.Sheet, StringComparison.OrdinalIgnoreCase);
        var prefix = !sameBook ? PointingText.Qualifier(point.Book, point.Sheet)
            : !sameSheet || _sheetSwitched ? PointingText.Qualifier(null, point.Sheet)
            : "";
        string Plain(CellBox b) => prefix + CellNames.Address(b, !sameBook);

        var block = point.Block;
        var single = block.Kind == SheetRefKind.Cells && block.AnchorRow == block.CursorRow && block.AnchorColumn == block.CursorColumn;
        var box = block.Kind == SheetRefKind.Cells && !single ? PointMoves.WithMerges(block.Box, view) : block.Box;
        if (point.Fixed.Count > 0)
            return string.Join(",", point.Fixed.Append(box).Select(Plain));

        if (block.Kind == SheetRefKind.Cells)
        {
            if (sameBook && (int)((dynamic)_app!).GenerateTableRefs == XlGenerateTableRefStruct
                && SheetView.Try("table", () => view.TableAt(box)) is { } table)
            {
                var (row, column) = sameSheet ? CellNames.Parse(source.Address) : (0, 0);
                if (TableReference.For(box, table, row, column) is { } structured)
                    return structured;
            }

            if (!single && view.IsWholeSpill(box))
                return Plain(new CellBox(box.Top, box.Left, box.Top, box.Left)) + "#";
        }

        return Plain(box);
    }

    // ------------------------------------------------------------ sheets

    /// <summary>Ctrl+PgUp, Ctrl+PgDn: the next visible sheet of the workbook, if there is one.</summary>
    private static void StepSheet(int step)
    {
        dynamic app = _app!;
        object? sheets = null;
        object? current = null;
        try
        {
            sheets = (object)((dynamic)app.ActiveWorkbook).Sheets;
            current = (object)app.ActiveSheet;
            int count = ((dynamic)sheets).Count;
            for (var i = (int)((dynamic)current).Index + step; i >= 1 && i <= count; i += step)
            {
                object sheet = ((dynamic)sheets).Item(i);
                try
                {
                    if ((int)((dynamic)sheet).Visible != XlSheetVisible)
                        continue;
                    ShowSheet(sheet);
                    return;
                }
                finally
                {
                    HiddenSheetEvaluator.Release(sheet);
                }
            }
        }
        finally
        {
            HiddenSheetEvaluator.Release(current);
            HiddenSheetEvaluator.Release(sheets);
        }
    }

    private static void ShowSheet(object sheet)
    {
        var own = _ownSelection;
        _ownSelection = true;
        try
        {
            ((dynamic)sheet).Activate();
            _sheetSwitched = true;
            _point = null;
        }
        finally
        {
            _ownSelection = own;
        }
    }

    /// <summary>
    ///     A sheet tab clicked mid-edit. The click never reaches Excel, which would take the keyboard
    ///     and eat the first one: the sheet is shown from here. As Excel does, the formula gets the
    ///     sheet's name where a reference can go, and is entered where none can.
    /// </summary>
    private static void OnTabClicked(string name, IntPtr grid)
    {
        if (FormulaBarOverlay.EditSourceAnyThread is not { } source)
            return;
        void Show(bool pointing)
        {
            if (pointing)
                FreshPointing();
            if (ShowTab(name, grid) is not { } bookName || !pointing)
                return;
            var prefix = PointingText.Qualifier(bookName == source.Workbook ? null : bookName, name);
            Post(o => o.InsertPointedReference(prefix));
        }

        var open = GridPointing.LiveAnyThread || GridPointing.SpotAnyThread == PointSpot.Open;
        if (!open && GridPointing.SpotAnyThread == PointSpot.Finished)
        {
            CommitThen(_ => Show(pointing: false), FormulaBarNative.TopLevelOf(grid));
            return;
        }

        // At once, not as a queued macro: the next press may already be on its way to this sheet.
        Show(pointing: open);
        Post(o => o.FinishPointing());
    }

    /// <summary>Shows a sheet of the workbook whose grid this is. Its workbook's name, or null when it couldn't.</summary>
    private static string? ShowTab(string name, IntPtr grid)
    {
        if (!ExcelGate.Allows("a sheet tab"))
            return null;
        object? window = null;
        object? sheet = null;
        object? book = null;
        try
        {
            window = WindowOf(grid);
            if (window is null)
                return null;
            book = (object)((dynamic)window).Parent;
            sheet = (object)((dynamic)book).Sheets[name];
            ((dynamic)window).Activate();
            ShowSheet(sheet);
            return (string)((dynamic)book).Name;
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/show sheet", ex);
            return null;
        }
        finally
        {
            HiddenSheetEvaluator.Release(sheet);
            HiddenSheetEvaluator.Release(book);
            HiddenSheetEvaluator.Release(window);
        }
    }

    // ------------------------------------------------------------ entering the formula by moving on

    /// <summary>
    ///     Excel enters a finished formula when an arrow or a click moves on. Asks the editor to
    ///     commit; <paramref name="then" /> gets the written cell, in the commit's own macro.
    /// </summary>
    /// <param name="window">See <see cref="PointedMove" />.</param>
    private static void CommitThen(Action<object> then, IntPtr window)
    {
        _afterPointedCommit = new PointedMove(then, window);
        Post(o => o.Pointing?.CommitAndMove());
    }

    /// <summary>Window thread: an arrow with nothing to point for. The formula is entered and the selection moves.</summary>
    internal static void SetMoveAfterCommit(PointKey key, bool ctrl, bool extend) =>
        _afterPointedCommit = new PointedMove(cell =>
        {
            if (key is PointKey.NextSheet or PointKey.PreviousSheet)
            {
                StepSheet(key == PointKey.NextSheet ? 1 : -1);
                return;
            }

            dynamic app = _app!;
            object? window = null;
            object? sheet = null;
            try
            {
                window = (object)app.ActiveWindow;
                sheet = (object)((dynamic)cell).Worksheet;
                using var view = new SheetView(sheet, window);
                var block = PointMoves.Apply(PointBlock.At((int)((dynamic)cell).Row, (int)((dynamic)cell).Column), key, ctrl, extend, view);
                dynamic target = view.Keep((object)((dynamic)sheet).Range[CellNames.Address(block.Box, false)]);
                if (!CanSelect((dynamic)sheet, target))
                    return;
                target.Select();
                if (extend)
                    ((dynamic)cell).Activate();
            }
            finally
            {
                HiddenSheetEvaluator.Release(sheet);
                HiddenSheetEvaluator.Release(window);
            }
        }, IntPtr.Zero);

    /// <summary>The formula is in: make the move that asked for it, and give the sheet it leads to the keyboard.</summary>
    private static void MoveAfterPointedCommit(SourceCell source)
    {
        var then = _afterPointedCommit;
        _afterPointedCommit = null;
        Microsoft.Office.Interop.Excel.Range? cell = null;
        var own = _ownSelection;
        _ownSelection = true;
        try
        {
            cell = Resolve(source);
            if (cell is null || then is null)
                return;
            var window = then.Window;
            if (window == IntPtr.Zero)
            {
                // An arrow moves on from the cell. The user has gone to another window since: nothing to move there.
                window = OwnWindow(cell, out var isActive);
                if (!isActive || window != _editWindow || OtherWorkbookInFront(cell) is not null)
                    return;
            }

            // Not Excel's own window: that can be another one already, and would get what was typed since.
            then.Make(cell);
            ExcelEditCommit.FocusGrid(window);
            KeyGate.LeadTo(window);
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/move after commit", ex);
        }
        finally
        {
            _ownSelection = own;
            HiddenSheetEvaluator.Release(cell);
        }
    }

    // ------------------------------------------------------------ the mouse (inside the hook)

    /// <summary>
    ///     A press, move or release of the left button over Excel while the editor is open. True when
    ///     it was ours: the hook then keeps it from Excel.
    /// </summary>
    private static bool OnPointer(PointerPhase phase, int x, int y, IntPtr grid)
    {
        try
        {
            // The click that brings the user back from another program only does that. During a commit it's
            // for the sheet, after the formula is in.
            if (phase == PointerPhase.Down)
            {
                EndDrag();
                _keptDown = null;
                var origin = FormulaBarOverlay.EditingAnyThread && !FormulaBarOverlay.CommittingAnyThread ? KeyGate.OriginOfClick() : ClickOrigin.Ordinary;
                _isComingBack = origin != ClickOrigin.Ordinary;
                if (origin == ClickOrigin.Unknown)
                {
                    Logger.Info("FormulaBar/mouse: a click from about when another program was in front: not used");
                    KeyGate.LoseClick(); // perhaps meant for the formula: what is typed after it can't go in without
                }
            }

            if (_isComingBack && phase != PointerPhase.RightDown)
            {
                if (phase == PointerPhase.Up)
                {
                    _isComingBack = false;
                    Post(o => o.FinishPointing());
                }

                return true;
            }

            switch (phase)
            {
                case PointerPhase.Up when _keptDown is { } kept:
                    _keptDown = null;
                    kept.To = (x, y);
                    kept.Released = true;
                    return true;
                case PointerPhase.Move when _keptDown is { } kept:
                    kept.To = (x, y);
                    return true;
                case PointerPhase.Up:
                    var up = Environment.TickCount;
                    if (_dragging && !FollowDrag(x, y))
                    {
                        FinishDragLater(x, y);
                        return true;
                    }

                    var followed = Environment.TickCount;
                    EndDrag();
                    Post(o =>
                    {
                        var turn = Environment.TickCount;
                        o.FinishPointing();
                        LogSlowDragEnd(up, followed, turn, "last cells read");
                    });
                    return true;
                case PointerPhase.Move:
                    FollowDrag(x, y);
                    return true;
            }

            EndDrag();
            _keptDown = null;
            // The object model only in Ready mode: a hook also runs inside Excel's own message peeks (a long
            // recalculation), where a COM call would re-enter Excel. Ours or not, it then waits.
            if (!KeyGate.IsKeeping && !FormulaBarOverlay.CommittingAnyThread && FormulaBarKeyHook.IsExcelReady() && !IsPointable(x, y, grid))
                return false;
            var click = new KeptClick(phase, x, y, grid, IsKeyDown(0x10), IsKeyDown(0x11));
            if (phase != PointerPhase.RightDown)
                _keptDown = click;
            KeyGate.KeepClick(turn => PlayClick(click, turn), FormulaBarOverlay.CommittingAnyThread, FormulaBarNative.TopLevelOf(grid));
            var number = ++_clicksKept;
            _dispatcher?.BeginInvoke(DispatcherPriority.Background, new Action(() => _caughtUp = number));
            return true;
        }
        catch (Exception ex)
        {
            EndDrag();
            Logger.Error("FormulaBar/pointer", ex);
            if (phase is not (PointerPhase.Down or PointerPhase.DoubleDown) || !FormulaBarOverlay.EditingAnyThread)
                return false;
            KeyGate.LoseClick();
            return true; // Excel would move the selection
        }
    }

    /// <summary>On a cell, a header or a sheet's tab; not on a tab button or a scroll bar, which stay Excel's.</summary>
    private static bool IsPointable(int x, int y, IntPtr grid)
    {
        if (NearBottom(y, grid) && SheetTabs.NameAt(x, y) is not null)
            return true;
        object? window = null;
        object? sheet = null;
        try
        {
            window = WindowOf(grid);
            if (window is null)
                return true; // looked at again in its turn, and lost openly if it's still not found
            if (!IsActive(window))
                return true; // no cell is found in a window that isn't active
            sheet = (object)((dynamic)window).ActiveSheet;
            using var view = new SheetView(sheet, window);
            return view.CellAt(x, y) is not null || OnOutline(view, x, y, grid) || HeaderAt(view, x, y) is not null;
        }
        catch (COMException)
        {
            return true; // Excel is at work and doesn't say: looked at again in its turn
        }
        finally
        {
            HiddenSheetEvaluator.Release(sheet);
            HiddenSheetEvaluator.Release(window);
        }
    }

    private static bool OnPress(int x, int y, IntPtr grid, bool shift, bool ctrl)
    {
        if (FormulaBarOverlay.EditSourceAnyThread is not { } source || _app is null)
            return false;
        FreshPointing();
        if (BringToFront(grid))
            return true;
        if (NearBottom(y, grid) && SheetTabs.NameAt(x, y) is { } tab)
        {
            OnTabClicked(tab, grid);
            return true;
        }

        return PressOnSheet(x, y, grid, source, shift, ctrl);
    }

    private static void BackToSource(SourceCell source)
    {
        BringToFront(_editWindow);
        KeyGate.LeadTo(_editWindow);
        SelectOn(source.Workbook, source.Sheet, source.Address);
    }

    /// <summary>The first click on a window that isn't active only activates it, as in Excel: the edit goes on.</summary>
    private static bool BringToFront(IntPtr grid)
    {
        object? window = null;
        try
        {
            window = WindowOf(grid);
            if (window is null || IsActive(window))
                return false;
            ActivateWindow(window);
            return true;
        }
        finally
        {
            HiddenSheetEvaluator.Release(window);
        }
    }

    /// <summary>The tab strip is the grid window's last rows of pixels: only there is a tab asked for.</summary>
    private static bool NearBottom(int y, IntPtr grid) =>
        FormulaBarNative.RectOf(grid) is { } r && y > r.Bottom - Math.Max(60, r.Height / 12);

    private static bool PressOnSheet(int x, int y, IntPtr grid, SourceCell source, bool shift, bool ctrl)
    {
        object? window = null;
        object? sheet = null;
        object? book = null;
        try
        {
            window = WindowOf(grid);
            if (window is null)
                return false;
            sheet = (object)((dynamic)window).ActiveSheet;
            book = (object)((dynamic)sheet).Parent;
            string bookName = ((dynamic)book).Name;
            string sheetName = ((dynamic)sheet).Name;
            using var view = new SheetView(sheet, window);

            _dragRows = _dragColumns = false;
            PointBlock? block = null;
            if (view.CellAt(x, y) is { } cell)
                block = PointBlock.At(cell.Row, cell.Column);
            else if (OnOutline(view, x, y, grid))
                return true; // as Excel: group buttons do nothing mid-edit
            else if (HeaderAt(view, x, y) is { } header)
                block = header;
            if (block is null)
                return false;

            if (GridPointing.SpotAnyThread == PointSpot.Inside)
                return true; // in a string: nothing to point for, and nothing for Excel to do
            if (!GridPointing.LiveAnyThread && GridPointing.SpotAnyThread == PointSpot.Finished)
            {
                var target = CellNames.Address(block.Box, false);
                if (new IntPtr((int)((dynamic)window).Hwnd) == _editWindow)
                    CommitThen(_ => SelectOn(bookName, sheetName, target), _editWindow);
                else // from another window Excel goes back to the formula's own, and the click is spent
                    CommitThen(_ => BackToSource(source), _editWindow);
                return true;
            }

            var ownSheet = bookName == source.Workbook && sheetName == source.Sheet;
            if (ownSheet && !shift && !ctrl && block.Kind == SheetRefKind.Cells
                && CellNames.Parse(source.Address) == (block.AnchorRow, block.AnchorColumn))
            {
                // The edited cell itself: Excel puts the caret in the text.
                Post(o => o.Pointing?.EditText());
                return true;
            }

            var last = GridPointing.LiveAnyThread && _point is { } p && p.Book == bookName && p.Sheet == sheetName ? p : null;
            IReadOnlyList<CellBox> before = Array.Empty<CellBox>();
            if (last is not null && shift)
            {
                before = last.Fixed;
                block = block with { AnchorRow = last.Block.AnchorRow, AnchorColumn = last.Block.AnchorColumn };
            }
            else if (last is not null && ctrl)
            {
                before = last.Fixed.Append(last.Block.Box).ToList();
            }

            _point = new Pointed(bookName, sheetName, before, block);
            _lastPointed = null;
            WritePointed(view, source);
            BeginDrag(grid, block);
            return true;
        }
        finally
        {
            HiddenSheetEvaluator.Release(book);
            HiddenSheetEvaluator.Release(sheet);
            HiddenSheetEvaluator.Release(window);
        }
    }

    /// <summary>A click on the strip with the buttons of grouped rows or columns.</summary>
    private static bool OnOutline(SheetView view, int x, int y, IntPtr grid)
    {
        if (FormulaBarNative.RectOf(grid) is not { } window)
            return false;
        var pane = view.Pane(1);
        var v = view.Visible(pane);
        var corner = view.ScreenRect(pane, new CellBox(v.Top, v.Left, v.Top, v.Left));
        var unit = view.PixelsPerPoint(pane) * 0.75;
        return (x < corner.Left && HeaderStrip.IsOutline(corner.Left - window.Left, x - window.Left, v.Bottom, unit))
               || (y < corner.Top && HeaderStrip.IsOutline(corner.Top - window.Top, y - window.Top, 0, unit));
    }

    /// <summary>A click on the column letters, the row numbers or the corner between them.</summary>
    private static PointBlock? HeaderAt(SheetView view, int x, int y)
    {
        var pane = view.Pane(1);
        var v = view.Visible(pane);
        var corner = view.ScreenRect(pane, new CellBox(v.Top, v.Left, v.Top, v.Left));
        var left = x < corner.Left;
        var above = y < corner.Top;
        if (left && above)
            return new PointBlock(1, 1, EnterSteps.SheetRows, 1, SheetRefKind.Rows);
        if (above && view.CellAt(x, corner.Top + 2) is { } column)
        {
            _dragColumns = true;
            return new PointBlock(v.Top, column.Column, v.Top, column.Column, SheetRefKind.Columns);
        }

        if (left && view.CellAt(corner.Left + 2, y) is { } row)
        {
            _dragRows = true;
            return new PointBlock(row.Row, v.Left, row.Row, v.Left, SheetRefKind.Rows);
        }

        return null;
    }

    private static void WritePointed(SheetView view, SourceCell source)
    {
        var reference = ReferenceTo(_point!, view, source);
        if (reference == _lastPointed)
            return;
        _lastPointed = reference;
        Post(o => o.InsertPointedReference(reference));
    }

    // ------------------------------------------------------------ dragging

    private static void BeginDrag(IntPtr grid, PointBlock block)
    {
        _dragging = true;
        _dragGrid = grid;
        _dragCell = (block.CursorRow, block.CursorColumn);
        SetCapture(grid); // the moves keep coming when the pointer leaves the sheet
        _dragTimerProc = OnDragTimer;
        _dragTimer = SetPointTimer(IntPtr.Zero, UIntPtr.Zero, 40, _dragTimerProc);
    }

    private static void EndDrag()
    {
        if (_dragTimer != UIntPtr.Zero)
            KillPointTimer(IntPtr.Zero, _dragTimer);
        _dragTimer = UIntPtr.Zero;
        _dragTimerProc = null;
        if (_dragging && GetCapture() == _dragGrid)
            ReleaseCapture();
        _dragging = _dragEnding = false;
        _dragCell = null;
        if (_dragTurn == 0)
            return;
        var turn = _dragTurn;
        _dragTurn = 0;
        Post(o =>
        {
            o.FinishPointing();
            KeyGate.EndTurn(turn, done: true);
        });
    }

    /// <summary>While the button is held outside the cells the sheet scrolls, as Excel's does.</summary>
    private static void OnDragTimer(IntPtr hwnd, uint msg, UIntPtr id, uint time)
    {
        try
        {
            if (!_dragging || _dragEnding)
                return;
            if (!FormulaBarOverlay.EditingAnyThread)
            {
                EndDrag();
            }
            else if (!FormulaBarMouseHook.PrimaryButtonDown())
            {
                if (FormulaBarMouseHook.IsMouseWaiting)
                    return; // the hook is about to hear where
                EndDrag(); // it came up where no one told us
                Post(o => o.FinishPointing());
            }
            else if (GetCursorPos(out var at))
                FollowDrag(at.X, at.Y, scroll: true);
        }
        catch (Exception ex)
        {
            EndDrag();
            Logger.Error("FormulaBar/drag", ex);
        }
    }

    /// <summary>In the hook or on the timer: not while Excel is at work, the next move or tick does it.</summary>
    private static bool FollowDrag(int x, int y, bool scroll = false)
    {
        if (!_dragging || !FormulaBarKeyHook.IsExcelReady())
            return false;
        try
        {
            DragTo(x, y, scroll);
            return true;
        }
        catch (COMException)
        {
            return false; // Ready, but recalculating: it takes no calls
        }
    }

    /// <summary>The button came up while Excel was at work: where counts, so the drag ends when it is free.</summary>
    private static void FinishDragLater(int x, int y)
    {
        _dragEnding = true;
        var up = Environment.TickCount;
        ExcelAsyncUtil.QueueAsMacro(() =>
        {
            if (!_dragEnding)
                return; // ended otherwise
            try
            {
                if (ExcelGate.Allows("the end of a drag"))
                    DragTo(x, y);
            }
            catch (Exception ex)
            {
                Logger.Error("FormulaBar/end of drag", ex);
            }
            finally
            {
                var followed = Environment.TickCount;
                EndDrag();
                Post(o =>
                {
                    var turn = Environment.TickCount;
                    o.FinishPointing();
                    LogSlowDragEnd(up, followed, turn, "Excel was at work, then last cells read");
                });
            }
        });
    }

    /// <summary>From the button coming up until the overlay can take a key again. Times from Environment.TickCount.</summary>
    private static void LogSlowDragEnd(int up, int followed, int turn, string first)
    {
        var now = Environment.TickCount;
        if (unchecked(now - up) >= 150)
            KeyGate.Log($"FormulaBar: slow end of a drag, {unchecked(now - up)} ms: {first} {unchecked(followed - up)} ms, editor's turn {unchecked(turn - followed)} ms, keyboard back {unchecked(now - turn)} ms");
    }

    private static void DragTo(int x, int y, bool scroll = false)
    {
        if (_point is not { } point || FormulaBarOverlay.EditSourceAnyThread is not { } source)
            return;
        object? window = null;
        object? sheet = null;
        try
        {
            window = WindowOf(_dragGrid);
            if (window is null)
                return;
            sheet = (object)((dynamic)window).ActiveSheet;
            if ((string)((dynamic)sheet).Name != point.Sheet)
                return;
            using var view = new SheetView(sheet, window);

            // Along the headers only one direction counts.
            var first = view.Pane(1);
            var firstSeen = view.Visible(first);
            var origin = view.ScreenRect(first, new CellBox(firstSeen.Top, firstSeen.Left, firstSeen.Top, firstSeen.Left));
            if (_dragColumns)
                y = origin.Top + 2;
            if (_dragRows)
                x = origin.Left + 2;

            var hit = view.CellAt(x, y);
            if (hit is null)
            {
                var pane = view.ScrollPane();
                var seen = view.Visible(pane);
                var end = view.ScreenRect(pane, new CellBox(seen.Bottom, seen.Right, seen.Bottom, seen.Right));
                var down = y >= end.Top ? 1 : y < origin.Top ? -1 : 0;
                var right = x >= end.Left ? 1 : x < origin.Left ? -1 : 0;
                if (down == 0 && right == 0)
                    return;
                if (scroll)
                {
                    view.Scroll(down * 2, right); // about Excel's speed
                    seen = view.Visible(pane);
                }

                var inside = view.CellAt(
                    Math.Max(origin.Left + 2, Math.Min(x, end.Left - 2)), Math.Max(origin.Top + 2, Math.Min(y, end.Top - 2)));
                hit = (down > 0 ? Math.Max(seen.Top, seen.Bottom - 1) : down < 0 ? seen.Top : inside?.Row ?? point.Block.CursorRow,
                    right > 0 ? Math.Max(seen.Left, seen.Right - 1) : right < 0 ? seen.Left : inside?.Column ?? point.Block.CursorColumn);
            }

            if (hit == _dragCell)
                return;
            _dragCell = hit;
            var block = point.Block with { CursorRow = hit.Value.Row, CursorColumn = hit.Value.Column };
            _point = point with { Block = block };
            WritePointed(view, source);
        }
        finally
        {
            HiddenSheetEvaluator.Release(sheet);
            HiddenSheetEvaluator.Release(window);
        }
    }

    // ------------------------------------------------------------ windows

    private static bool IsActive(object window)
    {
        object? active = null;
        try
        {
            active = (object?)((dynamic)_app!).ActiveWindow;
            return active is not null && (int)((dynamic)active).Hwnd == (int)((dynamic)window).Hwnd;
        }
        finally
        {
            HiddenSheetEvaluator.Release(active);
        }
    }

    private static void ActivateWindow(object window)
    {
        if (!ExcelGate.Allows("another window"))
            return;
        var own = _ownSelection;
        _ownSelection = true;
        try
        {
            ((dynamic)window).Activate();
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/activate window", ex);
        }
        finally
        {
            _ownSelection = own;
        }
    }

    /// <summary>Selects cells; <paramref name="active" />: the active one of them. False when that isn't allowed.</summary>
    private static bool SelectOn(string bookName, string sheetName, string address, string? active = null)
    {
        object? sheet = null;
        object? range = null;
        object? cell = null;
        try
        {
            sheet = (object)((dynamic)_app!).Workbooks[bookName].Sheets[sheetName];
            ((dynamic)sheet).Parent.Activate();
            ((dynamic)sheet).Activate();
            range = (object)((dynamic)sheet).Range[address];
            if (!CanSelect((dynamic)sheet, (dynamic)range))
                return false;
            ((dynamic)range).Select();
            if (active is not null)
            {
                cell = (object)((dynamic)sheet).Range[active];
                ((dynamic)cell).Activate();
            }

            return true;
        }
        finally
        {
            HiddenSheetEvaluator.Release(cell);
            HiddenSheetEvaluator.Release(range);
            HiddenSheetEvaluator.Release(sheet);
        }
    }

    private static bool IsKeyDown(int vk) => (FormulaBarNative.GetKeyState(vk) & 0x8000) != 0;

    private delegate void PointTimerProc(IntPtr hwnd, uint msg, UIntPtr id, uint time);

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorPoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll", EntryPoint = "SetTimer")]
    private static extern UIntPtr SetPointTimer(IntPtr hWnd, UIntPtr id, uint elapse, PointTimerProc proc);

    [DllImport("user32.dll", EntryPoint = "KillTimer")]
    private static extern bool KillPointTimer(IntPtr hWnd, UIntPtr id);

    [DllImport("user32.dll")]
    private static extern IntPtr SetCapture(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetCapture();

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out CursorPoint point);
}
