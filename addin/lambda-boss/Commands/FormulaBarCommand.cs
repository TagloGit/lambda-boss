using System.Runtime.InteropServices;
using System.Windows.Threading;

using ExcelDna.Integration;

using LambdaBoss.Common;
using LambdaBoss.FormulaBar;
using LambdaBoss.FormulaBar.Debugger;
using LambdaBoss.FormulaBar.Editor;
using LambdaBoss.FormulaBar.Evaluation;
using LambdaBoss.FormulaBar.Results;

using Excel = Microsoft.Office.Interop.Excel;

namespace LambdaBoss.Commands;

/// <summary>
///     Wires the formula bar POC's editor surface (spec 0023, #543, Labs switch <c>formulabar</c>) to
///     Excel: creates the <see cref="FormulaBarOverlay"/> on the add-in's WPF thread, feeds it the
///     active cell from Excel's selection events, turns a selection made while editing into a
///     pointed reference, installs the F2 / <c>=</c> key hook, and writes a committed formula with
///     <c>Formula2</c>. Nothing runs while the switch is off.
///     <para>
///         Excel's thread never waits on the WPF thread (only <c>BeginInvoke</c>): the overlay is owned
///         by <c>XLMAIN</c>, so the two threads' input is linked and a synchronous call could deadlock.
///     </para>
/// </summary>
internal static class FormulaBarCommand
{
    private static Excel.Application? _app;
    private static bool _started;
    private static Dispatcher? _dispatcher;

    /// <summary>True while our own macro moves Excel's selection, so it isn't read as pointing.</summary>
    private static bool _ownSelection;

    /// <summary>The cell a pointing drag started on, and the last reference it typed (main thread).</summary>
    private static object? _anchor;

    private static string? _lastPointed;

    /// <summary>The Excel window a pointing drag started in (main thread).</summary>
    private static object? _anchorWindow;

    /// <summary>The feature started at some point this session (its RCWs may be waiting for the finalizer).</summary>
    private static bool _everStarted;

    /// <summary>For the shutdown log: what <see cref="Stop"/> released.</summary>
    private static int _sinksRemoved;

    private static int _releasedAnchors;

    internal static bool Enabled => Labs.IsOn(Labs.FormulaBar);

    /// <summary>The overlay, for later PRs. Window thread only; null while the switch is off.</summary>
    internal static FormulaBarOverlay? Overlay { get; private set; }

    /// <summary>Result cards, pins and error origin in the overlay. Window thread only; null while the switch is off.</summary>
    internal static FormulaBarResults? Results { get; private set; }

    /// <summary>Fold steppers and the debugger panel. Window thread only; null while the switch is off.</summary>
    internal static FormulaBarDebugger? Debugger { get; private set; }

    /// <summary>The editor's text commands (format, rename, chaining). Overlay thread.</summary>
    internal static FormulaBar.Commands.FormulaBarTextCommands? TextCommands { get; private set; }

    /// <summary>The overlay's dispatcher (the add-in's WPF window thread).</summary>
    internal static Dispatcher? OverlayDispatcher => _dispatcher;

