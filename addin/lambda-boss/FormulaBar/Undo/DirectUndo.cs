using System.Runtime.InteropServices;

using ExcelDna.Integration;

using LambdaBoss.Commands;
using LambdaBoss.Common;
using LambdaBoss.FormulaBar.Evaluation;

namespace LambdaBoss.FormulaBar.Undo;

/// <summary>One cell of a directly written edit: what it held and what it holds now, as the bar shows it.</summary>
internal sealed record CellEdit(string Workbook, string Sheet, string Address, string Before, string After, string? FormatBefore);

/// <summary>
///     Undo for cells written directly (the <c>commit</c> option, and the fallback): a write through
///     COM empties Excel's undo list, so Excel is given one step of ours at a time through
///     <c>Application.OnUndo</c> and <c>OnRepeat</c>, each setting up the next. Only the bar's own
///     edits; a cell that has changed since stops it. Macro context.
/// </summary>
internal static class DirectUndo
{
    /// <summary>A Ctrl+Enter over more cells than this is written but can't be undone.</summary>
    public const int MaxCells = 2000;

    private static readonly UndoSteps<IReadOnlyList<CellEdit>> Steps = new();

    public static void Add(IReadOnlyList<CellEdit> edits)
    {
        Steps.Add(edits);
        Offer();
    }

    /// <summary>A write that can't be undone: the steps before it can't be reached any more either.</summary>
    public static void Forget() => Steps.Clear();

    public static void Undo() => Apply(Steps.NextUndo, e => e.After, e => e.Before, e => e.FormatBefore, Steps.MarkUndone);

    public static void Redo() => Apply(Steps.NextRedo, e => e.Before, e => e.After, _ => null, Steps.MarkRedone);

    private static void Apply(IReadOnlyList<CellEdit>? edits, Func<CellEdit, string> expected, Func<CellEdit, string> wanted,
        Func<CellEdit, string?> format, Action done)
    {
        if (edits is null || !ExcelGate.Allows("an undo"))
            return;
        var cells = new List<(object Cell, CellEdit Edit)>();
        try
        {
            dynamic app = ExcelDnaUtil.Application;
            foreach (var edit in edits)
            {
                object cell;
                try
                {
                    cell = (object)app.Workbooks[edit.Workbook].Worksheets[edit.Sheet].Range[edit.Address];
                }
                catch (COMException)
                {
                    Logger.Info($"FormulaBar: undo stopped: {edit.Sheet}!{edit.Address} is gone");
                    Steps.Clear();
                    return;
                }

                cells.Add((cell, edit));
                if (FormulaBarCommand.CellText(cell) != expected(edit))
                {
                    Logger.Info($"FormulaBar: undo stopped: {edit.Sheet}!{edit.Address} has changed since");
                    Steps.Clear();
                    return;
                }
            }

            foreach (var (cell, edit) in cells)
            {
                ((dynamic)cell).Formula2 = wanted(edit);
                if (format(edit) is { } f)
                    ((dynamic)cell).NumberFormat = f;
            }

            done();
            // Back to the cell, as Excel's undo does.
            dynamic first = cells[0].Cell;
            first.Worksheet.Parent.Activate();
            first.Worksheet.Activate();
            first.Select();
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/undo", ex);
            Steps.Clear();
        }
        finally
        {
            foreach (var (cell, _) in cells)
                HiddenSheetEvaluator.Release(cell);
        }

        // Excel forgets an OnUndo made inside the macro it runs to undo: make it once that has ended.
        ExcelAsyncUtil.QueueAsMacro(Offer);
    }

    /// <summary>Gives Excel the next step each way. Must come last: any change after it clears them.</summary>
    private static void Offer()
    {
        if (!ExcelGate.Allows("offering undo"))
            return;
        try
        {
            dynamic app = ExcelDnaUtil.Application;
            if (Steps.NextRedo is { } redo)
                app.OnRepeat("Redo formula in " + redo[0].Address, FormulaBarUndoCommands.RedoName);
            if (Steps.NextUndo is { } undo)
                app.OnUndo("Formula in " + undo[0].Address, FormulaBarUndoCommands.UndoName);
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/offer undo", ex);
        }
    }
}

/// <summary>The macros Excel's Undo and Redo run for a directly written formula.</summary>
public static class FormulaBarUndoCommands
{
    internal const string UndoName = "LambdaBossFormulaBarUndo";
    internal const string RedoName = "LambdaBossFormulaBarRedo";

    [ExcelCommand(Name = UndoName)]
    public static void Undo() => DirectUndo.Undo();

    [ExcelCommand(Name = RedoName)]
    public static void Redo() => DirectUndo.Redo();
}
