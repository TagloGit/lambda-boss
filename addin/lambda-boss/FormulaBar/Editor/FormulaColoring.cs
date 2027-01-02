using System.Text.RegularExpressions;

namespace LambdaBoss.FormulaBar.Editor;

/// <summary>What a span of formula text is, for the editor's syntax colouring.</summary>
internal enum FormulaSpanKind
{
    Function,
    Reference,
    DefinedName,
    LetName,
    String,
    Number,
    Boolean,
    Error,
    Array,
    Operator,
    Bracket
}

/// <summary>One coloured span: <see cref="Start"/> is an offset into the text.</summary>
internal readonly record struct FormulaSpan(int Start, int Length, FormulaSpanKind Kind)
{
    public int End => Start + Length;

    /// <summary>A bracket's depth: 0 for the outermost pair, -1 for one without a partner (and for other spans).</summary>
    public int Depth { get; init; } = -1;

    /// <summary>The colour of the range on the sheet that a reference is, by number; -1 for other spans.</summary>
    public int Range { get; init; } = -1;
}

/// <summary>
///     Classifies a formula's text for colouring, on top of <see cref="FormulaParser.Tokenize"/>
///     (the add-in's own tokenizer). Text being typed is often unfinished (an open string, a
///     quoted sheet name), which the tokenizer refuses, so the classifier retries with the
///     missing closer appended and drops what lies past the real text. Pure: no WPF, no Excel.
/// </summary>
internal static class FormulaColoring
{
    private static readonly string[] Closers = { "\"", "'", "]", "}", "'!A1", "\"}", "]]" };

    private static readonly Regex CellRef = new(@"^\$?[A-Za-z]{1,3}\$?\d{1,7}$", RegexOptions.CultureInvariant);
    private static readonly Regex ColumnOnly = new(@"^\$?[A-Za-z]{1,3}$", RegexOptions.CultureInvariant);
    private static readonly Regex R1C1Ref = new(@"^R(\[-?\d+\]|\d+)?C(\[-?\d+\]|\d+)?$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>
    ///     The spans of <paramref name="text"/>, in order. A text that isn't a formula (no leading
    ///     <c>=</c>) is a constant and gets no spans.
    /// </summary>
    public static IReadOnlyList<FormulaSpan> Classify(string text)
    {
        if (string.IsNullOrEmpty(text) || !text.TrimStart().StartsWith("=", StringComparison.Ordinal))
            return Array.Empty<FormulaSpan>();

        var tokens = TokenizeLeniently(text);
        if (tokens is null)
            return Array.Empty<FormulaSpan>();

        var letNames = DeclaredNames(tokens);
        var depths = BracketDepths(tokens);
        var spans = new List<FormulaSpan>(tokens.Count);
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t.Type == FormulaTokenType.Eof || t.Start >= text.Length)
                break;
            var length = Math.Min(t.Text.Length, text.Length - t.Start);
            if (length <= 0)
                continue;

            FormulaSpanKind kind = t.Type switch
            {
                FormulaTokenType.Number => FormulaSpanKind.Number,
                FormulaTokenType.String => FormulaSpanKind.String,
                FormulaTokenType.Error => FormulaSpanKind.Error,
                FormulaTokenType.Array => FormulaSpanKind.Array,
                FormulaTokenType.LParen or FormulaTokenType.RParen => FormulaSpanKind.Bracket,
                FormulaTokenType.Comma or FormulaTokenType.Operator => FormulaSpanKind.Operator,
                _ => ClassifyName(tokens, i, letNames)
            };
            spans.Add(new FormulaSpan(t.Start, length, kind) { Depth = depths[i] });
        }

