using LambdaBoss.FormulaBar.Editor;
using LambdaBoss.FormulaBar.Evaluation;
using LambdaBoss.FormulaBar.Folds;
using LambdaBoss.FormulaBar.Options;

namespace LambdaBoss.FormulaBar.Results;

/// <summary>Who wants an evaluation.</summary>
internal enum EvalAsk
{
    /// <summary>Nobody asked (the value at the caret): only if it costs nothing, whatever the option says.</summary>
    Free,

    /// <summary>Follows from something asked earlier (a pin, a step, typing <c>)</c>).</summary>
    Automatic,

    /// <summary>The user asked (F9, Ctrl+Click).</summary>
    Asked,

    /// <summary>The user asked again, knowing it clears Excel's undo list.</summary>
    Confirmed
}

/// <summary>
///     Lets an evaluation clear Excel's undo list only when it may (option <c>eval-undo</c>). Once the
///     user agreed, the list is empty, and nothing adds to it until the edit ends: the agreement holds
///     until then (<see cref="Forget" />). The only place the results and the debugger evaluate from.
///     Window thread.
/// </summary>
internal sealed class EvalGate
{
    /// <summary>An evaluation slower than this pauses the automatic ones: Excel can't do anything else meanwhile.</summary>
    public const double SlowMs = 300;

    public const string AskSentence = "This value would clear Excel's undo list: press F9 again to go ahead.";
    public const string NeverSentence = "Not evaluated: it would clear Excel's undo list (option \"When a value would cost Excel's undo list\").";

    /// <summary>The user agreed to lose the undo list, in this edit.</summary>
    public bool Agreed { get; private set; }

    /// <summary>How long the last evaluation took, in ms.</summary>
    public double LastMs { get; private set; }

    /// <summary>The last one was slow: skip the automatic ones until one that was asked for is quick.</summary>
    public bool IsSlow => LastMs > SlowMs;

    public void Agree()
    {
        if (!FormulaBarOptions.Is(FormulaBarOptions.EvalUndo, "never"))
            Agreed = true;
    }

    /// <summary>The edit ended, or another cell is shown.</summary>
    public void Forget()
    {
        Agreed = false;
        LastMs = 0;
    }

    /// <summary>May an evaluation asked for like this clear the undo list, under <paramref name="option" />?</summary>
    public static bool MayClearUndo(string option, bool agreed, EvalAsk ask) => option switch
    {
        "never" => false,
        "always" => ask != EvalAsk.Free,
        _ => agreed || ask == EvalAsk.Confirmed
    };

    /// <summary>The result says: this would clear the undo list, and wasn't done.</summary>
    public static bool NeedsConfirm(EvalResult result) => result.Refusal == AskSentence;

    /// <summary>Evaluates a span of a cell's formula.</summary>
    public Task<EvalResult> SpanAsync(string formula, int start, int end, SourceCell source, EvalAsk ask) =>
        Run(ask, () => FormulaEvaluator.EvaluateAsync(formula, start, end, source.Sheet, null, source.Address, source.Workbook));

    /// <summary>Evaluates a ready formula.</summary>
    public Task<EvalResult> FormulaAsync(string formula, string? address, string? workbook, EvalAsk ask) =>
        Run(ask, () => FormulaEvaluator.EvaluateFormulaAsync(formula, address, workbook));

    /// <summary>A fold stepper whose evaluations are asked for like this.</summary>
    public FoldStepper Stepper(EvalAsk ask) => new((formula, address, workbook) => FormulaAsync(formula, address, workbook, ask));

    private async Task<EvalResult> Run(EvalAsk ask, Func<Task<EvalResult>> evaluate)
    {
        if (ask == EvalAsk.Confirmed)
            Agree();
        var option = FormulaBarOptions.Get(FormulaBarOptions.EvalUndo);
        if (!MayClearUndo(option, Agreed, ask))
            return EvalResult.Refused(option == "never" ? NeverSentence : AskSentence);
        var result = await evaluate();
        if (!result.IsRefused && !result.IsFunction)
            LastMs = result.ElapsedMs;
        return result;
    }
}
