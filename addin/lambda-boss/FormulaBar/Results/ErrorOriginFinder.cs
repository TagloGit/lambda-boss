using LambdaBoss.FormulaBar.Evaluation;

namespace LambdaBoss.FormulaBar.Results;

/// <summary>One place an error starts: a span of the formula and its text.</summary>
internal sealed record ErrorOrigin(int Start, int End, string Expression);

/// <summary>What <see cref="ErrorOriginFinder.FindAsync" /> found.</summary>
/// <param name="Error">The formula's error (<c>#DIV/0!</c>), or null when its result has none.</param>
/// <param name="Origins">The innermost expressions giving that error, in formula order.</param>
/// <param name="Evaluations">How many evaluations it took.</param>
/// <param name="Capped">It stopped at the cap: an origin may be an outer expression.</param>
/// <param name="InsideLambda">An origin holds a LAMBDA, or a LAMBDA parameter couldn't be evaluated: the stepper goes further.</param>
/// <param name="Refusal">Why the formula itself couldn't be evaluated, or null.</param>
/// <param name="MayIncludeUntaken">
///     An IF, IFS, CHOOSE or SWITCH whose choice couldn't be told (an array or unknown condition):
///     its branches were all followed, so an origin may sit in one that doesn't run.
/// </param>
internal sealed record ErrorOriginReport(
    string? Error,
    IReadOnlyList<ErrorOrigin> Origins,
    int Evaluations,
    bool Capped,
    bool InsideLambda,
    string? Refusal = null,
    bool MayIncludeUntaken = false);

/// <summary>
///     Error origin (spec 0023, #17): the innermost expressions that give the same error as the
///     whole formula. From the whole formula down, each expression carrying the error has its parts
///     evaluated (a batch per level); an expression carrying it while none of its parts do is an
///     origin. A part "carries" the error when its value is that error or an array holding it, so
///     <c>SUM(A1:A3/B1:B3)</c> leads to the division. Parts are calls, operators and names (cells,
///     LET names, defined names); a LET's names are evaluated through their scope, and a LET name
///     itself is never an origin (its value is). A LAMBDA isn't entered: that's the stepper's job.
///     Pure apart from <c>evaluate</c>.
/// </summary>
internal static class ErrorOriginFinder
{
    public const int MaxEvaluations = 60;

