using System.Reflection;
using System.Runtime.InteropServices;

using LambdaBoss.Common;

using Excel = Microsoft.Office.Interop.Excel;

namespace LambdaBoss.FormulaBar.Evaluation;

/// <summary>A defined name as Excel has it.</summary>
/// <param name="RefersTo">What it refers to, or null when that can't be read.</param>
/// <param name="IsLocal">It belongs to one sheet, so the hidden sheet doesn't see it.</param>
internal sealed record FoundName(string? RefersTo, bool IsLocal);

/// <param name="WhyNot">Why the hidden sheet may not give the cell's value, as a sentence for the user; null when it does.</param>
/// <param name="FromAddIn">Functions of other add-ins or VBA it uses, which can't be looked into; null for none.</param>
internal sealed record HiddenSheetVerdict(string? WhyNot, string? FromAddIn = null);

/// <summary>
///     Whether the hidden sheet gives the value the cell would: <c>INDIRECT("B2")</c> reads the sheet
///     it is on, so there it reads an empty one. What can't be told counts as no: better no value than
///     a wrong one. Only for another add-in's function there is a value, with a hint: nearly all of them
///     use nothing but their arguments.
/// </summary>
internal static class HiddenSheetCheck
{
    /// <summary>Most defined names followed.</summary>
    internal const int MaxNames = 200;

    /// <summary>Checks a formula. Macro context.</summary>
    public static HiddenSheetVerdict Of(Excel.Workbook wb, string formula, string? sheetName, string? address) =>
        Of(formula, !string.IsNullOrWhiteSpace(address), name => Find(wb, sheetName, name));

    /// <param name="formula">What would be written on the hidden sheet.</param>
    /// <param name="sameAddress">It is written at the address of the cell it comes from.</param>
    /// <param name="find">A defined name, or null when the workbook has none called that.</param>
    internal static HiddenSheetVerdict Of(string formula, bool sameAddress, Func<string, FoundName?> find)
    {
        var foreign = new List<string>();
        return WhyNot(formula, sameAddress, find, foreign) is { } why
            ? new HiddenSheetVerdict(why)
            : new HiddenSheetVerdict(null, foreign.Count > 0 ? string.Join(", ", foreign) : null);
    }

    private static string? WhyNot(string formula, bool sameAddress, Func<string, FoundName?> find, List<string> foreign)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<(string Text, string? Name)>();
        queue.Enqueue((formula, null));
        while (queue.Count > 0)
        {
            var (text, inName) = queue.Dequeue();
            var safety = EvalSafety.Of(text, inName is not null);
            if (safety.IsUnread)
                return inName is null ? "No value: this formula can't be checked." : CantLookInto(inName);
            var used = inName is null ? "" : $", used in {inName},";
            if (safety.OnItsSheet is { } sheetBound)
                return $"No value: {sheetBound}{used} depends on the sheet the formula is on.";
            if (!sameAddress && (safety.ReadsPosition || safety.ReadsOwnRow))
                return $"No value: {(inName is null ? "it" : inName)} depends on the cell the formula is in.";

            foreach (var (name, called) in safety.Calls.Select(c => (c, true)).Concat(safety.Names.Select(n => (n, false))))
            {
                if (!seen.Add(name))
                    continue;
                if (seen.Count > MaxNames)
                    return "No value: the formula uses too many names to check.";
                if (find(name) is not { } found)
                {
                    // Another workbook's name may look at its sheet. What is called is an add-in's function,
                    // and anything else unknown a table, or either is #NAME? in the cell too.
                    if (name.IndexOf('!') >= 0)
                        return CantLookInto(name);
                    if (called)
                        foreign.Add(name);
                    continue;
                }

                if (found.IsLocal && name.IndexOf('!') < 0)
                    return $"No value: the name {name} belongs to one sheet only.";
                if (found.RefersTo is null)
                    return CantLookInto(name);
                queue.Enqueue((found.RefersTo, name));
            }
        }

        return null;
    }

    private static string CantLookInto(string name) =>
        $"No value: {name} can't be looked into, and it may depend on where the formula is.";

    /// <summary>
    ///     The sheet's own name first, as Excel takes it. A formula without its sheet's name (a
    ///     stepper's) might come from any sheet, so then a local name on any of them counts.
    /// </summary>
    private static FoundName? Find(Excel.Workbook wb, string? sheetName, string name)
    {
        if (name.IndexOf('!') < 0)
        {
            var sheets = wb.Worksheets;
            try
            {
                foreach (var o in sheets)
                {
                    try
                    {
                        if (o is Excel.Worksheet ws && (sheetName is null || ws.Name == sheetName)
                                                    && Look(ws.Names, name) is { IsLocal: true } local)
                            return local;
                    }
                    finally
                    {
                        HiddenSheetEvaluator.Release(o);
                    }
                }
            }
            finally
            {
                HiddenSheetEvaluator.Release(sheets);
            }
        }

        return Look(wb.Names, name);
    }

    private static FoundName? Look(Excel.Names names, string name)
    {
        Excel.Name? item = null;
        try
        {
            try
            {
                item = names.Item(name);
            }
            catch (Exception ex) when (ex is COMException or ArgumentException or TargetInvocationException)
            {
                return null; // no such name
            }

            if (item is null)
                return null;
            try
            {
                return new FoundName(item.RefersTo as string, item.Name.IndexOf('!') >= 0);
            }
            catch (Exception ex) when (ex is COMException or TargetInvocationException)
            {
                Logger.Error("FormulaBar/read a name", ex);
                return new FoundName(null, false);
            }
        }
        finally
        {
            HiddenSheetEvaluator.Release(item);
            HiddenSheetEvaluator.Release(names);
        }
    }
}
