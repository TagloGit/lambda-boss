using LambdaBoss.FormulaBar.Editor;
using LambdaBoss.FormulaBar.Evaluation;
using LambdaBoss.FormulaBar.Folds;
using LambdaBoss.FormulaBar.Options;

namespace LambdaBoss.FormulaBar.Results;

/// <summary>Who wants an evaluation.</summary>
internal enum EvalAsk
{
    /// <summary>Nobody asked (the value at the caret, or on typing <c>)</c>): only if it costs nothing, whatever the option says.</summary>
    Free,

    /// <summary>Follows from something asked earlier (a pin, a step).</summary>
    Automatic,

    /// <summary>The user asked (F9, Ctrl+Click).</summary>
    Asked,

    /// <summary>The user pressed F9 at the question: it may clear Excel's undo list.</summary>
    Confirmed
}

/// <summary>
///     What the results and the debugger evaluate through: it tells the evaluator how the value was
///     asked for, which decides whether it may clear Excel's undo list (option <c>eval-undo</c>), and
///     notes when evaluations are slow. What nobody asked for runs one at a time, and is dropped
///     before it reaches Excel when something newer took its place.
/// </summary>
internal sealed class EvalGate
{
    /// <summary>An evaluation slower than this pauses the automatic ones: Excel can't do anything else meanwhile.</summary>
    public const double SlowMs = 300;

    // A yes covers what follows from it at once (count the steps, then the table); by then the undo
    // list is empty, so nothing more needs one.
    private static readonly TimeSpan YesLasts = TimeSpan.FromSeconds(5);

    /// <summary>What an evaluation gives when something newer took its place while it waited.</summary>
    public static readonly EvalResult Superseded = EvalResult.Refused("Something newer took its place.");

    private readonly SemaphoreSlim _automatic = new(1, 1);
    private DateTime _agreedAt;

    /// <summary>How long the last evaluation took, in ms; a quick automatic one doesn't count.</summary>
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
    public Task<EvalResult> SpanAsync(string formula, int start, int end, SourceCell source, EvalAsk ask,
        Func<bool>? wanted = null) =>
        Run(ask, wanted, may => FormulaEvaluator.EvaluateAsync(formula, start, end, source.Sheet, null, source.Address,
            source.Workbook, asked: false, may));

    /// <summary>Evaluates a ready formula.</summary>
    public Task<EvalResult> FormulaAsync(string formula, string? address, string? workbook, EvalAsk ask,
        Func<bool>? wanted = null, string? sheet = null) =>
        Run(ask, wanted, may => FormulaEvaluator.EvaluateFormulaAsync(formula, address, workbook, asked: false, may, sheet));

    /// <summary>A fold stepper whose evaluations are asked for like this.</summary>
    public FoldStepper Stepper(EvalAsk ask, Func<bool>? wanted = null) =>
        new((formula, address, workbook, sheet) => FormulaAsync(formula, address, workbook, ask, wanted, sheet));

    /// <param name="ask">Who wants it.</param>
    /// <param name="wanted">For what nobody asked for: false once something newer took its place.</param>
    /// <param name="evaluate">
    ///     Does it, given <see cref="MayClearUndo" />. It is never told "asked": that lets the evaluator
    ///     take two requests close together for a yes, and only <see cref="EvalAsk.Confirmed" /> is one.
    /// </param>
    internal async Task<EvalResult> Run(EvalAsk ask, Func<bool>? wanted, Func<bool?, Task<EvalResult>> evaluate)
    {
        if (ask == EvalAsk.Confirmed)
            Agree();
        var automatic = ask < EvalAsk.Asked;
        if (automatic)
            await _automatic.WaitAsync();
        try
        {
            if (wanted?.Invoke() == false)
                return Superseded;
            var result = await evaluate(MayClearUndo(FormulaBarOptions.Get(FormulaBarOptions.EvalUndo), ask,
                DateTime.UtcNow - _agreedAt < YesLasts));
            if (TimeOf(result) is { } ms && (ms > SlowMs || !automatic))
                LastMs = ms;
            return result;
        }
        finally
        {
            if (automatic)
                _automatic.Release();
        }
    }

    /// <summary>How long it kept Excel busy, in ms: the whole wait when Excel never answered. Null when it didn't run.</summary>
    public static double? TimeOf(EvalResult result) =>
        result.Refusal == FormulaEvaluator.BusyRefusal ? FormulaEvaluator.Timeout.TotalMilliseconds
        : result.IsRefused || result.IsFunction ? null
        : result.ElapsedMs;
}
