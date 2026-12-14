using System.Text;

using LambdaBoss.FormulaBar.Editor;

namespace LambdaBoss.FormulaBar.Results;

/// <summary>A span of the editor's text to evaluate, and the formula to evaluate it in.</summary>
/// <param name="Formula">The formula the span is evaluated in (the text, or the text closed up to the caret).</param>
/// <param name="Start">Span start in the editor's text (and in <paramref name="Formula" />).</param>
/// <param name="End">Span end, exclusive.</param>
internal sealed record EvalTarget(string Formula, int Start, int End);

/// <summary>
///     What a gesture in the overlay evaluates (spec 0023, #4, #5, #25): the innermost call at the
///     caret (F9 with no selection), and the call a typed <c>)</c> just closed (auto on close). Pure.
/// </summary>
internal static class ResultTargets
{
    /// <summary>
    ///     The innermost function call around <paramref name="caret" /> (its name or brackets or
    ///     arguments), or null when the text doesn't parse or no call is around it.
    /// </summary>
    public static EvalTarget? InnermostCall(string text, int caret)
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

        FunctionCallNode? best = null;
        foreach (var node in StateStepParser.Walk(ast.Root))
            if (node is FunctionCallNode call && call.Start <= caret && caret <= call.End)
                best = call; // pre-order: the last hit is the innermost
        return best is null ? null : new EvalTarget(text, best.Start, best.End);
    }

    /// <summary>
    ///     The call closed by the <c>)</c> just before <paramref name="caret" />, when it is a call's
    ///     bracket (a name right before its <c>(</c>, not a group or a bracket in a string). The formula
    ///     is the text when it parses whole; else the text up to the caret with its open brackets
    ///     closed (typing <c>SEQUENCE(3,3)</c> inside an unfinished <c>SUM(</c>). Null otherwise; the
    ///     evaluator still refuses a formula that doesn't parse up to there.
    /// </summary>
    public static EvalTarget? ClosedCall(string text, int caret)
    {
        if (caret <= 0 || caret > text.Length || text[caret - 1] != ')')
            return null;

        var prefix = text.Substring(0, caret);
        var pairs = BracketMatcher.Pairs(prefix);
        if (!pairs.TryGetValue(caret - 1, out var open) || open < 0)
            return null;

        var nameStart = open;
        while (nameStart > 0 && IsNameChar(prefix[nameStart - 1]))
            nameStart--;
        if (nameStart == open || char.IsDigit(prefix[nameStart]))
            return null; // a group (…) or a number before it: not a call

        if (Parses(text))
            return new EvalTarget(text, nameStart, caret);

        // Close what's still open before the caret, innermost first.
        var closers = pairs.Count(p => p.Value < 0 && prefix[p.Key] == '(');
        var closed = prefix + new string(')', closers);
        return Parses(closed) ? new EvalTarget(closed, nameStart, caret) : null;
    }

    /// <summary>One line, at most <paramref name="max" /> characters, the middle cut with <c>…</c>.</summary>
    public static string Shorten(string expression, int max = 60)
    {
        var sb = new StringBuilder(expression.Length);
        var space = false;
        foreach (var c in expression)
        {
            if (char.IsWhiteSpace(c))
            {
                space = sb.Length > 0;
                continue;
            }

            if (space)
                sb.Append(' ');
            space = false;
            sb.Append(c);
        }

        var s = sb.ToString();
        if (s.Length <= max || max < 5)
            return s;
        var head = (max - 1) * 2 / 3;
        var tail = max - 1 - head;
        return s.Substring(0, head) + "…" + s.Substring(s.Length - tail);
    }

    internal static bool Parses(string text)
    {
        try
        {
            FormulaParser.Parse(text);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool IsNameChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '.' or '\\';
}
