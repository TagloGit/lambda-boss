using LambdaBoss.FormulaBar.Text;

namespace LambdaBoss.FormulaBar.Assist;

internal enum ScopeKind
{
    LetName,
    LambdaParameter
}

/// <summary>
///     A name in scope at a point of a formula: a LET name or a LAMBDA parameter. A LET name bound to
///     a LAMBDA (<c>LET(f, LAMBDA(x, [y], …), …)</c>) carries that LAMBDA's parameters.
/// </summary>
internal sealed record ScopeName(string Name, ScopeKind Kind, IReadOnlyList<FunctionParameter>? LambdaParameters)
{
    /// <summary>The start of a LET name's value as written, on one line; empty for a parameter.</summary>
    public string Value { get; init; } = "";
}

/// <summary>The LET names and LAMBDA parameters visible at an offset (#24: offered first by autocomplete).</summary>
internal static class ScopeNames
{
    /// <summary>
    ///     Innermost first. A LET name is visible in the arguments after its value (not in its own
    ///     value); a LAMBDA's parameters in its last argument, the body.
    /// </summary>
    public static IReadOnlyList<ScopeName> At(FormulaScan scan, int offset) =>
        Chain(scan, scan.InnermostAt(offset), offset);

    /// <summary>The names in scope at a call's name (its enclosing calls'), for resolving what it calls.</summary>
    public static IReadOnlyList<ScopeName> ForCall(FormulaScan scan, ScannedCall call) =>
        Chain(scan, call.Parent, call.NameStart);

    /// <summary>Walks out from <paramref name="innermost"/> through the enclosing calls.</summary>
    private static List<ScopeName> Chain(FormulaScan scan, ScannedCall? innermost, int offset)
    {
        var text = scan.Text;
        var result = new List<ScopeName>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var call = innermost; call is not null; call = call.Parent)
        {
            var k = call.ArgumentIndexAt(offset);
            switch (call.BareName.ToUpperInvariant())
            {
                case "LET":
                    for (var j = 0; j + 2 <= k; j += 2)
                    {
                        var name = call.ArgumentText(text, j);
                        if (FormulaScan.IsIdentifier(name) && seen.Add(name))
                            result.Add(new ScopeName(name, ScopeKind.LetName, LambdaBoundTo(scan, call, j + 1))
                            {
                                Value = OneLine(call, text, j + 1)
                            });
                    }

                    break;
                case "LAMBDA":
                    if (k == call.Arguments.Count - 1)
                        foreach (var p in LambdaParameters(scan, call))
                            if (seen.Add(p.Name))
                                result.Add(new ScopeName(p.Name, ScopeKind.LambdaParameter, null));
                    break;
            }
        }

        return result;
    }

    private static string OneLine(ScannedCall call, string text, int argument)
    {
        const int most = 80;
        var a = call.Arguments[argument];
        var start = a.Start;
        while (start < a.End && char.IsWhiteSpace(text[start]))
            start++;
        var value = text.Substring(start, Math.Min(most, a.End - start)).TrimEnd();
        return string.Join(" ", value.Split(new[] { ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    ///     A LAMBDA call's parameters: every argument but the last (the body), <c>[name]</c> optional.
    ///     Arguments that aren't names are skipped.
    /// </summary>
    public static IReadOnlyList<FunctionParameter> LambdaParameters(FormulaScan scan, ScannedCall lambda)
    {
        var result = new List<FunctionParameter>();
        for (var i = 0; i < lambda.Arguments.Count - 1; i++)
        {
            var raw = lambda.ArgumentText(scan.Text, i);
            var optional = raw.Length > 2 && raw[0] == '[' && raw[raw.Length - 1] == ']';
            var name = optional ? raw.Substring(1, raw.Length - 2).Trim() : raw;
            if (name.StartsWith("_xlpm.", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(6);
            if (FormulaScan.IsIdentifier(name))
                result.Add(new FunctionParameter(name, optional));
        }

        return result;
    }

    /// <summary>The parameters of a LAMBDA defined in a text (a defined name's <c>=LAMBDA(…)</c>), or null.</summary>
    public static IReadOnlyList<FunctionParameter>? LambdaDefinition(string refersTo)
    {
        if (string.IsNullOrWhiteSpace(refersTo))
            return null;
        var scan = FormulaScan.Scan(refersTo);
        var first = 0;
        while (first < refersTo.Length && (char.IsWhiteSpace(refersTo[first]) || refersTo[first] == '='))
            first++;
        var call = scan.Calls.FirstOrDefault(c => c.NameStart == first);
        return call is not null && IsLambda(call) && call.IsClosed ? LambdaParameters(scan, call) : null;
    }

    private static bool IsLambda(ScannedCall call) =>
        string.Equals(call.BareName, "LAMBDA", StringComparison.OrdinalIgnoreCase);

    /// <summary>The parameters when LET argument <paramref name="index"/> is a whole <c>LAMBDA(…)</c>, else null.</summary>
    private static IReadOnlyList<FunctionParameter>? LambdaBoundTo(FormulaScan scan, ScannedCall let, int index)
    {
        if (index >= let.Arguments.Count)
            return null;
        var a = let.Arguments[index];
        var start = a.Start;
        while (start < a.End && char.IsWhiteSpace(scan.Text[start]))
            start++;
        return scan.CallAt(start) is { } lambda && IsLambda(lambda) ? LambdaParameters(scan, lambda) : null;
    }
}
