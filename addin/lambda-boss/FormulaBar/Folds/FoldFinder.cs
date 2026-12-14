namespace LambdaBoss.FormulaBar.Folds;

/// <summary>The native folds the stepper understands (spec 0023, features #7–#10).</summary>
internal enum FoldKind
{
    Reduce,
    Scan,
    Map,
    ByRow,
    ByCol,
    MakeArray
}

/// <summary>What a fold's argument is for.</summary>
internal enum FoldArgumentRole
{
    /// <summary>REDUCE/SCAN's initial value (may be empty: <c>REDUCE(, arr, fn)</c>).</summary>
    Initial,

    /// <summary>The array iterated (MAP has one per LAMBDA parameter).</summary>
    Array,

    /// <summary>MAKEARRAY's row count.</summary>
    Rows,

    /// <summary>MAKEARRAY's column count.</summary>
    Columns
}

/// <summary>A span of the formula: <c>[Start, End)</c>.</summary>
internal readonly record struct TextSpan(int Start, int End)
{
    public int Length => End - Start;
    public bool Contains(int at) => Start <= at && at <= End;
    public bool Contains(TextSpan other) => Start <= other.Start && other.End <= End;
}

/// <summary>A fold argument other than its LAMBDA: its role, span and exact text as written.</summary>
internal sealed record FoldArgument(FoldArgumentRole Role, TextSpan Span, string Text)
{
    /// <summary>An omitted argument (<c>REDUCE(, arr, fn)</c>): empty text.</summary>
    public bool IsEmpty => Text.Length == 0;
}

/// <summary>A LAMBDA parameter: its name (brackets of an optional one taken off) and the span of its leaf.</summary>
internal sealed record FoldParameter(string Name, TextSpan Span);

/// <summary>
///     One fold in a formula whose LAMBDA can be stepped: <c>REDUCE(init, arr, LAMBDA(acc, x, body))</c>
///     and its kin. Spans are into the formula <see cref="FoldFinder.Find" /> was given.
/// </summary>
/// <param name="Kind">REDUCE, SCAN, MAP, BYROW, BYCOL or MAKEARRAY.</param>
/// <param name="Name">The function's name as written (<c>_xlfn.REDUCE</c>, <c>reduce</c>).</param>
/// <param name="Call">The whole call.</param>
/// <param name="Lambda">The <c>LAMBDA(…)</c>: inline in the call, or a LET binding's value.</param>
/// <param name="LambdaText">The LAMBDA's text exactly as written.</param>
/// <param name="Parameters">Its parameters, in order.</param>
/// <param name="Body">Its body (the LAMBDA's last argument).</param>
/// <param name="Arguments">The call's other arguments, in order.</param>
/// <param name="Parent">
///     The fold whose LAMBDA body holds this one (#10: a SCAN inside BYROW's LAMBDA), or null. A
///     fold in another fold's <em>arguments</em> isn't nested: it runs once, outside the LAMBDA.
/// </param>
/// <param name="LambdaName">The LET name the LAMBDA is bound to, when the call passes a name; null when inline.</param>
/// <param name="StepRefusal">
///     Why this fold can't be stepped although it was found (an argument reads a name its own
///     LAMBDA reuses as a parameter), or null. The steps table still works.
/// </param>
internal sealed record Fold(
    FoldKind Kind,
    string Name,
    TextSpan Call,
    TextSpan Lambda,
    string LambdaText,
    IReadOnlyList<FoldParameter> Parameters,
    TextSpan Body,
    IReadOnlyList<FoldArgument> Arguments,
    Fold? Parent,
    string? LambdaName,
    string? StepRefusal)
{
    /// <summary>How many folds enclose this one (0 for an outermost fold).</summary>
    public int Depth => Parent is null ? 0 : Parent.Depth + 1;

    /// <summary>REDUCE/SCAN's initial value; null for the other kinds.</summary>
    public FoldArgument? Initial => Arguments.FirstOrDefault(a => a.Role == FoldArgumentRole.Initial);

    /// <summary>The arrays iterated (one for all but MAP); empty for MAKEARRAY.</summary>
    public IReadOnlyList<FoldArgument> Arrays => Arguments.Where(a => a.Role == FoldArgumentRole.Array).ToList();

    /// <summary>MAKEARRAY's rows argument; null for the other kinds.</summary>
    public FoldArgument? RowsArgument => Arguments.FirstOrDefault(a => a.Role == FoldArgumentRole.Rows);

    /// <summary>MAKEARRAY's columns argument; null for the other kinds.</summary>
    public FoldArgument? ColumnsArgument => Arguments.FirstOrDefault(a => a.Role == FoldArgumentRole.Columns);

    /// <summary>The folds from the outermost down to this one.</summary>
    public IReadOnlyList<Fold> Chain()
    {
        var chain = new List<Fold>();
        for (var f = this; f is not null; f = f.Parent)
            chain.Insert(0, f);
        return chain;
    }
}

