namespace LambdaBoss.FormulaBar.Assist;

/// <summary>
///     Instead of typing a character: replace <see cref="Length" /> characters at <see cref="Start" />
///     with <see cref="Insert" />, then select <see cref="SelectLength" /> from <see cref="Caret" />.
/// </summary>
internal readonly record struct TypedEdit(int Start, int Length, string Insert, int Caret, int SelectLength = 0);

/// <summary>
///     Closing brackets and quotes as they're opened (option <c>auto-brackets</c>). Whatever is typed in
///     order comes out as typed: a closer that's already there is stepped over, never doubled. Pure.
/// </summary>
internal static class AutoBrackets
{
    /// <summary>What typing <paramref name="c" /> does, or null to type it as usual.</summary>
    public static TypedEdit? Type(string text, int selectionStart, int selectionLength, char c)
    {
        if (c is not ('(' or ')' or '"' or ']') || !text.TrimStart().StartsWith("=", StringComparison.Ordinal))
            return null;
        var scan = FormulaScan.Scan(text);
        var at = selectionStart;
        if (selectionLength > 0)
        {
            // Around the selection, which stays selected.
            if (c is not ('(' or '"') || scan.IsInLiteral(at) || scan.IsInLiteral(at + selectionLength))
                return null;
            var inner = text.Substring(at, selectionLength);
            if (c == '"' && inner.IndexOf('"') >= 0)
                return null;
            var close = c == '(' ? ')' : '"';
            return new TypedEdit(at, selectionLength, c + inner + close, at + 1, selectionLength);
        }

        var next = at < text.Length ? text[at] : '\0';
        switch (c)
        {
            case '(':
                return !scan.IsInLiteral(at) && CanCloseBefore(text, at) ? new TypedEdit(at, 0, "()", at + 1) : null;
            case ')':
                // Over the one that's there, when another would be one too many.
                return next == ')' && !scan.IsInLiteral(at) && scan.IsBalanced ? Over(at, c) : null;
            case ']':
                // Over a table's own, not one inside a string.
                return next == ']' && scan.LiteralAt(at) is { Open: false } table && text[table.Start] == '[' ? Over(at, c) : null;
            default:
                if (scan.LiteralAt(at) is { } literal)
                    return text[literal.Start] == '"' && next == '"' && !literal.Open && !IsDoubled(text, at) ? Over(at, c) : null;
                return scan.OpenLiteral is null && CanCloseBefore(text, at) ? new TypedEdit(at, 0, "\"\"", at + 1) : null;
        }
    }

    /// <summary>Backspace between an empty pair, <c>(|)</c> or <c>"|"</c>, takes both.</summary>
    public static bool DeletesPair(string text, int caret)
    {
        if (caret < 1 || caret >= text.Length)
            return false;
        var scan = FormulaScan.Scan(text);
        return (text[caret - 1], text[caret]) switch
        {
            ('(', ')') => !scan.IsInLiteral(caret) && scan.IsBalanced,
            ('"', '"') => scan.LiteralAt(caret) is { Open: false } literal && literal.Start == caret - 1,
            _ => false
        };
    }

    /// <summary>A closer put at <paramref name="at" /> wouldn't come between an opener and what it was meant to hold.</summary>
    public static bool CanCloseBefore(string text, int at) =>
        at >= text.Length || char.IsWhiteSpace(text[at]) || text[at] is ')' or ',' or ';' or '}' or '+' or '-' or '*' or '/' or '^' or '&'
            or '=' or '<' or '>' or ':' or '%' or '#';

    private static TypedEdit Over(int at, char c) => new(at, 1, c.ToString(), at + 1);

    /// <summary>The quote at <paramref name="at" />, inside a string, is half of a doubled one.</summary>
    private static bool IsDoubled(string text, int at) => at + 1 < text.Length && text[at + 1] == '"';
}
