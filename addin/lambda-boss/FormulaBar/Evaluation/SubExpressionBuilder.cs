using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace LambdaBoss.FormulaBar.Evaluation;

/// <summary>
///     What <see cref="SubExpressionBuilder.Build" /> made of a selection: either an evaluable
///     <see cref="Formula" /> for the node the selection resolved to, or a <see cref="Refusal" />
///     a user can read.
/// </summary>
/// <param name="Formula">
///     The formula to write into a cell (<c>=LET(…, expr)</c> or <c>=expr</c>), sheet-qualified so it
///     means the same on any sheet. Null on a refusal.
/// </param>
/// <param name="NodeStart">Start of the resolved node in the source formula, or -1 when nothing resolved.</param>
/// <param name="NodeEnd">End (exclusive) of the resolved node in the source formula, or -1.</param>
/// <param name="Refusal">Why nothing can be evaluated, in words for the user; null on success.</param>
/// <param name="IsFunctionValued">
///     The node is a <c>LAMBDA(…)</c>, or a name bound to one: Excel would show <c>#CALC!</c>, the
///     UI should say "a function".
/// </param>
/// <param name="Expression">The node's own text as emitted (sheet-qualified), without the scope around it.</param>
internal sealed record SubExpression(
    string? Formula,
    int NodeStart,
    int NodeEnd,
    string? Refusal,
    bool IsFunctionValued = false,
    string? Expression = null)
{
    public bool IsRefused => Refusal is not null;

    internal static SubExpression Refuse(string why, int start = -1, int end = -1) =>
        new(null, start, end, why);
}

/// <summary>
///     Turns a selection in a cell's formula into a formula that evaluates just that part (spec
///     0023, epic #543): the selection resolves to one node of the parsed formula, the
///     <c>LET</c> names and bound <c>LAMBDA</c> parameters it reads are carried in around it, and
///     every cell reference is qualified with the source sheet so the formula can be written on a
///     hidden sheet. Pure: no Excel.
/// </summary>
internal static class SubExpressionBuilder
{
    public const string SelectWholeExpression =
        "Select a whole expression, or put the cursor in a function name.";

    private static readonly Regex ColumnPattern = new(@"^\$?([A-Za-z]{1,3})$", RegexOptions.CultureInvariant);
    private static readonly Regex RowPattern = new(@"^\$?([0-9]{1,7})$", RegexOptions.CultureInvariant);
    private static readonly Regex PlainSheetName = new(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant);
    private static readonly Regex R1C1Like = new(@"^[Rr][0-9]*[Cc]?[0-9]*$|^[Cc][0-9]*$", RegexOptions.CultureInvariant);

    /// <summary>
    ///     Builds the evaluable formula for the selection <c>[start, end)</c> of <paramref name="formula" />.
    /// </summary>
    /// <param name="formula">The cell's formula as <c>Formula2</c> gives it (with the leading <c>=</c>).</param>
    /// <param name="start">Selection start (a caret when equal to <paramref name="end" />).</param>
    /// <param name="end">Selection end, exclusive.</param>
    /// <param name="sheetName">The sheet the formula lives on; its references are qualified with it.</param>
    /// <param name="extraBindings">
    ///     Values for <c>LAMBDA</c> parameters (name → expression text), e.g. from a fold stepper. A
    ///     parameter the evaluated node needs and that isn't here refuses.
    /// </param>
    /// <param name="bindingsAt">
    ///     Values for <c>LAMBDA</c> parameters by the parameter's position in
    ///     <paramref name="formula" /> (the start of its name), which win over
    ///     <paramref name="extraBindings" />: an inner LAMBDA reusing an outer parameter's name
    ///     still gets its own value (the fold stepper's nested folds).
    /// </param>
    public static SubExpression Build(
        string formula,
        int start,
        int end,
        string sheetName,
        IReadOnlyDictionary<string, string>? extraBindings = null,
        IReadOnlyDictionary<int, string>? bindingsAt = null)
    {
        if (!TryParse(formula, out var ast, out var refusal))
            return refusal!;

        var target = Resolve(ast!, formula, start, end);
        if (target is null)
            return SubExpression.Refuse(SelectWholeExpression);

        return Assemble(formula, ast!, target, null, sheetName, extraBindings, bindingsAt);
    }