    /// <summary>
    ///     Finds where the error of <paramref name="formula" /> starts. <paramref name="evaluate" />
    ///     evaluates the span <c>[start, end)</c> of the formula (the editor passes
    ///     <see cref="FormulaEvaluator.EvaluateAsync" />); it is called at most <paramref name="cap" />
    ///     times, the parts of one level together.
    /// </summary>
    public static async Task<ErrorOriginReport> FindAsync(string formula, Func<int, int, Task<EvalResult>> evaluate,
        int cap = MaxEvaluations, CancellationToken cancel = default)
    {
        FormulaAst ast;
        try
        {
            ast = FormulaParser.Parse(formula);
        }
        catch (FormatException)
        {
            return new ErrorOriginReport(null, Array.Empty<ErrorOrigin>(), 0, false, false,
                "The formula isn't complete (check its brackets and quotes).");
        }

        var root = ast.Root;
        var whole = await evaluate(root.Start, root.End).ConfigureAwait(true);
        var evaluations = 1;
        if (whole.IsRefused)
            return new ErrorOriginReport(null, Array.Empty<ErrorOrigin>(), evaluations, false, false, whole.Refusal);
        var error = FirstError(whole);
        if (error is null)
            return new ErrorOriginReport(null, Array.Empty<ErrorOrigin>(), evaluations, false, false);

        var origins = new List<FormulaNode>();
        var capped = false;
        var lambdaRefused = false;
        var untaken = false;
        var frontier = new List<Part> { new(root, Empty, false) };
        while (frontier.Count > 0)
        {
            if (cancel.IsCancellationRequested)
                return new ErrorOriginReport(error, Array.Empty<ErrorOrigin>(), evaluations, false, false, Cancelled);

            // Every part of every carrier on this level, evaluated as one batch.
            var children = frontier.Select(p => PartsOf(p)).ToList();
            var pending = children.SelectMany(c => c).Where(c => c.Known is null).ToList();
            var room = Math.Max(0, cap - evaluations);
            if (pending.Count > room)
                capped = true;
            var batch = pending.Take(room).ToList();
            var results = await Task.WhenAll(batch.Select(c => evaluate(c.Node.Start, c.Node.End))).ConfigureAwait(true);
            evaluations += batch.Count;
            var values = new Dictionary<Part, EvalResult>();
            for (var i = 0; i < batch.Count; i++)
                values[batch[i]] = results[i];

            var next = new List<Part>();
            for (var f = 0; f < frontier.Count; f++)
            {
                var parent = frontier[f];
                var parts = children[f];
                if (parts.Any(c => c.Known is null && !values.ContainsKey(c)))
                {
                    // Capped before all its parts were seen: report it as is.
                    AddOrigin(parent);
                    continue;
                }

                EvalResult ValueOf(Part c) => c.Known ?? values[c];
                foreach (var c in parts)
                    if (ValueOf(c).Refusal?.Contains("LAMBDA parameter") == true)
                        lambdaRefused = true;

                // An IF, IFS, CHOOSE or SWITCH runs only its chosen branch: the others don't count.
                var running = Running(parent.Node, parts, ValueOf, error, out var unsure);
                untaken |= unsure;
                var carriers = running.Where(c => Carries(ValueOf(c), error)).ToList();

                if (carriers.Count == 0)
                    AddOrigin(parent);
                else
                    next.AddRange(carriers);
            }

            frontier = next;
        }

        var found = origins.OrderBy(n => n.Start)
            .Select(n => new ErrorOrigin(n.Start, n.End, formula.Substring(n.Start, n.End - n.Start)))
            .ToList();
        var insideLambda = lambdaRefused || origins.Any(o => StateStepParser.Walk(o)
            .Any(n => n is FunctionCallNode call && StateStepParser.IsNamed(call.Name, "LAMBDA")));
        return new ErrorOriginReport(error, found, evaluations, capped, insideLambda, MayIncludeUntaken: untaken);

        void AddOrigin(Part p)
        {
            // A LET name's error is its value's, which is a part of the LET in its own right.
            if (!p.IsBoundName && !origins.Contains(p.Node))
                origins.Add(p.Node);
        }
    }

    /// <summary>The refusal of a search a newer one replaced.</summary>
    public const string Cancelled = "Cancelled: a newer search started.";

