using System.Text;

using LambdaBoss.FormulaBar.Editor;

namespace LambdaBoss.FormulaBar.Results;

/// <summary>A span of the editor's text to evaluate, and the formula to evaluate it in.</summary>
/// <param name="Formula">The formula the span is evaluated in (the text, or the text closed up to the caret).</param>
/// <param name="Start">Span start in the editor's text (and in <paramref name="Formula" />).</param>
/// <param name="End">Span end, exclusive.</param>
/// <param name="IsText">
///     The span is evaluated as the text it is, as Excel's F9 does, not as a part of the formula:
///     <c>B1+C1</c> selected in <c>A1+B1+C1</c>, which adds A1 first.
/// </param>
internal sealed record EvalTarget(string Formula, int Start, int End, bool IsText = false)
{
    public string Expression => Formula.Substring(Start, End - Start);
}

/// <summary>
///     What F9 evaluates at the caret or selection, and what it widens to: the selection or the
///     innermost call first, then each call around it, and the whole formula last. Pure.
/// </summary>
/// <param name="Rungs">Inside to outside; never empty.</param>
/// <param name="At">The rung to evaluate.</param>
internal sealed record TargetLadder(IReadOnlyList<EvalTarget> Rungs, int At)
{
    public EvalTarget Target => Rungs[At];

    public TargetLadder Wider() => this with { At = Math.Min(At + 1, Rungs.Count - 1) };

    public TargetLadder Narrower() => this with { At = Math.Max(At - 1, 0) };

    /// <summary>
    ///     The ladder for a selection (empty: the caret). It starts at the selection, else at the
    ///     innermost call, else (the caret at the formula's start or end, or in no call) at the whole
    ///     formula. Null when the text can't be read, even with its open brackets closed.
    /// </summary>
    public static TargetLadder? Of(string text, int selectionStart, int selectionEnd, int caret)
    {
        var selected = selectionEnd > selectionStart
                       && text.Substring(selectionStart, selectionEnd - selectionStart).Trim(' ', '\t', '\r', '\n', '=').Length > 0;
        if (ResultTargets.Readable(text, selected ? selectionEnd : caret) is not { } formula)
            return null;
        var root = FormulaParser.Parse(formula);
        var rungs = new List<EvalTarget>();
        int start = caret, end = caret;
        if (selected)
        {
            start = selectionStart;
            end = selectionEnd;
            while (char.IsWhiteSpace(formula[start]) || (start == 0 && formula[0] == '=')) start++;
            while (char.IsWhiteSpace(formula[end - 1])) end--;
            if (Evaluation.SubExpressionBuilder.Resolve(root, formula, start, end) is { } node)
                (start, end) = (node.Start, node.End);
            var isText = !StateStepParser.Walk(root.Root).Any(n => n.Start == start && n.End == end);
            if (isText && !ResultTargets.Parses(formula.Substring(start, end - start)))
                return null;
            rungs.Add(new EvalTarget(formula, start, end, isText));
        }

        // The calls around it, innermost first; a LAMBDA has no value to show.
        foreach (var call in StateStepParser.Walk(root.Root).OfType<FunctionCallNode>()
                     .Where(c => c.Start <= start && end <= c.End && !StateStepParser.IsNamed(c.Name, "LAMBDA"))
                     .OrderBy(c => c.End - c.Start))
            Add(call.Start, call.End);
        var calls = rungs.Count;
        Add(root.Root.Start, root.Root.End);
        var atEdge = !selected && (caret <= root.Root.Start || caret >= text.TrimEnd().Length);
        return new TargetLadder(rungs, atEdge || calls == 0 ? rungs.Count - 1 : 0);

        void Add(int s, int e)
        {
            if (rungs.Count == 0 || rungs[rungs.Count - 1].Start != s || rungs[rungs.Count - 1].End != e)
                rungs.Add(new EvalTarget(formula, s, e));
        }
    }
}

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

    /// <summary>
    ///     A formula that parses and starts with <paramref name="text" /> up to <paramref name="upTo" />:
    ///     the text itself, else the text with its open brackets closed, else the text cut at
    ///     <paramref name="upTo" /> and closed. Null when none parses.
    /// </summary>
    public static string? Readable(string text, int upTo)
    {
        if (Parses(text))
            return text;
        var closed = Closed(text);
        if (Parses(closed))
            return closed;
        var cut = Closed(text.Substring(0, Math.Max(0, Math.Min(upTo, text.Length))));
        return Parses(cut) ? cut : null;
    }

    /// <summary>Why <paramref name="target" /> can't be replaced by its value in <paramref name="text" />, or null.</summary>
    public static string? ReplaceRefusal(string text, EvalTarget target) =>
        target.Formula != text
            ? "Finish the formula first: a part of it can't be replaced while it doesn't read as a whole."
            : Folds.FoldFinder.Find(text).Any(f => f.Body.Contains(new Folds.TextSpan(target.Start, target.End)))
                ? "This is in a LAMBDA that runs once per step, so one value can't replace it."
                : null;

    private static string Closed(string text) =>
        text + new string(')', BracketMatcher.Pairs(text).Count(p => p.Value < 0 && text[p.Key] == '('));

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