    /// <summary>
    ///     Builds the evaluable formula for a free <paramref name="expression" /> (a watch, a fold's
    ///     steps table) as if it were written at the node <c>[scopeStart, scopeEnd)</c> of
    ///     <paramref name="formula" /> resolves to: it reads the LET names and LAMBDA parameters in
    ///     scope there, bound as <see cref="Build" /> binds them. The result's node span is -1.
    /// </summary>
    /// <param name="formula">The cell's formula, for scope.</param>
    /// <param name="scopeStart">Start of the node whose scope the expression is read in.</param>
    /// <param name="scopeEnd">End (exclusive) of that node.</param>
    /// <param name="expression">The expression, in the formula's own names (a leading <c>=</c> is dropped).</param>
    /// <param name="sheetName">As for <see cref="Build" />.</param>
    /// <param name="extraBindings">As for <see cref="Build" />.</param>
    /// <param name="bindingsAt">As for <see cref="Build" />.</param>
    public static SubExpression BuildExpression(
        string formula,
        int scopeStart,
        int scopeEnd,
        string expression,
        string sheetName,
        IReadOnlyDictionary<string, string>? extraBindings = null,
        IReadOnlyDictionary<int, string>? bindingsAt = null)
    {
        if (!TryParse(formula, out var ast, out var refusal))
            return refusal!;

        var text = (expression ?? "").Trim();
        if (text.StartsWith("=", StringComparison.Ordinal))
            text = text.Substring(1).Trim();
        if (text.Length == 0)
            return SubExpression.Refuse("There is no expression to evaluate.");

        FormulaNode root;
        try
        {
            root = FormulaParser.Parse(text).Root;
        }
        catch (FormatException ex)
        {
            return SubExpression.Refuse(
                "The expression isn't complete (check its brackets and quotes): " + ex.Message);
        }

        var scope = Resolve(ast!, formula, scopeStart, scopeEnd);
        if (scope is null)
            return SubExpression.Refuse(SelectWholeExpression);

        return Assemble(formula, ast!, scope, new FreeExpression(text, root), sheetName, extraBindings,
            bindingsAt);
    }

    private static bool TryParse(string formula, out FormulaAst? ast, out SubExpression? refusal)
    {
        ast = null;
        refusal = null;
        if (string.IsNullOrWhiteSpace(formula))
        {
            refusal = SubExpression.Refuse("There is no formula to evaluate.");
            return false;
        }

        try
        {
            ast = FormulaParser.Parse(formula);
            return true;
        }
        catch (FormatException ex)
        {
            // Excel's Formula2 would silently "fix" an unbalanced formula and evaluate something
            // the user didn't write, so a formula that doesn't parse is refused here.
            refusal = SubExpression.Refuse(
                "The formula isn't complete (check its brackets and quotes): " + ex.Message);
            return false;
        }
    }

    /// <summary>A free expression's text and parse, evaluated in a node's scope.</summary>
    private sealed record FreeExpression(string Text, FormulaNode Root);

