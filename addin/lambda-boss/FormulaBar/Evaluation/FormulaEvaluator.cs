using System.Runtime.CompilerServices;

using ExcelDna.Integration;

using LambdaBoss.Common;
using LambdaBoss.FormulaBar.Options;

using Excel = Microsoft.Office.Interop.Excel;

namespace LambdaBoss.FormulaBar.Evaluation;

/// <summary>
///     The formula bar's evaluator (spec 0023): from any thread, evaluates a selection in a formula,
///     or a whole formula, on Excel's main thread and hands back an <see cref="EvalResult" />.
///     Never throws: a failure comes back as a refusal.
/// </summary>
internal static class FormulaEvaluator
{
    /// <summary>The refusal when Excel hasn't run the evaluation within <see cref="Timeout" />.</summary>
    public const string BusyRefusal =
        "Excel didn't answer within 10 s (a cell or dialog is being edited, or a calculation is still running).";

    public const string AskQuestion = "This would clear Excel's undo list. ";

    /// <summary>The question while editing. Outside an edit F9 is Excel's: <see cref="AskQuestion" /> and a link.</summary>
    public const string AskSentence = AskQuestion + "F9 to go ahead.";

    public const string NeverSentence = "Not shown: it would clear Excel's undo list (see the option for that).";

    private const string ShuttingDown = "Excel is closing.";

    /// <summary>How long a queued evaluation may wait for Excel before it's given up.</summary>
    internal static TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    ///     Evaluates the selection <c>[start, end)</c> of <paramref name="formula" /> (a cell's
    ///     <c>Formula2</c> text on <paramref name="sheetName" />). A selection that can't be evaluated
    ///     returns a refusal at once, and a LAMBDA-valued one returns <see cref="EvalResult.IsFunction" />,
    ///     both without touching Excel.
    /// </summary>
    /// <param name="formula">The cell's formula.</param>
    /// <param name="start">Selection start (a caret when equal to <paramref name="end" />).</param>
    /// <param name="end">Selection end, exclusive.</param>
    /// <param name="sheetName">The source cell's sheet.</param>
    /// <param name="extraBindings">Values for LAMBDA parameters (see <see cref="SubExpressionBuilder.Build" />).</param>
    /// <param name="sourceAddress">
    ///     The source cell's address (<c>C5</c>); the evaluation is written at the same address on the
    ///     hidden sheet, so position-dependent functions agree. A1 when null.
    /// </param>
    /// <param name="workbookName">
    ///     The source cell's workbook (<c>Workbook.Name</c>), captured by the caller when the formula
    ///     was read, so a switch of workbook before Excel runs the evaluation doesn't matter. The
    ///     active workbook at that moment when null.
    /// </param>
    /// <param name="asked">
    ///     The user asked for this value just now (F9, a click), so it can be the yes to
    ///     <see cref="EvalResult.NeedsConfirm" />. False for a value that appears or refreshes by itself.
    /// </param>
    /// <param name="mayClearUndo">
    ///     Settles whether this one may clear Excel's undo list; null leaves it to the option
    ///     <c>eval-undo</c>.
    /// </param>
    public static Task<EvalResult> EvaluateAsync(
        string formula,
        int start,
        int end,
        string sheetName,
        IReadOnlyDictionary<string, string>? extraBindings = null,
        string? sourceAddress = null,
        string? workbookName = null,
        bool asked = false,
        bool? mayClearUndo = null)
    {
        try
        {
            var sub = SubExpressionBuilder.Build(formula, start, end, sheetName, extraBindings);
            if (sub.IsRefused)
                return Task.FromResult(EvalResult.Refused(sub.Refusal!, null, sub.NodeStart, sub.NodeEnd));
            if (sub.IsFunctionValued)
                return Task.FromResult(EvalResult.Function(sub.Formula, sub.NodeStart, sub.NodeEnd));

            return Continue(QueueEvaluation(sub.Formula!, sheetName, sourceAddress, workbookName, asked, mayClearUndo, BareName(sub.Expression)), sub);
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/EvaluateAsync", ex);
            return Task.FromResult(EvalResult.Refused("The evaluator failed: " + ex.Message));
        }

        static async Task<EvalResult> Continue(Task<EvalResult> task, SubExpression sub) =>
            (await task.ConfigureAwait(false)) with { NodeStart = sub.NodeStart, NodeEnd = sub.NodeEnd };
    }

