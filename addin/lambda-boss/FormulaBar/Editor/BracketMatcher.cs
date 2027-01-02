namespace LambdaBoss.FormulaBar.Editor;

/// <summary>
///     The bracket pair at the caret (#11). <see cref="Close"/> is -1 when the bracket at
///     <see cref="Open"/> has no partner (then <see cref="Open"/> is the lone bracket, open or close).
/// </summary>
internal readonly record struct BracketMatch(int Open, int Close)
{
    public bool IsMatched => Open >= 0 && Close >= 0;
}

/// <summary>
///     Finds the round bracket pair at the caret. Brackets inside strings, quoted sheet names and
///     structured-reference brackets don't count. Pure.
/// </summary>
internal static class BracketMatcher
{
    /// <summary>
    ///     The pair for the bracket just before the caret, else the one just after it; null when
    ///     neither side of the caret is a bracket.
    /// </summary>
    public static BracketMatch? At(string text, int caret)
    {
        if (string.IsNullOrEmpty(text))
            return null;
        caret = Math.Max(0, Math.Min(caret, text.Length));

        if (!((caret > 0 && text[caret - 1] is '(' or ')') || (caret < text.Length && text[caret] is '(' or ')')))
            return null; // most keys: no need to read the whole text

        var partner = Pairs(text);
        foreach (var pos in new[] { caret - 1, caret })
        {
            if (pos < 0 || pos >= text.Length || !partner.TryGetValue(pos, out var other))
                continue;
            if (other < 0)
                return new BracketMatch(pos, -1);
            return pos < other ? new BracketMatch(pos, other) : new BracketMatch(other, pos);
        }

        return null;
    }

    /// <summary>Every code bracket's position mapped to its partner's, or -1 when it has none.</summary>
    internal static Dictionary<int, int> Pairs(string text)
    {
        var partner = new Dictionary<int, int>();
        var stack = new Stack<int>();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            switch (c)
            {
                case '"':
                    i = SkipQuoted(text, i, '"');
                    continue;
                case '\'':
                    i = SkipQuoted(text, i, '\'');
                    continue;
                case '[':
                    i = SkipSquare(text, i);
                    continue;
                case '(':
                    stack.Push(i);
                    partner[i] = -1;
                    break;
                case ')':
                    if (stack.Count > 0)
                    {
                        var open = stack.Pop();
                        partner[open] = i;
                        partner[i] = open;
                    }
                    else
                        partner[i] = -1;

                    break;
            }

            i++;
        }

        return partner;
    }

    /// <summary>Past a quoted run (doubled quote escapes); an unclosed one runs to the end.</summary>
    private static int SkipQuoted(string s, int i, char quote)
    {
        i++;
        while (i < s.Length)
        {
            if (s[i] == quote)
            {
                if (i + 1 < s.Length && s[i + 1] == quote)
                {
                    i += 2;
                    continue;
                }

                return i + 1;
            }

            i++;
        }

        return s.Length;
    }

    /// <summary>Past a (possibly nested) structured-reference bracket; <c>'</c> escapes inside.</summary>
    private static int SkipSquare(string s, int i)
    {
        var depth = 0;
        while (i < s.Length)
        {
            var c = s[i];
            if (c == '\'')
            {
                i += 2;
                continue;
            }

            if (c == '[')
                depth++;
            else if (c == ']' && --depth == 0)
                return i + 1;
            i++;
        }

        return s.Length;
    }
}
