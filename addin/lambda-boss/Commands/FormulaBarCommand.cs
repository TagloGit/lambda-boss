using System.Runtime.InteropServices;
using System.Windows.Threading;

using ExcelDna.Integration;

using LambdaBoss.Common;
using LambdaBoss.FormulaBar;
using LambdaBoss.FormulaBar.Debugger;
using LambdaBoss.FormulaBar.Editor;
using LambdaBoss.FormulaBar.Evaluation;
using LambdaBoss.FormulaBar.OnSheet;
using LambdaBoss.FormulaBar.Options;
using LambdaBoss.FormulaBar.Results;
using LambdaBoss.FormulaBar.Undo;

using Excel = Microsoft.Office.Interop.Excel;

namespace LambdaBoss.Commands;

/// <summary>
///     Wires the formula bar POC's editor surface (spec 0023, #543, Labs switch <c>formulabar</c>) to
///     Excel: creates the <see cref="FormulaBarOverlay"/> on the add-in's WPF thread, feeds it the
///     active cell from Excel's selection events, turns a selection made while editing into a
///     pointed reference, installs the F2 / <c>=</c> key hook, and writes a committed formula through
///     Excel's own edit (<see cref="ExcelEditCommit"/>) or with <c>Formula2</c>. Nothing runs while
///     the switch is off.
///     <para>
///         Excel's thread never waits on the WPF thread (only <c>BeginInvoke</c>): the overlay is owned
///         by <c>XLMAIN</c>, so the two threads' input is linked and a synchronous call could deadlock.
///     </para>
/// </summary>
internal static partial class FormulaBarCommand
{
    private static Excel.Application? _app;
    private static volatile bool _started;
    private static volatile Dispatcher? _dispatcher; // null until the window thread runs
    private static int _starts; // which start this is: one overtaken by Stop makes no overlay

    /// <summary>True while our own macro moves Excel's selection, so it isn't read as pointing.</summary>
    private static bool _ownSelection;

    /// <summary>How the overlay treats the active cell, as last read (main thread).</summary>
    private static CellView _view = CellView.Excels;

    /// <summary>A read of the active cell is waiting for Excel to have a moment (main thread).</summary>
    private static UIntPtr _readTimer;

    /// <summary>The cell of an edit that opened while another cell was active (main thread).</summary>
    private static SourceCell? _wrongCell;
    private static bool _isWrongBook; // it is in another workbook than the one it was typed in

    private static TimerProc? _readProc; // kept alive while the timer runs

    /// <summary>What was selected when the edit began: Ctrl+Enter writes into all of it (main thread).</summary>
    private static (SourceCell Source, string Address)? _editSelection;

    /// <summary>The Excel window the edit began in (main thread).</summary>
    private static IntPtr _editWindow;

    /// <summary>The feature started at some point this session (its RCWs may be waiting for the finalizer).</summary>
    private static bool _everStarted;

    /// <summary>For the shutdown log: what <see cref="Stop"/> released.</summary>
    private static int _sinksRemoved;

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
            _app.ProtectedViewWindowActivate += OnProtectedViewActivate;
            _app.ProtectedViewWindowDeactivate += OnProtectedViewDeactivate;
            _app.WorkbookBeforeClose += OnWorkbookBeforeClose;
            _app.WorkbookBeforeSave += OnWorkbookBeforeSave;
            FormulaBarKeyHook.Install(OnOverlayKey, OnForwardedKey);
            FormulaBarMouseHook.Install(OnPointer);
            KeyGate.Tell = message => Post(o => o.TellOfKeys(message));
            KeyGate.OnOverlay = takeKeyboard => Post(o =>
            {
                if (takeKeyboard)
                    o.TakeKeyboardBack();
                KeyGate.LookSoon();
            });
            KeyGate.Install(excelThread: true); // last, so it comes before the other keyboard hooks

            _namesWarmed = false;
            _warmUp = null;
            Precompile.Start(typeof(FormulaBarCommand), typeof(FormulaBarOverlay), typeof(FormulaBarTheme), typeof(OverlayGeometry), typeof(KeyGate), typeof(CommitKeys),
                typeof(FormulaBar.Assist.FormulaBarAssist), typeof(FormulaBar.Assist.WorkbookNames), typeof(FormulaBar.Commands.FormulaBarTextCommands),
                typeof(FormulaBarResults), typeof(FormulaBarDebugger),
                typeof(ExcelEditCommit), typeof(EditCommit), typeof(ClipboardKeeper), typeof(CommitRoute), typeof(CommitCheck), typeof(StepTimes),
                typeof(DialogText), typeof(DirectUndo), typeof(GateKeeper), typeof(EnterSteps), typeof(FormulaBarKeyHook), typeof(FormulaBarNative));