/// <summary>
///     Finds the folds in a formula whose last argument is a LAMBDA written in the formula:
///     inline, or a LET name bound to one (spec 0023, #7–#10). Pure: no Excel.
///     <para>
///         Not found (skipped): a fold passed a defined name or a LAMBDA parameter (its body isn't in
///         the formula), library folds (REDUCEUNTIL, SCANWHILE…: their LAMBDA's parameters don't map
///         to one element per step), and a LET-bound LAMBDA whose fold's arguments read names that
///         aren't the same at the LAMBDA as at the call (the arguments are evaluated in the LAMBDA's
///         scope).
///     </para>
/// </summary>
internal static class FoldFinder
{
    private static readonly (string Name, FoldKind Kind, int MinArgs, int MaxArgs)[] Natives =
    {
        ("REDUCE", FoldKind.Reduce, 3, 3),
        ("SCAN", FoldKind.Scan, 3, 3),
        ("MAP", FoldKind.Map, 2, 255),
        ("BYROW", FoldKind.ByRow, 2, 2),
        ("BYCOL", FoldKind.ByCol, 2, 2),
        ("MAKEARRAY", FoldKind.MakeArray, 3, 3),
    };

    /// <summary>The folds in <paramref name="formula" />, outer before inner (source order); empty when it doesn't parse.</summary>
    public static IReadOnlyList<Fold> Find(string? formula)
    {
        if (string.IsNullOrWhiteSpace(formula))
            return Array.Empty<Fold>();

        FormulaAst ast;
        try
        {
            ast = FormulaParser.Parse(formula!);
        }
        catch (FormatException)
        {
            return Array.Empty<Fold>();
        }

        var source = formula!;
        var candidates = new List<(FunctionCallNode Call, FoldKind Kind, FunctionCallNode Lambda, string? LetName)>();
        foreach (var node in StateStepParser.Walk(ast.Root))
        {
            if (node is not FunctionCallNode call || KindOf(call) is not { } kind)
                continue;
            var last = Unwrap(call.Arguments[call.Arguments.Count - 1]);
            if (IsLambda(last))
            {
                candidates.Add((call, kind, (FunctionCallNode)last, null));
                continue;
            }

            if (NameOf(last) is { } name && LetBoundLambda(ast.Root, call, name, source) is { } bound)
                candidates.Add((call, kind, bound, name));
        }

        // Parents first: a fold's parent is the nearest enclosing LAMBDA that is a found fold's.
        var byLambda = new Dictionary<FunctionCallNode, Fold>();
        var folds = new List<Fold>();
        foreach (var (call, kind, lambda, letName) in candidates.OrderBy(c => c.Lambda.Start))
        {
            Fold? parent = null;
            var path = PathTo(ast.Root, lambda);
            for (var i = path.Count - 2; i >= 0 && parent is null; i--)
                if (path[i] is FunctionCallNode outer && IsLambda(outer)
                    && path[i + 1] == outer.Arguments[outer.Arguments.Count - 1]
                    && byLambda.TryGetValue(outer, out var p))
                    parent = p;

            var fold = Make(source, call, kind, lambda, letName, parent);
            byLambda[lambda] = fold;
            folds.Add(fold);
        }

        return folds.OrderBy(f => f.Call.Start).ThenBy(f => f.Depth).ToList();
    }

