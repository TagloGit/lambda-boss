using System.Text.RegularExpressions;

using HintParser = ExcelDna.IntelliSense.FormulaParser;

namespace LambdaBoss;

/// <summary>
///     What the LAMBDA skeleton (spec 0021) types at the caret: <paramref name="Backspaces"/>
///     characters removed first (a partly typed <c>LAM</c>), then <paramref name="Text"/>, then the
///     caret moved <paramref name="CaretFromEnd"/> characters left, to where the body goes.
/// </summary>
internal sealed record LambdaSkeletonEdit(
    string FunctionName,
    string ParameterName,
    int Backspaces,
    string Text,
    int CaretFromEnd);

/// <summary>
///     The LAMBDA skeleton (spec 0021): when the caret sits on an argument of a library LAMBDA whose
///     header describes it as <c>LAMBDA(p1, p2, …)</c>, the text to insert is
///     <c>LAMBDA(p1, p2, …, )</c>, with the caret before the closing bracket. Pure: the function
///     and argument under the caret come from the hints' own parser (the vendored
///     ExcelDna.IntelliSense <c>FormulaParser</c>), the parameter text from the header metadata.
/// </summary>
internal static class LambdaSkeleton
{
    // The first LAMBDA( … ) in a parameter's description, with no brackets inside it.
    private static readonly Regex Signature = new(@"\bLAMBDA\(([^()]*)\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex Identifier = new(@"^[A-Za-z_][A-Za-z0-9_.]*$", RegexOptions.CultureInvariant);

    /// <summary>
    ///     The parameter names of the first <c>LAMBDA(…)</c> in a parameter description that lists
    ///     only names, with <c>...</c> (more arguments allowed) dropped. An example with a body
    ///     (<c>LAMBDA(c, c*2)</c>) isn't a signature and is skipped. Null when there is none.
    /// </summary>
    internal static IReadOnlyList<string>? SignatureFrom(string? description)
    {
        if (string.IsNullOrEmpty(description))
            return null;

        foreach (Match m in Signature.Matches(description))
        {
            var names = new List<string>();
            var valid = true;
            foreach (var raw in m.Groups[1].Value.Split(','))
            {
                var name = raw.Trim();
                if (name is "..." or "…")
                    continue;
                if (!Identifier.IsMatch(name))
                {
                    valid = false;
                    break;
                }

                names.Add(name);
            }

            if (valid && names.Count > 0)
                return names;
        }

        return null;
    }

    /// <summary><c>LAMBDA(a, b, c, )</c>: the parameters, then an empty body.</summary>
    internal static string Text(IReadOnlyList<string> parameters)
    {
        var separator = HintParser.ListSeparator + " ";
        return "LAMBDA(" + string.Join(separator, parameters) + separator + ")";
    }

    /// <summary>
    ///     The edit for a formula whose text up to the caret is <paramref name="formulaPrefix"/>,
    ///     or null when the caret isn't on an argument the header describes as a LAMBDA, or that
    ///     argument already holds something other than the start of <c>LAMBDA</c>.
    ///     <paramref name="lookup"/> finds a name as typed (bare or prefixed) in the catalogue.
    /// </summary>
    internal static LambdaSkeletonEdit? TryBuild(string? formulaPrefix, Func<string, LambdaDoc?> lookup)
    {
        if (string.IsNullOrEmpty(formulaPrefix) || formulaPrefix![0] is not ('=' or '+' or '-'))
            return null;

        if (!HintParser.TryGetFormulaInfo(formulaPrefix, out var functionName, out var argIndex)
            || string.IsNullOrEmpty(functionName) || argIndex < 0)
            return null;

        var doc = lookup(functionName);
        if (doc is null || argIndex >= doc.Parameters.Count)
            return null;

        var parameter = doc.Parameters[argIndex];
        var signature = SignatureFrom(parameter.Description);
        if (signature is null)
            return null;

        var backspaces = TypedSoFar(formulaPrefix);
        if (backspaces is null)
            return null;

        return new LambdaSkeletonEdit(doc.Name, parameter.Name, backspaces.Value, Text(signature), 1);
    }

    /// <summary>
    ///     How many characters of the current argument to remove before inserting: 0 when the
    ///     argument is empty (or only whitespace) up to the caret, the length of a partly typed
    ///     <c>L</c>…<c>LAMBDA</c>, else null (something else is there; leave it alone).
    /// </summary>
    internal static int? TypedSoFar(string formulaPrefix)
    {
        var separator = HintParser.ListSeparator;
        var start = formulaPrefix.Length;
        while (start > 0 && formulaPrefix[start - 1] != separator && formulaPrefix[start - 1] != '(')
            start--;

        var typed = formulaPrefix[start..].TrimStart();
        if (typed.Length == 0)
            return 0;

        return "LAMBDA".StartsWith(typed, StringComparison.OrdinalIgnoreCase) ? typed.Length : null;
    }
}
