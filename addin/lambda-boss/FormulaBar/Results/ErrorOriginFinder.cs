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
internal sealed record ErrorOriginReport(
    string? Error,
    IReadOnlyList<ErrorOrigin> Origins,
    int Evaluations,
    bool Capped,
    bool InsideLambda,
    string? Refusal = null);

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
        int cap = MaxEvaluations)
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
        var frontier = new List<Part> { new(root, Empty, false) };
        while (frontier.Count > 0)
        {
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

                var carriers = new List<Part>();
                foreach (var c in parts)
                {
                    var value = c.Known ?? values[c];
                    if (value.Refusal?.Contains("LAMBDA parameter") == true)
                        lambdaRefused = true;
                    if (Carries(value, error))
                        carriers.Add(c);
                }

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
        return new ErrorOriginReport(error, found, evaluations, capped, insideLambda);

        void AddOrigin(Part p)
        {
            // A LET name's error is its value's, which is a part of the LET in its own right.
            if (!p.IsBoundName && !origins.Contains(p.Node))
                origins.Add(p.Node);
        }
    }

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
    private sealed class Part
    {
        public Part(FormulaNode node, HashSet<string> bound, bool isBoundName, EvalResult? known = null)
        {
            Node = node;
            Bound = bound;
            IsBoundName = isBoundName;
            Known = known;
        }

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
            default:
                foreach (var child in StateStepParser.Children(parent.Node))
                    Add(child, bound);
                break;
        }

        return parts;

        void Add(FormulaNode node, HashSet<string> scope)
        {
            switch (node)
            {
                case EmptyArgNode:
                    return;
                case ParenNode { Items.Count: 1 } paren:
                    Add(paren.Items[0], scope); // a group is its content
                    return;
                case LeafNode { TokenType: FormulaTokenType.Error } err:
                    parts.Add(new Part(node, scope, false, Literal(err.Text)));
                    return;
                case LeafNode { TokenType: FormulaTokenType.Name } leaf:
                    if (leaf.Text.Equals("TRUE", StringComparison.OrdinalIgnoreCase)
                        || leaf.Text.Equals("FALSE", StringComparison.OrdinalIgnoreCase))
                        return;
                    parts.Add(new Part(node, scope, scope.Contains(leaf.Text)));
                    return;
                case LeafNode:
                    return; // numbers, strings, array constants
                default:
                    parts.Add(new Part(node, scope, false));
                    return;
            }
        }
    }

    private static EvalResult Literal(string error)
    {
        var values = new object?[1, 1];
        values[0, 0] = new EvalError(error.ToUpperInvariant());
        return new EvalResult { Rows = 1, Cols = 1, Values = values };
    }
}