    /// <summary>
    ///     The evaluable formula for <paramref name="target" /> (or for <paramref name="free" />, read
    ///     in <paramref name="target" />'s scope).
    /// </summary>
    private static SubExpression Assemble(
        string formula,
        FormulaAst ast,
        FormulaNode target,
        FreeExpression? free,
        string sheetName,
        IReadOnlyDictionary<string, string>? extraBindings,
        IReadOnlyDictionary<int, string>? bindingsAt)
    {
        var extras = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (extraBindings is not null)
            foreach (var (name, value) in extraBindings)
                extras[name] = value;

        var path = PathTo(ast.Root, target);
        var entries = new List<ScopeEntry>();
        string? selfName = null;
        for (var depth = 0; depth < path.Count - 1; depth++)
        {
            if (path[depth] is not FunctionCallNode call)
                continue;
            var child = path[depth + 1];
            var index = IndexOf(call.Arguments, child);
            var args = call.Arguments;

            if (StateStepParser.IsNamed(call.Name, "LET"))
            {
                var pairs = (args.Count - 1) / 2;
                int upTo; // pairs [0, upTo) are in scope
                if (index == args.Count - 1 && args.Count % 2 == 1)
                    upTo = pairs;
                else if (index % 2 == 1)
                    upTo = index / 2;
                else
                {
                    // The node is a LET name itself: show the value it's bound to.
                    upTo = index / 2 + 1;
                    if (free is null && child == target && NameOf(child) is { } n)
                        selfName = n;
                }

                for (var k = 0; k < upTo && 2 * k + 1 < args.Count; k++)
                {
                    if (NameOf(args[2 * k]) is not { } name) continue;
                    entries.Add(ScopeEntry.Let(name, args[2 * k + 1]));
                }
            }
            else if (StateStepParser.IsNamed(call.Name, "LAMBDA") && args.Count > 0)
            {
                var isBody = index == args.Count - 1;
                if (free is null && !isBody && child == target && NameOf(child) is { } p)
                    selfName = p.Trim('[', ']');

                foreach (var param in args.Take(args.Count - 1))
                {
                    if (NameOf(param) is not { } raw) continue;
                    var name = raw.Trim('[', ']');
                    if (bindingsAt is not null && bindingsAt.TryGetValue(param.Start, out var at))
                        entries.Add(ScopeEntry.Extra(name, at));
                    else if (extras.TryGetValue(name, out var value))
                        entries.Add(ScopeEntry.Extra(name, value));
                    else
                        entries.Add(ScopeEntry.Unbound(name));
                }
            }
        }

        // Keep only the scope the node reads, following names back through earlier bindings. A
        // call reads a LET binding (it can hold a LAMBDA) and a parameter (it can be passed one),
        // except that a call spelled like a built-in in another case is the built-in: N(…) inside
        // LAMBDA(n, …) is N, while n(…) or fn(…) call the parameter.
        var needed = free is not null
            ? FreeReads(free.Root)
            : selfName is not null
                ? new Reads(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { selfName })
                : FreeReads(target);
        var kept = new List<int>();
        for (var i = entries.Count - 1; i >= 0; i--)
        {
            var entry = entries[i];
            var read = needed.Names.Remove(entry.Name);
            read |= needed.TakeCalls(entry.Name, entry.Kind == ScopeKind.Let);
            if (!read)
                continue;
            if (entry.Kind == ScopeKind.Unbound)
                return SubExpression.Refuse(
                    $"`{entry.Name}` is a LAMBDA parameter: step the fold to give it a value.",
                    target.Start, target.End);
            needed.Add(entry.FreeReads());
            kept.Add(i);
        }

        kept.Reverse();

        // A name is a LET name or parameter, not a cell or column, only where it's in scope: in
        // LET(d, D:D, …) the D:D is still column D. Each value sees the names bound before it.
        var prefix = SheetPrefix(sheetName);
        var inScope = entries.Select(e => e.Name).ToList();
        var expression = free is not null
            ? Qualify(free.Text, free.Root, inScope, prefix)
            : selfName ?? Qualify(formula, target, inScope, prefix);

        var readName = free is not null ? NameOf(free.Root) : selfName ?? NameOf(target);
        var keptEntries = kept.Select(i => entries[i]).ToList();
        var isFunction = IsLambdaCall(free?.Root ?? target)
                         || (readName is not null && BindingOf(keptEntries, readName) is { } bound && bound.IsLambda());

        var sb = new StringBuilder("=");
        var open = 0;
        var group = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var i in kept)
        {
            var entry = entries[i];
            if (open == 0 || !group.Add(entry.Name))
            {
                // A new LET for the first binding, and again when a name repeats (an inner LET or
                // LAMBDA reusing an outer name): one LET can't bind a name twice.
                sb.Append("LET(");
                open++;
                group.Clear();
                group.Add(entry.Name);
            }

            sb.Append(entry.Name).Append(',')
                .Append(entry.ValueText(formula, inScope.Take(i).ToList(), prefix)).Append(',');
        }