    /// <summary>
    ///     Evaluates a formula the caller built itself (a stepper's), as is: it must already be
    ///     balanced and sheet-qualified. <paramref name="sourceAddress" /> and
    ///     <paramref name="workbookName" /> as for <see cref="EvaluateAsync" />.
    /// </summary>
    public static Task<EvalResult> EvaluateFormulaAsync(string evaluableFormula, string? sourceAddress = null,
        string? workbookName = null, bool asked = true, bool? mayClearUndo = null, string? sheetName = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(evaluableFormula))
                return Task.FromResult(EvalResult.Refused("There is no formula to evaluate."));
            return QueueEvaluation(evaluableFormula, sheetName, sourceAddress, workbookName, asked, mayClearUndo);
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/EvaluateFormulaAsync", ex);
            return Task.FromResult(EvalResult.Refused("The evaluator failed: " + ex.Message, evaluableFormula));
        }
    }

    /// <summary>
    ///     Queues the evaluation as a macro and races it against <see cref="Timeout" />. A timed-out
    ///     evaluation that Excel gets to later is skipped, and its result would be ignored anyway.
    /// </summary>
    // Kept out of line so the pure paths above never need ExcelDna's runtime (unit tests).
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Task<EvalResult> QueueEvaluation(string formula, string? sheetName, string? sourceAddress,
        string? workbookName, bool asked, bool? mayClearUndo, string? bareName = null)
    {
        if (ExcelGate.IsClosed)
            return Task.FromResult(EvalResult.Refused(ShuttingDown, formula));
        var tcs = new TaskCompletionSource<EvalResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        ExcelAsyncUtil.QueueAsMacro(() =>
        {
            if (tcs.Task.IsCompleted)
                return; // timed out: the caller has moved on
            if (!ExcelGate.Allows("an evaluation"))
            {
                tcs.TrySetResult(EvalResult.Refused(ShuttingDown, formula));
                return;
            }

            try
            {
                var app = (Excel.Application)ExcelDnaUtil.Application;
                var wb = FindWorkbook(app, workbookName);
                if (wb is null)
                {
                    tcs.TrySetResult(EvalResult.Refused($"The workbook {workbookName} isn't open.", formula));
                    return;
                }

                try
                {
                    // A bare reference to a workbook LAMBDA (#21) is a function, not the #CALC! Excel shows.
                    tcs.TrySetResult(bareName is not null && IsNamedLambda(wb, bareName)
                        ? EvalResult.Function(formula)
                        : Evaluate(app, wb, formula, sheetName, sourceAddress, asked, mayClearUndo));
                }
                finally
                {
                    HiddenSheetEvaluator.Release(wb);
                }
            }
            catch (Exception ex)
            {
                Logger.Error("FormulaBar/Evaluate", ex);
                tcs.TrySetResult(EvalResult.Refused("Excel couldn't evaluate it: " + ex.Message, formula));
            }
        });

        Task.Delay(Timeout).ContinueWith(
            _ => tcs.TrySetResult(EvalResult.Refused(BusyRefusal, formula)),
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return tcs.Task;
    }

    private static readonly UndoConfirm Confirm = new(); // Excel's thread only

    /// <summary>
    ///     Without touching Excel's undo list when that gives the cell's value; else on the hidden
    ///     sheet, as far as the option <c>eval-undo</c> lets it. Macro context.
    /// </summary>
    internal static EvalResult Evaluate(Excel.Application app, Excel.Workbook wb, string formula, string? sheetName,
        string? sourceAddress, bool asked, bool? mayClearUndo = null)
    {
        formula = TableRefs.OutsideTable(wb, formula, sheetName, sourceAddress);
        if (SheetEvaluator.TryEvaluate(wb, formula, sheetName, sourceAddress, out var why) is { } result)
            return result;
        // Before the question: a yes that clears the undo list must not end in a wrong value.
        var check = HiddenSheetCheck.Of(wb, formula, sheetName, sourceAddress);
        if (check.WhyNot is { } wrong)
            return EvalResult.Refused(wrong, formula);
        var option = FormulaBarOptions.Get(FormulaBarOptions.EvalUndo);
        if (mayClearUndo != true && (mayClearUndo == false || option != "always") && !UndoListIsEmpty(app))
        {
            if (option == "never")
                return EvalResult.Refused(NeverSentence, formula);
            if (mayClearUndo == false || !Confirm.GoesAhead(wb.Name, asked, DateTime.UtcNow))
                return EvalResult.Confirm(AskSentence, formula);
        }

        Logger.Info($"FormulaBar: evaluated on the hidden sheet: {why}");
        return HiddenSheetEvaluator.Evaluate(wb, formula, sourceAddress) with { FromAddIn = check.FromAddIn };
    }

    /// <summary>Excel has nothing to undo, so a write costs nothing. False when that can't be told.</summary>
    private static bool UndoListIsEmpty(Excel.Application app)
    {
        const int undoButton = 128;
        try
        {
            dynamic bars = app.CommandBars;
            dynamic? undo = bars.FindControl(Type.Missing, undoButton);
            return undo is not null && (!(bool)undo.Enabled || (int)undo.ListCount == 0);
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/undo list", ex);
            return false;
        }
    }

    /// <summary>
    ///     The expression when it is nothing but a name (<c>MYFN</c>, not a cell or a call), which a
    ///     workbook LAMBDA might be; else null.
    /// </summary>
    internal static string? BareName(string? expression)
    {
        var e = expression?.Trim();
        if (string.IsNullOrEmpty(e) || !BareNamePattern.IsMatch(e!) || LetToLambdaBuilder.IsGridCell(e!))
            return null;
        return e;
    }

    private static readonly System.Text.RegularExpressions.Regex BareNamePattern =
        new(@"^[A-Za-z_\\][A-Za-z0-9_.\\]*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>The workbook (or one of its sheets) defines <paramref name="name" /> as a LAMBDA. Macro context.</summary>
    private static bool IsNamedLambda(Excel.Workbook wb, string name)
    {
        Excel.Names? names = null;
        try
        {
            names = wb.Names;
            foreach (var o in names)
            {
                try
                {
                    if (o is not Excel.Name n)
                        continue;
                    var full = n.Name;
                    var bang = full.LastIndexOf('!');
                    var local = bang >= 0 ? full[(bang + 1)..] : full;
                    if (!string.Equals(local, name, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (n.RefersTo is string refersTo
                        && refersTo.TrimStart('=', ' ').StartsWith("LAMBDA(", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                finally
                {
                    HiddenSheetEvaluator.Release(o);
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/IsNamedLambda", ex);
        }
        finally
        {
            HiddenSheetEvaluator.Release(names);
        }

        return false;
    }

    private static Excel.Workbook? FindWorkbook(Excel.Application app, string? name)
    {
        if (string.IsNullOrEmpty(name))
            return app.ActiveWorkbook;
        var books = app.Workbooks;
        try
        {
            foreach (var o in books)
            {
                if (o is Excel.Workbook wb && string.Equals(wb.Name, name, StringComparison.OrdinalIgnoreCase))
                    return wb;
                HiddenSheetEvaluator.Release(o);
            }

            return null;
        }
        finally
        {
            HiddenSheetEvaluator.Release(books);
        }
    }
}
