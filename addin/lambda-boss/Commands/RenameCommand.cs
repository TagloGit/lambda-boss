using System.Runtime.InteropServices;

using ExcelDna.Integration;

using LambdaBoss.Common;
using LambdaBoss.UI;

using Excel = Microsoft.Office.Interop.Excel;

namespace LambdaBoss.Commands;

/// <summary>
///     Rename (spec 0022, job 3, Labs switch <c>names</c>), Ready mode: Ctrl+Shift+R renames the
///     name at hand (a name covering the active cell, the cell's LET names and LAMBDA parameters,
///     the defined names its formula reads), and Ctrl+F3 lists every name to pick one. Both use the
///     naming box (<see cref="NameBoxWindow" />) with a <see cref="RenameModel" />. A defined name is
///     renamed with <c>Name.Name</c>, which Excel follows through every formula and name; a LET name
///     is renamed in the cell's formula. Each is one step in the add-in's name undo.
/// </summary>
public static class RenameCommand
{
    /// <summary>Excel's Name Manager dialog (<c>xlDialogNameManager</c>).</summary>
    private const int XlDialogNameManager = 977;

    /// <summary>Used ranges larger than this aren't read for the where-used count.</summary>
    private const long MaxCellsPerSheet = 2_000_000;

    /// <summary>Ctrl+Shift+R: rename the name at hand.</summary>
    /// <remarks>
    ///     With the formula bar editor (Labs <c>formulabar</c>) mid-edit, the key belongs to it: the
    ///     editor renames the LET name or LAMBDA parameter at its caret, not a workbook name. With
    ///     the editor focused Excel never sees the key; this covers the grid holding the keyboard.
    /// </remarks>
    [ExcelCommand]
    public static void RenameAtHand()
    {
        if (FormulaBarCommand.RenameInEditorIfEditing())
            return;
        Open(namesWindow: false);
    }

    /// <summary>Ctrl+F3: every name in a list; Enter renames the one picked, Alt+N opens Name Manager.</summary>
    [ExcelCommand]
    public static void ShowNames() => Open(namesWindow: true);

    private static void Open(bool namesWindow)
    {
        var turn = 0;
        try
        {
            if (!NamesCommand.Enabled)
            {
                CheckFormulaWindow.ShowMessage(
                    "Names is a Labs feature. Turn it on in Lambda Boss settings (the ribbon's channel button).");
                return;
            }

            var app = (Excel.Application)ExcelDnaUtil.Application;
            var wb = app.ActiveWorkbook;
            if (wb is null)
                return;
            turn = ShowLambdaPopupCommand.HoldKeys(new IntPtr(app.Hwnd));
            object activeSheet = app.ActiveSheet;
            var ws = activeSheet as Excel.Worksheet;

            var all = ReadTargets(wb, out var existing);
            var sheetLevel = new HashSet<(string, string)>(all.Where(t => t.Sheet is not null)
                .Select(t => (t.Sheet!.ToUpperInvariant(), t.Name.ToUpperInvariant())));
            bool SheetLevel(string sheet, string local) =>
                sheetLevel.Contains((sheet.ToUpperInvariant(), local.ToUpperInvariant()));
            var library = new HashSet<string>(LambdaHints.Catalog.Names(), StringComparer.OrdinalIgnoreCase);

            IReadOnlyList<RenameTarget> candidates;
            string? formula = null;
            Excel.Range? formulaCell = null;
            var cell = app.ActiveCell;
            if (namesWindow || ws is null || cell is null)
            {
                candidates = NameRenaming.InOrder(all, UI.Theming.Theme.Options.On);
            }
            else
            {
                formulaCell = FormulaCell(cell);
                if (formulaCell is not null)
                    formula = Com.Formula2(formulaCell);
                var lets = new List<LetBindingItem>();
                var read = new List<RenameTarget>();
                if (!string.IsNullOrEmpty(formula))
                {
                    try
                    {
                        lets.AddRange(LetRenamer.Bindings(formula!));
                    }
                    catch (FormatException)
                    {
                        // Unreadable formula: no LET names to offer.
                    }

                    var scopes = FormulaScopes.TryAnalyze(formula!);
                    var formulaSheet = formulaCell!.Worksheet.Name;
                    if (scopes is not null)
                        foreach (var use in scopes.FreeUses)
                            read.AddRange(all.Where(t => NameRenaming.Reads(use, formulaSheet, t, SheetLevel)));
                }

                var covering = Covering(all, ws, cell);
                candidates = NameRenaming.Candidates(covering, lets, read);
                if (candidates.Count == 0)
                    candidates = NameRenaming.InOrder(all, UI.Theming.Theme.Options.On);
            }

            // Every formula and name RefersTo, read once, when the first defined name is picked.
            List<NameSite>? sites = null;
            var skipped = new List<string>();
            RenameModel? model = null;
            void RequestImpact(RenameTarget target) =>
                ExcelAsyncUtil.QueueAsMacro(() =>
                {
                    try
                    {
                        var clock = System.Diagnostics.Stopwatch.StartNew();
                        sites ??= Sites(wb, skipped);
                        var impact = NameRenaming.Measure(target, sites, SheetLevel, skipped);
                        Logger.Info($"Names: {target.FullName} read by {impact.Formulas} formulas, {impact.Names} names "
                                    + $"({sites.Count} formulas and names looked at in {clock.ElapsedMilliseconds} ms)"
                                    + (impact.Caveat is { } caveat ? $"; {caveat}" : ""));
                        Post(model, target, impact);
                    }
                    catch (Exception ex)
                    {
                        Logger.Error("Names.RenameImpact", ex);
                        Post(model, target, RenameImpact.CountFailed);
                    }
                });

            var cellForLet = formulaCell;
            model = new RenameModel(candidates, namesWindow, existing, library, formula, RequestImpact,
                commit => ExcelAsyncUtil.QueueAsMacro(() => Rename(wb, cellForLet, commit)),
                () => ExcelAsyncUtil.QueueAsMacro(OpenNameManager));
            var excelHwnd = new IntPtr(app.Hwnd);
            var at = cell is null ? null : NameSelectionReader.ScreenRect(app, cell);
            Logger.Info($"Names: {(namesWindow ? "names list" : "rename")} with {candidates.Count} candidate(s)");
            NameBoxWindow.Show(excelHwnd, at, model);
        }
        catch (Exception ex)
        {
            Logger.Error("Names.Rename", ex);
        }
        finally
        {
            ShowLambdaPopupCommand.KeysOver(turn);
        }
    }

