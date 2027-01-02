using System.Windows;
using System.Windows.Interop;

using ExcelDna.Integration;

using LambdaBoss.UI;

using LambdaBoss.Common;

namespace LambdaBoss.Commands;

/// <summary>
///     Slash-command handler for <c>/Gather</c>. Reads the active cell and
///     the multi-selection (PR 7), synthesises a single <c>=LET(...)</c>
///     formula equivalent to the calculation graph rooted at the active
///     cell, and on Save writes the LET back to the sink. PR 7 also routes
///     refusals (cycle in the graph, multi-sink selection) into a
///     <c>MessageBox</c> rather than opening the dialog — as does spec
///     0010's spill-child sink.
/// </summary>
internal static class GatherCommand
{
    /// <summary>The gathered cells on screen, for a look that opens clear of them. Excel's thread.</summary>
    private static IReadOnlyList<NativeMethods.Rect>? WhereItReads(object app, object worksheet, GatherResult result, string sheetName)
    {
        if (!UI.Theming.LookFrame.WantsSources)
            return null;
        try
        {
            var excel = (Microsoft.Office.Interop.Excel.Application)app;
            var sheet = (Microsoft.Office.Interop.Excel.Worksheet)worksheet;
            var found = new List<NativeMethods.Rect>();
            foreach (var (row, column, lastRow, lastColumn) in UI.Theming.ClearPlace.Blocks(result.Bindings.Select(b => b.Source), sheetName))
                if (NameSelectionReader.ScreenRect(excel, Com.Block(sheet, row, column, lastRow, lastColumn)) is { } at)
                    found.Add(at);
            return found;
        }
        catch (Exception ex)
        {
            Logger.Info($"Gather: where its cells are isn't known ({ex.GetBaseException().Message})");
            return null;
        }
    }

