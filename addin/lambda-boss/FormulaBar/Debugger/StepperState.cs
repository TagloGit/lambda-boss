using System.Globalization;

using LambdaBoss.FormulaBar.Folds;

namespace LambdaBoss.FormulaBar.Debugger;

/// <summary>A change of a stepper's step: back, on, first, last, or to a step.</summary>
internal enum StepMove
{
    Previous,
    Next,
    First,
    Last,
    To
}

/// <summary>
///     The editor's fold steppers (spec 0023, #7–#10, #26), without the UI: the folds in the text,
///     each one's step count n (once counted) and chosen step k, and the <see cref="FoldContext" />
///     a span or a fold is evaluated in. Pure: the counts are handed in by the caller.
///     <para>
///         A fold's k survives a change of text while the fold is still there (matched by
///         <see cref="KeyOf" />: its chain of kinds and parameter names, and which occurrence it is).
///         Nested folds (#10): an inner fold's n is counted at its outer folds' steps, so it is
///         unknown again after an outer step changes until the caller counts it again; its k is
///         clamped to the new n.
///     </para>
/// </summary>
internal sealed class StepperState
{
    private readonly Dictionary<string, int> _ks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int?> _counts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _why = new(StringComparer.Ordinal);
    private Dictionary<Fold, string> _keys = new(FoldIdentity.Instance);

    /// <summary>The formula the folds were found in.</summary>
    public string Formula { get; private set; } = "";

    /// <summary>The folds in <see cref="Formula" />, outer before inner.</summary>
    public IReadOnlyList<Fold> Folds { get; private set; } = Array.Empty<Fold>();

    /// <summary>
    ///     Finds the folds in <paramref name="formula" />. Steps chosen for folds still there are kept;
    ///     every count is unknown again (the text changed). False when the text is the same.
    /// </summary>
    public bool Update(string formula)
    {
        formula ??= "";
        if (formula == Formula)
            return false;
        Formula = formula;
        Folds = FoldFinder.Find(formula);
        _keys = Keys(Folds);
        _counts.Clear();
        _why.Clear();

        // Forget the steps of folds that are gone, so a fold typed again starts at 1.
        var live = new HashSet<string>(_keys.Values, StringComparer.Ordinal);
        foreach (var gone in _ks.Keys.Where(k => !live.Contains(k)).ToList())
            _ks.Remove(gone);
        return true;
    }

    /// <summary>Forgets everything (another cell).</summary>
    public void Clear()
    {
        Formula = "";
        Folds = Array.Empty<Fold>();
        _keys = new Dictionary<Fold, string>(FoldIdentity.Instance);
        _ks.Clear();
        _counts.Clear();
        _why.Clear();
    }

    /// <summary>
    ///     A fold's identity across edits: its chain of kinds and parameter names (outer first), and
    ///     which occurrence of that chain it is.
    /// </summary>
    public string KeyOf(Fold fold) => _keys.TryGetValue(fold, out var key) ? key : Signature(fold);

    private static Dictionary<Fold, string> Keys(IReadOnlyList<Fold> folds)
    {
        var keys = new Dictionary<Fold, string>(FoldIdentity.Instance);
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var fold in folds)
        {
            var sig = Signature(fold);
            seen.TryGetValue(sig, out var n);
            seen[sig] = n + 1;
            keys[fold] = sig + "#" + n.ToString(CultureInfo.InvariantCulture);
        }