    /// <summary>Hands a count to the box on its window thread.</summary>
    private static void Post(RenameModel? model, RenameTarget target, RenameImpact impact) =>
        ShowLambdaPopupCommand.InvokeOnWindowThread(d =>
            d.BeginInvoke(new Action(() => model?.SetImpact(target, impact))));

    /// <summary>The cell whose formula holds the LET names: the cell, or its spill's anchor.</summary>
    private static Excel.Range? FormulaCell(Excel.Range cell)
    {
        try
        {
            if (cell.HasFormula is true)
                return cell;
            if (Com.Get(cell, "HasSpill") is true && Com.Get(cell, "SpillParent") is Excel.Range anchor)
                return anchor;
        }
        catch (Exception ex)
        {
            Logger.Info($"Names: formula cell read failed ({ex.GetBaseException().Message})");
        }

        return null;
    }

    /// <summary>Every name but Excel's own, as rename targets, and every name and Table for the taken check.</summary>
    private static List<RenameTarget> ReadTargets(Excel.Workbook wb, out List<ExistingName> existing)
    {
        var targets = new List<RenameTarget>();
        existing = new List<ExistingName>();
        foreach (Excel.Name n in wb.Names)
        {
            try
            {
                var full = n.Name;
                var (sheet, local) = A1.SplitNameKey(full);
                existing.Add(new ExistingName(local, sheet));
                if (NameGuardRules.IsSystemName(full))
                    continue;
                var comment = "";
                try
                {
                    comment = n.Comment ?? "";
                }
                catch
                {
                    // Some names have no comment to read.
                }

                targets.Add(RenameTarget.Defined(full, NamesCommand.RefersToOf(n) ?? "", !n.Visible,
                    comment.StartsWith(LambdaLoader.CommentMarker, StringComparison.Ordinal)));
            }
            catch
            {
                // A broken name: skip it.
            }
        }

        try
        {
            foreach (Excel.Worksheet sheet in wb.Worksheets)
            foreach (Excel.ListObject lo in sheet.ListObjects)
                existing.Add(new ExistingName(lo.Name, null, IsTable: true));
        }
        catch (Exception ex)
        {
            Logger.Info($"Names: Table names failed ({ex.GetBaseException().Message})");
        }

        return targets;
    }

