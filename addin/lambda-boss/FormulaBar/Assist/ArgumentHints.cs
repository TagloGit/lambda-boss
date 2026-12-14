namespace LambdaBoss.FormulaBar.Assist;

/// <summary>
///     Text drawn in the editor that isn't part of the formula, at a document offset. Hints at the
///     same offset are drawn in <see cref="Order"/> (inner calls first).
/// </summary>
internal sealed record InlineHint(int Offset, string Text, int Order);

/// <summary>
///     Ghost arguments (#3) and the missing / too-many argument markers (#12), worked out from the
///     text and the caret alone. Pure; the editor draws what these return.
/// </summary>
internal static class ArgumentHints
{
    /// <summary>
    ///     The greyed parameter names. Every call open at the caret gets the parameters still to
    ///     come after its last argument (<c>=ROUND(IFERROR(A1/B1</c> → <c>, value_if_error)</c> then
    ///     <c>, num_digits)</c>); any other closed call short of its required arguments gets the
    ///     missing ones. A call or bracket still open is closed with a ghost <c>)</c>. One hint per
    ///     offset, inner calls first.
    /// </summary>
    public static IReadOnlyList<InlineHint> Ghosts(FormulaScan scan, int caret, AssistCatalog catalog)
    {
        var text = scan.Text;
        var n = text.Length;
        var pieces = new List<(int Offset, int Depth, string Text)>();

        foreach (var call in scan.Calls)
        {
            var atCaret = call.Contains(caret);
            if (!atCaret && call.IsClosed)
            {
                // Not being typed: only the required arguments it lacks.
                var sig = catalog.Resolve(call.Name, ScopeNames.At(scan, call.NameStart));
                var count = call.ArgumentCount(text);
                if (sig is null || count >= sig.MinArguments)
                    continue;
                var missing = Enumerable.Range(count, sig.MinArguments - count)
                    .Select(i => sig.ParameterAt(i)?.Name ?? $"argument{i + 1}").ToList();
                var lead = count == 0 || ScannedCall.IsBlank(text, call.Arguments[call.Arguments.Count - 1]) ? "" : ", ";
                pieces.Add((call.CloseParen, call.Depth, lead + string.Join(", ", missing)));
                continue;
            }

            var ghost = atCaret ? CaretGhost(scan, call, catalog) : "";
            if (!call.IsClosed)
                ghost += ")";
            if (ghost.Length > 0)
                pieces.Add((call.IsClosed ? call.CloseParen : n, call.Depth, ghost));
        }

        foreach (var (_, depth) in scan.OpenGroups)
            pieces.Add((n, depth, ")"));

        return pieces
            .GroupBy(p => p.Offset)
            .OrderBy(g => g.Key)
            .Select(g => new InlineHint(g.Key, string.Concat(g.OrderByDescending(p => p.Depth).Select(p => p.Text)), 0))
            .ToList();
    }

    /// <summary>The parameters after the last argument of a call being typed, without the closing bracket.</summary>
    private static string CaretGhost(FormulaScan scan, ScannedCall call, AssistCatalog catalog)
    {
        var sig = catalog.Resolve(call.Name, ScopeNames.At(scan, call.NameStart));
        if (sig is null || sig.Parameters.Count == 0)
            return "";

        var text = scan.Text;
        var lastBlank = ScannedCall.IsBlank(text, call.Arguments[call.Arguments.Count - 1]);
        var from = lastBlank ? call.Arguments.Count - 1 : call.Arguments.Count;
        var parts = new List<string>();
        if (string.Equals(call.BareName, "LET", StringComparison.OrdinalIgnoreCase))
        {
            // LET's optional pairs are noise: only the three it can't do without.
            for (var i = from; i < sig.MinArguments; i++)
                parts.Add(sig.ParameterAt(i)?.Name ?? "");
            return parts.Count == 0 ? "" : (lastBlank ? "" : ", ") + string.Join(", ", parts);
        }

        for (var i = from; i < sig.Parameters.Count; i++)
            parts.Add(i < sig.MinArguments ? sig.Parameters[i].Name : sig.Parameters[i].Display);
        if (sig.RepeatingTail > 0 && from < sig.MaxArguments)
        {
            if (from >= sig.Parameters.Count && sig.ParameterAt(from) is { } next)
                parts.Add(next.Display);
            parts.Add("…");
        }

        if (parts.Count == 0)
            return "";
        return (lastBlank ? "" : ", ") + string.Join(", ", parts);
    }

    /// <summary>
    ///     The red markers (#12), after each call's closing bracket: <c>Missing wrap_count</c> for a
    ///     closed call short of its required arguments, once the caret has left it (or for every call
    ///     when <paramref name="includeCaretCalls"/>, as on Enter); <c>Too many arguments (max 3)</c>
    ///     for any call, as soon as the extra argument is typed.
    /// </summary>
    public static IReadOnlyList<InlineHint> Problems(FormulaScan scan, int caret, AssistCatalog catalog,
        bool includeCaretCalls)
    {
        var text = scan.Text;
        var result = new List<(int Offset, int Depth, string Text)>();
        foreach (var call in scan.Calls)
        {
            var sig = catalog.Resolve(call.Name, ScopeNames.At(scan, call.NameStart));
            if (sig is null)
                continue;
            var count = call.ArgumentCount(text);
            var at = call.EndOffset(text.Length);
            if (count > sig.MaxArguments)
            {
                result.Add((at, call.Depth, $"Too many arguments (max {sig.MaxArguments})"));
            }
            else if (count < sig.MinArguments && (includeCaretCalls || (call.IsClosed && !call.Contains(caret))))
            {
                var name = sig.ParameterAt(count)?.Name ?? $"argument {count + 1}";
                result.Add((at, call.Depth, $"Missing {name}"));
            }
        }

        return result
            .GroupBy(p => p.Offset)
            .OrderBy(g => g.Key)
            .Select(g => new InlineHint(g.Key, string.Join("; ", g.OrderByDescending(p => p.Depth).Select(p => p.Text)), 1))
            .ToList();
    }
}
