namespace LambdaBoss.FormulaBar.Results;

/// <summary>
///     Finds a pinned expression again after the text changed (spec 0023, #6): the pin keeps its
///     expression's text and where it started, and looks for that text in the new formula. Pure.
/// </summary>
internal static class PinLocator
{
    /// <summary>
    ///     Where <paramref name="expression" /> is in <paramref name="newText" />, or -1 when it's gone.
    ///     The first match from the old start (moved back by however much the text shrank, so an edit
    ///     before it still finds it) wins; failing that, the first match anywhere. Among those, a match
    ///     that is a whole expression of the parsed formula is preferred over one that is only text
    ///     (<c>A1</c> inside <c>A10</c>), when the formula parses.
    /// </summary>
    public static int Relocate(string newText, string expression, int oldStart, int oldTextLength)
    {
        if (string.IsNullOrEmpty(expression) || string.IsNullOrEmpty(newText))
            return -1;

        var matches = new List<int>();
        for (var i = newText.IndexOf(expression, StringComparison.Ordinal);
             i >= 0;
             i = newText.IndexOf(expression, i + 1, StringComparison.Ordinal))
            matches.Add(i);
        if (matches.Count == 0)
            return -1;

        var from = Math.Max(0, oldStart - Math.Max(0, oldTextLength - newText.Length));
        var ordered = matches.Where(m => m >= from).Concat(matches.Where(m => m < from)).ToList();

        var nodes = NodeSpans(newText);
        if (nodes is not null)
            foreach (var m in ordered)
                if (nodes.Contains((m, m + expression.Length)))
                    return m;
        return ordered[0];
    }

    /// <summary>Every node's span in the parsed text, or null when it doesn't parse.</summary>
    private static HashSet<(int, int)>? NodeSpans(string text)
    {
        try
        {
            var ast = FormulaParser.Parse(text);
            return new HashSet<(int, int)>(StateStepParser.Walk(ast.Root).Select(n => (n.Start, n.End)));
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