    /// <summary>The innermost fold whose LAMBDA body holds <paramref name="position" />, or null.</summary>
    public static Fold? InnermostAt(IReadOnlyList<Fold> folds, int position) =>
        folds.Where(f => f.Body.Contains(position)).OrderByDescending(f => f.Depth).ThenByDescending(f => f.Body.Start)
            .FirstOrDefault();

    /// <summary>The fold whose LAMBDA has the parameter at <paramref name="position" /> (for a stepper beside it), or null.</summary>
    public static Fold? ByParameterAt(IReadOnlyList<Fold> folds, int position) =>
        folds.FirstOrDefault(f => f.Parameters.Any(p => p.Span.Contains(position)));

    private static FoldKind? KindOf(FunctionCallNode call)
    {
        foreach (var (name, kind, min, max) in Natives)
            if (IsNative(call.Name, name))
                return call.Arguments.Count >= min && call.Arguments.Count <= max ? kind : null;
        return null;
    }

    /// <summary>The native name, bare or with Excel's <c>_xlfn.</c> prefix; a library prefix (<c>lb.MAP</c>) is not the native.</summary>
    private static bool IsNative(string callName, string name) =>
        string.Equals(callName, name, StringComparison.OrdinalIgnoreCase)
        || string.Equals(callName, "_xlfn." + name, StringComparison.OrdinalIgnoreCase);

    private static Fold Make(string source, FunctionCallNode call, FoldKind kind, FunctionCallNode lambda,
        string? letName, Fold? parent)
    {
        var args = call.Arguments;
        var arguments = new List<FoldArgument>();
        for (var i = 0; i < args.Count - 1; i++)
        {
            var role = kind switch
            {
                FoldKind.Reduce or FoldKind.Scan => i == 0 ? FoldArgumentRole.Initial : FoldArgumentRole.Array,
                FoldKind.MakeArray => i == 0 ? FoldArgumentRole.Rows : FoldArgumentRole.Columns,
                _ => FoldArgumentRole.Array
            };
            arguments.Add(new FoldArgument(role, Span(args[i]), TextOf(source, args[i])));
        }

        var parameters = new List<FoldParameter>();
        var largs = lambda.Arguments;
        for (var i = 0; i < largs.Count - 1; i++)
            if (NameOf(largs[i]) is { } raw)
                parameters.Add(new FoldParameter(raw.Trim('[', ']'), Span(largs[i])));

        var body = largs[largs.Count - 1];

        // A parameter's step value reads the fold's arguments, written after the parameters
        // before it in one LET: an argument reading one of those names would see the parameter.
        string? refusal = null;
        var argReads = arguments.Where(a => !a.IsEmpty)
            .SelectMany(a => Reads(a.Text))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var clash = parameters.Take(Math.Max(0, parameters.Count - 1)).FirstOrDefault(p => argReads.Contains(p.Name));
        if (clash is not null && parameters.Count > 1)
            refusal = $"This fold's arguments read `{clash.Name}`, which its LAMBDA also uses as a parameter: "
                      + "rename the parameter to step it.";

        return new Fold(kind, call.Name, Span(call), Span(lambda), TextOf(source, lambda), parameters,
            Span(body), arguments, parent, letName, refusal);
    }