        return spans;
    }

    /// <summary>Each round bracket token's depth; an unfinished formula's open ones count, a lone closing one is -1.</summary>
    private static int[] BracketDepths(IReadOnlyList<FormulaToken> tokens)
    {
        var result = new int[tokens.Count];
        var depth = 0;
        for (var i = 0; i < tokens.Count; i++)
            result[i] = tokens[i].Type switch
            {
                FormulaTokenType.LParen => depth++,
                FormulaTokenType.RParen when depth > 0 => --depth,
                _ => -1
            };
        return result;
    }

    private static FormulaSpanKind ClassifyName(IReadOnlyList<FormulaToken> tokens, int i, HashSet<string> letNames)
    {
        var text = tokens[i].Text;
        if (letNames.Contains(text))
            return FormulaSpanKind.LetName;
        if (i + 1 < tokens.Count && tokens[i + 1].Type == FormulaTokenType.LParen)
            return FormulaSpanKind.Function;
        if (string.Equals(text, "TRUE", StringComparison.OrdinalIgnoreCase)
            || string.Equals(text, "FALSE", StringComparison.OrdinalIgnoreCase))
            return FormulaSpanKind.Boolean;
        if (IsReference(tokens, i))
            return FormulaSpanKind.Reference;
        return FormulaSpanKind.DefinedName;
    }

    /// <summary>A cell, range end, structured or sheet-qualified reference.</summary>
    internal static bool IsReference(IReadOnlyList<FormulaToken> tokens, int i)
    {
        var text = tokens[i].Text;
        if (text.IndexOf('!') >= 0 || text.IndexOf('[') >= 0)
            return true;
        if (CellRef.IsMatch(text) || R1C1Ref.IsMatch(text))
            return true;

        // A column in A:C: a bare column name beside the range operator.
        if (ColumnOnly.IsMatch(text))
            return (i + 1 < tokens.Count && tokens[i + 1].Text == ":")
                   || (i > 0 && tokens[i - 1].Text == ":");
        return false;
    }

    /// <summary>
    ///     The names a LET or LAMBDA in the formula declares: LET's odd arguments but the last,
    ///     LAMBDA's arguments but the last. Scope is ignored: a name declared anywhere colours
    ///     everywhere.
    /// </summary>
    internal static HashSet<string> DeclaredNames(IReadOnlyList<FormulaToken> tokens)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i + 1 < tokens.Count; i++)
        {
            if (tokens[i].Type != FormulaTokenType.Name || tokens[i + 1].Type != FormulaTokenType.LParen)
                continue;
            var fn = tokens[i].Text;
            if (fn.StartsWith("_xlfn.", StringComparison.OrdinalIgnoreCase))
                fn = fn[6..];
            var isLet = string.Equals(fn, "LET", StringComparison.OrdinalIgnoreCase);
            var isLambda = string.Equals(fn, "LAMBDA", StringComparison.OrdinalIgnoreCase);
            if (!isLet && !isLambda)
                continue;

            var args = Arguments(tokens, i + 1);
            for (var a = 0; a < args.Count - 1; a++)
            {
                if (isLet && a % 2 == 1)
                    continue;
                if (args[a] is { } single)
                    names.Add(single.Text);
            }
        }

        return names;
    }

    /// <summary>
    ///     The arguments of the call whose <c>(</c> is at <paramref name="open"/>: for each, its
    ///     single Name token, or null when it's anything else. An unclosed call stops at the end.
    /// </summary>
    private static List<FormulaToken?> Arguments(IReadOnlyList<FormulaToken> tokens, int open)
    {
        var args = new List<FormulaToken?>();
        var depth = 0;
        FormulaToken? only = null;
        var count = 0;
        for (var j = open + 1; j < tokens.Count; j++)
        {
            var t = tokens[j];
            if (t.Type == FormulaTokenType.Eof)
                break;
            if (depth == 0 && (t.Type == FormulaTokenType.Comma || t.Type == FormulaTokenType.RParen))
            {
                args.Add(count == 1 && only is { Type: FormulaTokenType.Name } ? only : null);
                only = null;
                count = 0;
                if (t.Type == FormulaTokenType.RParen)
                    return args;
                continue;
            }

            if (t.Type == FormulaTokenType.LParen)
                depth++;
            else if (t.Type == FormulaTokenType.RParen)
                depth--;
            only = t;
            count++;
        }

        // Unclosed: the argument being typed counts too, so the names before it still colour.
        args.Add(count == 1 && only is { Type: FormulaTokenType.Name } ? only : null);
        return args;
    }

    /// <summary>The tokens of <paramref name="text"/>, completing an unfinished string or name; null if hopeless.</summary>
    internal static IReadOnlyList<FormulaToken>? TokenizeLeniently(string text)
    {
        // What's open is known without asking the tokenizer: a refusal per key is slow.
        try
        {
            return FormulaParser.Tokenize(text + Assist.FormulaScan.Scan(text).LiteralCloser);
        }
        catch (FormatException)
        {
        }

        foreach (var closer in Closers)
        {
            try
            {
                return FormulaParser.Tokenize(text + closer);
            }
            catch (FormatException)
            {
            }
        }

        return null;
    }
}