    /// <summary>Starts the overlay, events and hooks if the switch is on. Main thread (macro context).</summary>
    internal static void StartIfEnabled()
    {
        if (!Enabled || _started)
            return;

        // Started first, so a failure part way is unwound by Stop (which tolerates what never ran).
        _started = true;
        _everStarted = true;
        ExcelGate.Open();
        try
        {
            _app = (Excel.Application)ExcelDnaUtil.Application;
            _app.SheetSelectionChange += OnSheetSelectionChange;
            _app.SheetChange += OnSheetChange;
            _app.SheetActivate += OnSheetActivate;
            _app.WorkbookActivate += OnWorkbookActivate;
            _app.WindowActivate += OnWindowActivate;
            _app.WorkbookBeforeClose += OnWorkbookBeforeClose;
            _app.WorkbookBeforeSave += OnWorkbookBeforeSave;
            FormulaBarKeyHook.Install(OnOverlayKey, OnForwardedKey);
            FormulaBarMouseHook.Install(OnPointer);

            var xlMain = new IntPtr(_app.Hwnd);
            ShowLambdaPopupCommand.InvokeOnWindowThread(d =>
            {
                _dispatcher = d;
                d.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        if (!_started)
                            return;
                        var overlay = new FormulaBarOverlay();
                        overlay.CommitRequested += OnCommitRequested;
                        overlay.CancelRequested += OnCancelRequested;
                        Overlay = overlay;
                        Results = new FormulaBarResults(overlay);
                        Debugger = new FormulaBarDebugger(overlay, Results);
                        overlay.Start(xlMain);
                        var assist = FormulaBar.Assist.FormulaBarAssist.Attach(overlay);
                        TextCommands = FormulaBar.Commands.FormulaBarTextCommands.Attach(overlay, Results, assist);
                        d.BeginInvoke(new Action(() => WarmUp(overlay, assist)), DispatcherPriority.Background);
                    }
                    catch (Exception ex)
                    {
                        Logger.Error("FormulaBar.Start/overlay", ex);
                    }
                }));
            });

            ReadActiveCell();
            Logger.Info("FormulaBar: started");
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar.Start", ex);
            Stop();
        }
    }

    /// <summary>The first edit's loading, done while nobody waits. Window thread.</summary>
    private static void WarmUp(FormulaBarOverlay overlay, FormulaBar.Assist.FormulaBarAssist assist)
    {
        try
        {
            const string sample = "=LET(total,SUM(B2:B5,1.5),IF(total>3,\"yes\",ROUND(total,2";
            var watch = System.Diagnostics.Stopwatch.StartNew();
            assist.WarmUp(sample);
            overlay.WarmUp(sample + ")))");
            Logger.Info($"FormulaBar: ready for the first edit after {watch.ElapsedMilliseconds} ms of loading");
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/warm-up", ex);
        }
    }

    /// <summary>
    ///     Stops everything <see cref="StartIfEnabled"/> started. Main thread. At Excel's shutdown the
    ///     add-in then calls <see cref="ReleaseExcelObjects"/>.
    /// </summary>
    internal static void Stop()
    {
        if (!_started)
            return;
        _started = false;
        FormulaBarKeyHook.Uninstall();
        FormulaBarMouseHook.Uninstall();
        if (_app != null)
        {
            // One at a time: a handler that was never added (a failed start) mustn't stop the rest.
            _sinksRemoved = 0;
            Unsubscribe(() => _app.SheetSelectionChange -= OnSheetSelectionChange);
            Unsubscribe(() => _app.SheetChange -= OnSheetChange);
            Unsubscribe(() => _app.SheetActivate -= OnSheetActivate);
            Unsubscribe(() => _app.WorkbookActivate -= OnWorkbookActivate);
            Unsubscribe(() => _app.WindowActivate -= OnWindowActivate);
            Unsubscribe(() => _app.WorkbookBeforeClose -= OnWorkbookBeforeClose);
            Unsubscribe(() => _app.WorkbookBeforeSave -= OnWorkbookBeforeSave);
        }

        _app = null;
        // The pointing gesture's range and window, if one was cut short: released now, not left
        // in a static for the rest of the session.
        _releasedAnchors = (_anchor is not null ? 1 : 0) + (_anchorWindow is not null ? 1 : 0);
        HiddenSheetEvaluator.Release(_anchor);
        HiddenSheetEvaluator.Release(_anchorWindow);
        _anchor = null;
        _anchorWindow = null;

        // Detach the overlay from XLMAIN now, from this thread: a window owned across threads can't
        // be destroyed with its owner, and Excel is about to destroy XLMAIN.
        var hwnd = FormulaBarOverlay.HandleAnyThread;
        if (hwnd != IntPtr.Zero)
        {
            try
            {
                FormulaBarNative.ShowWindowAsync(hwnd, FormulaBarNative.SwHide);
                FormulaBarNative.SetOwner(hwnd, IntPtr.Zero);
            }
            catch (Exception ex)
            {
                Logger.Error("FormulaBar.Stop/detach", ex);
            }
        }

        _dispatcher?.BeginInvoke(new Action(() =>
        {
            // Timers first: a tick after the switch is off mustn't queue an evaluation.
            Debugger?.Shutdown();
            Results?.Shutdown();
            Overlay?.Shutdown();
            Overlay = null;
            Results = null;
            Debugger = null;
            TextCommands = null;
        }));

        Logger.Info("FormulaBar: stopped");
    }

    private static void Unsubscribe(Action remove)
    {
        try
        {
            remove();
            _sinksRemoved++;
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar.Stop/unsubscribe", ex);
        }
    }

    /// <summary>
    ///     Releases the RCWs the events and reads left for the finalizer (each event argument is one):
    ///     until they go, an automation-started Excel doesn't exit after Quit. Nothing when the feature
    ///     never started this session (the switch off): no forced collections for everyone else.
    /// </summary>
    internal static void ReleaseExcelObjects()
    {
        if (!_everStarted)
            return;
        try
        {
            // Nothing queued from here on calls Excel (an evaluation, a names read, a commit): its
            // COM objects would come after the collections below and wait for a finalizer that
            // never runs. The WPF side's teardown (Stop) is posted, not awaited; with the gate shut,
            // whatever its timers still start is refused.
            ExcelGate.Close();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Logger.Info($"FormulaBar: released Excel objects at shutdown: {_sinksRemoved} Application event sinks removed, "
                        + $"{_releasedAnchors} pointing RCW(s) released, Excel gate closed "
                        + $"({ExcelGate.Skipped} queued call(s) skipped so far), 2 GC passes for the event "
                        + "arguments' and reads' RCWs");
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/release", ex);
        }
    }

    /// <summary>Applies the switch after the settings window saves. Safe from any thread.</summary>
    internal static void ApplySwitch() =>
        ExcelAsyncUtil.QueueAsMacro(() =>
        {
            if (Enabled)
                StartIfEnabled();
            else
                Stop();
        });

    // ------------------------------------------------------------ Excel's events (main thread)

    private static void OnSheetSelectionChange(object sh, Excel.Range target)
    {
        if (_ownSelection)
            return;
        try
        {
            if (FormulaBarOverlay.EditingAnyThread && FormulaBarOverlay.EditSourceAnyThread is { } source)
            {
                dynamic ws = sh;
                string address = ((dynamic)target).Address(false, false);
                string sheet = ws.Name;
                string book = ws.Parent.Name;
                var reference = PointingText.FormatReference(address, book, sheet, source.Workbook, source.Sheet);
                Logger.Info($"FormulaBar: selection changed mid-edit to {reference}: pointed, overlay takes the keyboard back");
                Post(o => o.InsertPointedReference(reference));
                return;
            }

            ReadActiveCell();
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/selection", ex);
        }
    }

    /// <summary>A cell changed (Ctrl+Enter, paste, undo): re-read the active cell, which may be one of them.</summary>
    private static void OnSheetChange(object sh, Excel.Range target)
    {
        if (_ownSelection || FormulaBarOverlay.EditingAnyThread)
            return;
        try
        {
            ReadActiveCell();
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/change", ex);
        }
    }

    private static void OnSheetActivate(object sh)
    {
        if (FormulaBarOverlay.EditingAnyThread && !_ownSelection)
        {
            // A sheet tab clicked mid-edit (the mouse hook let it through): the overlay is still
            // editing and takes the keyboard back, so the next cell click points on this sheet.
            try
            {
                Logger.Info($"FormulaBar: sheet {(string)((dynamic)sh).Name} activated mid-edit: overlay takes the keyboard back");
            }
            catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
            {
                Logger.Info("FormulaBar: a sheet activated mid-edit: overlay takes the keyboard back");
            }

            Post(o => o.FinishPointing());
            return;
        }

        OnExcelMoved();
    }

    private static void OnWorkbookActivate(Excel.Workbook wb) => OnExcelMoved();

    private static void OnWindowActivate(Excel.Workbook wb, Excel.Window wn) => OnExcelMoved();

    /// <summary>
    ///     The evaluator's hidden sheet doesn't travel with the file or outlive the workbook: it's
    ///     removed before a save and at close, keeping a saved workbook saved. The next evaluation
    ///     adds it again.
    /// </summary>
    private static void OnWorkbookBeforeClose(Excel.Workbook wb, ref bool cancel) => RemoveHiddenSheet(wb);

    private static void OnWorkbookBeforeSave(Excel.Workbook wb, bool saveAsUi, ref bool cancel) => RemoveHiddenSheet(wb);

    private static void RemoveHiddenSheet(Excel.Workbook wb)
    {
        try
        {
            HiddenSheetEvaluator.RemoveFrom(wb);
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/remove hidden sheet", ex);
        }
    }

    private static void OnExcelMoved()
    {
        if (_ownSelection || FormulaBarOverlay.EditingAnyThread)
            return;
        try
        {
            var hwnd = new IntPtr(_app!.Hwnd);
            Post(o => o.SetExcelWindow(hwnd));
            ReadActiveCell();
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/activate", ex);
        }
    }

    /// <summary>Reads the active cell's formula (a constant's text) and shows it. Main thread.</summary>
    private static void ReadActiveCell()
    {
        SourceCell? source = null;
        var text = "";
        string? error = null;
        // Released here: read on every selection change, they'd pile up for the finalizer.
        object? cellObject = null;
        object? wsObject = null;
        object? bookObject = null;
        try
        {
            dynamic? app = _app;
            cellObject = (object?)app?.ActiveCell;
            if (cellObject != null)
            {
                dynamic cell = cellObject;
                wsObject = (object)cell.Worksheet;
                dynamic ws = wsObject;
                bookObject = (object)ws.Parent;
                source = new SourceCell((string)((dynamic)bookObject).Name, (string)ws.Name, (string)cell.Address(false, false));
                text = CellText(cell);
                if ((bool)cell.HasFormula)
                    error = ErrorOf((object?)cell.Value2);
            }
        }
        catch (Exception ex)
        {
            // A chart sheet or no workbook: no active cell.
            Logger.Info($"FormulaBar: no active cell ({ex.Message})");
        }
        finally
        {
            HiddenSheetEvaluator.Release(bookObject);
            HiddenSheetEvaluator.Release(wsObject);
            HiddenSheetEvaluator.Release(cellObject);
        }

        Post(o =>
        {
            o.ShowCell(source, text);
            Results?.SetCellError(source, error);
        });
    }

    /// <summary>A cell's <c>Value2</c> as an error's text (<c>#DIV/0!</c>), or null when it isn't one.</summary>
    internal static string? ErrorOf(object? value2) => value2 is int code ? EvalResult.ErrorTextFor(code) : null;

    /// <summary>The cell as Excel's bar shows it: Formula2, with a constant's <c>'</c> prefix kept. Macro context.</summary>
    private static string CellText(dynamic cell)
    {
        string text = FormulaText(cell.Formula2);
        string prefix = "";
        try
        {
            prefix = (string)cell.PrefixCharacter ?? "";
        }
        catch (COMException)
        {
        }

        return WithPrefix(text, prefix, (bool)cell.HasFormula);
    }

    /// <summary>A text constant entered as <c>'007</c> or <c>'=A1</c> shows (and is written back) with its apostrophe.</summary>
    internal static string WithPrefix(string text, string prefix, bool hasFormula) =>
        !hasFormula && prefix == "'" ? "'" + text : text;

    internal static string FormulaText(object? value) => value switch
    {
        null => "",
        string s => s,
        IFormattable f => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        _ => value.ToString() ?? ""
    };

    // ------------------------------------------------------------ keys and mouse (main thread, inside the hooks)

    private static bool OnOverlayKey(OverlayKey key)
    {
        if (!FormulaBarOverlay.CanTakeKeysAnyThread || _dispatcher is null)
            return false;
        FormulaBarOverlay.Opening();
        FormulaBar.Assist.KeyTrace.Step("key taken", first: true);
        Post(o => o.BeginEdit(key == OverlayKey.Equals ? "=" : null, caretAtEnd: true));
        return true;
    }

    /// <summary>An editing key reached the grid mid-edit: the hook swallowed it; the overlay applies it.</summary>
    private static void OnForwardedKey(ForwardedKey key, string? text) => Post(o => o.ForwardKey(key, text));

    /// <summary>
    ///     Pointing with the mouse (spec 0023, P3): the hook hands over a click or drag on a sheet grid;
    ///     the cell under the pointer (from <c>RangeFromPoint</c> of the window clicked, screen pixels)
    ///     becomes a reference typed in the overlay, qualified with its sheet or workbook when it isn't
    ///     the edited cell's. A drag types the range from where it started, replacing the reference
    ///     as it grows. Excel's selection doesn't move. Returns whether a cell was pointed at: only
    ///     then does the hook swallow the click.
    /// </summary>
    private static bool OnPointer(PointerPhase phase, int x, int y, IntPtr grid)
    {
        try
        {
            if (phase == PointerPhase.Up)
            {
                _anchor = null;
                _anchorWindow = null;
                _lastPointed = null;
                Post(o => o.FinishPointing());
                return true;
            }

            if (FormulaBarOverlay.EditSourceAnyThread is not { } source || _app is null)
                return false;

            if (phase == PointerPhase.Down || _anchorWindow is null)
                _anchorWindow = WindowOf(grid);
            if (_anchorWindow is null)
                return false;

            dynamic window = _anchorWindow;
            object? hit = window.RangeFromPoint(x, y);
            if (hit is null || !IsRange(hit))
            {
                if (phase == PointerPhase.Down)
                    Logger.Info($"FormulaBar/pointer: down at ({x},{y}): no cell under it");
                return false;
            }

            // A click on the tab strip or a scroll bar can hit-test to a cell hidden under it.
            if (phase == PointerPhase.Down && !InVisibleCells(window, hit))
            {
                Logger.Info($"FormulaBar/pointer: down at ({x},{y}) hit {((dynamic)hit).Address(false, false)} outside the visible cells (tab strip or scroll bar)");
                return false;
            }

            if (phase == PointerPhase.Down || _anchor is null)
            {
                _anchor = hit;
                _lastPointed = null;
            }

            dynamic anchor = _anchor;
            dynamic ws = anchor.Worksheet;
            dynamic range = phase == PointerPhase.Down ? anchor : ws.Range[anchor, hit];
            string address = range.Address(false, false);
            var reference = PointingText.FormatReference(address, (string)ws.Parent.Name, (string)ws.Name,
                source.Workbook, source.Sheet);
            if (reference != _lastPointed)
            {
                _lastPointed = reference;
                Post(o => o.InsertPointedReference(reference));
            }

            return true;
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/pointer", ex);
            return false;
        }
    }

    /// <summary>
    ///     The Excel window a grid window belongs to: the one whose <c>Hwnd</c> (its <c>XLMAIN</c>) is
    ///     the grid's top-level window, so a click in another workbook's window points there. The
    ///     active window when none matches.
    /// </summary>
    private static object? WindowOf(IntPtr grid)
    {
        dynamic app = _app!;
        var root = FormulaBarNative.TopLevelOf(grid);
        if (root != IntPtr.Zero)
        {
            foreach (var w in app.Windows)
            {
                try
                {
                    if (new IntPtr((int)((dynamic)w).Hwnd) == root)
                        return w;
                }
                catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
                {
                    // A window without an Hwnd (older Excel): fall back below.
                }
            }
        }

        return app.ActiveWindow;
    }

    /// <summary>The cell is in a pane's visible range; true when that can't be told.</summary>
    private static bool InVisibleCells(dynamic window, object hit)
    {
        try
        {
            // By index: foreach over Panes through dynamic fails (InvalidCastException to IEnumerable).
            dynamic app = _app!;
            dynamic panes = window.Panes;
            int count = panes.Count;
            for (var i = 1; i <= count; i++)
            {
                dynamic pane = panes.Item(i);
                object? visible = pane.VisibleRange;
                if (visible is not null && app.Intersect(visible, hit) is not null)
                    return true;
            }

            return false;
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/visible cells", ex);
            return true;
        }
    }

    /// <summary>RangeFromPoint gives a Shape over a picture or chart: only a Range points.</summary>
    private static bool IsRange(object hit)
    {
        try
        {
            dynamic d = hit;
            _ = (string)d.Address(false, false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    // ------------------------------------------------------------ commit and cancel (from the window thread)

    private static void OnCommitRequested(string text, SourceCell source, CommitMove move) =>
        ExcelAsyncUtil.QueueAsMacro(() =>
        {
            if (!ExcelGate.Allows("a commit"))
                return;
            _ownSelection = true;
            try
            {
                var cell = Resolve(source);
                if (cell is null)
                {
                    Post(o => o.CommitFailed($"{source.Sheet}!{source.Address} is no longer there (its workbook or sheet was closed or renamed)."));
                    return;
                }

                SelectIfMoved(cell, source);
                try
                {
                    cell.Formula2 = text;
                }
                catch (COMException ex)
                {
                    Logger.Info($"FormulaBar: Excel refused the formula for {source} ({ex.Message})");
                    var message = RejectionMessage(text);
                    Post(o => o.CommitFailed(message));
                    return;
                }

                string stored = CellText(cell);
                Post(o => o.CommitSucceeded(stored));
                MoveAfterEnter(cell, move);
            }
            catch (Exception ex)
            {
                Logger.Error("FormulaBar/commit", ex);
                var message = $"The formula couldn't be written: {ex.Message}";
                Post(o => o.CommitFailed(message));
            }
            finally
            {
                _ownSelection = false;
            }
        });

    private static void OnCancelRequested(SourceCell source, CommitMove move) =>
        ExcelAsyncUtil.QueueAsMacro(() =>
        {
            if (!ExcelGate.Allows("a cancel"))
                return;
            _ownSelection = true;
            try
            {
                if (Resolve(source) is { } cell)
                {
                    SelectIfMoved(cell, source);
                    MoveAfterEnter(cell, move);
                }
            }
            catch (Exception ex)
            {
                Logger.Error("FormulaBar/cancel", ex);
            }
            finally
            {
                _ownSelection = false;
            }
        });

    // Excel's XlDirection values (MoveAfterReturnDirection).
    internal const int XlDown = -4121;
    internal const int XlUp = -4162;
    internal const int XlToRight = -4161;
    internal const int XlToLeft = -4159;

    /// <summary>
    ///     The step Enter takes from the written cell (rows, columns): Excel's own
    ///     <c>MoveAfterReturn</c> / <c>MoveAfterReturnDirection</c>, reversed for Shift+Enter; none
    ///     for <see cref="CommitMove.Stay"/> or when Excel's option is off. Pure.
    /// </summary>
    internal static (int Rows, int Columns) EnterStep(CommitMove move, bool excelMoves, int direction)
    {
        if (move == CommitMove.Stay || !excelMoves)
            return (0, 0);
        var (r, c) = direction switch
        {
            XlUp => (-1, 0),
            XlToRight => (0, 1),
            XlToLeft => (0, -1),
            _ => (1, 0)
        };
        return move == CommitMove.Previous ? (-r, -c) : (r, c);
    }

    /// <summary>
    ///     After Enter (spec 0023): selects the next cell as
    ///     Excel's Enter would, and shows it. Nothing at the sheet's edge. Macro context, inside
    ///     <c>_ownSelection</c>.
    /// </summary>
    private static void MoveAfterEnter(dynamic cell, CommitMove move)
    {
        if (move == CommitMove.Stay)
            return;
        var fetched = new List<object?>(); // every COM object fetched here, released at the end
        T Keep<T>(T o)
        {
            fetched.Add(o);
            return o;
        }

        try
        {
            dynamic app = _app ?? (Excel.Application)ExcelDnaUtil.Application;
            bool excelMoves = true;
            int direction = XlDown;
            try
            {
                excelMoves = (bool)app.MoveAfterReturn;
                direction = (int)app.MoveAfterReturnDirection;
            }
            catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
            {
                // Can't read Excel's option: down, as its default.
            }

            var (dr, dc) = EnterStep(move, excelMoves, direction);
            if (dr == 0 && dc == 0)
                return;
            int row = cell.Row;
            int column = cell.Column;
            dynamic sheet = Keep((object)cell.Worksheet);
            bool RowHidden(int r) => (bool)((dynamic)Keep((object)((dynamic)Keep((object)sheet.Rows))[r])).Hidden;
            bool ColumnHidden(int c) => (bool)((dynamic)Keep((object)((dynamic)Keep((object)sheet.Columns))[c])).Hidden;

            // A block selected around the cell: Enter moves within it, as Excel's does. Other
            // selections (several areas, merged cells in it) stay on the cell. A merged cell alone
            // selects its whole merge area: that's the one-cell case below.
            var merge = BoxOf(Keep((object)cell.MergeArea), o => Keep(o));
            dynamic selection = Keep((object?)app.Selection)!;
            dynamic areas = Keep((object)selection.Areas);
            if ((int)areas.Count != 1)
                return;
            var box = BoxOf((object)selection, o => Keep(o));
            if (box != merge)
            {
                if (selection.MergeCells is not false)
                    return;
                var inBlock = EnterSteps.NextInSelection(row, column, dr, dc, box, (r, c) => RowHidden(r) || ColumnHidden(c));
                if (inBlock is not { } b)
                    return;
                dynamic target = Keep((object)sheet.Cells[b.Row, b.Column]);
                if (!CanSelect(sheet, target))
                    return;
                target.Activate(); // keeps the block selected
                ReadActiveCell();
                return;
            }

            // From the edge of a merged area, over hidden rows or columns.
            if (EnterSteps.Next(row, column, dr, dc, merge, RowHidden, ColumnHidden) is not { } next)
                return;
            dynamic nextCell = Keep((object)sheet.Cells[next.Row, next.Column]);
            if (!CanSelect(sheet, nextCell))
                return;
            nextCell.Select();
            ReadActiveCell();
        }
        catch (Exception ex)
        {
            // A protected sheet refusing the selection, or anything else: the selection stays.
            Logger.Error("FormulaBar/move after Enter", ex);
        }
        finally
        {
            for (var i = fetched.Count - 1; i >= 0; i--)
                HiddenSheetEvaluator.Release(fetched[i]);
        }
    }

    /// <summary>A range's rows and columns as a box, releasing what it fetches through <paramref name="keep" />.</summary>
    private static CellBox BoxOf(object rangeObject, Func<object?, object?> keep)
    {
        dynamic range = rangeObject;
        int top = range.Row;
        int left = range.Column;
        int rows = ((dynamic)keep((object)range.Rows)!).Count;
        int columns = ((dynamic)keep((object)range.Columns)!).Count;
        return new CellBox(top, left, top + rows - 1, left + columns - 1);
    }

    private const int XlNoSelection = -4142;
    private const int XlUnlockedCells = 1;

    /// <summary>A protected sheet lets the cell be selected (else Enter stays, where Excel would hunt for an unlocked one).</summary>
    private static bool CanSelect(dynamic sheet, dynamic target)
    {
        if (!(bool)sheet.ProtectContents)
            return true;
        int mode = sheet.EnableSelection;
        if (mode == XlNoSelection)
            return false;
        return mode != XlUnlockedCells || target.Locked is false;
    }

    /// <summary>
    ///     What the status strip says when Excel refuses a formula: Excel gives no reason over COM,
    ///     so the bracket and shape check says what it can.
    /// </summary>
    internal static string RejectionMessage(string text)
    {
        const string Tail = " Fix it and press Enter, or Esc to discard.";
        try
        {
            var problem = FormulaChecker.Check(text).Problems.FirstOrDefault(p =>
                !p.IsNote && p.Kind is not (FormulaProblemKind.UnknownName or FormulaProblemKind.NotLoaded
                    or FormulaProblemKind.UnknownReference or FormulaProblemKind.More));
            if (problem is not null)
                return $"Excel didn't accept the formula: {problem.Message}{Tail}";
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/reject message", ex);
        }

        return "Excel didn't accept the formula." + Tail;
    }

    /// <summary>The source cell's range, or null when its workbook or sheet is gone. Macro context.</summary>
    private static dynamic? Resolve(SourceCell source)
    {
        try
        {
            dynamic app = _app ?? (Excel.Application)ExcelDnaUtil.Application;
            dynamic ws = app.Workbooks[source.Workbook].Worksheets[source.Sheet];
            return ws.Range[source.Address];
        }
        catch (COMException)
        {
            return null;
        }
    }

    /// <summary>Puts Excel's selection back on the cell if pointing moved it. Macro context.</summary>
    private static void SelectIfMoved(dynamic cell, SourceCell source)
    {
        dynamic app = _app ?? (Excel.Application)ExcelDnaUtil.Application;
        dynamic active = app.ActiveCell;
        if (active != null)
        {
            dynamic ws = active.Worksheet;
            if ((string)ws.Parent.Name == source.Workbook && (string)ws.Name == source.Sheet
                                                         && (string)active.Address(false, false) == source.Address)
                return;
        }

        dynamic sheet = cell.Worksheet;
        sheet.Parent.Activate();
        sheet.Activate();
        cell.Select();
    }

    /// <summary>
    ///     Ctrl+Shift+R reached Excel (Names' OnKey) while the overlay edits, the grid holding the
    ///     keyboard (after pointing): the editor takes the keyboard back and renames the LET name at
    ///     its caret, as if the key had been pressed there. Any thread. True when the overlay edits.
    /// </summary>
    internal static bool RenameInEditorIfEditing()
    {
        if (!_started || !FormulaBarOverlay.EditingAnyThread)
            return false;
        Post(_ => TextCommands?.RenameFromExcel());
        return true;
    }

    /// <summary>Runs <paramref name="action"/> on the overlay, on its thread, without waiting.</summary>
    private static void Post(Action<FormulaBarOverlay> action) =>
        _dispatcher?.BeginInvoke(new Action(() =>
        {
            try
            {
                if (Overlay is { } overlay)
                    action(overlay);
            }
            catch (Exception ex)
            {
                Logger.Error("FormulaBar/overlay", ex);
            }
        }));
}