    public static void Run()
    {
        try
        {
            dynamic app = ExcelDnaUtil.Application;
            dynamic workbook = app.ActiveWorkbook;
            if (workbook == null)
                return;

            dynamic activeCell = app.ActiveCell;
            if (activeCell == null)
                return;

            dynamic worksheet = activeCell.Worksheet;
            string sheetName = (string)worksheet.Name;
            int sinkColumn = (int)activeCell.Column;
            int sinkRow = (int)activeCell.Row;

            var sink = new CellRef(sheetName, sinkColumn, sinkRow);
            var live = new LiveCellSource(workbook, sheetName);
            var source = new GatherCellMemo(live);

            // A cell with no formula stays a silent no-op — with one
            // exception. A spill child reports HasFormula false (spec 0010's
            // COM spike) yet is a deliberate, nameable mistake: the author
            // pointed at an array's output instead of the formula that
            // produced it. Let it through so the engine can answer with the
            // SpillChildSink diagnostic. An anchor always has a formula, so
            // the Anchor check is belt-and-braces.
            if (!(bool)activeCell.HasFormula)
            {
                var sinkSpill = source.GetSpill(sink);
                if (sinkSpill == null || sinkSpill.Anchor.Equals(sink))
                    return;
            }

            var selection = ReadSelection(app, sheetName, sink);
            var gatherNext = Labs.IsOn(Labs.GatherNext);
            // Read on Excel's thread, before the dialog's own thread starts.
            Dictionary<string, string>? existingNames = gatherNext
                ? ConvertLetToLambdaCommand.GetExistingNames(workbook)
                : null;
            var options = new GatherOptions(gatherNext, TakenNames.Read((object)workbook))
            {
                ReadValues = gatherNext ? live.ReadValues : null,
                LambdaDefinition = name =>
                    existingNames != null && existingNames.TryGetValue(name, out string? refersTo) ? refersTo : null
            };

            GatherResult? result;
            try
            {
                result = GatherEngine.Gather(sink, selection, source, options);
            }
            catch (Exception ex)
            {
                Logger.Error("Gather/Engine", ex);
                ShowError($"Failed to gather: {ex.Message}");
                return;
            }

            if (result == null)
                return;

            if (result.Diagnostic != null)
            {
                Logger.Info($"Gather: refused — {result.Diagnostic.Kind}");
                ShowError(result.Diagnostic.Message);
                return;
            }

            var excelHwnd = new IntPtr(app.Hwnd);

            int firstSinkOffset = gatherNext ? (int)ReadSpillWidth(activeCell) : 1;
            IReadOnlyList<SinkCellInfo>? sinkTargets = gatherNext
                ? (IReadOnlyList<SinkCellInfo>)ReadSinkTargets(app, worksheet, activeCell, sink, firstSinkOffset)
                : null;

            ShowLambdaPopupCommand.AboutCells(() => WhereItReads((object)app, (object)worksheet, result, sheetName));
            ShowLambdaPopupCommand.InvokeOnWindowThread(dispatcher =>
            {
                string? saved = null;
                GatherLambda? savedLambda = null;
                string? letToCheck = null;
                CellRef target = sink;

                dispatcher.Invoke(() =>
                {
                    // Captured closure: PR 10's Recompute reuses the same
                    // sink/selection/source that produced the initial
                    // result, so the dialog only has to pass row state.
                    // The closure runs on the UI thread alongside the
                    // dialog (no thread marshalling needed).
                    GatherResult? Recompute(IReadOnlyList<RowState> rows)
                    {
                        try
                        {
                            return GatherEngine.Recompute(sink, selection, source, rows, options);
                        }
                        catch (Exception ex)
                        {
                            Logger.Error("Gather/Recompute", ex);
                            return null;
                        }
                    }

                    Func<string, string?>? resolveExisting = null;
                    if (existingNames != null)
                    {
                        resolveExisting = name =>
                            existingNames.TryGetValue(name, out string? refersTo) ? refersTo : null;
                    }

                    var window = new GatherWindow(
                        result, Recompute, gatherNext, resolveExisting, sinkTargets, firstSinkOffset,
                        cells => GatherValues.Describe(cells, source, live.ReadValues));
                    var wpfHwnd = new WindowInteropHelper(window).EnsureHandle();
                    WindowPositioner.CenterOnExcel(excelHwnd, wpfHwnd);

                    if (window.ShowDialog() == true)
                    {
                        saved = window.SavedFormula;
                        savedLambda = window.SavedLambda;
                        letToCheck = window.SavedLetToCheck;
                        target = window.SavedTarget;
                    }
                });

                if (saved == null) return;

                try
                {
                    if (letToCheck != null)
                    {
                        var check = (HardcodedCheck)TryHardcoded(
                            app, activeCell, letToCheck, keep: savedLambda == null && target.Equals(sink));
                        if (check == HardcodedCheck.Different)
                        {
                            Logger.Info("Gather: hardcoded result differed, put back");
                            ShowError("With the hardcoded value the result is different, so nothing was changed. "
                                      + "A function in it probably needs the cell itself: switch that row back to an input and save again."
                                      + (IsAutomatic(app) ? "" : "\n\nCalculation is manual, so the cells may also be out of date: press F9 first."));
                            return;
                        }

                        if (check == HardcodedCheck.CantTell)
                            ShowError("The original formula gives a different result each time, so the hardcoded one couldn't be checked against it. It has been written.");
                    }

                    // Spec 0019: a named gather registers the LAMBDA first, so the
                    // call written below evaluates at once.
                    if (savedLambda != null)
                    {
                        LambdaLoader.InjectLambda(savedLambda.Name, savedLambda.Formula);
                        Logger.Info($"Gather: Registered LAMBDA '{savedLambda.Name}'");
                    }

                    // Formula2 is the dynamic-array-aware setter — the
                    // legacy Formula property silently wraps array refs
                    // like `A1#` with the implicit-intersection `@`
                    // operator on write, which would scalarise our LET.
                    if (target.Equals(sink))
                    {
                        activeCell.Formula2 = saved;
                    }
                    else
                    {
                        // Issue #470: the start cell stays as it is, as a fallback. Select
                        // the new cell so filling down starts from it.
                        dynamic targetCell = worksheet.Cells[target.Row, target.Column];
                        targetCell.Formula2 = saved;
                        try
                        {
                            targetCell.Select();
                        }
                        catch (Exception ex)
                        {
                            Logger.Error("Gather/SelectTarget", ex);
                        }
                    }

                    Logger.Info($"Gather: Wrote {(savedLambda != null ? "LAMBDA call" : "LET")} into {target.A1Address}");
                }
                catch (Exception ex)
                {
                    Logger.Error("Gather/SetFormula", ex);
                    ShowError($"Failed to update cell: {ex.Message}");
                }
            });
        }
        catch (Exception ex)
        {
            Logger.Error("Gather", ex);
            ShowError($"Unexpected error: {ex.Message}");
        }
    }

    private enum HardcodedCheck
    {
        Same,
        Different,

        /// <summary>The original formula itself gives something new each time (RAND, NOW).</summary>
        CantTell
    }