    /// <summary>
    ///     The names whose range covers the active cell. A plain range is checked from its text; a
    ///     spill (<c>#</c>) or structured reference asks Excel for its range.
    /// </summary>
    private static List<RenameTarget> Covering(IEnumerable<RenameTarget> all, Excel.Worksheet ws, Excel.Range cell)
    {
        var at = new CellRect(cell.Row, cell.Column, 1, 1);
        var found = new List<RenameTarget>();
        foreach (var t in all)
        {
            if (t.Sheet is not null && !string.Equals(t.Sheet, ws.Name, StringComparison.OrdinalIgnoreCase))
                continue;
            if (A1.TryParseRefersTo(t.RefersTo, out var sheet, out var areas))
            {
                if (string.Equals(sheet, ws.Name, StringComparison.OrdinalIgnoreCase) && areas.Any(a => a.Contains(at)))
                    found.Add(t);
                continue;
            }

            if (t.RefersTo.IndexOf('#') < 0 && t.RefersTo.IndexOf('[') < 0)
                continue;
            try
            {
                var wb = (Excel.Workbook)ws.Parent;
                var name = NamesCommand.FindName(wb, t.Sheet, t.Name);
                if (name?.RefersToRange is Excel.Range r
                    && string.Equals(r.Worksheet.Name, ws.Name, StringComparison.OrdinalIgnoreCase)
                    && new CellRect(r.Row, r.Column, r.Rows.Count, r.Columns.Count).Contains(at))
                    found.Add(t);
            }
            catch
            {
                // Not a range now (an empty spill, a #REF!): it covers nothing.
            }
        }

        return found;
    }

    /// <summary>Every formula in the workbook (one Formula2 read per sheet's used range) and every name's RefersTo.</summary>
    private static List<NameSite> Sites(Excel.Workbook wb, List<string> skipped)
    {
        var sites = new List<NameSite>();
        foreach (Excel.Worksheet ws in wb.Worksheets)
        {
            try
            {
                var used = ws.UsedRange;
                var rows = used.Rows.Count;
                var cols = used.Columns.Count;
                if ((long)rows * cols > MaxCellsPerSheet)
                {
                    Logger.Info($"Names: {ws.Name}'s used range is too big to count uses in");
                    skipped.Add(ws.Name);
                    continue;
                }

                int r0 = used.Row, c0 = used.Column;
                var values = Com.Get(used, "Formula2");
                if (values is object[,] arr)
                {
                    int lb0 = arr.GetLowerBound(0), lb1 = arr.GetLowerBound(1);
                    for (var i = 0; i < rows; i++)
                    for (var j = 0; j < cols; j++)
                        if (arr[lb0 + i, lb1 + j] is string f && f.StartsWith("=", StringComparison.Ordinal))
                            sites.Add(new NameSite($"{A1.SheetPrefix(ws.Name)}{new CellRect(r0 + i, c0 + j, 1, 1).Address(false)}",
                                ws.Name, f, false));
                }
                else if (values is string one && one.StartsWith("=", StringComparison.Ordinal))
                    sites.Add(new NameSite($"{A1.SheetPrefix(ws.Name)}{new CellRect(r0, c0, 1, 1).Address(false)}", ws.Name, one, false));
            }
            catch (Exception ex)
            {
                Logger.Info($"Names: couldn't read {ws.Name}'s formulas ({ex.GetBaseException().Message})");
                skipped.Add(ws.Name);
            }
        }

        foreach (Excel.Name n in wb.Names)
        {
            try
            {
                var full = n.Name;
                if (NamesCommand.RefersToOf(n) is { } refersTo)
                    sites.Add(new NameSite(full, A1.SplitNameKey(full).Sheet, refersTo, true));
            }
            catch
            {
                // A broken name: skip it.
            }
        }

        return sites;
    }

