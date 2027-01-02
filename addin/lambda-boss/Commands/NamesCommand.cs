using System.Runtime.InteropServices;

using ExcelDna.Integration;

using LambdaBoss.Common;
using LambdaBoss.UI;

using Excel = Microsoft.Office.Interop.Excel;

namespace LambdaBoss.Commands;

/// <summary>
///     Names under the clock (spec 0022, lambda-boss#536, Labs switch <c>names</c>), phase 1:
///     Ctrl+Shift+N names the selection the right way, the Name Box guard fixes names the Name Box
///     made on a spill, and the popup's <c>Names: undo</c> reverses the add-in's last name change.
///     The keys register and unregister live when the switch or a key setting changes.
/// </summary>
public static class NamesCommand
{
    /// <summary>One key: its setting, the default, and the macro OnKey runs.</summary>
    private sealed record KeyBinding(Func<Settings, string?> Setting, string Default, string Macro);

    /// <summary>
    ///     The keys this switch owns. Ctrl+F3 is Excel's Name Manager key: while the switch is on it
    ///     opens the add-in's list (Alt+N there opens Excel's dialog), and turning the switch off
    ///     gives it back at once.
    /// </summary>
    private static readonly KeyBinding[] Bindings =
    {
        new(s => s.NameSelectionShortcut, Settings.DefaultNameSelectionShortcut, nameof(NameTheSelection)),
        new(s => s.RenameShortcut, Settings.DefaultRenameShortcut, nameof(RenameCommand.RenameAtHand)),
        new(s => s.NamesWindowShortcut, Settings.DefaultNamesWindowShortcut, nameof(RenameCommand.ShowNames))
    };

    private static readonly List<ShortcutKey> Registered = new();
    private static bool _started;

    /// <summary>The add-in's own name undo, this session.</summary>
    internal static readonly NameUndoLog UndoLog = new();

    internal static bool Enabled => Labs.IsOn(Labs.Names);

    private static IReadOnlyList<ShortcutKey> WantedKeys() =>
        Bindings.Select(b => ShortcutKey.ParseOr(b.Setting(Settings.Current), b.Default)).ToList();

    /// <summary>Registers the keys and starts the guard if the switch is on. Macro context.</summary>
    internal static void StartIfEnabled()
    {
        if (!Enabled || _started)
            return;
        try
        {
            var keys = WantedKeys();
            for (var i = 0; i < Bindings.Length; i++)
            {
                XlCall.Excel(XlCall.xlcOnKey, keys[i].OnKey, Bindings[i].Macro);
                Registered.Add(keys[i]);
            }

            _started = true;
            NameBoxGuard.Apply(Settings.Current.NameBoxGuard);
            Logger.Info($"Names: started ({string.Join(", ", Registered.Select(k => k.Label))})");
        }
        catch (Exception ex)
        {
            Logger.Error("Names.Start", ex);
            // A key that failed part-way: unbind what was bound, so the next start begins clean.
            foreach (var key in Registered)
            {
                try
                {
                    XlCall.Excel(XlCall.xlcOnKey, key.OnKey);
                }
                catch (Exception unbind)
                {
                    Logger.Error("Names.Start/unbind", unbind);
                }
            }

            Registered.Clear();
        }
    }

    /// <summary>Unregisters the keys and stops the guard. Macro context.</summary>
    internal static void Stop(bool excelShuttingDown = false)
    {
        if (!_started)
            return;
        if (!excelShuttingDown)
        {
            foreach (var key in Registered)
            {
                try
                {
                    XlCall.Excel(XlCall.xlcOnKey, key.OnKey);
                }
                catch (Exception ex)
                {
                    Logger.Error("Names.Stop/OnKey", ex);
                }
            }
        }

        Registered.Clear();
        NameBoxGuard.Stop(excelShuttingDown);
        _started = false;
        Logger.Info("Names: stopped");
    }

    /// <summary>Applies the switch, the keys and the guard setting after the settings window saves. Any thread.</summary>
    internal static void ApplySwitch() =>
        ExcelAsyncUtil.QueueAsMacro(() =>
        {
            if (!Enabled)
            {
                Stop();
                return;
            }

            // A changed key takes effect on save: unbind the old keys, bind the new ones.
            if (_started && !WantedKeys().Select(k => k.OnKey).SequenceEqual(Registered.Select(k => k.OnKey)))
                Stop();
            StartIfEnabled();
            NameBoxGuard.Apply(Settings.Current.NameBoxGuard);
        });

    // ------------------------------------------------------------ Ctrl+Shift+N

