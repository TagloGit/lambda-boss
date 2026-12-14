using ExcelDna.Integration;

using LambdaBoss.Common;

using Excel = Microsoft.Office.Interop.Excel;

namespace LambdaBoss.Commands;

/// <summary>
///     The Name Box guard (spec 0022, job 2). The Name Box fires no event, so a typed
///     SheetSelectionChange handler watches each workbook's <c>Names.Count</c> against a baseline
///     and keeps the selection made before the current one. When the count rises it diffs a
///     name → RefersTo snapshot, and a new name whose RefersTo is exactly that previous selection
///     (the Name Box's signature) goes to <see cref="NameGuardRules.Decide" />: a spill's exact
///     rectangle is rewritten to <c>=Sheet!$A$1#</c> with <c>Name.RefersTo</c>; part of a spill or a
///     column short of its data gets a status-bar warning. Written from inside the add-in, the
///     rewrite clears Excel's undo (seen in the VM, accepted by Tim): the popup's
///     <c>Names: undo</c> is the way back. Hidden names (<c>Visible = false</c>) are never looked
///     at. A selection change costs the Names.Count read (plus the workbook lookup when the sheet
///     changes); the snapshot is read only when the count rises. A workbook's baseline is taken
///     when it's first seen and never acts. States are found by the Workbook object, not its
///     FullName, which changes on Save As.
/// </summary>
internal static class NameBoxGuard
{
    private sealed class BookState
    {
        public BookState(Excel.Workbook workbook, Excel.Range? current)
        {
            Workbook = workbook;
            Current = current;
        }

        public Excel.Workbook Workbook { get; }
        public int Count { get; set; }
        public Dictionary<string, string> Snapshot { get; set; } = new();

        /// <summary>The selection now, as the last event left it: the "previous" one at the next event.</summary>
        public Excel.Range? Current { get; set; }
    }

    private static readonly List<BookState> Books = new();
    private static Excel.Application? _app;
    private static object? _lastSheet;
    private static BookState? _lastState;
    private static bool _started;

    /// <summary>Starts or stops the guard to match the setting (the names switch is on). Macro context.</summary>
    internal static void Apply(bool on)
    {
        if (on)
            Start();
        else
            Stop();
    }

    private static void Start()
    {
        if (_started)
            return;
        try
        {
            _app = (Excel.Application)ExcelDnaUtil.Application;
            _app.SheetSelectionChange += OnSelectionChange;
            _app.WorkbookActivate += OnWorkbookActivate;
            _app.WorkbookBeforeClose += OnWorkbookBeforeClose;
            _started = true;
            // The workbook in front now gets its baseline at once, so a Name Box name made before
            // the first selection change still counts as new.
            if (_app.ActiveWorkbook is { } wb)
                StateFor(wb, SelectionOf(_app));
            Logger.Info("Names: Name Box guard started");
        }
        catch (Exception ex)
        {
            Logger.Error("NameBoxGuard.Start", ex);
        }
    }

    internal static void Stop(bool excelShuttingDown = false)
    {
        if (!_started)
            return;
        if (!excelShuttingDown && _app is not null)
        {
            try
            {
                _app.SheetSelectionChange -= OnSelectionChange;
                _app.WorkbookActivate -= OnWorkbookActivate;
                _app.WorkbookBeforeClose -= OnWorkbookBeforeClose;
            }
            catch (Exception ex)
            {
                Logger.Error("NameBoxGuard.Stop", ex);
            }
        }

        Books.Clear();
        _lastSheet = null;
        _lastState = null;
        _app = null;
        _started = false;
        Logger.Info("Names: Name Box guard stopped");
    }

    /// <summary>
    ///     Re-reads a workbook's count and snapshot after the add-in itself changed its names, so its
    ///     own writes are never taken for the Name Box's. Excel's thread.
    /// </summary>
    internal static void Rebaseline(Excel.Workbook wb)
    {
        if (!_started)
            return;
        try
        {
            if (Find(wb) is { } state)
                TakeBaseline(state);
        }
        catch (Exception ex)
        {
            Logger.Error("NameBoxGuard.Rebaseline", ex);
        }
    }

    private static void TakeBaseline(BookState state)
    {
        state.Count = state.Workbook.Names.Count;
        state.Snapshot = NamesCommand.ReadNames(state.Workbook, includeSystem: true, includeHidden: false);
    }

    /// <summary>
    ///     The state for <paramref name="wb" />: by the Workbook object, else by its FullName as it
    ///     is now (both read live, so Save As doesn't lose it). Null when it hasn't been seen.
    /// </summary>
    private static BookState? Find(Excel.Workbook wb)
    {
        foreach (var s in Books)
            if (ReferenceEquals(s.Workbook, wb))
                return s;

        string fullName;
        try
        {
            fullName = wb.FullName;
        }
        catch
        {
            return null;
        }

        foreach (var s in Books.ToList())
        {
            try
            {
                if (string.Equals(s.Workbook.FullName, fullName, StringComparison.OrdinalIgnoreCase))
                    return s;
            }
            catch
            {
                Books.Remove(s); // its workbook is closed
            }
        }

        return null;
    }