    private static HashSet<string> Reads(string text)
    {
        try
        {
            return Evaluation.SubExpressionBuilder.FreeNames(FormulaParser.Parse(text).Root);
        }
        catch (FormatException)
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    ///     The LAMBDA a LET name passed to <paramref name="call" /> is bound to, when the call's
    ///     arguments read the same bindings at the LAMBDA as at the call; else null.
    /// </summary>
    private static FunctionCallNode? LetBoundLambda(FormulaNode root, FunctionCallNode call, string name, string source)
    {
        var atCall = ScopeAt(root, call);
        if (!atCall.TryGetValue(name, out var declared) || declared.Value is not { } value)
            return null;
        if (Unwrap(value) is not FunctionCallNode lambda || !IsLambda(lambda))
            return null;

        var atLambda = ScopeAt(root, lambda);
        foreach (var arg in call.Arguments.Take(call.Arguments.Count - 1))
        {
            if (arg is EmptyArgNode) continue;
            foreach (var read in Reads(TextOf(source, arg)))
            {
                atCall.TryGetValue(read, out var a);
                atLambda.TryGetValue(read, out var b);
                if (a?.Leaf != b?.Leaf)
                    return null;
            }
        }

        return lambda;
    }

    /// <summary>A name in scope: the leaf that binds it, and its LET value (null for a LAMBDA parameter).</summary>
    private sealed record Declared(FormulaNode Leaf, FormulaNode? Value);

    /// <summary>The LET names and LAMBDA parameters in scope at <paramref name="node" />, inner winning.</summary>
    private static Dictionary<string, Declared> ScopeAt(FormulaNode root, FormulaNode node)
    {
        var scope = new Dictionary<string, Declared>(StringComparer.OrdinalIgnoreCase);
        var path = PathTo(root, node);
        for (var depth = 0; depth < path.Count - 1; depth++)
        {
            if (path[depth] is not FunctionCallNode call)
                continue;
            var child = path[depth + 1];
            var args = call.Arguments;
            var index = -1;
            for (var i = 0; i < args.Count; i++)
                if (args[i] == child)
                    index = i;

            if (StateStepParser.IsNamed(call.Name, "LET"))
            {
                // A value sees the names bound before it; the body sees them all.
                var upTo = index == args.Count - 1 && args.Count % 2 == 1 ? (args.Count - 1) / 2 : index / 2;
                for (var k = 0; k < upTo && 2 * k + 1 < args.Count; k++)
                    if (NameOf(args[2 * k]) is { } n)
                        scope[n] = new Declared(args[2 * k], args[2 * k + 1]);
            }
            else if (IsLambda(call) && index == args.Count - 1)
            {
                foreach (var param in args.Take(args.Count - 1))
                    if (NameOf(param) is { } raw)
                        scope[raw.Trim('[', ']')] = new Declared(param, null);
            }
        }

        return scope;
    }

    internal static List<FormulaNode> PathTo(FormulaNode root, FormulaNode target)
    {
        var path = new List<FormulaNode>();
        Find(root);
        return path;

        bool Find(FormulaNode node)
        {
            path.Add(node);
            if (node == target)
                return true;
            if (node.Start <= target.Start && target.End <= node.End)
                foreach (var child in StateStepParser.Children(node))
                    if (Find(child))
                        return true;
            path.RemoveAt(path.Count - 1);
            return false;
        }
    }

    private static bool IsLambda(FormulaNode node) =>
        node is FunctionCallNode { Arguments.Count: > 0 } call && IsNative(call.Name, "LAMBDA");

    private static FormulaNode Unwrap(FormulaNode node)
    {
        while (node is ParenNode { Items.Count: 1 } paren)
            node = paren.Items[0];
        return node;
    }

    private static string? NameOf(FormulaNode node) =>
        node is LeafNode { TokenType: FormulaTokenType.Name } leaf && !leaf.Text.Contains('!') ? leaf.Text : null;

    private static TextSpan Span(FormulaNode node) => new(node.Start, node.End);

    private static string TextOf(string source, FormulaNode node) =>
        node is EmptyArgNode ? "" : source.Substring(node.Start, node.End - node.Start);
}
