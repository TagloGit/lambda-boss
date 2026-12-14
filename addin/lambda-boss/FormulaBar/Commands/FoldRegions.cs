namespace LambdaBoss.FormulaBar.Commands;

/// <summary>A foldable call: the text between its brackets, shown as <c>…</c> when folded.</summary>
/// <param name="Start">Just after the call's <c>(</c>.</param>
/// <param name="End">At its <c>)</c>.</param>
/// <param name="Name">The call's function (empty for a bracketed group).</param>
internal sealed record FoldRegion(int Start, int End, string Name);

/// <summary>
///     Code folding (#20): every call (LET, LAMBDA, any other) and bracketed group that spans more
///     than one line folds between its brackets, so a folded LET reads <c>LET(…)</c>. Pure.
/// </summary>
internal static class FoldRegions
{
    /// <summary>The regions, in order of their start; null when the text doesn't parse (keep the last ones).</summary>
    public static IReadOnlyList<FoldRegion>? Find(string text)
    {
        FormulaAst ast;
        try
        {
            ast = FormulaParser.Parse(text);
        }
        catch (FormatException)
        {
            return null;
        }

        var result = new List<FoldRegion>();
        foreach (var node in StateStepParser.Walk(ast.Root))
        {
            var (open, close, name) = node switch
            {
                FunctionCallNode c => (c.OpenParen, c.CloseParen, c.Name),
                ParenNode p => (p.OpenParen, p.CloseParen, ""),
                _ => ((FormulaToken?)null, (FormulaToken?)null, "")
            };
            if (open is null || close is null)
                continue;
            if (HasNewline(text, open.End, close.Start))
                result.Add(new FoldRegion(open.End, close.Start, name));
        }

        return result.OrderBy(r => r.Start).ToList();
    }

    private static bool HasNewline(string text, int from, int to)
    {
        for (var i = from; i < to && i < text.Length; i++)
            if (text[i] is '\n' or '\r')
                return true;
        return false;
    }
}
