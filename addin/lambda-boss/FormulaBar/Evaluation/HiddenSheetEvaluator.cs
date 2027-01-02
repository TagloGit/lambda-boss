using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

using LambdaBoss.Commands;
using LambdaBoss.Common;

using Excel = Microsoft.Office.Interop.Excel;

namespace LambdaBoss.FormulaBar.Evaluation;

/// <summary>
///     Evaluates a formula by writing it into A1 of a very hidden sheet in the user's workbook and
///     reading the value (or spill) back (spec 0023, probe P2). The sheet shares the workbook's
///     names, tables and calculation version, so the formula means what it would in the cell, except
///     what <see cref="HiddenSheetCheck" /> turns down first.
///     COM: call on Excel's main thread in a macro context (<c>ExcelAsyncUtil.QueueAsMacro</c>).
///     Every write clears Excel's undo stack.
/// </summary>
internal static class HiddenSheetEvaluator
{
    /// <summary>The hidden sheet's name.</summary>
    public const string SheetName = "__lbeval";

    /// <summary>
    ///     Evaluates <paramref name="formula" /> (with its <c>=</c>) in <paramref name="wb" />, written
    ///     at <paramref name="address" />, the source cell's own address, so <c>ROW()</c>,
    ///     <c>COLUMN()</c>, relative <c>OFFSET</c> and <c>@</c> intersection behave as they do there.
    ///     The cell (and so its spill) is cleared afterwards. A spill that would run off the sheet from
    ///     a far cell comes back as <c>#SPILL!</c>.
    /// </summary>
    public static EvalResult Evaluate(Excel.Workbook? wb, string formula, string? address = null)
    {
        if (wb is null)
            return EvalResult.Refused("No workbook is open.", formula);

        // Every COM object taken here is released at the end (each fetch counts on its RCW, so a
        // release per fetch is balanced): left to the finalizer they kept Excel alive after Quit.
        var app = wb.Application;
        var events = app.EnableEvents;
        // An evaluation isn't an edit: a saved workbook stays saved (no "save changes?" at close).
        var saved = wb.Saved;
        Excel.Worksheet? ws = null;
        Excel.Range? cell = null;
        Excel.Range? spill = null;
        Excel.Range? read = null;
        try
        {
            // Our writes aren't the user's: other handlers (the example check, the editor's
            // selection tracking) mustn't see the sheet being added or the cell being written.
            app.EnableEvents = false;

            ws = FindSheet(wb);
            if (ws is null)
            {
                if (wb.ProtectStructure)
                    return EvalResult.Refused("The workbook is protected, so the evaluator can't add its hidden sheet.",
                        formula);
                ws = AddSheet(wb);
            }

            cell = ws.Range[CellAddress(address)];
            var clock = Stopwatch.StartNew();
            try
            {
                // A text format left here (=A2:A5 takes its cells' formats) would store the formula as text.
                Set(cell, "NumberFormat", "General");
                Set(cell, "Formula2", formula);
            }
            catch (Exception ex) when (ex is COMException or TargetInvocationException)
            {
                return EvalResult.Refused("Excel couldn't read that formula.", formula);
            }

            EvalResult result;
            if (Com.Get(cell, "HasSpill") is true && Com.Get(cell, "SpillingToRange") is Excel.Range spilled)
            {
                spill = spilled;
                var rows = Count(spill, "Rows");
                var cols = Count(spill, "Columns");
                read = rows > EvalResult.MaxRows || cols > EvalResult.MaxCols
                    ? spill.Resize[Math.Min(rows, EvalResult.MaxRows), Math.Min(cols, EvalResult.MaxCols)]
                    : null;
                object? value = (read ?? spill).Value2;
                clock.Stop();
                result = EvalResult.FromValue2(value, formula, clock.Elapsed.TotalMilliseconds, rows, cols);
            }
            else
            {
                object? value = cell.Value2;
                clock.Stop();
                result = EvalResult.FromValue2(value, formula, clock.Elapsed.TotalMilliseconds);
            }

            return result;
        }
        finally
        {
            try
            {
                // The formats too: =A2 takes A2's text format, and the next formula would be stored as text.
                cell?.Clear();
            }
            catch (Exception ex)
            {
                Logger.Error("FormulaBar/Evaluate clear", ex);
            }

            try
            {
                if (saved && !wb.Saved)
                    wb.Saved = true;
            }
            catch (Exception ex)
            {
                Logger.Error("FormulaBar/Evaluate saved", ex);
            }

            app.EnableEvents = events;
            Release(read);
            Release(spill);
            Release(cell);
            Release(ws);
            Release(app);
        }
    }

    /// <summary>A range's <c>Rows.Count</c> or <c>Columns.Count</c>, releasing the collection.</summary>
    private static int Count(Excel.Range range, string part)
    {
        var o = Com.Get(range, part) as Excel.Range;
        try
        {
            return o?.Count ?? 0;
        }
        finally
        {
            Release(o);
        }
    }

    /// <summary>Releases one fetch of a COM object (never throws).</summary>
    internal static void Release(object? o)
    {
        try
        {
            if (o is not null && Marshal.IsComObject(o))
                Marshal.ReleaseComObject(o);
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/release", ex);
        }
    }