            var xlMain = new IntPtr(_app.Hwnd);
            var start = ++_starts;
            // From the thread pool: creating the window thread can take seconds, and Excel's thread never
            // waits for it. Until the overlay is there, a formula is Excel's own.
            _ = Task.Run(() => OnWindowThread(d =>
            {
                _dispatcher = d;
                d.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        if (!_started || start != Volatile.Read(ref _starts))
                            return;
                        var overlay = new FormulaBarOverlay();
                        overlay.CommitRequested += OnCommitRequested;
                        overlay.CloseRequested += OnCloseRequested;
                        overlay.CancelRequested += OnCancelRequested;
                        overlay.Pointing = new FormulaBar.OnSheet.GridPointing(overlay);
                        overlay.EditStarted += (_, _) => ExcelAsyncUtil.QueueAsMacro(NoteEditSelection);
                        KeyGate.Install(excelThread: false);
                        SlowWork.Watch(d);
                        Overlay = overlay;
                        Results = new FormulaBarResults(overlay);
                        Debugger = new FormulaBarDebugger(overlay, Results);
                        overlay.Start(xlMain);
                        ExcelAsyncUtil.QueueAsMacro(() =>
                        {
                            if (_started)
                                ReadActiveCell();
                        });
                        var assist = FormulaBar.Assist.FormulaBarAssist.Attach(overlay);
                        TextCommands = FormulaBar.Commands.FormulaBarTextCommands.Attach(overlay, Results, assist);
                        d.BeginInvoke(new Action(() => WarmUp(overlay, assist)), DispatcherPriority.Background);
                    }
                    catch (Exception ex)
                    {
                        Logger.Error("FormulaBar.Start/overlay", ex);
                    }
                }));
            }));

            FormulaBarOptions.Changed += OnOptionsChanged;
            Logger.Info("FormulaBar: started");
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar.Start", ex);
            Stop();
        }
    }

    private static void OnWindowThread(Action<Dispatcher> action)
    {
        try
        {
            ShowLambdaPopupCommand.InvokeOnWindowThread(action);
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar.Start/window thread", ex);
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
    /// <param name="unloading">
    ///     The code goes next, with Excel still running: waits for the overlay's windows to close. The thread's
    ///     shutdown drops what is still queued, and windows left behind, owned by Excel's, share its input.
    /// </param>
    internal static void Stop(bool unloading = false)
    {
        if (!_started)
            return;
        _started = false;
        FormulaBarOptions.Changed -= OnOptionsChanged;
        StopReadTimer();
        StopWarmUp();
        FormulaBarKeyHook.Uninstall();
        FormulaBarMouseHook.Uninstall();
        ExcelEditCommit.Abandon();
        SaveHold.Forget();
        KeyGate.Uninstall();
        ClipboardKeeper.Shutdown();
        if (_app != null)
        {
            // One at a time: a handler that was never added (a failed start) mustn't stop the rest.
            _sinksRemoved = 0;
            Unsubscribe(() => _app.SheetSelectionChange -= OnSheetSelectionChange);
            Unsubscribe(() => _app.SheetChange -= OnSheetChange);
            Unsubscribe(() => _app.SheetActivate -= OnSheetActivate);
            Unsubscribe(() => _app.WorkbookActivate -= OnWorkbookActivate);
            Unsubscribe(() => _app.WindowActivate -= OnWindowActivate);
            Unsubscribe(() => _app.ProtectedViewWindowActivate -= OnProtectedViewActivate);
            Unsubscribe(() => _app.ProtectedViewWindowDeactivate -= OnProtectedViewDeactivate);
            Unsubscribe(() => _app.WorkbookBeforeClose -= OnWorkbookBeforeClose);
            Unsubscribe(() => _app.WorkbookBeforeSave -= OnWorkbookBeforeSave);
        }

        _app = null;
        EndDrag();

        // Detach the overlay from XLMAIN now, from this thread: a window owned across threads can't
        // be destroyed with its owner, and Excel is about to destroy XLMAIN.
        var hwnd = FormulaBarOverlay.HandleAnyThread;
        if (hwnd != IntPtr.Zero)
        {
            try
            {
                GiveKeyboardBack(hwnd);
                FormulaBarNative.ShowWindowAsync(hwnd, FormulaBarNative.SwHide);
                FormulaBarNative.SetOwner(hwnd, IntPtr.Zero);
            }
            catch (Exception ex)
            {
                Logger.Error("FormulaBar.Stop/detach", ex);
            }
        }

        var closing = _dispatcher?.BeginInvoke(new Action(() =>
        {
            if (unloading)
                FormulaBarNative.DetachOwnWindows();
            // Timers first: a tick after the switch is off mustn't queue an evaluation.
            Debugger?.Shutdown();
            Results?.Shutdown();
            Overlay?.Shutdown();
            Overlay = null;
            Results = null;
            Debugger = null;
            TextCommands = null;
        }));
        // The one time Excel's thread waits for the overlay's, so with a limit.
        if (unloading && closing?.Wait(TimeSpan.FromMilliseconds(UnloadWaitMs)) is { } status and not DispatcherOperationStatus.Completed)
            Logger.Info($"FormulaBar: its windows aren't closed after {UnloadWaitMs} ms ({status})");

        Logger.Info("FormulaBar: stopped");
    }

    private const int UnloadWaitMs = 2000;

    /// <summary>
    ///     The overlay has the keyboard: its Excel window gets it, before the overlay goes. Otherwise Windows
    ///     picks a window, perhaps another program's. Not when Settings, a dialog or another program has it.
    /// </summary>
    private static void GiveKeyboardBack(IntPtr overlay)
    {
        if (FormulaBarNative.GetForegroundWindow() != overlay)
            return;
        var excel = FormulaBarNative.RootOwnerOf(overlay);
        if (excel == overlay || !FormulaBarNative.IsWindowVisible(excel) || ExcelEditCommit.HasDialog(excel))
            return;
        if (!ExcelEditCommit.FocusGrid(excel))
            Logger.Info("FormulaBar: stopping, the sheet didn't get the keyboard");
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
                        + "Excel gate closed "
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
        if (_ownSelection || ExcelEditCommit.IsRunning)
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
                var open = GridPointing.LiveAnyThread || GridPointing.SpotAnyThread == PointSpot.Open;
                Logger.Info($"FormulaBar: selection changed mid-edit to {reference}: {(open ? "pointed" : "no place for a reference")}, overlay takes the keyboard back");
                if (open)
                    Post(o => o.InsertPointedReference(reference));
                else
                    Post(o => o.FinishPointing());
                return;
            }

            ReadSoon();
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/selection", ex);
        }
    }

    /// <summary>A cell changed (Ctrl+Enter, paste, undo): re-read the active cell, which may be one of them.</summary>
    private static void OnSheetChange(object sh, Excel.Range target)
    {
        if (ExcelEditCommit.IsRunning)
            ExcelEditCommit.NoteChange();
        if (_ownSelection || FormulaBarOverlay.EditingAnyThread)
            return;
        try
        {
            ReadSoon();
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/change", ex);
        }
    }

    private static void OnSheetActivate(object sh)
    {
        if (ExcelEditCommit.IsRunning)
        {
            return; // the commit goes back to its own sheet
        }

        if (FormulaBarOverlay.EditingAnyThread && !_ownSelection)
        {
            // Another sheet came up mid-edit some other way than a tab click (which never reaches
            // Excel): the overlay is still editing and takes the keyboard back.
            FreshPointing();
            _sheetSwitched = true;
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

    private static void OnProtectedViewActivate(Excel.ProtectedViewWindow window) => OnExcelMoved();

    // Excel still counts it as the active one during the event.
    private static void OnProtectedViewDeactivate(Excel.ProtectedViewWindow window) => ExcelAsyncUtil.QueueAsMacro(OnExcelMoved);

    /// <summary>A file in Protected View is in front: Excel gives no cell for it, and nothing can be edited.</summary>
    private static bool InProtectedView()
    {
        object? window = null;
        try
        {
            window = _app?.ActiveProtectedViewWindow;
            return window is not null;
        }
        catch (COMException)
        {
            return false;
        }
        finally
        {
            HiddenSheetEvaluator.Release(window);
        }
    }

    /// <summary>
    ///     The evaluator's hidden sheet doesn't travel with the file or outlive the workbook: it's
    ///     removed before a save and at close, keeping a saved workbook saved. The next evaluation
    ///     adds it again.
    /// </summary>
    private static void OnWorkbookBeforeClose(Excel.Workbook wb, ref bool cancel)
    {
        if (cancel)
            return;
        if (HoldsClose(wb))
        {
            cancel = true;
            return;
        }

        if (FormulaBarOverlay.EditSourceAnyThread?.Workbook is { } book && book == wb.Name)
            SaveHold.NoteClosing(FormulaBarOverlay.TypedAtAnyThread);
        ExcelEditCommit.NoteClosingOrSaving();
        RemoveHiddenSheet(wb);
    }

    private static readonly CloseHold CloseHold = new();

    /// <summary>The formula entered last is for this workbook and not in yet: see <see cref="CloseHold" />.</summary>
    private static bool HoldsClose(Excel.Workbook wb)
    {
        try
        {
            var goingIn = FormulaBarOverlay.GoingInAnyThread || KeyGate.IsTypingOnItsWay;
            var typed = !FormulaBarOverlay.CommittingAnyThread
                        && (FormulaBarOverlay.HasTypedAnyThread || (FormulaBarOverlay.EditingAnyThread && KeyGate.IsOverlayAtKey));
            if (!goingIn && !typed)
                return false;
            // No edit yet: the keys kept are for the cell in front. Never ask for it while Excel is editing.
            var book = FormulaBarOverlay.EditSourceAnyThread?.Workbook ?? (FormulaBarKeyHook.IsExcelReady() ? ActiveSource()?.Workbook : null);
            if (book is null)
                Logger.Info($"FormulaBar: a workbook is closed while keys are on their way, and nobody can tell for which (Excel ready: {FormulaBarKeyHook.IsExcelReady()})");
            if (book != wb.Name)
                return false;
            var (usersOwn, endsSession, now) = (KeyGate.CanUserHaveClosedSince(FormulaBarOverlay.BeganAtAnyThread), FormulaBarNative.IsSessionEnding, Environment.TickCount);
            if (!goingIn)
            {
                if (!CloseHold.HoldsEdit(endsSession, typed, FormulaBarOverlay.TypedAtAnyThread, KeyGate.IsKeyRepeating, now))
                    return false;
                Logger.Info("FormulaBar: the workbook was closed during an edit: it stays open");
                Post(o => o.GoOnEditing("This formula isn't in its cell yet, so the workbook stays open. Enter to put it in, Esc to discard; closing again discards it too."));
                return true;
            }

            var (entered, enter) = (FormulaBarOverlay.EnteredAtAnyThread, KeyGate.EnterAt);
            if (!CloseHold.Holds(usersOwn, endsSession, goingIn, unchecked(enter - entered) > 0 ? enter : entered, now))
                return false;
            Logger.Info("FormulaBar: the workbook was closed before the formula was in: it stays open");
            Post(o => o.Tell("What you typed isn't in its cell yet, so the workbook stays open. Close it again once it is."));
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/hold a close", ex);
            return false;
        }
    }

    private static void OnWorkbookBeforeSave(Excel.Workbook wb, bool saveAsUi, ref bool cancel)
    {
        if (!cancel && HoldsSave(wb))
        {
            cancel = true;
            return;
        }

        ExcelEditCommit.NoteClosingOrSaving();
        RemoveHiddenSheet(wb);
    }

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
        if (_app is null || _ownSelection || ExcelEditCommit.IsRunning)
            return;
        try
        {
            var stay = InProtectedView();
            Post(o => o.StayAway(stay));
            if (stay)
                return;
            var hwnd = new IntPtr(_app.Hwnd);
            if (FormulaBarOverlay.EditingAnyThread)
            {
                Post(o => o.FollowMidEdit(hwnd));
                return;
            }

            Post(o => o.SetExcelWindow(hwnd));
            ReadSoon();
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/activate", ex);
        }
    }

    /// <summary>
    ///     Reads the active cell once Excel's queue is empty: a timer message comes last, so a held
    ///     arrow key moves at Excel's own speed and only the cells it rests on are read. Main thread.
    /// </summary>
    private static void ReadSoon()
    {
        if (_readTimer != UIntPtr.Zero)
            return;
        _readProc ??= OnReadTimer;
        _readTimer = SetTimer(IntPtr.Zero, UIntPtr.Zero, 10, _readProc);
        if (_readTimer == UIntPtr.Zero)
            ReadActiveCell();
    }

    private static void OnReadTimer(IntPtr hwnd, uint msg, UIntPtr id, uint time)
    {
        StopReadTimer();
        if (!_started)
            return;
        if (!FormulaBarOverlay.EditingAnyThread && !ExcelEditCommit.IsRunning && FormulaBarKeyHook.IsExcelReady())
            ReadActiveCell();
        else
            // Typing began. Look again until it ends: Esc gives no event, and the bar still shows the last cell.
            _readTimer = SetTimer(IntPtr.Zero, UIntPtr.Zero, 50, _readProc!);
    }

    private static void StopReadTimer()
    {
        if (_readTimer != UIntPtr.Zero)
            KillTimer(IntPtr.Zero, _readTimer);
        _readTimer = UIntPtr.Zero;
    }

    /// <summary>An option changed: which cells are covered may have, or where an open edit goes. Any thread.</summary>
    private static void OnOptionsChanged() =>
        ExcelAsyncUtil.QueueAsMacro(() =>
        {
            if (!_started || !ExcelGate.Allows("the options"))
                return;
            if (FormulaBarOverlay.EditingAnyThread)
                PlaceEdit();
            else
                ReadActiveCell();
        });

    /// <summary>Reads the active cell's formula (a constant's text) and shows it. Main thread.</summary>
    private static void ReadActiveCell()
    {
        StopReadTimer();
        SourceCell? source = null;
        var view = CellView.Excels;
        var text = "";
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
                var hasFormula = (bool)cell.HasFormula;
                var spills = cell.HasSpill is true;
                var spilled = spills && !hasFormula;
                view = CellViews.Of(hasFormula, spilled, !spills && cell.HasArray is true,
                    FormulaBarOptions.Is(FormulaBarOptions.ShowFor, "all"));
                text = spilled ? AnchorText(cell) : CellText(cell);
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

        if (source is not null && !_namesWarmed)
        {
            _namesWarmed = true;
            WarmUpReads(source);
        }

        _view = view;
        Post(o => o.ShowCell(source, text, view));
    }

    /// <summary>The formula whose spill fills this cell.</summary>
    private static string AnchorText(dynamic cell)
    {
        object? anchor = null;
        try
        {
            anchor = (object?)cell.SpillParent;
            return anchor is null ? CellText(cell) : CellText((dynamic)anchor);
        }
        finally
        {
            HiddenSheetEvaluator.Release(anchor);
        }
    }

    private static bool _namesWarmed;

    /// <summary>
    ///     What an edit reads from Excel, read once as soon as there's a workbook: the first time takes
    ///     over 100 ms even with no names, and Excel's thread would hold the first edit's keys meanwhile.
    /// </summary>
    private static void WarmUpReads(SourceCell source) =>
        FormulaBar.Assist.WorkbookNames.Read(source.Workbook, parts =>
        {
            try
            {
                if (parts is null)
                    return;
                FormulaBar.Assist.FormulaBarAssist.NamesFrom(source, parts);
                SelectionAddress();
                FormulaBar.Assist.FormulaBarAssist.ReadFormulasOnce(source.Workbook);
            }
            catch (Exception ex)
            {
                Logger.Info($"FormulaBar: reading ahead failed ({ex.Message})");
            }
            finally
            {
                StartWarmUp();
            }
        });

    /// <summary>The cell as Excel's bar shows it: Formula2, with a constant's <c>'</c> prefix kept. Macro context.</summary>
    internal static string CellText(dynamic cell)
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

    private static int _openings;

    private static bool OnOverlayKey(OverlayKey key)
    {
        if (key == OverlayKey.Options)
        {
            if (_dispatcher is null)
                return false;
            Post(o => o.ToggleOptions());
            return true;
        }

        var excelWindow = FormulaBarNative.ForegroundExcelMain();
        if (!FormulaBarOverlay.CanTakeKeysAnyThread || _dispatcher is null)
            return false;
        StepTimes.Opening.Start(StepTimes.MessageAge);
        // No window is in front for a moment during a switch. The sheet with the keyboard is there, or the key wouldn't be.
        var typedIn = excelWindow != IntPtr.Zero ? excelWindow : FormulaBarNative.TopLevelOf(FormulaBarNative.GetFocus());
        if (!IsCellInFront(typedIn))
        {
            KeyGate.Log($"FormulaBar: {key} left to Excel: its active cell isn't in the workbook in front yet");
            return false;
        }

        var awakeAgo = FormulaBarOverlay.AwakeAgoAnyThread;
        var reading = System.Diagnostics.Stopwatch.StartNew();
        ReadActiveCell(); // always: whatever the bar shows, the edit is of the active cell
        reading.Stop();
        StepTimes.Opening.Step("cell read");
        if (!CellsSelected())
            return false; // a shape or chart: F2 and = are about it
        if (key == OverlayKey.F2 && (_view != CellView.Covered || FormulaBarOptions.Is(FormulaBarOptions.OpenWith, "click")))
            return false; // Excel's own F2
        PlaceEdit();
        // Typed on at once, =SUM( would put SUM( on the sheet: keep it until the overlay has the keyboard.
        KeyGate.Hold();
        var opening = new Opening();
        FormulaBarOverlay.Opening(opening, typedIn);
        FormulaBarKeyHook.LeaveNextToExcel = false;
        StepTimes.Opening.Step("key taken");
        Post(o =>
        {
            StepTimes.Opening.Step("overlay's turn");
            if (!opening.Start())
                return; // too late: Excel has the keys
            var opened = false;
            try
            {
                opened = o.BeginEdit(key == OverlayKey.Equals ? "=" : null, caretAtEnd: true, opening) && o.HasKeyboard;
                if (opened)
                    opening.Opened();
            }
            finally
            {
                if (!opened)
                {
                    try
                    {
                        o.CancelOpening();
                    }
                    finally
                    {
                        opening.Fail(); // only now: Excel goes on at once
                    }
                }
            }
        });
        KeyGate.ReleaseOnce(() => opening.IsSettled, release =>
        {
            FormulaBarOverlay.Opened();
            // The figures for when to leave an edit to Excel.
            KeyGate.Log(FormattableString.Invariant(
                $"FormulaBar: opening {++_openings} ({key}, {(opening.IsOpen ? "open" : "given up")}): editor's thread last ran {awakeAgo} ms before, cell read in {reading.Elapsed.TotalMilliseconds:0.0} ms, {opening.Times}"));
            if (opening.IsOpen)
            {
                StepTimes.Opening.Step("Excel sees it open");
                Post(_ =>
                {
                    StepTimes.Opening.Step("keys let go");
                    release();
                    StepTimes.Opening.Step("played back");
                    if (KeyGate.IsIdle) // no key was kept: from here on it's the user who takes the time
                        LogIfSlow("open");
                });
                return;
            }

            // All Excel's then, as if there were no overlay: its grid, the key itself, and the rest.
            Logger.Info($"FormulaBar: the overlay didn't open for {key}: left to Excel");
            LogIfSlow("given up");
            KeyGate.TurnBack();
            if (KeyGate.IsOurs(FormulaBarNative.GetForegroundWindow()))
                ExcelEditCommit.FocusGrid(excelWindow);
            if (!opening.TookKeyboard)
            {
                ToExcel(release);
                return;
            }

            // Some keys may still wait for the overlay: it takes those first.
            var taken = false;
            _dispatcher?.BeginInvoke(DispatcherPriority.Background, new Action(() => Volatile.Write(ref taken, true)));
            KeyGate.ReleaseOnce(() => Volatile.Read(ref taken) && _caughtUp == _clicksKept, ToExcel);
        });

        void ToExcel(Action release)
        {
            FormulaBarKeyHook.LeaveNextToExcel = true;
            KeyGate.PutBack((ushort)(key == OverlayKey.F2 ? OverlayKeys.VkF2 : FormulaBarNative.VkKeyScan('=') & 0xFF));
            release();
        }

        return true;
    }

    private static void LogIfSlow(string how)
    {
        if (StepTimes.Opening.End(how, over: StepTimes.SlowMs) is { } times)
            KeyGate.Log($"FormulaBar: slow to open: {times}");
    }

    /// <summary>An editing key reached the grid mid-edit: the hook swallowed it; the overlay applies it.</summary>
    private static readonly ForwardedKeys Forwarded = new();

    private static void OnForwardedKey(ForwardedKey key, string? text, int vk) => Post(_ => Forwarded.Add(() =>
    {
        try
        {
            if (Overlay is not { } o)
                return;
            if (key == ForwardedKey.Press)
                o.ForwardPress(vk);
            else
                o.ForwardKey(key, text, vk);
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/forwarded key", ex);
        }
    }, KeyGate.IsKeyWaiting && FormulaBarNative.GetForegroundWindow() != FormulaBarOverlay.HandleAnyThread,
        run => _dispatcher?.BeginInvoke(DispatcherPriority.Background, run)));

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

    // ------------------------------------------------------------ commit and cancel (from the window thread)

    private static void OnCommitRequested(CommitRequest request) => QueueCommit(request, again: false);

    private static void QueueCommit(CommitRequest request, bool again) =>
        ExcelAsyncUtil.QueueAsMacro(() => WriteCell(request, again));

    /// <summary>A commit, from the request on. Macro context.</summary>
    internal static void WriteCell(CommitRequest request, bool again = false)
    {
        if (request.Finish == FinishKey.Save)
            SaveHold.Ask(request.Source.Workbook);
        EndCommit(() => Commit(request, again));
    }

    /// <summary>
    ///     How a step of a commit came out. From the finishing key on the keyboard is held, and only
    ///     <see cref="EndCommit" /> gives it back: each step has to return one of these, so none can end
    ///     without.
    /// </summary>
    private abstract record CommitEnd
    {
        /// <param name="Window">Excel's, with the keyboard.</param>
        /// <param name="Last">Done after everything else.</param>
        public sealed record Written(IntPtr Window, CommitRequest Request, Action? Last = null) : CommitEnd;

        public sealed record Refused(string Message) : CommitEnd;

        /// <summary>Another step is on its way, and will end it.</summary>
        public sealed record Later : CommitEnd;

        public sealed record ExcelCloses : CommitEnd;
    }

    /// <summary>Runs a step of a commit, and tells the overlay and the key gate how it came out. Excel's thread.</summary>
    private static void EndCommit(Func<CommitEnd> step)
    {
        string? how = null;
        var own = _ownSelection;
        _ownSelection = true;
        try
        {
            CommitEnd end;
            try
            {
                end = ExcelGate.Allows("a commit") ? step() : new CommitEnd.ExcelCloses();
            }
            catch (Exception ex)
            {
                Logger.Error("FormulaBar/commit", ex);
                end = new CommitEnd.Refused($"The formula couldn't be written: {ex.Message}");
            }

            switch (end)
            {
                case CommitEnd.Written written:
                    FormulaBarOverlay.NoteIsIn();
                    AfterCommit(written.Window, written.Request);
                    written.Last?.Invoke();
                    var (toSave, wasHeld) = SaveHold.End(isIn: true);
                    if (CloseHold.End())
                        Post(o => o.Tell($"The formula is in. The workbook stayed open for it: {(wasHeld ? "save it and " : "")}close it again."));
                    else if (wasHeld)
                        TellToSave("The formula is in now.", written.Request.Source.Workbook);
                    if (toSave is not null)
                        ExcelAsyncUtil.QueueAsMacro(() => Save(toSave)); // after the move to the next cell, which can be queued too
                    how = "written, and the next cell shown,";
                    break;
                case CommitEnd.Refused refused:
                    CloseHold.End();
                    Refuse(refused.Message, isNotSaved: SaveHold.End(isIn: false) is not (null, false));
                    how = "refused";
                    break;
                case CommitEnd.ExcelCloses:
                    SaveHold.Forget();
                    KeyGate.Drop("Excel is closing");
                    how = "given up";
                    break;
            }
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/after a commit", ex);
        }
        finally
        {
            _ownSelection = own;
            if (how is not null && StepTimes.Commit.End(how) is { } times)
                KeyGate.Log($"FormulaBar: commit {times}{(_warmUp is { IsFinished: false } some ? $"; only {some.Done} of {some.Count} steps warmed up" : "")}");
        }
    }

    /// <summary>Writes the cell through Excel's own edit, or directly where that can't be. Macro context.</summary>
    /// <param name="again">The selection had moved before Excel's edit opened: the second try.</param>
    private static CommitEnd Commit(CommitRequest request, bool again)
    {
        StepTimes.Commit.Step("Excel's turn");
        var source = request.Source;
        if (_wrongCell == source)
        {
            return new CommitEnd.Refused(_isWrongBook
                ? $"Not entered: this opened on {source.Address} of {source.Workbook}, but you typed it in another workbook. Copy it, press Esc and start again in the right cell."
                : $"Not written: this opened on {source.Address}, but another cell was selected. Esc to discard, then start again.");
        }

        var cell = Resolve(source);
        if (cell is null)
            return new CommitEnd.Refused($"{source.Sheet}!{source.Address} is no longer there (its workbook or sheet was closed or renamed).");

        var app = App;
        StepTimes.Commit.Step("cell found");
        if (OtherWorkbookInFront(cell) is { } own)
            return WriteFromElsewhere(cell, request, own); // selecting the cell would pull the user back

        SelectIfMoved(cell, source);
        var fill = request.Fills ? app.ActiveWindow.RangeSelection : null;
        var window = OwnWindow(cell, out var isActive);
        // The user can have gone to another workbook since: then Excel's window and selection are that one's.
        // Another window on the same workbook has an active cell of its own, so the keys aren't for that either.
        if (!isActive || window != _editWindow || OtherWorkbookInFront(cell) is not null || (fill is not null && BookOf(fill.Worksheet).Name != source.Workbook))
            return WriteFromElsewhere(cell, request, window);

        if (fill is not null)
            request = request with { Fill = fill };
        // Excel answers F2 on a locked cell with a dialog: say it here instead, or just move on.
        if (IsLocked(cell))
        {
            return request.Unchanged
                ? WriteInstead(request, window, "a locked cell, not changed: only moving")
                : new CommitEnd.Refused($"{source.Address} is locked on a protected sheet. Unprotect the sheet (Review), or Esc to discard.");
        }

        StepTimes.Commit.Step("window and selection checked");
        string before = CellText(cell);
        var why = CommitRoute.WhyDirect(request.Text, FormulaBarOptions.Get(FormulaBarOptions.Commit), LocaleOf(app),
            FormatOf(cell));
        StepTimes.Commit.Step("cell read");
        if (why is null)
        {
            var started = ExcelEditCommit.Start(new EditCommit(window, request.Text, request.Unchanged, request.Finish,
                Before: before,
                Now: () =>
                {
                    try
                    {
                        return CellText(cell);
                    }
                    catch (COMException ex) when (ex.HResult == unchecked((int)0x800A01A8))
                    {
                        return null; // the cell is gone
                    }
                },
                Succeeded: () => EndCommit(() => new CommitEnd.Written(window, request)),
                Failed: dialog => EndCommit(() =>
                {
                    Logger.Info($"FormulaBar: Excel refused the formula for {source}");
                    return new CommitEnd.Refused(RejectionMessage(request.Text, dialog));
                }),
                NotIn: what => EndCommit(() =>
                {
                    Logger.Info($"FormulaBar: the formula isn't in {source}: {what}");
                    return new CommitEnd.Refused($"Not in {source.Address} yet: {what}. What you typed since was dropped. Press Enter to try again, or Esc to discard.");
                }),
                NoEdit: () => ExcelAsyncUtil.QueueAsMacro(() =>
                    EndCommit(() => WriteInstead(request, window, "F2 didn't open Excel's edit", tell: true))),
                IsOnCell: () => IsActive(source),
                OtherCell: () => EndCommit(() =>
                {
                    if (again)
                        return new CommitEnd.Refused($"Not in {source.Address} yet: something moved the selection to another cell. Press Enter to try again, or Esc to discard.");
                    QueueCommit(request, again: true); // it selects the cell first
                    return new CommitEnd.Later();
                }),
                // Excel's own bar would have entered it. Mostly the user is still away, and a write needs no keyboard.
                Interrupted: () => ExcelAsyncUtil.QueueAsMacro(() =>
                    EndCommit(() => WriteInstead(request, window, "another window came in front", tell: true)))));
            if (started)
                return new CommitEnd.Later();
            return WriteInstead(request, window, "Excel's edit wasn't available", tell: true);
        }

        return WriteInstead(request, window, why);
    }

    private static bool IsLocked(Excel.Range cell) => cell.Worksheet.ProtectContents && !cell.AllowEdit;

    private static string FormatOf(Excel.Range cell) => cell.NumberFormat as string ?? "";

    /// <summary>
    ///     The active cell is in the workbook whose window is in front. Not for a moment after a change of
    ///     workbook: Windows has switched and Excel hasn't, and the edit would be of a cell in the other one.
    /// </summary>
    private static bool IsCellInFront(IntPtr front)
    {
        if (front == IntPtr.Zero)
            return true;
        object? cell = null, sheet = null, book = null, windows = null;
        try
        {
            cell = (object?)((dynamic?)_app)?.ActiveCell;
            if (cell is null)
                return true;
            sheet = (object)((dynamic)cell).Worksheet;
            book = (object)((dynamic)sheet).Parent;
            windows = (object)((dynamic)book).Windows;
            var count = (int)((dynamic)windows).Count;
            for (var i = 1; i <= count; i++)
            {
                var window = (object)((dynamic)windows)[i];
                try
                {
                    if (new IntPtr((int)((dynamic)window).Hwnd) == front)
                        return true;
                }
                finally
                {
                    HiddenSheetEvaluator.Release(window);
                }
            }

            return count == 0;
        }
        catch (Exception ex)
        {
            KeyGate.Log($"FormulaBar: can't tell whose window is in front ({ex.Message})");
            return true;
        }
        finally
        {
            HiddenSheetEvaluator.Release(windows);
            HiddenSheetEvaluator.Release(book);
            HiddenSheetEvaluator.Release(sheet);
            HiddenSheetEvaluator.Release(cell);
        }
    }

    /// <summary>The window of the cell's workbook, when another workbook's is in front; else null.</summary>
    private static IntPtr? OtherWorkbookInFront(Excel.Range cell)
    {
        var front = FormulaBarNative.GetForegroundWindow();
        // The overlay goes along to another workbook, to point there. Gone there after Enter, the user stays.
        if (front == FormulaBarOverlay.HandleAnyThread && KeyGate.HasLeftSinceEnter)
            front = FormulaBarNative.RootOwnerOf(front);
        if (!KeyGate.IsOurs(front) || FormulaBarNative.ClassOf(front) != FormulaBarNative.ExcelMainClass)
            return null;
        List<IntPtr> own = WindowsOf(cell);
        return own.Count == 0 || own.Contains(front) ? null : own[0];
    }

    /// <summary>The windows of the cell's workbook.</summary>
    private static List<IntPtr> WindowsOf(Excel.Range cell)
    {
        var windows = BookOf(cell.Worksheet).Windows;
        var all = new List<IntPtr>();
        for (var i = 1; i <= windows.Count; i++)
            all.Add(new IntPtr(windows[i].Hwnd));
        return all;
    }

    /// <summary>
    ///     The window of the cell's workbook: the one in front, or the active one, or the first. What Excel
    ///     says is its window can already be another workbook's while its active cell isn't.
    /// </summary>
    /// <param name="isActive">Excel's own window is one of the workbook's.</param>
    private static IntPtr OwnWindow(Excel.Range cell, out bool isActive)
    {
        List<IntPtr> own = WindowsOf(cell);
        var active = new IntPtr(App.Hwnd);
        isActive = own.Contains(active);
        var front = FormulaBarNative.RootOwnerOf(FormulaBarNative.GetForegroundWindow());
        return own.Contains(front) ? front : isActive ? active : own.FirstOrDefault();
    }

    /// <summary>Writes directly, without selecting anything: the user is in another workbook.</summary>
    private static CommitEnd WriteFromElsewhere(Excel.Range cell, CommitRequest request, IntPtr window)
    {
        // What was typed since is for where the edit began, not for the window the user has gone to.
        if (WindowsOf(cell).Contains(_editWindow))
            window = _editWindow;
        if (request.Fills && _editSelection is { } noted && noted.Source == request.Source)
            request = request with { Fill = cell.Worksheet.Range[noted.Address] };
        return WriteInstead(request, window, "another window of Excel is in front", tell: true);
    }

    /// <summary>The direct route: writes the cell, with our own undo. Macro context.</summary>
    /// <param name="tell">The user isn't used to it in this workbook: say that Excel's undo list is gone.</param>
    private static CommitEnd WriteInstead(CommitRequest request, IntPtr window, string why, bool tell = false)
    {
        var source = request.Source;
        var cell = Resolve(source);
        if (cell is null)
            return new CommitEnd.Refused("The cell can't be reached any more.");

        Logger.Info($"FormulaBar: {source} written directly: {why}");
        IReadOnlyList<CellEdit>? undo = null;
        var writes = !request.Unchanged || request.Fills;
        if (writes)
        {
            try
            {
                undo = WriteDirectly(cell, request);
                StepTimes.Commit.Step("written directly");
            }
            catch (COMException ex)
            {
                Logger.Info($"FormulaBar: Excel refused the formula for {source} ({ex.Message})");
                return new CommitEnd.Refused(RejectionMessage(request.Text));
            }
        }

        // Back by a click on another cell, or in another workbook: the user stays there.
        var stays = !IsActive(source);
        if (!stays)
            MoveAfterEnter(cell, request.Finish);
        else
            _afterPointedCommit = null;
        var front = FormulaBarNative.GetForegroundWindow();
        if (!KeyGate.IsOurs(front) || FormulaBarNative.RootOwnerOf(front) == window)
            ExcelEditCommit.FocusGrid(window);
        else if (front == FormulaBarOverlay.HandleAnyThread)
            ExcelEditCommit.FocusGrid(FormulaBarNative.RootOwnerOf(front)); // where the user went: on a formula there, the overlay would keep the keyboard
        return new CommitEnd.Written(window, stays ? request with { Finish = FinishKey.None } : request, () =>
        {
            if (tell && writes)
                Post(o => o.SetPassingStatus("Entered directly: Excel's earlier undo steps are gone."));
            if (undo is not null)
                DirectUndo.Add(undo); // last: any change after it would clear it
            else if (writes)
                DirectUndo.Forget();
        });
    }

    /// <summary>
    ///     The formula is in and Excel has the keyboard: end the edit, show the cell Excel moved to,
    ///     then play back what was typed meanwhile, in that order. For <see cref="EndCommit" /> only.
    /// </summary>
    private static void AfterCommit(IntPtr window, CommitRequest request)
    {
        Post(o => o.CommitSucceeded());
        KeyGate.LeadOn(window);
        void Arrive()
        {
            if (request.Finish == FinishKey.Pointed)
                MoveAfterPointedCommit(request.Source);
            else if (request.Finish is FinishKey.Stay or FinishKey.Save)
                BackToWrittenCell(request.Source);
            ReadActiveCell(); // always, and last: the next key typed edits the cell this finds
        }

        try
        {
            if (ExcelEditCommit.HasDialog(window))
                ExcelAsyncUtil.QueueAsMacro(Arrive); // once the user has answered it
            else
                Arrive();
        }
        finally
        {
            ReleaseToExcel();
        }
    }

    /// <summary>
    ///     Back to the overlay, which still has the text, with the reason. What was typed since Enter was
    ///     for the next cell: given up, but only once both threads have taken theirs, or a late key would
    ///     end in the refused formula. For <see cref="EndCommit" /> only.
    /// </summary>
    private static void Refuse(string message, bool isNotSaved)
    {
        WhenOverlayHasTakenItsKeys(_ =>
        {
            KeyGate.Hold();
            FormulaBarOverlay.Opening();
            KeyGate.ReleaseOnceOpen(release => Post(_ => release()), dropWhy: "refused");
            Post(o =>
            {
                try
                {
                    o.CommitFailed(message, isNotSaved);
                }
                finally
                {
                    FormulaBarOverlay.Opened();
                }
            });
        });
    }

    /// <summary>
    ///     Plays the kept keys back to Excel, once the overlay has taken those still waiting for it
    ///     (below input in priority): released sooner, such a key would come after later ones. Excel's thread.
    /// </summary>
    private static void ReleaseToExcel() => WhenOverlayHasTakenItsKeys(release => release(), GridHasKeyboard);

    private static void WhenOverlayHasTakenItsKeys(Action<Action> then, Func<bool>? andThen = null)
    {
        var taken = false;
        if (_dispatcher is { HasShutdownStarted: false } dispatcher)
            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => Volatile.Write(ref taken, true)));
        else
            taken = true;
        KeyGate.ReleaseWhen(() => Volatile.Read(ref taken) && _caughtUp == _clicksKept, then, andSoon: andThen);
    }

    /// <summary>
    ///     Excel is out of its edit and its grid has the keyboard: played back sooner, an = would go into
    ///     Excel's own edit, and all that follows with it.
    /// </summary>
    private static bool GridHasKeyboard()
    {
        if (!FormulaBarKeyHook.IsExcelReady())
            return false;
        var focus = FormulaBarNative.ClassOf(FormulaBarNative.GetFocus());
        if (focus == FormulaBarNative.SheetGridClass)
            return true;
        var front = FormulaBarNative.GetForegroundWindow();
        if (FormulaBarNative.ClassOf(front) != FormulaBarNative.ExcelMainClass || ExcelEditCommit.HasDialog(front))
            return false;
        Logger.Info($"FormulaBar: after the edit {(focus.Length == 0 ? "no window" : focus)} had the keyboard: given to the grid");
        return ExcelEditCommit.FocusGrid(front);
    }

    /// <summary>
    ///     Formula2 into the cell, or (Ctrl+Enter) the whole selection, or an array formula over it.
    ///     Returns what to undo, or null when it can't be undone.
    /// </summary>
    private static IReadOnlyList<CellEdit>? WriteDirectly(dynamic cell, CommitRequest request)
    {
        var (book, sheet) = (request.Source.Workbook, request.Source.Sheet);
        if (request.Finish is not (FinishKey.CtrlEnter or FinishKey.CtrlShiftEnter))
        {
            string before = CellText(cell);
            var format = cell.NumberFormat as string;
            SetText(cell, request.Text);
            return new[] { new CellEdit(book, sheet, request.Source.Address, before, CellText(cell), format) };
        }

        dynamic selection = request.Fill ?? throw new InvalidOperationException("the selected cells can't be reached any more.");
        if (request.Finish == FinishKey.CtrlShiftEnter)
        {
            selection.FormulaArray = request.Text;
            return null;
        }

        List<CellEdit>? edits = null;
        if ((double)selection.CountLarge <= DirectUndo.MaxCells)
        {
            edits = new List<CellEdit>();
            foreach (var o in selection.Cells)
            {
                dynamic c = o;
                edits.Add(new CellEdit(book, sheet, (string)c.Address(false, false), CellText(c), "", c.NumberFormat as string));
                HiddenSheetEvaluator.Release((object)o);
            }
        }

        SetText(cell, request.Text);
        // Relative to the active cell, as Ctrl+Enter is; A1 text would be read from the first cell.
        if ((bool)cell.HasFormula)
            selection.Formula2R1C1 = cell.Formula2R1C1;
        else
            SetText(selection, request.Text);
        dynamic ws = cell.Worksheet;
        return edits?.Select(e => e with { After = CellText(ws.Range[e.Address]) }).ToList();
    }

    private static void SetText(dynamic range, string text)
    {
        if (CommitRoute.IsLocal(text))
            range.Formula2Local = text;
        else
            range.Formula2 = text;
    }

    /// <summary>How this Excel reads typed text.</summary>
    private static TypingLocale LocaleOf(Excel.Application app)
    {
        const int xlDecimalSeparator = 3, xlListSeparator = 5, xlR1C1 = -4150, english = 9;
        try
        {
            return new TypingLocale((string)app.International[xlListSeparator], (string)app.International[xlDecimalSeparator],
                (int)app.ReferenceStyle == xlR1C1, (app.LanguageSettings.LanguageID[Microsoft.Office.Core.MsoAppLanguageID.msoLanguageIDUI] & 0x3FF) == english);
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/locale", ex);
            return new TypingLocale("?", "?", false, false); // can't tell: write directly
        }
    }

    private static void OnCancelRequested(SourceCell source) =>
        ExcelAsyncUtil.QueueAsMacro(() =>
        {
            _ownSelection = true;
            try
            {
                if (_wrongCell != source && ExcelGate.Allows("a cancel") && Resolve(source) is { } cell)
                {
                    if (OtherWorkbookInFront(cell) is null) // else the user has gone there, and stays
                    {
                        SelectIfMoved(cell, source);
                        ExcelEditCommit.FocusGrid(OwnWindow(cell, out bool _));
                    }

                    KeyGate.LeadOn(_editWindow);
                }

                ReadActiveCell();
            }
            catch (Exception ex)
            {
                Logger.Error("FormulaBar/cancel", ex);
            }
            finally
            {
                _ownSelection = false;
                ReleaseToExcel();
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
    ///     when Excel's option is off. Tab goes right and Shift+Tab left; the Ctrl keys stay. Pure.
    /// </summary>
    internal static (int Rows, int Columns) EnterStep(FinishKey finish, bool excelMoves, int direction)
    {
        if (finish is FinishKey.Tab or FinishKey.ShiftTab)
            return (0, finish == FinishKey.Tab ? 1 : -1);
        if (finish is not (FinishKey.Enter or FinishKey.ShiftEnter) || !excelMoves)
            return (0, 0);
        var (r, c) = direction switch
        {
            XlUp => (-1, 0),
            XlToRight => (0, 1),
            XlToLeft => (0, -1),
            _ => (1, 0)
        };
        return finish == FinishKey.ShiftEnter ? (-r, -c) : (r, c);
    }

    /// <summary>
    ///     After a direct write: selects the next cell as Excel's Enter or Tab would. Nothing at the
    ///     sheet's edge. Macro context, inside <c>_ownSelection</c>.
    /// </summary>
    private static void MoveAfterEnter(dynamic cell, FinishKey finish)
    {
        if (finish is FinishKey.None or FinishKey.CtrlEnter or FinishKey.CtrlShiftEnter or FinishKey.Pointed or FinishKey.Stay or FinishKey.Save)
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
            var (excelMoves, direction) = EnterOption(App);
            var (dr, dc) = EnterStep(finish, excelMoves, direction);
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
                return;
            }

            // From the edge of a merged area, over hidden rows or columns.
            if (EnterSteps.Next(row, column, dr, dc, merge, RowHidden, ColumnHidden) is not { } next)
                return;
            dynamic nextCell = Keep((object)sheet.Cells[next.Row, next.Column]);
            if (!CanSelect(sheet, nextCell))
                return;
            nextCell.Select();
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

    /// <summary>Whether and where Excel's Enter moves; down, its default, when it doesn't say.</summary>
    private static (bool Moves, int Direction) EnterOption(Excel.Application app)
    {
        try
        {
            return ((bool)app.MoveAfterReturn, (int)app.MoveAfterReturnDirection);
        }
        catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            return (true, XlDown);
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
    ///     What the status strip says when Excel refuses a formula: what Excel's own dialog said
    ///     (<paramref name="dialog" />), when it could be read; else what the bracket and shape check finds.
    /// </summary>
    internal static string RejectionMessage(string text, string? dialog = null)
    {
        const string Tail = " Fix it and press Enter, or Esc to discard.";
        if (dialog is not null && dialog.StartsWith("Update Values", StringComparison.OrdinalIgnoreCase))
            return "Excel can't find a sheet or workbook the formula names." + Tail;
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

        if (dialog is null && text.Contains("!"))
            return "Excel didn't accept the formula. Does the sheet it names exist?" + Tail;
        return (dialog is null ? "Excel didn't accept the formula." : $"Excel didn't accept the formula: {dialog}") + Tail;
    }

    /// <summary>
    ///     Excel. What a key or a commit reads goes through its types, not <c>dynamic</c>: each <c>dynamic</c>
    ///     call takes long at its first use, with the user waiting.
    /// </summary>
    private static Excel.Application App => _app ?? (Excel.Application)ExcelDnaUtil.Application;

    private static Excel.Workbook BookOf(Excel.Worksheet sheet) => (Excel.Workbook)sheet.Parent;

    /// <summary>The source cell's range, or null when its workbook or sheet is gone. Macro context.</summary>
    private static Excel.Range? Resolve(SourceCell source)
    {
        try
        {
            return ((Excel.Worksheet)App.Workbooks[source.Workbook].Worksheets[source.Sheet]).Range[source.Address];
        }
        catch (COMException)
        {
            return null;
        }
    }

    /// <summary>Notes what is selected as an edit begins. Macro context.</summary>
    private static void NoteEditSelection()
    {
        try
        {
            _editSelection = null;
            _wrongCell = null;
            CloseHold.NoteNewEdit();
            SaveHold.NoteNewEdit(FormulaBarOverlay.BeganAtAnyThread);
            if (FormulaBarOverlay.EditSourceAnyThread is { } source && ExcelGate.Allows("the selection"))
            {
                // Excel can name a cell of the other workbook for a moment after the user has changed to this one.
                var isElsewhere = FormulaBarOverlay.OpenedInAnyThread is var openedIn && FormulaBarNative.IsWindow(openedIn)
                    && Resolve(source) is { } opened && WindowsOf(opened) is List<IntPtr> { Count: > 0 } own && !own.Contains(openedIn);
                if (ActiveSource(source) is var active && (active != source || isElsewhere))
                {
                    Logger.Info($"FormulaBar: the edit opened on {source}, but {(isElsewhere ? "it was typed in another workbook's window" : $"the active cell is {active}")}: left");
                    _wrongCell = source;
                    _isWrongBook = isElsewhere;
                    Post(o => o.LeaveWrongCell());
                    ReadSoon();
                    return;
                }

                var isActive = false;
                _editWindow = Resolve(source) is { } cell ? OwnWindow(cell, out isActive) : IntPtr.Zero;
                KeyGate.EditIn(_editWindow);
                if (isActive) // else it would be another workbook's selection
                    _editSelection = (source, SelectionAddress());
                PlaceEdit();
            }
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/edit selection", ex);
        }
    }

    /// <summary>Tells the overlay where the active cell is on screen, for editing over it (option <c>place</c>).</summary>
    private static void PlaceEdit()
    {
        if (!FormulaBarOptions.Is(FormulaBarOptions.Place, "cell"))
            return;
        PixelRect? at = null;
        object? cellObject = null;
        object? windowObject = null;
        object? paneObject = null;
        try
        {
            dynamic app = _app!;
            windowObject = (object)app.ActiveWindow;
            // Mid-edit, pointing may have gone to another cell or sheet.
            cellObject = FormulaBarOverlay.EditSourceAnyThread is { } source
                ? (string)app.ActiveSheet.Name == source.Sheet && (string)app.ActiveWorkbook.Name == source.Workbook ? (object?)Resolve(source) : null
                : (object?)app.ActiveCell;
            dynamic window = windowObject;
            if (cellObject is not null && InVisibleCells(window, cellObject))
            {
                dynamic cell = cellObject;
                paneObject = (object)window.ActivePane;
                dynamic pane = paneObject;
                double left = cell.Left, top = cell.Top, width = cell.Width, height = cell.Height;
                int x = pane.PointsToScreenPixelsX((int)Math.Round(left)), y = pane.PointsToScreenPixelsY((int)Math.Round(top));
                int right = pane.PointsToScreenPixelsX((int)Math.Round(left + width)),
                    bottom = pane.PointsToScreenPixelsY((int)Math.Round(top + height));
                at = new PixelRect(x, y, right - x, bottom - y);
            }
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/place", ex); // edited in the bar instead
        }
        finally
        {
            HiddenSheetEvaluator.Release(paneObject);
            HiddenSheetEvaluator.Release(cellObject);
            HiddenSheetEvaluator.Release(windowObject);
        }

        Post(o => o.SetEditPlace(at));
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

    /// <summary>The active cell; null when there is none.</summary>
    /// <param name="of">With another workbook in front by now, the active cell in this one's.</param>
    private static SourceCell? ActiveSource(SourceCell? of = null)
    {
        Excel.Range? cell = null;
        Excel.Worksheet? sheet = null;
        Excel.Workbook? book = null;
        Excel.Window? window = null;
        try
        {
            if (of is not null && App.ActiveWorkbook?.Name != of.Workbook)
                window = App.Workbooks[of.Workbook].Windows[1];
            cell = window is null ? App.ActiveCell : window.ActiveCell;
            if (cell is null)
                return null;
            sheet = cell.Worksheet;
            book = BookOf(sheet);
            return new SourceCell(book.Name, sheet.Name, cell.Address[false, false]);
        }
        finally
        {
            HiddenSheetEvaluator.Release(window);
            HiddenSheetEvaluator.Release(book);
            HiddenSheetEvaluator.Release(sheet);
            HiddenSheetEvaluator.Release(cell);
        }
    }

    private static string SelectionAddress()
    {
        var window = App.ActiveWindow;
        var range = window.RangeSelection;
        var address = range.Address[false, false];
        HiddenSheetEvaluator.Release(range);
        HiddenSheetEvaluator.Release(window);
        return address;
    }

    /// <summary>
    ///     Puts Excel's selection back as it was when the edit began, the cell active, if pointing
    ///     moved it. Macro context.
    /// </summary>
    /// <summary>The cell is the active one. Never while Excel is editing: it would hang.</summary>
    private static bool IsActive(SourceCell source)
    {
        try
        {
            return ActiveSource() == source; // null on a chart sheet
        }
        catch (Exception ex) // any: what goes up from here lets the F2 through
        {
            Logger.Info($"FormulaBar: Excel doesn't say which cell is active: {ex.Message}");
            return false;
        }
    }

    private static void SelectIfMoved(dynamic cell, SourceCell source)
    {
        var selected = _editSelection is { } noted && noted.Source == source ? noted.Address : null;
        if (IsSelected(source, selected))
            return;

        dynamic sheet = cell.Worksheet;
        sheet.Parent.Activate();
        sheet.Activate();
        if (selected is null)
        {
            cell.Select();
            return;
        }

        sheet.Range[selected].Select();
        cell.Activate();
    }

    /// <summary>The cell is active, with these cells (null: any) selected around it. Only reads.</summary>
    private static bool IsSelected(SourceCell source, string? selected)
    {
        return ActiveSource() == source && (selected is null || SelectionAddress() == selected) && CellsSelected();
    }

    /// <summary>Cells are selected, not a shape or a chart (which would take the keys).</summary>
    private static bool CellsSelected()
    {
        object? selection = null;
        try
        {
            selection = App.Selection;
            return selection is Excel.Range;
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/selected", ex);
            return true;
        }
        finally
        {
            HiddenSheetEvaluator.Release(selection);
        }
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

    private delegate void TimerProc(IntPtr hwnd, uint msg, UIntPtr id, uint time);

    [DllImport("user32.dll")]
    private static extern UIntPtr SetTimer(IntPtr hWnd, UIntPtr id, uint elapse, TimerProc proc);

    [DllImport("user32.dll")]
    private static extern bool KillTimer(IntPtr hWnd, UIntPtr id);
}
