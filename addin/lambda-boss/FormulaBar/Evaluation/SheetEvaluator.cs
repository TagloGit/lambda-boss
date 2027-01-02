using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

using LambdaBoss.Commands;
using LambdaBoss.Common;

using Excel = Microsoft.Office.Interop.Excel;

namespace LambdaBoss.FormulaBar.Evaluation;

/// <summary>
///     Works out a formula with <c>Worksheet.Evaluate</c>, which leaves Excel's undo list alone. It
///     gives a cell's value only for some formulas, so anything known to differ, or that can't be
///     told, is turned down: the caller then uses <see cref="HiddenSheetEvaluator" />. Macro context.
/// </summary>
internal static class SheetEvaluator
{
    /// <summary>Most defined names followed to see what a formula really calls.</summary>
    private const int MaxNames = 60;

    private const string ValueError = "#VALUE!";

    /// <summary>The value, or null with <paramref name="why" /> it can't be had this way.</summary>
    public static EvalResult? TryEvaluate(Excel.Workbook wb, string formula, string? sheetName, string? address,
        out string why)
    {
        why = "";
        var app = wb.Application;
        Excel.Worksheet? ws = null;
        var saved = wb.Saved;
        try
        {
            ws = SheetOf(app, wb, sheetName, address, out var atCell);
            if (ws is null)
            {
                why = "no sheet to evaluate on";
                return null;
            }

            if ((int)app.ReferenceStyle != (int)Excel.XlReferenceStyle.xlA1)
            {
                why = "R1C1 references";
                return null;
            }

            if (Doubt(wb, ws, formula, atCell) is { } doubt)
            {
                why = doubt;
                return null;
            }

            if (EvalShortener.Shorten(formula, ws.Name) is not { } text)
            {
                why = $"longer than {EvalShortener.MaxLength} characters";
                return null;
            }

            var clock = Stopwatch.StartNew();
            var result = Read(ws, text, formula, address, clock);
            if (result is null)
            {
                why = "a reference to several areas";
                return null;
            }

            // What this can't find or read, a cell sometimes can.
            if (result.Values.Cast<object?>().Any(v => v is EvalError { Text: "#REF!" or "#NAME?" }))
            {
                why = "#REF! or #NAME? that may not be the cell's";
                return null;
            }

            // A cell shows #CALC! for a LAMBDA or an array in an array, where this gives #VALUE!, as it
            // does for a formula it can't read. A real #VALUE! is error type 3.
            if (result.ErrorText == ValueError)
            {
                var probe = $"ERROR.TYPE({text})";
                var type = probe.Length > EvalShortener.MaxLength ? null : Evaluate(ws, probe);
                if (type is not (double or int) || Convert.ToDouble(type) != 3)
                {
                    why = "#VALUE! that may not be the cell's";
                    return null;
                }
            }

            else if (HasValueError(result) && MayHoldLambda(formula))
            {
                why = "#VALUE! in the array that may not be the cell's";
                return null;
            }

            return result;
        }
        catch (Exception ex) when (ex is COMException or TargetInvocationException)
        {
            why = ex.InnerException?.Message ?? ex.Message;
            return null;
        }
        finally
        {
            if (saved && !wb.Saved)
                wb.Saved = true;
            HiddenSheetEvaluator.Release(ws);
            HiddenSheetEvaluator.Release(app);
        }
    }

    private static bool HasValueError(EvalResult result) =>
        result.Values.Cast<object?>().Any(v => v is EvalError { Text: ValueError });

    /// <summary>A LAMBDA may be among the values: a cell shows #CALC! for it.</summary>
    private static bool MayHoldLambda(string formula)
    {
        var safety = EvalSafety.Of(formula);
        return formula.IndexOf("LAMBDA", StringComparison.OrdinalIgnoreCase) >= 0
               || safety.Calls.Count > 0 || safety.Names.Count > 0;
    }

    private static object? Evaluate(Excel.Worksheet ws, string text) =>
        ws.GetType().InvokeMember("Evaluate", BindingFlags.InvokeMethod, null, ws, new object[] { text }, Com.DispatchCulture);

