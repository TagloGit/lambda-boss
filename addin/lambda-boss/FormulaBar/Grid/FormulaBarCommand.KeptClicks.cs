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
///     Clicks on the sheet during an edit, or while typed keys are kept (<see cref="KeyGate" />). Each
///     takes its place behind every key typed before it: the editor may still be at work on those, or be
///     opening, or Excel may be writing the formula. By its turn it points in the formula, or, when the
///     edit has ended, selects as Excel would. One that can't be done takes the keys after it along: they
///     were meant for where it led.
/// </summary>
internal static partial class FormulaBarCommand
{
    /// <summary>A press, and where the button has gone since. Excel's thread, but for the flags.</summary>
    private sealed class KeptClick
    {
        public KeptClick(PointerPhase kind, int x, int y, IntPtr grid, bool shift, bool ctrl)
        {
            (Kind, X, Y, Grid, Shift, Ctrl) = (kind, x, y, grid, shift, ctrl);
            To = (x, y);
            Released = kind == PointerPhase.RightDown;
        }

        public PointerPhase Kind { get; }
        public int X { get; }
        public int Y { get; }
        public IntPtr Grid { get; }
        public bool Shift { get; }
        public bool Ctrl { get; }
        public (int X, int Y) To { get; set; }

        private volatile bool _released;

        /// <summary>The button came up, and <see cref="To" /> is where.</summary>
        public bool Released
        {
            get => _released;
            set => _released = value;
        }
    }

    private const int ClickLookMs = 30;

    /// <summary>A click still not done by now has met Excel in an edit of its own (the keys before it began one).</summary>
    private const int ExcelEditsMs = 1000;

    /// <summary>Less than the gate's own limit, after which the keys would be played without the click.</summary>
    private const int ClickLostMs = 9000;

    /// <summary>The turn that ends with the drag going on; 0: none.</summary>
    private static int _dragTurn;

    /// <summary>
    ///     How many clicks were kept, and up to which the editor has since taken the keys typed after: those
    ///     wait in Windows' queue behind the click. Nothing is played to Excel before.
    /// </summary>
    private static int _clicksKept;
    private static volatile int _caughtUp;

    /// <summary>The last press kept, while its button is down and it hasn't been done.</summary>
    private static KeptClick? _keptDown;

    /// <summary>One turn of a click: it can be put back, and get another.</summary>
    private sealed class ClickTurn
    {
        private volatile bool _asked;
        private volatile bool _over;

        public ClickTurn(KeptClick click, int number) => (Click, Number) = (click, number);

        public KeptClick Click { get; }

        /// <summary>For <see cref="KeyGate.EndTurn" />.</summary>
        public int Number { get; }

        /// <summary>Excel's thread has been asked to do it.</summary>
        public bool Asked
        {
            get => _asked;
            set => _asked = value;
        }

        /// <summary>Done, given up, or put back.</summary>
        public bool Over
        {
            get => _over;
            set => _over = value;
        }
    }

