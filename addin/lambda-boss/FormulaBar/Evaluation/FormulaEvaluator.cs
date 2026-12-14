using System.Runtime.CompilerServices;

using ExcelDna.Integration;

using LambdaBoss.Common;

using Excel = Microsoft.Office.Interop.Excel;

namespace LambdaBoss.FormulaBar.Evaluation;

/// <summary>
///     The formula bar's evaluator (spec 0023): from any thread, evaluates a selection in a formula,
///     or a whole formula, on Excel's main thread and hands back an <see cref="EvalResult" />.
///     Never throws: a failure comes back as a refusal.
/// </summary>
internal static class FormulaEvaluator
{
    /// <summary>
    ///     Evaluates the selection <c>[start, end)</c> of <paramref name="formula" /> (a cell's
    ///     <c>Formula2</c> text on <paramref name="sheetName" />). A selection that can't be evaluated
    ///     returns a refusal at once, and a LAMBDA-valued one returns <see cref="EvalResult.IsFunction" />,
    ///     both without touching Excel.
    /// </summary>
    public static Task<EvalResult> EvaluateAsync(
        string formula,
        int start,
        int end,
        string sheetName,
        IReadOnlyDictionary<string, string>? extraBindings = null)
    {
        SubExpression sub;
        try
        {
            sub = SubExpressionBuilder.Build(formula, start, end, sheetName, extraBindings);
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/Build", ex);
            return Task.FromResult(EvalResult.Refused("The evaluator failed: " + ex.Message));
        }

        if (sub.IsRefused)
            return Task.FromResult(EvalResult.Refused(sub.Refusal!, null, sub.NodeStart, sub.NodeEnd));
        if (sub.IsFunctionValued)
            return Task.FromResult(EvalResult.Function(sub.Formula, sub.NodeStart, sub.NodeEnd));

        return Continue(QueueEvaluation(sub.Formula!), sub);

        static async Task<EvalResult> Continue(Task<EvalResult> task, SubExpression sub) =>
            (await task.ConfigureAwait(false)) with { NodeStart = sub.NodeStart, NodeEnd = sub.NodeEnd };
    }

    /// <summary>
    ///     Evaluates a formula the caller built itself (a stepper's), as is: it must already be
    ///     balanced and sheet-qualified.
    /// </summary>
    public static Task<EvalResult> EvaluateFormulaAsync(string evaluableFormula)
    {
        if (string.IsNullOrWhiteSpace(evaluableFormula))
            return Task.FromResult(EvalResult.Refused("There is no formula to evaluate."));
        try
        {
            return QueueEvaluation(evaluableFormula);
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/Queue", ex);
            return Task.FromResult(EvalResult.Refused("The evaluator failed: " + ex.Message, evaluableFormula));
        }
    }

    // Kept out of line so the pure paths above never need ExcelDna's runtime (unit tests).
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Task<EvalResult> QueueEvaluation(string formula)
    {
        var tcs = new TaskCompletionSource<EvalResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        ExcelAsyncUtil.QueueAsMacro(() =>
        {
            try
            {
                var app = (Excel.Application)ExcelDnaUtil.Application;
                tcs.TrySetResult(HiddenSheetEvaluator.Evaluate(app.ActiveWorkbook, formula));
            }
            catch (Exception ex)
            {
                Logger.Error("FormulaBar/Evaluate", ex);
                tcs.TrySetResult(EvalResult.Refused("Excel couldn't evaluate it: " + ex.Message, formula));
            }
        });
        return tcs.Task;
    }
}