    /// <summary>The OnKey and popup entry point: opens the naming box for the selection.</summary>
    [ExcelCommand]
    public static void NameTheSelection()
    {
        var turn = 0;
        try
        {
            if (!Enabled)
            {
                CheckFormulaWindow.ShowMessage(
                    "Names is a Labs feature. Turn it on in Lambda Boss settings (the ribbon's channel button).");
                return;
            }

            var app = (Excel.Application)ExcelDnaUtil.Application;
            turn = ShowLambdaPopupCommand.HoldKeys(new IntPtr(app.Hwnd));
            object selected = app.Selection;
            if (selected is not Excel.Range range)
            {
                StatusNote.Show("Select cells to name.");
                return;
            }

            var ws = range.Worksheet;
            var wb = (Excel.Workbook)ws.Parent;
            var selection = NameSelectionReader.Read(range, forNaming: true);
            var options = NameReferenceRules.Options(selection);
            // Every name, system and hidden ones too: a name is taken whatever made it.
            var existing = ReadNames(wb, includeSystem: true);
            var tables = TableNames(wb);
            var library = new HashSet<string>(LambdaHints.Catalog.Names(), StringComparer.OrdinalIgnoreCase);
            var seed = NameDefinitionRules.Suggest(selection, n => NameDefinitionRules.Validate(n, library, tables).IsValid);

            var model = new DefineNameModel(selection.Sheet, options, existing, library, tables, seed,
                commit => ExcelAsyncUtil.QueueAsMacro(() => Define(wb, ws, commit)));
            var excelHwnd = new IntPtr(app.Hwnd);
            var at = NameSelectionReader.ScreenRect(app, app.ActiveCell ?? range);
            Logger.Info($"Names: naming {selection.Sheet}!{selection.Rect} ({options.Count} option(s), first {options[0].RefersTo})");
            NameBoxWindow.Show(excelHwnd, at, model);
        }
        catch (Exception ex)
        {
            Logger.Error("Names.NameTheSelection", ex);
        }
        finally
        {
            ShowLambdaPopupCommand.KeysOver(turn);
        }
    }

    /// <summary>
    ///     Writes the name (Excel's thread). A taken name is re-pointed with <c>Name.RefersTo</c>, a new
    ///     one made with <c>Names.Add</c>. Either clears Excel's undo when written from the add-in;
    ///     <c>Names: undo</c> reverses it.
    /// </summary>
    private static void Define(Excel.Workbook wb, Excel.Worksheet ws, NameCommit commit)
    {
        try
        {
            var name = FindName(wb, commit.SheetScope ? ws.Name : null, commit.Name);
            NameOpKind kind;
            string? old = null;
            if (name is not null)
            {
                kind = NameOpKind.Repoint;
                old = RefersToOf(name);
                name.RefersTo = commit.RefersTo;
            }
            else
            {
                kind = NameOpKind.Define;
                if (commit.SheetScope)
                    ws.Names.Add(commit.Name, commit.RefersTo);
                else
                    wb.Names.Add(commit.Name, commit.RefersTo);
                name = FindName(wb, commit.SheetScope ? ws.Name : null, commit.Name);
            }

            if (name is null)
            {
                StatusNote.Show($"{commit.Name} wasn't defined: Excel didn't keep it.");
                return;
            }

            var actual = RefersToOf(name) ?? "";
            UndoLog.Record(new NameOp(kind, wb.FullName, name.Name, old, actual, Book: wb));
            NameBoxGuard.Rebaseline(wb);
            var label = A1.SplitNameKey(name.Name).Local;
            var note = NameDefinitionRules.SameRefersTo(actual, commit.RefersTo)
                ? $"{label} → {actual}"
                : $"{label} → {actual} (asked for {commit.RefersTo})";
            if (kind == NameOpKind.Repoint)
                note += $" (was {old})";
            Logger.Info($"Names: {kind} {name.Name} {actual}");
            StatusNote.Show(note);
        }
        catch (COMException ex)
        {
            Logger.Error("Names.Define", ex);
            StatusNote.Show($"{commit.Name} wasn't defined: {ex.Message}");
        }
        catch (Exception ex)
        {
            Logger.Error("Names.Define", ex);
        }
    }

    // ------------------------------------------------------------ Names: undo

