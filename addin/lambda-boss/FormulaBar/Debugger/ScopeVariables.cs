using LambdaBoss.FormulaBar.Folds;

namespace LambdaBoss.FormulaBar.Debugger;

/// <summary>A name in scope at the caret: a LET name or a LAMBDA parameter, and where it is bound.</summary>
internal sealed record ScopeVariable(string Name, bool IsParameter, int BoundAt);

/// <summary>The names in scope at the caret, innermost first, and the node they are read at.</summary>
internal sealed record ScopeAtCaret(IReadOnlyList<ScopeVariable> Names, TextSpan? Scope);

/// <summary>
///     The debugger's Variables tab (#15): the LET names and LAMBDA parameters in scope at the caret.
///     Pure: no Excel.
/// </summary>
internal static class ScopeVariables
{
    /// <summary>Most names the Variables tab evaluates.</summary>
    public const int MaxNames = 20;

    /// <summary>
    ///     The names in scope at <paramref name="caret" />, innermost binding first (an inner name
    ///     hides an outer one of the same name), at most <see cref="MaxNames" />. <c>Scope</c> is the
    ///     deepest LET value or body, or LAMBDA body, holding the caret: the names are read there.
    ///     Empty, with no scope, when the caret is in none or the text doesn't parse.
    /// </summary>
    public static ScopeAtCaret At(string? formula, int caret)
    {
        var none = new ScopeAtCaret(Array.Empty<ScopeVariable>(), null);
        if (string.IsNullOrWhiteSpace(formula))
            return none;

        FormulaNode root;
        try
        {
            root = FormulaParser.Parse(formula!).Root;
        }
        catch (FormatException)
        {
            return none;
        }

        // The path from the root to the deepest node holding the caret.
        var path = new List<FormulaNode> { root };
        while (true)
        {
            var next = StateStepParser.Children(path[path.Count - 1])
                .FirstOrDefault(c => c is not EmptyArgNode && c.Start <= caret && caret <= c.End);
            if (next is null)
                break;
            path.Add(next);
        }

        var names = new List<ScopeVariable>();
        TextSpan? scope = null;
        for (var depth = 0; depth < path.Count - 1; depth++)
        {
            if (path[depth] is not FunctionCallNode call)
                continue;
            var child = path[depth + 1];
            var args = call.Arguments;
            var index = -1;
            for (var i = 0; i < args.Count; i++)
                if (ReferenceEquals(args[i], child))
                    index = i;
            if (index < 0)
                continue;

            if (StateStepParser.IsNamed(call.Name, "LET"))
            {
                var isBody = index == args.Count - 1 && args.Count % 2 == 1;
                var isValue = index % 2 == 1;
                if (!isBody && !isValue)
                    continue; // on a name being bound: its own scope is the LET's
                // A value sees the names bound before it; the body sees them all.
                var upTo = isBody ? (args.Count - 1) / 2 : index / 2;
                for (var k = 0; k < upTo && 2 * k + 1 < args.Count; k++)
                    if (NameOf(args[2 * k]) is { } n)
                        names.Add(new ScopeVariable(n, false, args[2 * k].Start));
                scope = new TextSpan(child.Start, child.End);
            }
            else if (StateStepParser.IsNamed(call.Name, "LAMBDA"))
            {
                if (index != args.Count - 1)
                    continue;
                foreach (var param in args.Take(args.Count - 1))
                    if (NameOf(param) is { } raw)
                        names.Add(new ScopeVariable(raw.Trim('[', ']'), true, param.Start));
                scope = new TextSpan(child.Start, child.End);
            }
        }

        // Innermost first; an inner binding hides an outer one of the same name.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<ScopeVariable>();
        for (var i = names.Count - 1; i >= 0 && result.Count < MaxNames; i--)
            if (seen.Add(names[i].Name))
                result.Add(names[i]);
        return new ScopeAtCaret(result, scope);
    }

    private static string? NameOf(FormulaNode node) =>
        node is LeafNode { TokenType: FormulaTokenType.Name } leaf && !leaf.Text.Contains('!') ? leaf.Text : null;
}