    /// <summary>
    ///     #579: tries the LET with its hardcoded values in the start cell and compares the result.
    ///     The dialog refuses the functions known to need a reference; this catches the rest. The
    ///     start cell gets its own formula back unless the result is the same and
    ///     <paramref name="keep" /> is set, and whatever goes wrong.
    /// </summary>
    private static HardcodedCheck TryHardcoded(dynamic app, dynamic startCell, string let, bool keep)
    {
        // With calculation off the start cell may be out of date.
        if (!IsAutomatic(app))
            startCell.Calculate();
        object before = ReadResult(startCell);
        string original = (string)startCell.Formula2;

        var kept = false;
        try
        {
            startCell.Formula2 = let;
            if ((bool)GatherResultCheck.Same(before, ReadResult(startCell)))
            {
                kept = keep;
                return HardcodedCheck.Same;
            }
        }
        finally
        {
            if (!kept)
                startCell.Formula2 = original;
        }

        return (bool)GatherResultCheck.Same(before, ReadResult(startCell))
            ? HardcodedCheck.Different
            : HardcodedCheck.CantTell;
    }

    private static bool IsAutomatic(dynamic app)
    {
        const int xlCalculationAutomatic = -4105;
        return (int)app.Calculation == xlCalculationAutomatic;
    }

    /// <summary>A cell's result: its whole spill, or its value, or what it shows when it has no plain value (an array in a cell).</summary>
    private static object ReadResult(dynamic cell)
    {
        try
        {
            if ((bool)cell.HasSpill)
                return (object)cell.SpillingToRange.Value2;
        }
        catch
        {
            // Excel 365 only.
        }

        object? value = cell.Value2;
        return value ?? (string)cell.Text;
    }

    /// <summary>
    ///     Issue #470: what the cells right of the start cell hold, read on Excel's thread
    ///     so the dialog can say what moving the result there would overwrite. Index
    ///     offset - 1. A cell that can't be read counts as empty.
    /// </summary>
    private static IReadOnlyList<SinkCellInfo> ReadSinkTargets(
        dynamic app, dynamic worksheet, dynamic activeCell, CellRef sink, int firstOffset)
    {
        // Excel's own precedents of the start cell (every level, this sheet): catches
        // whole-column, table and name refs the text check can't see. Throws when the
        // cell has none.
        object? precedents = null;
        try
        {
            precedents = activeCell.Precedents;
        }
        catch
        {
            // No precedents on this sheet.
        }

        var count = Math.Min(GatherSinkTarget.LastOffset(firstOffset), 16384 - sink.Column);
        var infos = new List<SinkCellInfo>(count);
        for (var offset = 1; offset <= count; offset++)
        {
            try
            {
                dynamic cell = worksheet.Cells[sink.Row, sink.Column + offset];
                var hasFormula = (bool)cell.HasFormula;
                var isEmpty = !hasFormula && cell.Value2 == null;
                CellRef? anchor = null;
                object? parent = null;
                try
                {
                    parent = cell.SpillParent;
                }
                catch
                {
                    // Excel 365 only; older builds have no spills.
                }

                if (parent != null)
                {
                    dynamic p = parent;
                    var a = new CellRef(sink.Sheet, (int)p.Column, (int)p.Row);
                    if (a.Column != sink.Column + offset || a.Row != sink.Row)
                        anchor = a;
                }

                var isPrecedent = false;
                if (precedents != null)
                {
                    try
                    {
                        isPrecedent = app.Intersect(cell, precedents) != null;
                    }
                    catch (Exception ex)
                    {
                        Logger.Error("Gather/ReadSinkTargets/Intersect", ex);
                    }
                }

                infos.Add(new SinkCellInfo(isEmpty, hasFormula, anchor, isPrecedent));
            }
            catch (Exception ex)
            {
                Logger.Error("Gather/ReadSinkTargets", ex);
                infos.Add(SinkCellInfo.Empty);
            }
        }

        return infos;
    }

    /// <summary>
    ///     Issue #470: how many columns the start cell's own spill covers (1 when it
    ///     doesn't spill), so the first Alt+Right steps over it.
    /// </summary>
    private static int ReadSpillWidth(dynamic activeCell)
    {
        try
        {
            if (!(bool)activeCell.HasSpill)
                return 1;
            dynamic? rect = activeCell.SpillingToRange;
            return rect == null ? 1 : Math.Max(1, (int)rect.Columns.Count);
        }
        catch
        {
            // Excel 365 only; older builds have no spills.
            return 1;
        }
    }