        return keys;
    }

    private static string Signature(Fold fold) =>
        string.Join("/", fold.Chain().Select(f =>
            f.Kind + "(" + string.Join(",", f.Parameters.Select(p => p.Name.ToUpperInvariant())) + ")"));

    // ------------------------------------------------------------ counts and steps

    /// <summary>The fold's chosen step (1 until one is chosen).</summary>
    public int K(Fold fold) => _ks.TryGetValue(KeyOf(fold), out var k) ? k : 1;

    /// <summary>The fold's step count, or null when it isn't counted (yet) or can't be.</summary>
    public int? Count(Fold fold) => _counts.TryGetValue(KeyOf(fold), out var n) ? n : null;

    /// <summary>True once <see cref="SetCount" /> was called for the fold since the text or an outer step changed.</summary>
    public bool IsCounted(Fold fold) => _counts.ContainsKey(KeyOf(fold));

    /// <summary>Why the fold has no stepper (shown on hover), or null.</summary>
    public string? Refusal(Fold fold) => _why.TryGetValue(KeyOf(fold), out var why) ? why : null;

    /// <summary>
    ///     Records the fold's count (null when it couldn't be had, with <paramref name="why" />) and
    ///     clamps its k to it.
    /// </summary>
    public void SetCount(Fold fold, int? count, string? why = null)
    {
        var key = KeyOf(fold);
        _counts[key] = count;
        _why[key] = count is null ? why ?? "The steps couldn't be counted." : count < 1 ? "No steps: the fold's array is empty." : null;
        if (count is >= 1 && _ks.TryGetValue(key, out var k))
            _ks[key] = Clamp(k, count.Value);
    }

    /// <summary>Forgets the counts of <paramref name="fold" />'s inner folds (an outer step changed).</summary>
    public IReadOnlyList<Fold> Uncount(IEnumerable<Fold> folds)
    {
        var list = folds.ToList();
        foreach (var f in list)
        {
            _counts.Remove(KeyOf(f));
            _why.Remove(KeyOf(f));
        }

        return list;
    }

    /// <summary>A step within <c>1..n</c> (1 when there are no steps).</summary>
    public static int Clamp(int k, int n) => n < 1 ? 1 : Math.Min(Math.Max(1, k), n);

    /// <summary>The step <paramref name="move" /> leads to from <paramref name="k" /> of <paramref name="n" />, clamped.</summary>
    public static int Moved(int k, int n, StepMove move, int to = 1) => Clamp(move switch
    {
        StepMove.Previous => k - 1,
        StepMove.Next => k + 1,
        StepMove.First => 1,
        StepMove.Last => n,
        _ => to
    }, n);

    /// <summary>
    ///     A fold can be stepped: it is counted with at least one step, has no step refusal, and its
    ///     outer folds can be stepped too.
    /// </summary>
    public bool IsSteppable(Fold fold)
    {
        for (var f = fold; f is not null; f = f.Parent)
            if (f.StepRefusal is not null || Count(f) is not >= 1)
                return false;
        return true;
    }

    /// <summary>
    ///     Moves the fold's step. Returns the folds whose counts are now stale (its inner folds) when
    ///     k changed, else an empty list. Does nothing on a fold that can't be stepped.
    /// </summary>
    public IReadOnlyList<Fold> Step(Fold fold, StepMove move, int to = 1)
    {
        if (!IsSteppable(fold))
            return Array.Empty<Fold>();
        var key = KeyOf(fold);
        var k = K(fold);
        var next = Moved(k, Count(fold)!.Value, move, to);
        if (next == k)
            return Array.Empty<Fold>();
        _ks[key] = next;
        return Uncount(Inner(fold));
    }

    /// <summary>The folds nested in <paramref name="fold" />'s LAMBDA body, at any depth.</summary>
    public IReadOnlyList<Fold> Inner(Fold fold) =>
        Folds.Where(f => !ReferenceEquals(f, fold) && f.Chain().Any(c => ReferenceEquals(c, fold))).ToList();

    // ------------------------------------------------------------ where things are evaluated

    /// <summary>
    ///     The fold the caret is in: the innermost whose LAMBDA body holds it, else the one whose
    ///     parameter it is on (the stepper sits there). Null when neither.
    /// </summary>
    public Fold? FoldAt(int caret) => FoldFinder.InnermostAt(Folds, caret) ?? FoldFinder.ByParameterAt(Folds, caret);

    /// <summary>
    ///     The innermost fold that can be stepped whose LAMBDA body holds the whole span
    ///     <c>[start, end]</c>, or null.
    /// </summary>
    public Fold? SteppedFoldFor(int start, int end)
    {
        var span = new TextSpan(Math.Min(start, end), Math.Max(start, end));
        return Folds.Where(f => f.Body.Contains(span) && IsSteppable(f))
            .OrderByDescending(f => f.Depth).ThenByDescending(f => f.Body.Start)
            .FirstOrDefault();
    }

    /// <summary>The context with <paramref name="fold" /> and its outer folds at their chosen steps.</summary>
    public FoldContext ContextFor(Fold fold, string sheet, string? address, string? workbook) =>
        new(Formula, sheet, fold.Chain().Select(f => new FoldStep(f, K(f))).ToList(), address, workbook);

    /// <summary>
    ///     The context a span of <paramref name="formula" /> is evaluated in (F9, Ctrl+Click, pins):
    ///     the innermost stepped fold whose body holds it, at the chosen steps; null when the text
    ///     isn't the one the folds were found in or no stepped body holds the span.
    /// </summary>
    public FoldContext? ContextForSpan(string formula, int start, int end, string sheet, string? address,
        string? workbook)
    {
        if (formula != Formula)
            return null;
        return SteppedFoldFor(start, end) is { } fold ? ContextFor(fold, sheet, address, workbook) : null;
    }

    /// <summary>Where the fold's stepper is drawn: right after its LAMBDA's last parameter.</summary>
    public static int StepperOffset(Fold fold) =>
        fold.Parameters.Count > 0 ? fold.Parameters[fold.Parameters.Count - 1].Span.End : fold.Lambda.Start;

    /// <summary>What the stepper shows: <c>k / n</c>, <c>… </c> while counting, <c>–</c> when it can't step.</summary>
    public string Label(Fold fold)
    {
        if (!IsCounted(fold))
            return "…";
        return Count(fold) is >= 1 and var n && fold.StepRefusal is null
            ? K(fold).ToString(CultureInfo.InvariantCulture) + " / " + n.Value.ToString(CultureInfo.InvariantCulture)
            : "–";
    }
}

/// <summary>Compares by reference (records compare by value); net48 has no <c>FoldIdentity</c>.</summary>
internal sealed class FoldIdentity : IEqualityComparer<object>
{
    public static readonly FoldIdentity Instance = new();

    bool IEqualityComparer<object>.Equals(object? x, object? y) => ReferenceEquals(x, y);

    public int GetHashCode(object obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
}