    /// <summary>
    ///     A click's turn. The editor first finishes the keys it has already taken, all typed before the
    ///     click; then Excel does it. Any thread.
    /// </summary>
    private static void PlayClick(KeptClick click, int number) =>
        _dispatcher?.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (KeyGate.PutBack(number, FormulaBarOverlay.CommittingAnyThread))
                return; // one of those keys was Enter or Esc, say: after what that does
            var turn = new ClickTurn(click, number);
            var began = Environment.TickCount;
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(ClickLookMs) };
            void Look()
            {
                if (turn.Over)
                {
                    timer.Stop();
                    return;
                }

                // In the formula a drag goes on live; on the sheet it is done whole.
                if (!turn.Asked && (click.Released || !FormulaBarMouseHook.PrimaryButtonDown() || FormulaBarOverlay.EditingAnyThread))
                {
                    turn.Asked = true;
                    ExcelAsyncUtil.QueueAsMacro(() => DoClick(turn));
                }

                var age = Environment.TickCount - began;
                if (age < ClickLostMs && !(turn.Asked && age > ExcelEditsMs && FormulaBarKeyHook.ExcelEditingAnyThread))
                    return;
                timer.Stop();
                turn.Over = true;
                KeyGate.EndTurn(number, done: false);
            }

            timer.Tick += (_, _) => Look();
            timer.Start();
            Look();
        }));

    /// <summary>Excel's thread, as a macro.</summary>
    private static void DoClick(ClickTurn turn)
    {
        if (turn.Over)
            return;
        var click = turn.Click;
        if (!click.Released && !FormulaBarMouseHook.PrimaryButtonDown() && FormulaBarMouseHook.IsMouseWaiting)
        {
            turn.Asked = false; // the end of a quick drag is still behind this macro: look again after it
            return;
        }

        turn.Over = true;
        if (KeyGate.PutBack(turn.Number, FormulaBarOverlay.OpeningAnyThread || FormulaBarOverlay.CommittingAnyThread))
            return;
        if (_keptDown == click)
            _keptDown = null;
        var pointing = FormulaBarOverlay.EditingAnyThread;
        var done = false;
        try
        {
            if (ExcelGate.Allows("a click"))
                done = pointing ? PointWith(click) : SelectWith(click);
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/kept click", ex);
        }
        finally
        {
            if (!done && !pointing && click.Kind == PointerPhase.Down)
                FormulaBarMouseHook.LoseSecondPress();
            if (done && _dragging)
                _dragTurn = turn.Number; // the drag goes on live: what is typed comes after all of it
            else if (pointing)
                Post(_ => KeyGate.EndTurn(turn.Number, done)); // after the reference, or the commit, it asked for
            else
                OnceEditorHasItsKeys(() => KeyGate.EndTurn(turn.Number, done));
        }
    }

    private static void OnceEditorHasItsKeys(Action onExcel) =>
        _dispatcher?.BeginInvoke(DispatcherPriority.Background, new Action(() => ExcelAsyncUtil.QueueAsMacro(() =>
        {
            if (_caughtUp == _clicksKept)
                onExcel();
            else
                OnceEditorHasItsKeys(onExcel);
        })));

    private static bool PointWith(KeptClick click)
    {
        if (click.Kind == PointerPhase.RightDown)
            return true; // does nothing mid-edit
        if (!OnPress(click.X, click.Y, click.Grid, click.Shift, click.Ctrl))
            return false;
        if (_dragging && click.To != (click.X, click.Y))
            DragTo(click.To.X, click.To.Y);
        if (click.Released || (!FormulaBarMouseHook.PrimaryButtonDown() && !FormulaBarMouseHook.IsMouseWaiting))
        {
            EndDrag();
            Post(o => o.FinishPointing());
        }

        return true;
    }

    /// <summary>The edit has ended: what Excel's own click or drag would have selected. False when it is more than that.</summary>
    private static bool SelectWith(KeptClick click)
    {
        // A cell menu, an edit in the cell, a second selection: not ours to make.
        if (click.Kind != PointerPhase.Down || click.Ctrl)
            return false;
        var own = _ownSelection;
        _ownSelection = true;
        try
        {
            var done = BringToFront(click.Grid) || (NearBottom(click.Y, click.Grid) && SheetTabs.NameAt(click.X, click.Y) is { } tab
                ? ShowTab(tab, click.Grid) is not null
                : SelectCells(click));
            if (!done)
                return false;
            ExcelEditCommit.FocusGrid(FormulaBarNative.TopLevelOf(click.Grid));
            ReadActiveCell(); // the next key typed edits the cell this finds
            return true;
        }
        finally
        {
            _ownSelection = own;
        }
    }

    /// <summary>
    ///     Asked when the click's turn has come: a key before it may have moved the selection under the pointer.
    /// </summary>
    private static bool IsOnSelectionEdge(SheetView view, (int Row, int Column) cell, int x, int y)
    {
        try
        {
            dynamic app = _app!;
            if (!(bool)app.CellDragAndDrop || view.SelectedBox((object?)app.Selection) is not { } box)
                return false;
            var under = new CellBox(cell.Row, cell.Column, cell.Row, cell.Column);
            for (var i = 1; i <= view.PaneCount; i++)
            {
                var pane = view.Pane(i);
                var v = view.Visible(pane);
                if (SelectionEdge.Shown(v, under) is null || SelectionEdge.Shown(v, box) is not { } shown)
                    continue;
                var at = view.ScreenRect(pane, under);
                if (x >= at.Left && x <= at.Right && y >= at.Top && y <= at.Bottom
                    && SelectionEdge.IsOn(view.ScreenRect(pane, shown), at, x, y, view.DisplayScale(pane)))
                    return true;
            }
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/selection's edge", ex); // then it's a click like any other
        }

        return false;
    }

    private static bool SelectCells(KeptClick click)
    {
        object? window = null;
        object? sheet = null;
        object? book = null;
        object? active = null;
        try
        {
            window = WindowOf(click.Grid);
            if (window is null)
                return false;
            sheet = (object)((dynamic)window).ActiveSheet;
            book = (object)((dynamic)sheet).Parent;
            string bookName = ((dynamic)book).Name;
            string sheetName = ((dynamic)sheet).Name;
            using var view = new SheetView(sheet, window);
            _dragRows = _dragColumns = false;
            PointBlock? start = null;
            if (view.CellAt(click.X, click.Y) is { } cell)
            {
                if (IsOnSelectionEdge(view, cell, click.X, click.Y))
                {
                    Logger.Info("FormulaBar/mouse: a click kept was on the fill handle or the selection's border: not done");
                    return false;
                }

                start = PointBlock.At(cell.Row, cell.Column);
            }
            else if (!OnOutline(view, click.X, click.Y, click.Grid))
                start = HeaderAt(view, click.X, click.Y);
            if (start is null)
                return false;
            PointBlock? to = start;
            if (click.To != (click.X, click.Y))
            {
                // Along the headers only one direction counts.
                var x = _dragRows ? click.X : click.To.X;
                var y = _dragColumns ? click.Y : click.To.Y;
                if (view.CellAt(x, y) is { } end)
                    to = PointBlock.At(end.Row, end.Column);
                else
                    to = start.Kind == SheetRefKind.Cells ? null : HeaderAt(view, x, y);
                if (to is null || to.Kind != start.Kind)
                    return false;
            }

            var block = start with { CursorRow = to.CursorRow, CursorColumn = to.CursorColumn };
            if (click.Shift)
            {
                active = (object)((dynamic)_app!).ActiveCell;
                block = block with { AnchorRow = (int)((dynamic)active).Row, AnchorColumn = (int)((dynamic)active).Column };
            }

            return SelectOn(bookName, sheetName, CellNames.Address(block.Box, false),
                CellNames.Address(new CellBox(block.AnchorRow, block.AnchorColumn, block.AnchorRow, block.AnchorColumn), false));
        }
        finally
        {
            HiddenSheetEvaluator.Release(active);
            HiddenSheetEvaluator.Release(book);
            HiddenSheetEvaluator.Release(sheet);
            HiddenSheetEvaluator.Release(window);
        }
    }
}