    private static void ShowError(string message)
    {
        try
        {
            ShowLambdaPopupCommand.KeysBeforeMessage();
            MessageBox.Show(message, "Lambda Boss", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch
        {
            Logger.Info($"ShowError: {message}");
        }
    }

    /// <summary>
    ///     Enumerates every cell in <c>Application.Selection</c> on the
    ///     active sheet, including each disjoint area when the user has
    ///     Ctrl-clicked a multi-area range. Falls back to the sink alone
    ///     if the selection can't be read for any reason — the engine's
    ///     multi-sink check short-circuits on a single-cell list, so this
    ///     keeps the command working even when the COM call surface
    ///     misbehaves. Selections are restricted to the active sheet; we
    ///     don't currently model multi-sheet selections (which Excel
    ///     allows via Ctrl-click on a sheet tab) — those would surface as
    ///     a single-area Selection on the active sheet here, and the
    ///     multi-sink check operates on that subset.
    /// </summary>
    private static List<CellRef> ReadSelection(dynamic app, string sheetName, CellRef sink)
    {
        try
        {
            dynamic? selection = app.Selection;
            if (selection == null)
                return new List<CellRef> { sink };

            var cells = new List<CellRef>();
            dynamic areas = selection.Areas;
            int areaCount = (int)areas.Count;
            for (var a = 1; a <= areaCount; a++)
            {
                dynamic area = areas[a];
                int firstRow = (int)area.Row;
                int firstCol = (int)area.Column;
                int rowCount = (int)area.Rows.Count;
                int colCount = (int)area.Columns.Count;
                for (var r = 0; r < rowCount; r++)
                for (var c = 0; c < colCount; c++)
                    cells.Add(new CellRef(sheetName, firstCol + c, firstRow + r));
            }

            if (cells.Count == 0)
                cells.Add(sink);
            return cells;
        }
        catch (Exception ex)
        {
            Logger.Error("Gather/ReadSelection", ex);
            return new List<CellRef> { sink };
        }
    }

    /// <summary>
    ///     Live adapter over the active workbook. Resolves
    ///     <see cref="CellRef.Sheet" /> case-insensitively against the
    ///     workbook's worksheets and returns null for external-workbook
    ///     refs (we never reach into other workbooks) and for refs into
    ///     sheets that aren't part of this workbook — both classify as
    ///     leaf inputs upstream.
    /// </summary>
    private sealed class LiveCellSource : ICellSource
    {
        private readonly dynamic _workbook;

        public LiveCellSource(dynamic workbook, string sinkSheet)
        {
            _workbook = workbook;
            SinkSheet = sinkSheet;
        }

        public string SinkSheet { get; }

        public string? GetFormula(CellRef cell)
        {
            if (cell.IsExternal)
                return null;
            var sheet = TryGetWorksheet(cell.Sheet);
            if (sheet == null)
                return null;
            try
            {
                dynamic range = sheet.Cells[cell.Row, cell.Column];
                if ((bool)range.HasFormula)
                    return (string)range.Formula2;
                return null;
            }
            catch (Exception ex)
            {
                Logger.Error($"Gather/GetFormula({cell.Sheet}!{cell.A1Address})", ex);
                return null;
            }
        }

        public string? GetCellAboveText(CellRef cell)
        {
            if (cell.IsExternal || cell.Row <= 1)
                return null;
            return ReadStringValue(cell.Sheet, cell.Row - 1, cell.Column,
                $"GetCellAboveText({cell.Sheet}!{cell.A1Address})");
        }

        public string? GetCellLeftText(CellRef cell)
        {
            if (cell.IsExternal || cell.Column <= 1)
                return null;
            return ReadStringValue(cell.Sheet, cell.Row, cell.Column - 1,
                $"GetCellLeftText({cell.Sheet}!{cell.A1Address})");
        }

        public SpillInfo? GetSpill(CellRef cell)
        {
            if (cell.IsExternal)
                return null;
            var sheet = TryGetWorksheet(cell.Sheet);
            if (sheet == null)
                return null;
            try
            {
                dynamic range = sheet.Cells[cell.Row, cell.Column];

                // SpillParent returns the anchor for both the anchor itself
                // and every child of the spill, and null (not an error) for
                // any cell that isn't part of one. Spec 0010's spike pins
                // this — see the Open Questions table.
                dynamic? anchorRange = range.SpillParent;
                if (anchorRange == null)
                    return null;

                var anchor = new CellRef(cell.Sheet, (int)anchorRange.Column, (int)anchorRange.Row);

                // A child's own SpillingToRange is null, so the rectangle is
                // always read from the anchor — one extra dereference, not a
                // conditional fallback. Measured at ~1.6 ms/op on top of the
                // anchor's own read (out-of-process). The walker probes some
                // cells more than once per walk (once on discovery, once per
                // precedent occurrence), so it memoises this call for the
                // duration of a single CellGraphWalker.Walk — see
                // GetSpillMemo there. Nothing is cached across walks, so a
                // Recompute after an edit re-reads live geometry.
                dynamic? rect = anchorRange.SpillingToRange;
                if (rect == null)
                    return null;

                return new SpillInfo(anchor, (int)rect.Rows.Count, (int)rect.Columns.Count);
            }
            catch (Exception ex)
            {
                // Range.SpillParent / SpillingToRange are Excel 365 only. On
                // older builds the properties don't exist and the dynamic
                // call throws — log and treat as non-spilling. The plan
                // documents this as "modern Excel 365 only, no fallback";
                // this catch is the graceful-degradation safety net rather
                // than a feature.
                Logger.Error($"Gather/GetSpill({cell.Sheet}!{cell.A1Address})", ex);
                return null;
            }
        }

        public bool IsLambdaName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return false;
            try
            {
                dynamic? n = _workbook.Names.Item(name);
                var refersTo = n?.RefersTo as string;
                return LambdaSignatureParser.IsLambdaFormula(refersTo);
            }
            catch
            {
                // Names.Item throws on missing names — that's the cheapest
                // existence probe. Built-in functions like SUM aren't in
                // the Names collection so they land here as "not a LAMBDA",
                // which is exactly what PR 8 needs.
                return false;
            }
        }

        /// <summary>#579: the values under a row, as <c>Value2</c> gives them (a date is its serial number).</summary>
        public CellValues ReadValues(CellRef first, int rows, int columns)
        {
            var sheet = first.IsExternal ? null : TryGetWorksheet(first.Sheet);
            if (sheet == null)
                return new CellValues(null, "Its value can't be read.");
            try
            {
                dynamic range = sheet.Range[
                    sheet.Cells[first.Row, first.Column],
                    sheet.Cells[first.Row + rows - 1, first.Column + columns - 1]];

                // True, or null when only some are: a LAMBDA, an array in a cell, a picture, a stock.
                object? rich = null;
                try
                {
                    rich = range.HasRichDataType;
                }
                catch
                {
                    rich = false; // Not in this Excel, so neither are they.
                }

                if (rich is not false)
                    return new CellValues(null, "It isn't a plain number, text, TRUE/FALSE or error.");

                object? value = range.Value2;
                return new CellValues(value as object?[,] ?? new[,] { { value } });
            }
            catch (Exception ex)
            {
                Logger.Error($"Gather/ReadValues({first.Sheet}!{first.A1Address})", ex);
                return new CellValues(null, "Its value can't be read.");
            }
        }

        public CellContent ReadCell(CellRef cell)
        {
            if (cell.IsExternal)
                return new CellContent(true, null);
            var sheet = TryGetWorksheet(cell.Sheet);
            if (sheet == null)
                return new CellContent(true, null);
            try
            {
                dynamic range = sheet.Cells[cell.Row, cell.Column];
                var value = range.Value2;
                if (value == null)
                    return new CellContent(true, null);
                if (value is string s)
                    return s.Length == 0 ? new CellContent(true, null) : new CellContent(false, s);
                return new CellContent(false, null);
            }
            catch (Exception ex)
            {
                Logger.Error($"Gather/ReadCell({cell.Sheet}!{cell.A1Address})", ex);
                return new CellContent(true, null);
            }
        }

        private string? ReadStringValue(string sheetName, int row, int column, string context)
        {
            var sheet = TryGetWorksheet(sheetName);
            if (sheet == null)
                return null;
            try
            {
                dynamic range = sheet.Cells[row, column];
                var value = range.Value2;
                if (value is string s && !string.IsNullOrEmpty(s))
                    return s;
                return null;
            }
            catch (Exception ex)
            {
                Logger.Error($"Gather/{context}", ex);
                return null;
            }
        }

        // The COM Worksheets[name] indexer throws when the name is missing;
        // catching the exception is the cheapest "does this sheet exist?"
        // probe. Walking the collection by index is also valid but pays a
        // round-trip per sheet.
        private dynamic? TryGetWorksheet(string sheetName)
        {
            try
            {
                return _workbook.Worksheets[sheetName];
            }
            catch
            {
                return null;
            }
        }
    }
}