        sb.Append(expression);
        sb.Append(')', open);

        return free is not null
            ? new SubExpression(sb.ToString(), -1, -1, null, isFunction, expression)
            : new SubExpression(sb.ToString(), target.Start, target.End, null, isFunction, expression);
    }

    // ------------------------------------------------------------ resolving the selection

    /// <summary>The node the selection means, or null when it doesn't mean one.</summary>
    internal static FormulaNode? Resolve(FormulaAst ast, string formula, int start, int end)
    {
        if (start > end)
            (start, end) = (end, start);
        start = Math.Max(0, Math.Min(start, formula.Length));
        end = Math.Max(0, Math.Min(end, formula.Length));

        // The '=' marker isn't part of any expression.
        if (ast.EqualsToken is { } eq && start <= eq.Start)
        {
            start = Math.Max(start, eq.End);
            end = Math.Max(end, start);
        }

        // A caret, or a selection of nothing but whitespace, means the caret at its start.
        var caret = start;
        while (start < end && IsWhitespace(formula[start])) start++;
        while (end > start && IsWhitespace(formula[end - 1])) end--;

        if (start == end)
            return InnermostAt(ast.Root, caret);

        foreach (var node in StateStepParser.Walk(ast.Root))
            if (node is not EmptyArgNode && node.Start == start && node.End == end)
                return node;

        // A selection inside a function's name (or name and its bracket) means that call.
        FunctionCallNode? call = null;
        foreach (var node in StateStepParser.Walk(ast.Root))
            if (node is FunctionCallNode c && start >= c.NameToken.Start && end <= c.OpenParen.End)
                call = c; // pre-order: the last hit is the innermost

        return call;
    }

    /// <summary>The innermost call or leaf around a caret, else the innermost node of any kind.</summary>
    private static FormulaNode? InnermostAt(FormulaNode root, int caret)
    {
        if (!Contains(root, caret))
            return root;

        FormulaNode? best = null;
        var node = root;
        while (true)
        {
            if (node is FunctionCallNode or LeafNode)
                best = node;

            // Inside a function's argument list: a caret strictly within a child wins over one
            // touching a child's end (A1|+B1 is A1, A1+|B1 is B1).
            var children = StateStepParser.Children(node).Where(c => c is not EmptyArgNode).ToList();
            var next = children.FirstOrDefault(c => c.Start <= caret && caret < c.End)
                       ?? children.FirstOrDefault(c => c.End == caret);
            if (next is null)
                break;
            node = next;
        }

        return best ?? node;
    }

    private static bool Contains(FormulaNode node, int caret) => node.Start <= caret && caret <= node.End;

    private static List<FormulaNode> PathTo(FormulaNode root, FormulaNode target)
    {
        var path = new List<FormulaNode>();
        Find(root);
        return path;

        bool Find(FormulaNode node)
        {
            path.Add(node);
            if (node == target)
                return true;
            foreach (var child in StateStepParser.Children(node))
                if (Find(child))
                    return true;
            path.RemoveAt(path.Count - 1);
            return false;
        }
    }

    private static int IndexOf(IReadOnlyList<FormulaNode> list, FormulaNode node)
    {
        for (var i = 0; i < list.Count; i++)
            if (list[i] == node)
                return i;
        return -1;
    }

    private static string? NameOf(FormulaNode node) =>
        node is LeafNode { TokenType: FormulaTokenType.Name } leaf ? leaf.Text : null;

    private static bool IsWhitespace(char c) => c is ' ' or '\t' or '\r' or '\n';

    private static bool IsLambdaCall(FormulaNode node) => Unwrap(node) is FunctionCallNode call
                                                         && StateStepParser.IsNamed(call.Name, "LAMBDA");

    private static FormulaNode Unwrap(FormulaNode node)
    {
        while (node is ParenNode { Items.Count: 1 } paren)
            node = paren.Items[0];
        return node;
    }

    private static ScopeEntry? BindingOf(List<ScopeEntry> kept, string name)
    {
        for (var i = kept.Count - 1; i >= 0; i--)
            if (string.Equals(kept[i].Name, name, StringComparison.OrdinalIgnoreCase))
                return kept[i];
        return null;
    }

    // ------------------------------------------------------------ names

    /// <summary>What a node reads: names as values, and names it calls (a binding can hold a LAMBDA).</summary>
    internal sealed class Reads
    {
        public Reads(HashSet<string>? names = null, HashSet<string>? calls = null)
        {
            Names = names ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Exact case: a call's spelling tells a built-in from a parameter (TakeCalls).
            Calls = calls ?? new HashSet<string>(StringComparer.Ordinal);
        }

        public HashSet<string> Names { get; }
        public HashSet<string> Calls { get; }

        /// <summary>
        ///     Takes the calls of <paramref name="name" /> out, and says whether there were any. With
        ///     <paramref name="anyCase" /> off (a parameter), a call matching only in another case
        ///     that is a built-in's name stays: it's the built-in.
        /// </summary>
        public bool TakeCalls(string name, bool anyCase)
        {
            var taken = Calls.Where(c => string.Equals(c, name, StringComparison.OrdinalIgnoreCase)
                                         && (anyCase || c == name || !ExcelFunctions.IsNative(c)))
                .ToList();
            foreach (var c in taken)
                Calls.Remove(c);
            return taken.Count > 0;
        }

        public void Add(Reads other)
        {
            Names.UnionWith(other.Names);
            Calls.UnionWith(other.Calls);
        }
    }

    /// <summary>
    ///     The names <paramref name="node" /> reads that it doesn't bind itself, read and called,
    ///     together. See <see cref="FreeReads" />.
    /// </summary>
    internal static HashSet<string> FreeNames(FormulaNode node)
    {
        var reads = FreeReads(node);
        reads.Names.UnionWith(reads.Calls);
        return reads.Names;
    }

    /// <summary>
    ///     The names <paramref name="node" /> reads that it doesn't bind itself: name leaves (as
    ///     values) and called names (kept apart: <c>n(…)</c> never reads a parameter <c>n</c>), minus
    ///     what an inner LET or LAMBDA binds around them. Case-insensitive, as Excel's names are.
    /// </summary>
    internal static Reads FreeReads(FormulaNode node)
    {
        var free = new Reads();
        Visit(node, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        return free;

        void Visit(FormulaNode n, HashSet<string> bound)
        {
            switch (n)
            {
                case LeafNode { TokenType: FormulaTokenType.Name } leaf:
                    if (!bound.Contains(leaf.Text))
                        free.Names.Add(leaf.Text);
                    return;

                case FunctionCallNode call when StateStepParser.IsNamed(call.Name, "LET"):
                    ForEachLetScope(call, bound, Visit);
                    return;

                case FunctionCallNode call when StateStepParser.IsNamed(call.Name, "LAMBDA"):
                    ForLambdaBody(call, bound, Visit);
                    return;

                case FunctionCallNode call:
                    if (!bound.Contains(call.Name))
                        free.Calls.Add(call.Name);
                    break;
            }

            foreach (var child in StateStepParser.Children(n))
                Visit(child, bound);
        }
    }

    /// <summary>
    ///     Visits a LET's values and body, each with the names in scope at it: a value sees the names
    ///     bound before it, the body sees them all. Name leaves aren't visited.
    /// </summary>
    private static void ForEachLetScope(FunctionCallNode let, HashSet<string> bound,
        Action<FormulaNode, HashSet<string>> visit)
    {
        var inner = new HashSet<string>(bound, StringComparer.OrdinalIgnoreCase);
        var args = let.Arguments;
        var i = 0;
        for (; i + 1 < args.Count; i += 2)
        {
            visit(args[i + 1], inner);
            if (NameOf(args[i]) is { } name)
                inner = new HashSet<string>(inner, StringComparer.OrdinalIgnoreCase) { name };
            else
                visit(args[i], inner);
        }

        if (i < args.Count)
            visit(args[i], inner);
    }

    /// <summary>Visits a LAMBDA's body with its parameters in scope. Parameter leaves aren't visited.</summary>
    private static void ForLambdaBody(FunctionCallNode lambda, HashSet<string> bound,
        Action<FormulaNode, HashSet<string>> visit)
    {
        var inner = new HashSet<string>(bound, StringComparer.OrdinalIgnoreCase);
        var args = lambda.Arguments;
        for (var i = 0; i < args.Count - 1; i++)
            if (NameOf(args[i]) is { } name)
                inner.Add(name.Trim('[', ']'));
        if (args.Count > 0)
            visit(args[args.Count - 1], inner);
    }

    // ------------------------------------------------------------ sheet qualification

    /// <summary>
    ///     <c>Sheet1!</c>, or <c>'My Sheet'!</c> when the name needs quotes. Empty for no sheet
    ///     (nothing is qualified then).
    /// </summary>
    internal static string SheetPrefix(string? sheetName)
    {
        if (string.IsNullOrEmpty(sheetName))
            return "";
        var needsQuotes = !PlainSheetName.IsMatch(sheetName)
                          || LetToLambdaBuilder.IsGridCell(sheetName!)
                          || R1C1Like.IsMatch(sheetName)
                          || IsBoolean(sheetName!);
        return needsQuotes ? "'" + sheetName!.Replace("'", "''") + "'!" : sheetName + "!";
    }

    private static bool IsBoolean(string s) =>
        s.Equals("TRUE", StringComparison.OrdinalIgnoreCase) || s.Equals("FALSE", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    ///     The source text of <paramref name="node" /> with every unqualified cell, range, whole
    ///     column/row and spill reference prefixed with <paramref name="prefix" />. A name is left
    ///     alone where a LET or LAMBDA has it in scope, even when it looks like a cell (<c>x1</c>) or
    ///     a column (<c>d</c> in <c>d:d</c>): <paramref name="inScope" /> around the node, and the
    ///     node's own LETs and LAMBDAs inside it. Qualified refs, defined names, table refs, function
    ///     names and literals are left alone too.
    /// </summary>
    internal static string Qualify(string source, FormulaNode node, IEnumerable<string> inScope, string prefix)
    {
        var text = source.Substring(node.Start, node.End - node.Start);
        if (prefix.Length == 0)
            return text;

        var inserts = new List<int>();
        Collect(node, new HashSet<string>(inScope, StringComparer.OrdinalIgnoreCase));
        if (inserts.Count == 0)
            return text;

        var sb = new StringBuilder(text.Length + inserts.Count * prefix.Length);
        var copied = node.Start;
        foreach (var at in inserts.OrderBy(i => i))
        {
            sb.Append(source, copied, at - copied).Append(prefix);
            copied = at;
        }

        return sb.Append(source, copied, node.End - copied).ToString();

        void Collect(FormulaNode n, HashSet<string> bound)
        {
            switch (n)
            {
                case BinaryNode { Operator: ":", Left: LeafNode left, Right: LeafNode right }
                    when EndpointKind(left, bound) is { } kind && kind == EndpointKind(right, bound):
                    // A1:B5, A:A, 1:1. Only the first end takes the sheet: Sheet1!A1:B5. A first end
                    // already qualified (Sheet2!A1:B5 lexes as Sheet2!A1 : B5) leaves the second alone.
                    if (!left.Text.Contains('!'))
                        inserts.Add(left.Start);
                    return;

                case LeafNode { TokenType: FormulaTokenType.Name } leaf:
                    if (LetToLambdaBuilder.IsGridCell(leaf.Text) && !bound.Contains(leaf.Text))
                        inserts.Add(leaf.Start);
                    return;

                case FunctionCallNode call when StateStepParser.IsNamed(call.Name, "LET"):
                    ForEachLetScope(call, bound, Collect);
                    return;

                case FunctionCallNode call when StateStepParser.IsNamed(call.Name, "LAMBDA"):
                    ForLambdaBody(call, bound, Collect);
                    return;
            }

            foreach (var child in StateStepParser.Children(n))
                Collect(child, bound);
        }
    }

    /// <summary>What a range end is: a cell, a column, a row, or (null) not a range end.</summary>
    private static string? EndpointKind(LeafNode leaf, HashSet<string> bound)
    {
        var text = leaf.Text;
        var bang = text.LastIndexOf('!');
        var address = bang >= 0 ? text[(bang + 1)..] : text;
        if (bang < 0 && bound.Contains(text))
            return null;

        if (leaf.TokenType == FormulaTokenType.Number)
            return bang < 0 && RowPattern.IsMatch(text) && IsGridRow(text) ? "row" : null;
        if (leaf.TokenType != FormulaTokenType.Name)
            return null;
        if (LetToLambdaBuilder.IsGridCell(address))
            return "cell";
        if (ColumnPattern.Match(address) is { Success: true } col && ColumnNumber(col.Groups[1].Value) <= 16384)
            return "column";
        if (RowPattern.IsMatch(address) && IsGridRow(address))
            return "row";
        return null;
    }

    private static bool IsGridRow(string text)
    {
        var digits = text.TrimStart('$');
        return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var row)
               && row is >= 1 and <= 1048576;
    }

    private static int ColumnNumber(string letters) =>
        letters.Aggregate(0, (n, c) => n * 26 + char.ToUpperInvariant(c) - 'A' + 1);

    // ------------------------------------------------------------ scope entries

    private enum ScopeKind
    {
        Let,
        Extra,
        Unbound
    }

    /// <summary>One name in scope around the node: a LET binding, or a LAMBDA parameter.</summary>
    private sealed class ScopeEntry
    {
        private ScopeEntry(ScopeKind kind, string name, FormulaNode? value, string? text)
        {
            Kind = kind;
            Name = name;
            Value = value;
            Text = text;
        }

        public ScopeKind Kind { get; }
        public string Name { get; }
        private FormulaNode? Value { get; }
        private string? Text { get; }

        public static ScopeEntry Let(string name, FormulaNode value) => new(ScopeKind.Let, name, value, null);
        public static ScopeEntry Extra(string name, string text) =>
            new(ScopeKind.Extra, name, null, text.TrimStart().TrimStart('='));
        public static ScopeEntry Unbound(string name) => new(ScopeKind.Unbound, name, null, null);

        public Reads FreeReads()
        {
            if (Value is not null)
                return SubExpressionBuilder.FreeReads(Value);
            return ParseText() is { } root ? SubExpressionBuilder.FreeReads(root) : new Reads();
        }

        public bool IsLambda() => Value is not null
            ? IsLambdaCall(Value)
            : ParseText() is { } root && IsLambdaCall(root);

        /// <summary>The value's text, qualified with <paramref name="inScope" /> (the names bound before it).</summary>
        public string ValueText(string source, IReadOnlyCollection<string> inScope, string prefix)
        {
            if (Value is not null)
                return Qualify(source, Value, inScope, prefix);
            var text = Text ?? "";
            return ParseText() is { } root ? Qualify(text, root, inScope, prefix) : text;
        }

        private FormulaNode? ParseText()
        {
            if (string.IsNullOrWhiteSpace(Text))
                return null;
            try
            {
                return FormulaParser.Parse(Text!).Root;
            }
            catch (FormatException)
            {
                return null;
            }
        }
    }
}
