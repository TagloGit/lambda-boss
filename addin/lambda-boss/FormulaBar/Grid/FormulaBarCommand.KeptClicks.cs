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
///     Clicks on the sheet made while typed keys are kept (<see cref="KeyGate" />): the editor is
///     opening, the formula is being written, or a key waits for Excel. Each takes its turn among the
///     keys. By then it points in the formula, or, when the edit has ended, selects as Excel would.
///     One that can't be done takes the keys after it along: they were meant for where it led.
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
        private volatile bool _asked;
        private volatile bool _over;

        /// <summary>Excel's thread has been asked to do it.</summary>
        public bool Asked
        {
            get => _asked;
            set => _asked = value;
        }

        /// <summary>The button came up, and <see cref="To" /> is where.</summary>
        public bool Released
        {
            get => _released;
            set => _released = value;
        }

        /// <summary>Done, or given up.</summary>
        public bool Over
        {
            get => _over;
            set => _over = value;
        }
    }

    private const int ClickLookMs = 30;

    /// <summary>A click still not done by now has met Excel in an edit of its own (the keys before it began one).</summary>
    private const int ExcelEditsMs = 1000;

    /// <summary>Less than the gate's own limit, after which the keys would be played without the click.</summary>
    private const int ClickLostMs = 9000;

    /// <summary>Kept keys wait for the end of the drag going on.</summary>
    private static bool _keysAfterDrag;

    /// <summary>The last press kept, while its button is down and it hasn't had its turn.</summary>
    private static KeptClick? _keptDown;

    /// <summary>
    ///     A kept click's turn. The keys before it are in their window's queue: the editor works through
    ///     them first, and Excel before it runs a macro. Any thread.
    /// </summary>
    private static void PlayClick(KeptClick click) =>
        _dispatcher?.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            var began = Environment.TickCount;
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(ClickLookMs) };
            void Look()
            {
                if (click.Over)
                {
                    timer.Stop();
                    return;
                }

                // In the formula a drag goes on live; on the sheet it is done whole.
                if (!click.Asked && (click.Released || !FormulaBarMouseHook.PrimaryButtonDown() || FormulaBarOverlay.EditingAnyThread))
                {
                    click.Asked = true;
                    ExcelAsyncUtil.QueueAsMacro(() => DoClick(click));
                }

                var age = Environment.TickCount - began;
                if (age < ClickLostMs && !(click.Asked && age > ExcelEditsMs && FormulaBarKeyHook.ExcelEditingAnyThread))
                    return;
                timer.Stop();
                click.Over = true;
                Logger.Info("FormulaBar: a click made meanwhile couldn't be done; the keys after it are dropped");
                KeyGate.Drop();
            }

            timer.Tick += (_, _) => Look();
            timer.Start();
            Look();
        }));

    /// <summary>Excel's thread, as a macro.</summary>
    private static void DoClick(KeptClick click)
    {
        if (click.Over)
            return;
        if (!click.Released && !FormulaBarMouseHook.PrimaryButtonDown() && IsMouseWaiting)
        {
            click.Asked = false; // the end of a quick drag is still behind this macro: look again after it
            return;
        }

        click.Over = true;
        if (_keptDown == click)
            _keptDown = null;
        var done = false;
        try
        {
            if (ExcelGate.Allows("a click"))
                done = FormulaBarOverlay.EditingAnyThread ? PointWith(click) : SelectWith(click);
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/kept click", ex);
        }
        finally
        {
            if (done && _dragging)
                _keysAfterDrag = true; // the drag goes on live: what is typed comes after all of it
            else
                Post(_ => LetKeysGo(done));
        }
    }

    /// <summary>Window thread. A click that enters the formula is a commit, which lets the keys go itself.</summary>
    private static void LetKeysGo(bool done)
    {
        if (!done)
            KeyGate.Drop();
        else if (!FormulaBarOverlay.CommittingAnyThread)
            KeyGate.Release();
    }

    /// <summary>A move or the button coming up is still to be read: the pointer's last place isn't known yet.</summary>
    private static bool IsMouseWaiting => (GetQueueStatus(QsMouse) >> 16 & QsMouse) != 0;

    private const uint QsMouse = 0x0006; // moves and buttons

    [DllImport("user32.dll")]
    private static extern uint GetQueueStatus(uint flags);

    private static bool PointWith(KeptClick click)
    {
        if (click.Kind == PointerPhase.RightDown)
            return true; // does nothing mid-edit
        if (!OnPress(click.X, click.Y, click.Grid, click.Shift, click.Ctrl))
            return false;
        if (_dragging && click.To != (click.X, click.Y))
            DragTo(click.To.X, click.To.Y);
        if (click.Released || (!FormulaBarMouseHook.PrimaryButtonDown() && !IsMouseWaiting))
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
            var done = NearBottom(click.Y, click.Grid) && SheetTabs.NameAt(click.X, click.Y) is { } tab
                ? ShowTab(tab, click.Grid) is not null
                : SelectCells(click);
            if (!done)
                return false;
            ExcelEditCommit.FocusGrid(new IntPtr((int)((dynamic)_app!).Hwnd));
            ReadActiveCell(); // the next key typed edits the cell this finds
            return true;
        }
        finally
        {
            _ownSelection = own;
        }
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
            if (!string.Equals(ActiveBookName(), bookName, StringComparison.OrdinalIgnoreCase))
                ActivateBook(bookName);
            using var view = new SheetView(sheet, window);
            _dragRows = _dragColumns = false;
            PointBlock? start = null;
            if (view.CellAt(click.X, click.Y) is { } cell)
                start = PointBlock.At(cell.Row, cell.Column);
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
