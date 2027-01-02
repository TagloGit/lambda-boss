using LambdaBoss.FormulaBar.Assist;

namespace LambdaBoss.FormulaBar.Text;

/// <summary>Where the caret goes and what gets selected or pasted in a formula's text, as in Excel's own bar. Pure.</summary>
internal static class EditorText
{
    private enum CharKind
    {
        Space,
        Word,
        Comparison,
        Symbol
    }

    private static CharKind KindOf(char c) =>
        char.IsWhiteSpace(c) ? CharKind.Space
        : FormulaScan.IsNameChar(c) || c == '$' ? CharKind.Word
        : c is '<' or '>' or '=' ? CharKind.Comparison
        : CharKind.Symbol;

    /// <summary>Ctrl+Right: the start of the next token (a name or reference, a number, an operator, a bracket).</summary>
    public static int NextStop(string text, int caret)
    {
        if (caret >= text.Length)
            return text.Length;
        var kind = KindOf(text[caret]);
        var i = caret + 1;
        if (kind is CharKind.Word or CharKind.Comparison)
            while (i < text.Length && KindOf(text[i]) == kind)
                i++;
        while (i < text.Length && char.IsWhiteSpace(text[i]))
            i++;
        return i;
    }

    /// <summary>Ctrl+Left: the start of the token before the caret, or of the one it's in.</summary>
    public static int PreviousStop(string text, int caret)
    {
        var i = caret;
        while (i > 0 && char.IsWhiteSpace(text[i - 1]))
            i--;
        if (i == 0)
            return 0;
        var kind = KindOf(text[--i]);
        if (kind is CharKind.Word or CharKind.Comparison)
            while (i > 0 && KindOf(text[i - 1]) == kind)
                i--;
        return i;
    }

    /// <summary>
    ///     What a double-click at <paramref name="offset" /> selects: a whole reference with its sheet,
    ///     range and spill mark (<c>'My Sheet'!A1:B5</c>, <c>A1#</c>), a whole table reference
    ///     (<c>Sales[Amount]</c>), a name or number, a word inside a string, else the one character.
    /// </summary>
    public static (int Start, int Length)? WordAt(string text, int offset)
    {
        if (text.Length == 0 || offset < 0 || offset > text.Length)
            return null;
        if (offset == text.Length || (offset > 0 && KindOf(text[offset]) != CharKind.Word && KindOf(text[offset - 1]) == CharKind.Word))
            offset--;

        if (FormulaColoringTokens(text) is { } tokens)
        {
            var at = tokens.FindIndex(t => t.Start <= offset && offset < t.End);
            if (at >= 0 && (tokens[at].IsRange || IsSpill(tokens[at])) && at > 0
                && tokens[at - 1].Type == FormulaTokenType.Name && tokens[at - 1].End == tokens[at].Start)
                at--;
            if (at >= 0 && tokens[at].Type is FormulaTokenType.Name or FormulaTokenType.Number or FormulaTokenType.Error)
            {
                var (first, last) = (at, at);
                while (first >= 2 && JoinsRange(tokens, first - 1) && IsOperand(tokens[first - 2]))
                    first -= 2;
                while (last + 2 < tokens.Count && JoinsRange(tokens, last + 1) && IsOperand(tokens[last + 2])
                       && !IsCall(tokens, last + 2))
                    last += 2;
                if (last + 1 < tokens.Count && IsSpill(tokens[last + 1]) && tokens[last + 1].Lead.Length == 0)
                    last++;
                var end = Math.Min(tokens[last].End, text.Length);
                return (tokens[first].Start, end - tokens[first].Start);
            }
        }

        var kind = KindOf(text[offset]);
        var (from, to) = (offset, offset + 1);
        if (kind != CharKind.Symbol)
        {
            while (from > 0 && KindOf(text[from - 1]) == kind)
                from--;
            while (to < text.Length && KindOf(text[to]) == kind)
                to++;
        }

        return (from, to - from);
    }

    private static List<FormulaToken>? FormulaColoringTokens(string text) =>
        Editor.FormulaColoring.TokenizeLeniently(text)?.Where(t => t.Type != FormulaTokenType.Eof).ToList();

    private static bool IsOperand(FormulaToken t) => t.Type is FormulaTokenType.Name or FormulaTokenType.Number;

    private static bool IsCall(List<FormulaToken> tokens, int i) =>
        i + 1 < tokens.Count && tokens[i + 1].Type == FormulaTokenType.LParen && tokens[i + 1].Start == tokens[i].End;

    private static bool IsSpill(FormulaToken t) => t.Type == FormulaTokenType.Operator && t.Text == "#";

    /// <summary>Token <paramref name="i" /> is a range's colon (<c>:</c>, or a trimmed range's), without spaces around it.</summary>
    private static bool JoinsRange(List<FormulaToken> tokens, int i) =>
        tokens[i].IsRange && tokens[i].Lead.Length == 0 && i + 1 < tokens.Count && tokens[i + 1].Lead.Length == 0;

    /// <summary>
    ///     A clipboard text as it goes into the formula: one kind of line break, tabs as spaces, and
    ///     without the line break Excel adds after a copied cell. Pasting a whole formula straight after
    ///     a typed <c>=</c> doesn't double the <c>=</c>.
    /// </summary>
    public static string Pasted(string text, int selectionStart, int selectionLength, string clipboard)
    {
        var s = clipboard.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\t', ' ').Replace("\0", "");
        if (s.EndsWith("\n", StringComparison.Ordinal))
            s = s.Substring(0, s.Length - 1);
        var before = text.Substring(0, selectionStart);
        if (before.Trim() == "=" && s.TrimStart().StartsWith("=", StringComparison.Ordinal))
            s = s.TrimStart().Substring(1);
        return s;
    }

    /// <summary>
    ///     Ctrl+Shift+A: the argument names for the function at the caret (<c>=ROUND|</c> or
    ///     <c>=ROUND(|</c> gives <c>=ROUND(number,num_digits)</c>), the first one selected. Null when
    ///     the caret isn't there or the function's arguments aren't known.
    /// </summary>
    public static TypedEdit? ArgumentNames(string text, int caret, AssistCatalog catalog)
    {
        var scan = FormulaScan.Scan(text);
        if (caret > 0 && caret < text.Length && text[caret] == '(' && FormulaScan.IsNameChar(text[caret - 1]))
            caret++; // on the name of a call that has its bracket
        var hasBracket = caret > 0 && text[caret - 1] == '(';
        var nameEnd = hasBracket ? caret - 1 : caret;
        var nameStart = nameEnd;
        while (nameStart > 0 && FormulaScan.IsNameChar(text[nameStart - 1]))
            nameStart--;
        if (nameStart == nameEnd || scan.IsInLiteral(caret) || !AutoBrackets.CanCloseBefore(text, caret))
            return null;
        var scope = ScopeNames.At(scan, nameStart);
        if (catalog.Resolve(text.Substring(nameStart, nameEnd - nameStart), scope) is not { Parameters.Count: > 0 } sig)
            return null;

        var closed = caret < text.Length && text[caret] == ')';
        var names = string.Join(",", sig.Parameters.Select(p => p.Name));
        var insert = (hasBracket ? "" : "(") + names + (hasBracket && closed ? "" : ")");
        return new TypedEdit(caret, 0, insert, caret + (hasBracket ? 0 : 1), sig.Parameters[0].Name.Length);
    }
}
