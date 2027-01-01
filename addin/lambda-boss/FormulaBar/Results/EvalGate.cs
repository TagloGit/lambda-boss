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
///     What the results and the debugger evaluate through: it tells the evaluator how the value was
///     asked for, which decides whether it may clear Excel's undo list (option <c>eval-undo</c>), and
///     notes when evaluations are slow. Window thread.
/// </summary>
internal sealed class EvalGate
{
    /// <summary>An evaluation slower than this pauses the automatic ones: Excel can't do anything else meanwhile.</summary>
    public const double SlowMs = 300;

    // A yes covers what follows from it at once (count the steps, then the table); by then the undo
    // list is empty, so nothing more needs one.
    private static readonly TimeSpan YesLasts = TimeSpan.FromSeconds(5);

    private DateTime _agreedAt;

    /// <summary>How long the last evaluation took, in ms.</summary>
    public double LastMs { get; private set; }

    /// <summary>The last one was slow: skip the automatic ones until one that was asked for is quick.</summary>
    public bool IsSlow => LastMs > SlowMs;

    /// <summary>The user said yes to losing the undo list.</summary>
    public void Agree() => _agreedAt = DateTime.UtcNow;

    /// <summary>The edit ended, or another cell is shown.</summary>
    public void Forget()
    {
        _agreedAt = default;
        LastMs = 0;
    }

    /// <summary>
    ///     May this clear the undo list: no, yes, or null to leave it to the option (and to whether the
    ///     list is empty).
    /// </summary>
    public static bool? MayClearUndo(string option, EvalAsk ask, bool agreed) =>
        ask == EvalAsk.Free ? false
        : option != "never" && (agreed || ask == EvalAsk.Confirmed) ? true
        : null;

    /// <summary>Evaluates a span of a cell's formula.</summary>
    public Task<EvalResult> SpanAsync(string formula, int start, int end, SourceCell source, EvalAsk ask) =>
        Run(ask, may => FormulaEvaluator.EvaluateAsync(formula, start, end, source.Sheet, null, source.Address,
            source.Workbook, ask >= EvalAsk.Asked, may));

    /// <summary>Evaluates a ready formula.</summary>
    public Task<EvalResult> FormulaAsync(string formula, string? address, string? workbook, EvalAsk ask) =>
        Run(ask, may => FormulaEvaluator.EvaluateFormulaAsync(formula, address, workbook, ask >= EvalAsk.Asked, may));

    /// <summary>A fold stepper whose evaluations are asked for like this.</summary>
    public FoldStepper Stepper(EvalAsk ask) => new((formula, address, workbook) => FormulaAsync(formula, address, workbook, ask));

    private async Task<EvalResult> Run(EvalAsk ask, Func<bool?, Task<EvalResult>> evaluate)
    {
        if (ask == EvalAsk.Confirmed)
            Agree();
        var result = await evaluate(MayClearUndo(FormulaBarOptions.Get(FormulaBarOptions.EvalUndo), ask,
            DateTime.UtcNow - _agreedAt < YesLasts));
        if (!result.IsRefused && !result.IsFunction)
            LastMs = result.ElapsedMs;
        return result;
    }
}