    /// <summary>
    ///     The parts of <paramref name="parent" /> that run: all of them, except in IF, IFS, CHOOSE and
    ///     SWITCH, where the chooser's value picks one branch. <paramref name="unsure" /> when the
    ///     choice can't be told (an array or unknown chooser) and every branch was kept.
    /// </summary>
    internal static List<Part> Running(FormulaNode parent, List<Part> parts, Func<Part, EvalResult> valueOf,
        string error, out bool unsure)
    {
        unsure = false;
        if (parent is not FunctionCallNode call)
            return parts;
        var byArg = new Dictionary<int, Part>();
        foreach (var p in parts)
            if (p.ArgIndex >= 0)
                byArg[p.ArgIndex] = p;
        var n = call.Arguments.Count;

        // The value of argument i: a part's value, or for an empty slot nothing.
        object? Scalar(int i, out bool known, out bool carries)
        {
            known = false;
            carries = false;
            if (!byArg.TryGetValue(i, out var part))
            {
                known = i < n; // an empty or skipped argument: no error from it
                return null;
            }

            var v = valueOf(part);
            carries = Carries(v, error);
            if (v.IsRefused || v.IsFunction || v.Rows != 1 || v.Cols != 1 || v.Values.Length == 0)
                return null;
            known = true;
            return v.Values[0, 0];
        }

        List<Part> Keep(IEnumerable<int> args) =>
            parts.Where(p => p.ArgIndex < 0 || args.Contains(p.ArgIndex)).ToList();

        List<Part> All(out bool u)
        {
            u = true;
            return parts;
        }

        if (StateStepParser.IsNamed(call.Name, "IF") && n >= 1)
        {
            var c = Scalar(0, out var known, out var carries);
            if (carries)
                return Keep(new[] { 0 });
            if (!known || Truthy(c) is not { } t)
                return All(out unsure);
            return Keep(new[] { 0, t ? 1 : 2 });
        }

        if (StateStepParser.IsNamed(call.Name, "IFS"))
        {
            var keep = new List<int>();
            for (var i = 0; i + 1 < n; i += 2)
            {
                keep.Add(i);
                var c = Scalar(i, out var known, out var carries);
                if (carries)
                    return Keep(keep);
                if (!known || Truthy(c) is not { } t)
                    return All(out unsure);
                if (t)
                {
                    keep.Add(i + 1);
                    return Keep(keep);
                }
            }

            return Keep(keep);
        }

        if (StateStepParser.IsNamed(call.Name, "CHOOSE") && n >= 2)
        {
            var c = Scalar(0, out var known, out var carries);
            if (carries)
                return Keep(new[] { 0 });
            if (!known || c is not double d)
                return All(out unsure);
            var k = (int)Math.Floor(d);
            return Keep(k >= 1 && k < n ? new[] { 0, k } : new[] { 0 });
        }

        if (StateStepParser.IsNamed(call.Name, "SWITCH") && n >= 3)
        {
            var e = Scalar(0, out var known, out var carries);
            if (carries)
                return Keep(new[] { 0 });
            if (!known)
                return All(out unsure);
            var keep = new List<int> { 0 };
            var i = 1;
            for (; i + 1 < n; i += 2)
            {
                keep.Add(i);
                var v = Scalar(i, out var vKnown, out var vCarries);
                if (vCarries)
                    return Keep(keep);
                if (!vKnown)
                    return All(out unsure);
                if (SameValue(e, v))
                {
                    keep.Add(i + 1);
                    return Keep(keep);
                }
            }

            if (i < n)
                keep.Add(i); // the default
            return Keep(keep);
        }

        return parts;
    }

    /// <summary>A condition's truth as Excel reads it: a boolean, or a number (non-zero); else null.</summary>
    private static bool? Truthy(object? v) => v switch
    {
        bool b => b,
        double d => d != 0,
        null => false,
        _ => null
    };

    /// <summary>SWITCH's match: equal numbers or booleans, or text equal ignoring case.</summary>
    private static bool SameValue(object? a, object? b) => (a, b) switch
    {
        (double x, double y) => x.Equals(y),
        (bool x, bool y) => x == y,
        (string x, string y) => string.Equals(x, y, StringComparison.OrdinalIgnoreCase),
        (null, null) => true,
        _ => false
    };

    /// <summary>The error a result is or holds first (<c>#N/A</c>), or null.</summary>
    internal static string? FirstError(EvalResult result)
    {
        if (result.IsRefused || result.IsFunction)
            return null;
        foreach (var v in result.Values)
            if (v is EvalError e)
                return e.Text;
        return null;
    }

    /// <summary>The result is <paramref name="error" /> or an array holding it.</summary>
    internal static bool Carries(EvalResult result, string error)
    {
        if (result.IsRefused || result.IsFunction)
            return false;
        foreach (var v in result.Values)
            if (v is EvalError e && e.Text == error)
                return true;
        return false;
    }