    /// <summary>Writes the rename (Excel's thread), confirms it took, and records it for <c>Names: undo</c>.</summary>
    private static void Rename(Excel.Workbook wb, Excel.Range? formulaCell, RenameCommit commit)
    {
        var target = commit.Target;
        try
        {
            if (target.IsDefined)
            {
                var name = NamesCommand.FindName(wb, target.Sheet, target.Name);
                if (name is null)
                {
                    StatusNote.Show($"{target.FullName} is gone; not renamed.");
                    return;
                }

                var oldFull = name.Name;
                name.Name = commit.NewName;
                var nowFull = name.Name;
                // Excel silently ignores a rename it doesn't like (the phase 1 probe): check it took.
                if (!string.Equals(A1.SplitNameKey(nowFull).Local, commit.NewName, StringComparison.Ordinal))
                {
                    Logger.Info($"Names: rename of {oldFull} to {commit.NewName} ignored by Excel ({nowFull})");
                    StatusNote.Show($"Excel didn't rename {oldFull} to {commit.NewName}.");
                    return;
                }

                var refersTo = NamesCommand.RefersToOf(name) ?? "";
                NamesCommand.UndoLog.Record(new NameOp(NameOpKind.Rename, wb.FullName, nowFull, refersTo, refersTo,
                    oldFull, wb));
                NameBoxGuard.Rebaseline(wb);
                Logger.Info($"Names: renamed {oldFull} to {nowFull}");
                StatusNote.Show($"{target.Name} → {commit.NewName}");
                return;
            }

            if (formulaCell is null || commit.NewFormula is null)
                return;
            var before = Com.Formula2(formulaCell);
            var where = $"{A1.SheetPrefix(formulaCell.Worksheet.Name)}{formulaCell.Address[false, false]}";
            if (commit.OldFormula is not null && !string.Equals(before, commit.OldFormula, StringComparison.Ordinal))
            {
                Logger.Info($"Names: {where} changed since the rename box opened; LET rename not written");
                StatusNote.Show($"{where} has changed since; {target.Name} not renamed.");
                return;
            }
            SetFormula2(formulaCell, commit.NewFormula);
            var after = Com.Formula2(formulaCell);
            if (!string.Equals(after, commit.NewFormula, StringComparison.Ordinal))
                Logger.Info($"Names: {where} reads back differently after the LET rename: {after}");
            NamesCommand.UndoLog.Record(new NameOp(NameOpKind.LetRename, wb.FullName, where, before, after,
                Book: wb));
            Logger.Info($"Names: renamed LET {target.Name} to {commit.NewName} in {where}");
            StatusNote.Show($"{target.Name} → {commit.NewName} in {where}");
        }
        catch (COMException ex)
        {
            Logger.Error("Names.Rename", ex);
            StatusNote.Show($"{target.Name} wasn't renamed: {ex.Message}");
        }
        catch (Exception ex)
        {
            Logger.Error("Names.Rename", ex);
        }
    }

    /// <summary><c>Names: undo</c> of a LET rename: the cell's old formula back, if nothing changed it since.</summary>
    internal static void UndoFormula(Excel.Workbook? wb, NameUndoStep step)
    {
        if (wb is null)
        {
            StatusNote.Show($"Names: {step.FullName}'s workbook is gone; nothing undone.");
            return;
        }

        var (sheet, address) = A1.SplitNameKey(step.FullName);
        var ws = wb.Worksheets.Cast<Excel.Worksheet>()
            .FirstOrDefault(w => string.Equals(w.Name, sheet, StringComparison.OrdinalIgnoreCase));
        if (ws is null)
        {
            StatusNote.Show($"Names: {step.FullName} is gone; nothing undone.");
            return;
        }

        var cell = ws.Range[address];
        if (!NameUndoLog.StillAsLeft(step, Com.Formula2(cell)))
        {
            StatusNote.Show($"Names: {step.FullName} has changed since; not undone.");
            return;
        }

        SetFormula2(cell, step.RefersTo ?? "");
        Logger.Info($"Names: undo, {step.Description}");
        StatusNote.Show($"Undone: {step.Description}");
    }

    /// <summary>Formula2 through IDispatch (it's newer than the embedded Excel types), as <see cref="Com" /> reads it.</summary>
    private static void SetFormula2(Excel.Range cell, string formula) =>
        cell.GetType().InvokeMember("Formula2", System.Reflection.BindingFlags.SetProperty, null, cell,
            new object[] { formula }, Com.DispatchCulture);

    /// <summary>Alt+N in the list: Excel's own Name Manager. Macro context.</summary>
    private static void OpenNameManager()
    {
        try
        {
            var app = (Excel.Application)ExcelDnaUtil.Application;
            app.Dialogs[(Excel.XlBuiltInDialog)XlDialogNameManager].Show();
        }
        catch (Exception ex)
        {
            Logger.Error("Names.OpenNameManager", ex);
            StatusNote.Show($"Name Manager didn't open ({ex.GetBaseException().Message})");
        }
    }
}