    private static EvalResult? Read(Excel.Worksheet ws, string text, string formula, string? address, Stopwatch clock)
    {
        var value = Evaluate(ws, text);
        int rows = 1, cols = 1;
        if (value is Excel.Range range)
        {
            Excel.Range? part = null;
            try
            {
                if (range.Areas.Count != 1)
                    return null;
                rows = range.Rows.Count;
                cols = range.Columns.Count;
                if (rows > EvalResult.MaxRows || cols > EvalResult.MaxCols)
                    part = range.Resize[Math.Min(rows, EvalResult.MaxRows), Math.Min(cols, EvalResult.MaxCols)];
                value = (part ?? range).Value2;
            }
            finally
            {
                HiddenSheetEvaluator.Release(part);
                HiddenSheetEvaluator.Release(range);
            }
        }
        else if (value is Array array)
        {
            if (array.Rank == 1)
                value = OneRow(array); // a single row comes without its second dimension
            rows = ((Array)value!).GetLength(0);
            cols = ((Array)value).GetLength(1);
        }

        var ms = clock.Elapsed.TotalMilliseconds;
        // As in the cell: too tall or wide to spill from there.
        if (address is not null && !FitsFrom(HiddenSheetEvaluator.CellAddress(address), rows, cols))
            return EvalResult.FromValue2(new EvalError("#SPILL!"), formula, ms);
        var result = EvalResult.FromValue2(value, formula, ms, rows, cols);
        // A formula giving an empty cell shows 0.
        for (var r = 0; r < result.Values.GetLength(0); r++)
            for (var c = 0; c < result.Values.GetLength(1); c++)
                result.Values[r, c] ??= 0d;
        return result;
    }

    internal static object?[,] OneRow(Array array)
    {
        var row = new object?[1, array.Length];
        var from = array.GetLowerBound(0);
        for (var i = 0; i < array.Length; i++)
            row[0, i] = array.GetValue(from + i);
        return row;
    }

    /// <summary>A result this size fits on the sheet from the cell at <paramref name="address" /> (<c>C5</c>).</summary>
    internal static bool FitsFrom(string address, int rows, int cols)
    {
        var letters = address.TakeWhile(char.IsLetter).Count();
        var column = address.Take(letters).Aggregate(0, (n, c) => n * 26 + char.ToUpperInvariant(c) - 'A' + 1);
        var row = int.Parse(address.Substring(letters), System.Globalization.CultureInfo.InvariantCulture);
        return row + rows - 1 <= 1048576 && column + cols - 1 <= 16384;
    }

    /// <summary>
    ///     The sheet to evaluate on: the named one; without a name, the active one (the formula's
    ///     references say their sheets). <paramref name="atCell" />: the source cell is the active cell.
    /// </summary>
    private static Excel.Worksheet? SheetOf(Excel.Application app, Excel.Workbook wb, string? sheetName, string? address,
        out bool atCell)
    {
        atCell = false;
        object? activeBook = app.ActiveWorkbook;
        object? active = wb.ActiveSheet;
        object? cell = null;
        try
        {
            var bookIsActive = activeBook is Excel.Workbook b && b.Name == wb.Name;
            Excel.Worksheet? ws = null;
            if (active is Excel.Worksheet a && (sheetName is null || a.Name == sheetName))
            {
                ws = a;
                active = null; // handed over, not released
            }
            else if (sheetName is not null)
            {
                var sheets = wb.Worksheets;
                ws = (Excel.Worksheet)sheets[sheetName];
                HiddenSheetEvaluator.Release(sheets);
                return ws;
            }

            if (ws is null || !bookIsActive)
                return ws;
            cell = app.ActiveCell;
            atCell = address is not null && cell is Excel.Range r
                                         && r.Address[false, false] == HiddenSheetEvaluator.CellAddress(address);
            return ws;
        }
        finally
        {
            HiddenSheetEvaluator.Release(cell);
            HiddenSheetEvaluator.Release(active);
            HiddenSheetEvaluator.Release(activeBook);
        }
    }

    /// <summary>Why the formula, or a name it reads (and what that reads), might come out differently; null when none.</summary>
    private static string? Doubt(Excel.Workbook wb, Excel.Worksheet ws, string formula, bool atCell)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<(string Text, bool IsName)>();
        queue.Enqueue((formula, false));
        while (queue.Count > 0)
        {
            var (text, isName) = queue.Dequeue();
            var safety = EvalSafety.Of(text, isName);
            if (safety.Why is not null)
                return safety.Why;
            if (safety.ReadsPosition && !atCell)
                return "it depends on its cell, which isn't the active one";
            foreach (var (name, called) in safety.Calls.Select(c => (c, true)).Concat(safety.Names.Select(n => (n, false))))
            {
                if (!seen.Add(name))
                    continue;
                if (seen.Count > MaxNames)
                    return "it reads too many names to check";
                if (RefersTo(ws.Names, name) is { } local)
                    queue.Enqueue((local, true));
                else if (RefersTo(wb.Names, name) is { } refersTo)
                    queue.Enqueue((refersTo, true));
                else if (called)
                    return $"{name} isn't a workbook LAMBDA"; // an add-in's function may look at its cell
            }
        }

        return null;
    }

    private static string? RefersTo(Excel.Names names, string name)
    {
        Excel.Name? item = null;
        try
        {
            item = names.Item(name);
            return item?.RefersTo as string;
        }
        catch (Exception ex) when (ex is COMException or ArgumentException)
        {
            return null; // no such name: a table, or a column in A:C
        }
        finally
        {
            HiddenSheetEvaluator.Release(item);
            HiddenSheetEvaluator.Release(names);
        }
    }
}