    private static readonly HashSet<string> Empty = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A part of the formula to look at: its node, the LET and LAMBDA names in scope, and its value if known without Excel.</summary>
    internal sealed class Part
    {
        public Part(FormulaNode node, HashSet<string> bound, bool isBoundName, EvalResult? known = null,
            int argIndex = -1)
        {
            Node = node;
            Bound = bound;
            IsBoundName = isBoundName;
            Known = known;
            ArgIndex = argIndex;
        }

        /// <summary>Which argument of the parent call this part is, or -1.</summary>
        public int ArgIndex { get; }

        public FormulaNode Node { get; }
        public HashSet<string> Bound { get; }
        public bool IsBoundName { get; }
        public EvalResult? Known { get; }
    }

    /// <summary>The parts of <paramref name="parent" /> worth evaluating, with the scope each sees.</summary>
    private static List<Part> PartsOf(Part parent)
    {
        var parts = new List<Part>();
        var bound = parent.Bound;
        switch (parent.Node)
        {
            case FunctionCallNode call when StateStepParser.IsNamed(call.Name, "LAMBDA"):
                break; // the stepper's job
            case FunctionCallNode call when StateStepParser.IsNamed(call.Name, "LET"):
            {
                var args = call.Arguments;
                var scope = new HashSet<string>(bound, StringComparer.OrdinalIgnoreCase);
                var i = 0;
                for (; i + 1 < args.Count; i += 2)
                {
                    Add(args[i + 1], scope);
                    if (args[i] is LeafNode { TokenType: FormulaTokenType.Name } name)
                        scope = new HashSet<string>(scope, StringComparer.OrdinalIgnoreCase) { name.Text };
                }

                if (i < args.Count)
                    Add(args[i], scope);
                break;
            }
            case BinaryNode { Operator: ":" }:
                break; // a range is one thing
            case FunctionCallNode call:
                for (var i = 0; i < call.Arguments.Count; i++)
                    Add(call.Arguments[i], bound, i);
                break;
            default:
                foreach (var child in StateStepParser.Children(parent.Node))
                    Add(child, bound);
                break;
        }

        return parts;

        void Add(FormulaNode node, HashSet<string> scope, int arg = -1)
        {
            switch (node)
            {
                case EmptyArgNode:
                    return;
                case ParenNode { Items.Count: 1 } paren:
                    Add(paren.Items[0], scope, arg); // a group is its content
                    return;
                case LeafNode { TokenType: FormulaTokenType.Error } err:
                    parts.Add(new Part(node, scope, false, Literal(new EvalError(err.Text.ToUpperInvariant())), arg));
                    return;
                case LeafNode { TokenType: FormulaTokenType.Name } leaf:
                    if (leaf.Text.Equals("TRUE", StringComparison.OrdinalIgnoreCase))
                        parts.Add(new Part(node, scope, false, Literal(true), arg));
                    else if (leaf.Text.Equals("FALSE", StringComparison.OrdinalIgnoreCase))
                        parts.Add(new Part(node, scope, false, Literal(false), arg));
                    else
                        parts.Add(new Part(node, scope, scope.Contains(leaf.Text), argIndex: arg));
                    return;
                case LeafNode { TokenType: FormulaTokenType.Number } number:
                    // Known without Excel: CHOOSE's index, IF's condition. Never an error.
                    if (double.TryParse(number.Text, System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out var d))
                        parts.Add(new Part(node, scope, false, Literal(d), arg));
                    return;
                case LeafNode { TokenType: FormulaTokenType.String } text:
                    parts.Add(new Part(node, scope, false, Literal(text.Text[1..^1].Replace("\"\"", "\"")), arg));
                    return;
                case LeafNode:
                    return; // array constants
                default:
                    parts.Add(new Part(node, scope, false, argIndex: arg));
                    return;
            }
        }
    }

    private static EvalResult Literal(object value)
    {
        var values = new object?[1, 1];
        values[0, 0] = value;
        return new EvalResult { Rows = 1, Cols = 1, Values = values };
    }
}