    /// <summary>The workbook's state, taking its baseline when it's first seen (which never acts).</summary>
    private static BookState StateFor(Excel.Workbook wb, Excel.Range? selection)
    {
        if (Find(wb) is { } state)
            return state;
        state = new BookState(wb, selection);
        TakeBaseline(state);
        Books.Add(state);
        return state;
    }

    private static Excel.Range? SelectionOf(Excel.Application app)
    {
        object selected = app.Selection;
        return selected as Excel.Range;
    }

    private static void OnWorkbookActivate(Excel.Workbook wb)
    {
        try
        {
            if (!Labs.IsOn(Labs.Names))
                return;
            StateFor(wb, _app is null ? null : SelectionOf(_app));
        }
        catch (Exception ex)
        {
            Logger.Error("NameBoxGuard/Activate", ex);
        }
    }

    private static void OnWorkbookBeforeClose(Excel.Workbook wb, ref bool cancel)
    {
        try
        {
            // Closing may yet be cancelled: then the next event takes a fresh baseline.
            if (Find(wb) is { } state)
                Books.Remove(state);
            _lastSheet = null;
            _lastState = null;
        }
        catch (Exception ex)
        {
            Logger.Error("NameBoxGuard/BeforeClose", ex);
        }
    }

    private static void OnSelectionChange(object sh, Excel.Range target)
    {
        try
        {
            if (!Labs.IsOn(Labs.Names))
                return;

            BookState state;
            if (_lastState is not null && ReferenceEquals(sh, _lastSheet))
                state = _lastState;
            else
            {
                if (sh is not Excel.Worksheet ws)
                    return;
                var wb = (Excel.Workbook)ws.Parent;
                var seen = Find(wb) is not null;
                state = StateFor(wb, target);
                _lastSheet = sh;
                _lastState = state;
                if (!seen)
                    return; // first seen: that was the baseline
            }

            var previous = state.Current;
            state.Current = target;
            var count = state.Workbook.Names.Count;
            if (count == state.Count)
                return;
            if (count < state.Count)
            {
                TakeBaseline(state); // a name went (Excel's undo, Name Manager): start again from here
                return;
            }

            var after = NamesCommand.ReadNames(state.Workbook, includeSystem: true, includeHidden: false);
            var added = NameGuardRules.NewNames(state.Snapshot, after);
            state.Snapshot = after;
            state.Count = count;
            if (previous is null || added.Count == 0)
                return;

            NameSelection selection;
            try
            {
                // Only the new name's own selection matters; read it only now.
                selection = NameSelectionReader.Read(previous, forNaming: false);
            }
            catch (Exception ex)
            {
                Logger.Info($"Names: guard couldn't read the previous selection ({ex.GetBaseException().Message})");
                return;
            }

            foreach (var kv in added)
            {
                var decision = NameGuardRules.Decide(kv.Key, kv.Value, selection);
                Logger.Info($"Names: guard saw {kv.Key} = {kv.Value} after {selection.Sheet}!{selection.Rect}: {decision.Action}");
                if (decision.Action == GuardAction.Rewrite)
                {
                    var wb = state.Workbook;
                    var name = kv.Key;
                    var was = kv.Value;
                    var now = decision.NewRefersTo!;
                    var note = decision.Note!;
                    ExcelAsyncUtil.QueueAsMacro(() => Rewrite(wb, name, was, now, note));
                }
                else if (decision.Action == GuardAction.Warn)
                {
                    var note = decision.Note!;
                    ExcelAsyncUtil.QueueAsMacro(() => StatusNote.Show(note, 10));
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Error("NameBoxGuard", ex);
        }
    }

    /// <summary>The rewrite, as a macro: only while the name still refers to what the Name Box wrote.</summary>
    private static void Rewrite(Excel.Workbook wb, string fullName, string was, string now, string note)
    {
        try
        {
            var (sheet, local) = A1.SplitNameKey(fullName);
            var name = NamesCommand.FindName(wb, sheet, local);
            if (name is null || !NameDefinitionRules.SameRefersTo(NamesCommand.RefersToOf(name), was))
                return;
            name.RefersTo = now;
            var actual = NamesCommand.RefersToOf(name) ?? "";
            if (!NameDefinitionRules.SameRefersTo(actual, now))
            {
                Logger.Info($"Names: guard wrote {now} to {fullName}; Excel kept {actual}");
                StatusNote.Show($"{local}: Excel kept {actual}, not {now}", 10);
                return;
            }

            NamesCommand.UndoLog.Record(new NameOp(NameOpKind.GuardRewrite, wb.FullName, fullName, was, actual, Book: wb));
            Rebaseline(wb);
            StatusNote.Show(note, 10);
        }
        catch (Exception ex)
        {
            Logger.Error("NameBoxGuard/Rewrite", ex);
        }
    }
}
