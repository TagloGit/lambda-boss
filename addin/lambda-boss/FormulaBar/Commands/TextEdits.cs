namespace LambdaBoss.FormulaBar.Commands;

/// <summary>A span of the editor's text: <c>[Start, Start + Length)</c>.</summary>
internal readonly record struct TextSpan(int Start, int Length)
{
    public int End => Start + Length;

    public bool Touches(int offset) => Start <= offset && offset <= End;
}

/// <summary>
///     Caret mapping across a whitespace-only rewrite (format and minify, #2). Pure.
/// </summary>
internal static class CaretMap
{
    /// <summary>
    ///     Where <paramref name="caret" /> in <paramref name="oldText" /> lands in
    ///     <paramref name="newText" />, when the two differ only in whitespace: after the same number
    ///     of non-whitespace characters, so it stays on the same character of the same token. A caret
    ///     at the start of a token (whitespace before it, or the text's start) stays at that token's
    ///     start; with <paramref name="afterCharacter" /> it stays straight after the character before it
    ///     instead (a fold starts after its bracket).
    /// </summary>
    public static int AfterWhitespaceChange(string oldText, int caret, string newText, bool afterCharacter = false)
    {
        caret = Math.Max(0, Math.Min(caret, oldText.Length));
        var seen = 0;
        for (var i = 0; i < caret; i++)
            if (!char.IsWhiteSpace(oldText[i]))
                seen++;

        // After the seen-th non-whitespace character of the new text.
        var pos = 0;
        var count = 0;
        while (pos < newText.Length && count < seen)
        {
            if (!char.IsWhiteSpace(newText[pos]))
                count++;
            pos++;
        }

        // The caret sat right before a non-whitespace character: put it right before that
        // character again (skipping the new layout's indent), not at the end of the line above.
        var beforeToken = !afterCharacter && caret < oldText.Length && !char.IsWhiteSpace(oldText[caret]);
        if (beforeToken)
            while (pos < newText.Length && char.IsWhiteSpace(newText[pos]))
                pos++;
        return pos;
    }
}

/// <summary>
///     Occurrence finding for Ctrl+D (#14): whole tokens by <see cref="FormulaParser.Tokenize" />, so
///     <c>B3</c> never matches inside <c>B30</c>, <c>"B3"</c> or <c>Sheet1!B3</c>. Pure.
/// </summary>
internal static class TokenOccurrences
{
    /// <summary>
    ///     The token at <paramref name="caret" /> (a name, reference, number, string or error); a
    ///     caret between two tokens takes the one before it when the one after isn't selectable.
    ///     Null when there is none or the text doesn't tokenize.
    /// </summary>
    public static TextSpan? TokenAt(string text, int caret)
    {
        var tokens = Selectable(text);
        if (tokens is null)
            return null;
        TextSpan? before = null;
        foreach (var t in tokens)
        {
            if (t.Start <= caret && caret < t.End)
                return t;
            if (t.End == caret)
                before = t;
        }

        return before;
    }

    /// <summary>
    ///     The next token after <paramref name="after" /> with the same text as
    ///     <paramref name="word" /> (names case-insensitively, as Excel reads them), wrapping round to
    ///     the start, skipping the ones in <paramref name="taken" />. Null when there are no more.
    /// </summary>
    public static TextSpan? Next(string text, string word, int after, IReadOnlyCollection<TextSpan> taken)
    {
        var tokens = Selectable(text);
        if (tokens is null)
            return null;
        var matches = tokens.Where(t => Same(text.Substring(t.Start, t.Length), word) && !taken.Contains(t)).ToList();
        if (matches.Count == 0)
            return null;
        return matches.FirstOrDefault(t => t.Start >= after) is { Length: > 0 } next ? next : matches[0];
    }

    /// <summary>Every whole-token occurrence of <paramref name="word" />.</summary>
    public static IReadOnlyList<TextSpan> All(string text, string word)
    {
        var tokens = Selectable(text);
        return tokens is null
            ? Array.Empty<TextSpan>()
            : tokens.Where(t => Same(text.Substring(t.Start, t.Length), word)).ToList();
    }

    private static bool Same(string a, string b) =>
        a.Length > 0 && a[0] == '"'
            ? string.Equals(a, b, StringComparison.Ordinal)
            : string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static List<TextSpan>? Selectable(string text)
    {
        try
        {
            return FormulaParser.Tokenize(text)
                .Where(t => t.Type is FormulaTokenType.Name or FormulaTokenType.Number or FormulaTokenType.String
                    or FormulaTokenType.Error)
                .Select(t => new TextSpan(t.Start, t.Text.Length))
                .ToList();
        }
        catch (FormatException)
        {
            return null;
        }
    }
}

/// <summary>
///     The linked edit behind Ctrl+D (#14): the same change made at the same place in every
///     occurrence. Pure; the editor applies the result as one undo step.
/// </summary>
internal static class LinkedEdit
{
    /// <summary>
    ///     An edit of its own in each span (accepting from the list: <c>(</c> may follow one and not the
    ///     next), in the spans' order. The spans after all of them, and the caret, which
    ///     <paramref name="primary" />'s edit sets. Null when an edit starts outside its span.
    /// </summary>
    public static (IReadOnlyList<TextSpan> Spans, int Caret)? Each(IReadOnlyList<TextSpan> spans,
        IReadOnlyList<Assist.CompletionEdit> edits, int primary)
    {
        var result = new TextSpan[spans.Count];
        var caret = 0;
        var shift = 0;
        foreach (var i in Enumerable.Range(0, spans.Count).OrderBy(i => spans[i].Start))
        {
            var (s, e) = (spans[i], edits[i]);
            if (e.Start < s.Start || e.Start > s.End)
                return null;
            var rest = Math.Max(0, s.End - (e.Start + e.Length));
            result[i] = new TextSpan(s.Start + shift, e.Start - s.Start + e.Insert.Length + rest);
            if (i == primary)
                caret = e.Caret + shift;
            shift += e.Insert.Length - e.Length;
        }

        return (result, caret);
    }

    /// <summary>
    ///     Replaces <paramref name="removeLength" /> characters at <paramref name="offsetInSpan" /> of
    ///     each span with <paramref name="insert" />. Spans are disjoint; the result's spans are in the
    ///     same order, resized. Null when the edit doesn't fit inside every span.
    /// </summary>
    public static (string Text, IReadOnlyList<TextSpan> Spans)? Apply(string text, IReadOnlyList<TextSpan> spans,
        int offsetInSpan, int removeLength, string insert)
    {
        if (offsetInSpan < 0 || removeLength < 0)
            return null;
        if (spans.Any(s => offsetInSpan + removeLength > s.Length))
            return null;

        var order = Enumerable.Range(0, spans.Count).OrderBy(i => spans[i].Start).ToList();
        var result = new TextSpan[spans.Count];
        var sb = new System.Text.StringBuilder(text.Length);
        var pos = 0;
        foreach (var i in order)
        {
            var s = spans[i];
            if (s.Start < pos || s.End > text.Length)
                return null; // overlapping or stale
            sb.Append(text, pos, s.Start - pos);
            var newStart = sb.Length;
            sb.Append(text, s.Start, offsetInSpan);
            sb.Append(insert);
            sb.Append(text, s.Start + offsetInSpan + removeLength, s.Length - offsetInSpan - removeLength);
            result[i] = new TextSpan(newStart, s.Length - removeLength + insert.Length);
            pos = s.End;
        }

        sb.Append(text, pos, text.Length - pos);
        return (sb.ToString(), result);
    }
}