    /// <summary>The popup's <c>Names: undo</c>: reverses the add-in's last name change. Macro context.</summary>
    internal static void UndoLast()
    {
        try
        {
            var step = UndoLog.Peek();
            if (step is null)
            {
                StatusNote.Show("Names: nothing to undo.");
                return;
            }

            var app = (Excel.Application)ExcelDnaUtil.Application;
            var wb = WorkbookOf(app, step);
            if (step.Kind == NameUndoKind.SetFormula)
            {
                UndoLog.Pop();
                RenameCommand.UndoFormula(wb, step);
                return;
            }

            var (sheet, local) = A1.SplitNameKey(step.FullName);
            var name = wb is null ? null : FindName(wb, sheet, local);
            UndoLog.Pop();
            if (wb is null || name is null)
            {
                StatusNote.Show($"Names: {step.FullName} is gone; nothing undone.");
                return;
            }

            if (!NameUndoLog.StillAsLeft(step, RefersToOf(name)))
            {
                StatusNote.Show($"Names: {step.FullName} has changed since; not undone.");
                return;
            }

            switch (step.Kind)
            {
                case NameUndoKind.Delete:
                    name.Delete();
                    break;
                case NameUndoKind.SetRefersTo:
                    name.RefersTo = step.RefersTo;
                    break;
                case NameUndoKind.Rename:
                    name.Name = step.NewName;
                    if (!string.Equals(A1.SplitNameKey(name.Name).Local, step.NewName, StringComparison.OrdinalIgnoreCase))
                    {
                        StatusNote.Show($"Names: Excel kept {name.Name}; not renamed back.");
                        return;
                    }

                    break;
            }

            NameBoxGuard.Rebaseline(wb);
            Logger.Info($"Names: undo, {step.Description}");
            StatusNote.Show($"Undone: {step.Description}");
        }
        catch (Exception ex)
        {
            Logger.Error("Names.UndoLast", ex);
            StatusNote.Show($"Names: undo failed ({ex.GetBaseException().Message})");
        }
    }

    // ------------------------------------------------------------ helpers (Excel's thread)

    /// <summary>The name <paramref name="local" /> at workbook scope (sheet null) or on <paramref name="sheet" />, or null.</summary>
    internal static Excel.Name? FindName(Excel.Workbook wb, string? sheet, string local)
    {
        foreach (Excel.Name n in wb.Names)
        {
            try
            {
                var (s, l) = A1.SplitNameKey(n.Name);
                if (string.Equals(l, local, StringComparison.OrdinalIgnoreCase)
                    && (sheet is null ? s is null : string.Equals(s, sheet, StringComparison.OrdinalIgnoreCase)))
                    return n;
            }
            catch
            {
                // A broken name: skip it.
            }
        }

        return null;
    }

    internal static string? RefersToOf(Excel.Name name)
    {
        object refersTo = name.RefersTo;
        return refersTo as string;
    }

    /// <summary>
    ///     The workbook an undo step belongs to: its Workbook object while that's still open (so
    ///     Save As doesn't lose it), else an open workbook with the FullName it had then.
    /// </summary>
    internal static Excel.Workbook? WorkbookOf(Excel.Application app, NameUndoStep step)
    {
        if (step.Book is Excel.Workbook book)
        {
            try
            {
                _ = book.FullName; // throws once the workbook is closed
                return book;
            }
            catch
            {
                // Closed: fall back to the name.
            }
        }

        return app.Workbooks.Cast<Excel.Workbook>()
            .FirstOrDefault(w => string.Equals(w.FullName, step.Workbook, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    ///     Every name (<c>Name.Name</c> → RefersTo). System names are left out unless asked for;
    ///     hidden ones (<c>Visible = false</c>) unless <paramref name="includeHidden" />.
    /// </summary>
    internal static Dictionary<string, string> ReadNames(Excel.Workbook wb, bool includeSystem, bool includeHidden = true)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Excel.Name n in wb.Names)
        {
            try
            {
                var full = n.Name;
                if (!includeSystem && NameGuardRules.IsSystemName(full))
                    continue;
                if (!includeHidden && !n.Visible)
                    continue;
                names[full] = RefersToOf(n) ?? "";
            }
            catch
            {
                // A broken name: skip it.
            }
        }

        return names;
    }

    private static HashSet<string> TableNames(Excel.Workbook wb)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (Excel.Worksheet sheet in wb.Worksheets)
            foreach (Excel.ListObject lo in sheet.ListObjects)
                set.Add(lo.Name);
        }
        catch (Exception ex)
        {
            Logger.Info($"Names: Table names failed ({ex.GetBaseException().Message})");
        }

        return set;
    }
}

/// <summary>
///     A short note on Excel's status bar, handed back to Excel after a few seconds unless
///     something else changed it. Excel's thread.
/// </summary>
internal static class StatusNote
{
    private static string? _text;

    // Held in a field: a local timer can be collected before it fires.
    private static Timer? _timer;

    public static void Show(string text, int seconds = 6)
    {
        try
        {
            var app = (Excel.Application)ExcelDnaUtil.Application;
            _text = "Lambda Boss: " + text;
            app.StatusBar = _text;
        }
        catch (Exception ex)
        {
            Logger.Error("Names/StatusBar", ex);
            return;
        }

        _timer?.Dispose();
        _timer = new Timer(_ => ExcelAsyncUtil.QueueAsMacro(() =>
        {
            try
            {
                var a = (Excel.Application)ExcelDnaUtil.Application;
                object current = a.StatusBar;
                if (current is string s && s == _text)
                    a.StatusBar = false;
            }
            catch
            {
                // Excel busy or closing: leave it.
            }
        }), null, TimeSpan.FromSeconds(seconds), Timeout.InfiniteTimeSpan);
    }
}