    /// <summary>
    ///     Deletes the hidden sheet from <paramref name="wb" />, if it's there, without Excel's
    ///     confirmation prompt. False when it couldn't (a protected workbook).
    /// </summary>
    public static bool RemoveFrom(Excel.Workbook? wb)
    {
        if (wb is null)
            return true;
        var ws = FindSheet(wb);
        if (ws is null)
            return true;
        if (wb.ProtectStructure)
        {
            Release(ws);
            return false;
        }

        var app = wb.Application;
        var alerts = app.DisplayAlerts;
        var events = app.EnableEvents;
        var saved = wb.Saved;
        try
        {
            app.DisplayAlerts = false;
            app.EnableEvents = false;
            try
            {
                ws.Delete();
            }
            catch (COMException)
            {
                // Should a very hidden sheet refuse deletion, unhide it (it doesn't activate) and retry.
                ws.Visible = Excel.XlSheetVisibility.xlSheetHidden;
                ws.Delete();
            }

            return true;
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/RemoveFrom", ex);
            return false;
        }
        finally
        {
            try
            {
                if (saved && !wb.Saved)
                    wb.Saved = true;
            }
            catch (Exception ex)
            {
                Logger.Error("FormulaBar/RemoveFrom saved", ex);
            }

            app.DisplayAlerts = alerts;
            app.EnableEvents = events;
            Release(ws);
            Release(app);
        }
    }

    /// <summary>
    ///     The single-cell A1 address to write at: <c>$C$5</c>, <c>Sheet1!C5</c> and <c>C5:D6</c> all
    ///     give <c>C5</c>; anything that isn't a cell on the grid gives <c>A1</c>.
    /// </summary>
    internal static string CellAddress(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
            return "A1";
        var a = address!.Trim();
        var bang = a.LastIndexOf('!');
        if (bang >= 0)
            a = a[(bang + 1)..];
        var colon = a.IndexOf(':');
        if (colon >= 0)
            a = a[..colon];
        a = a.Replace("$", "").ToUpperInvariant();
        return LetToLambdaBuilder.IsGridCell(a) ? a : "A1";
    }

    private static Excel.Worksheet? FindSheet(Excel.Workbook wb)
    {
        var sheets = wb.Worksheets;
        try
        {
            foreach (var sheet in sheets)
            {
                if (sheet is Excel.Worksheet ws && string.Equals(ws.Name, SheetName, StringComparison.OrdinalIgnoreCase))
                    return ws;
                Release(sheet);
            }

            return null;
        }
        finally
        {
            Release(sheets);
        }
    }

    /// <summary>
    ///     Adds the sheet at the end, very hidden. Adding a sheet activates it, so the sheet that was
    ///     active is activated again before hiding.
    /// </summary>
    private static Excel.Worksheet AddSheet(Excel.Workbook wb)
    {
        var app = wb.Application;
        var screen = app.ScreenUpdating;
        // object, not var: these are variants, and dynamic would bring in the slow DLR binder.
        object? active = wb.ActiveSheet;
        Excel.Worksheet? ws = null;
        try
        {
            app.ScreenUpdating = false;
            var sheets = wb.Sheets;
            var worksheets = wb.Worksheets;
            object last = sheets[sheets.Count];
            try
            {
                ws = (Excel.Worksheet)worksheets.Add(After: last);
            }
            finally
            {
                Release(last);
                Release(worksheets);
                Release(sheets);
            }

            ws.Name = SheetName;
            Activate(active);
            ws.Visible = Excel.XlSheetVisibility.xlSheetVeryHidden;
            Logger.Info($"FormulaBar: added the hidden evaluation sheet to {wb.Name}");
            return ws;
        }
        catch
        {
            // Don't leave a half-made sheet in the user's workbook: delete it (or at least hide it)
            // and put the user back on their sheet.
            if (ws is not null)
                Discard(app, ws);
            try
            {
                Activate(active);
            }
            catch (Exception ex)
            {
                Logger.Error("FormulaBar/AddSheet re-activate", ex);
            }

            throw;
        }
        finally
        {
            app.ScreenUpdating = screen;
            Release(active);
            Release(app);
        }
    }

    private static void Activate(object? sheet)
    {
        if (sheet is not null)
            sheet.GetType().InvokeMember("Activate", BindingFlags.InvokeMethod, null, sheet, null,
                Com.DispatchCulture);
    }

    private static void Discard(Excel.Application app, Excel.Worksheet ws)
    {
        var alerts = app.DisplayAlerts;
        try
        {
            app.DisplayAlerts = false;
            ws.Delete();
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/AddSheet delete", ex);
            try
            {
                ws.Visible = Excel.XlSheetVisibility.xlSheetVeryHidden;
            }
            catch (Exception ex2)
            {
                Logger.Error("FormulaBar/AddSheet hide", ex2);
            }
        }
        finally
        {
            app.DisplayAlerts = alerts;
        }
    }

    private static void Set(object o, string property, object value) =>
        o.GetType().InvokeMember(property, BindingFlags.SetProperty, null, o, new[] { value }, Com.DispatchCulture);
}
