using System.Text.RegularExpressions;

using LambdaBoss.FormulaBar.Evaluation;

namespace LambdaBoss.FormulaBar.Results;

/// <summary>How a column of numbers is shown.</summary>
internal enum DateKind
{
    None,
    Date,
    Time
}

/// <summary>
///     Finds the cells a result's numbers come from unchanged (<c>FILTER(Sheet1!A1:B9, …)</c> gives
///     A1:B9's own values), so that dates there can be shown as dates. Reads the evaluated formula,
///     whose references name their sheet. Only the plain cases: anything computed shows as a number. Pure.
/// </summary>
internal static class DateSources
{
    private const int MaxDepth = 30;

    // Functions that return part of one range, and which argument that is. Not those that can answer
    // with something else (IF, IFERROR, VSTACK) or work something out (MAX).
    private static readonly Dictionary<string, int> PassThrough = new(StringComparer.OrdinalIgnoreCase)
    {
        ["FILTER"] = 0, ["SORT"] = 0, ["SORTBY"] = 0, ["UNIQUE"] = 0, ["TAKE"] = 0, ["DROP"] = 0, ["INDEX"] = 0,
        ["TOCOL"] = 0, ["TOROW"] = 0, ["TRANSPOSE"] = 0, ["CHOOSEROWS"] = 0, ["CHOOSECOLS"] = 0, ["XLOOKUP"] = 2
    };

    // The argument that is given back when nothing is found: with it, a value may not be the range's.
    private static readonly Dictionary<string, int> Fallback = new(StringComparer.OrdinalIgnoreCase)
    {
        ["FILTER"] = 2, ["XLOOKUP"] = 3
    };

    /// <summary>The result's columns are the range's, in order. SORTBY can sort columns; SORT only when told to.</summary>
    private static bool KeepsColumns(FunctionCallNode call) => call.Name.ToUpperInvariant() switch
    {
        "FILTER" or "UNIQUE" or "CHOOSEROWS" or "XLOOKUP" => true,
        "SORT" => call.Arguments.Count < 4,
        _ => false
    };

    private static readonly Regex Reference = new(
        @"^(?:'(?<q>(?:[^']|'')+)'|(?<p>[\w.]+))!(?<a>\$?[A-Za-z]{1,3}\$?\d{1,7}(?::\$?[A-Za-z]{1,3}\$?\d{1,7})?)$",
        RegexOptions.CultureInvariant);

    /// <param name="Sheet">The sheet's name.</param>
    /// <param name="Address">The cells there (<c>A1:B9</c>).</param>
    /// <param name="ByColumn">The result's columns are the cells' columns; else any column may be anywhere.</param>
    internal sealed record Source(string Sheet, string Address, bool ByColumn);

    /// <summary>The cells <paramref name="formula" />'s values come from unchanged, or null.</summary>
    public static Source? Of(string? formula)
    {
        if (string.IsNullOrEmpty(formula))
            return null;
        try
        {
            return At(FormulaParser.Parse(formula!).Root, new Dictionary<string, FormulaNode>(StringComparer.OrdinalIgnoreCase),
                true, 0);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static Source? At(FormulaNode node, Dictionary<string, FormulaNode> names, bool byColumn, int depth)
    {
        if (depth > MaxDepth)
            return null;
        var text = node.ToFormula().Trim();
        if (Reference.Match(text) is { Success: true } m)
            return new Source(m.Groups["q"].Success ? m.Groups["q"].Value.Replace("''", "'") : m.Groups["p"].Value,
                m.Groups["a"].Value.Replace("$", ""), byColumn);

        switch (node)
        {
            case ParenNode { Items.Count: 1 } paren:
                return At(paren.Items[0], names, byColumn, depth + 1);
            case LeafNode { TokenType: FormulaTokenType.Name } leaf when names.TryGetValue(leaf.Text, out var value):
                return At(value, names, byColumn, depth + 1);
            case FunctionCallNode call when StateStepParser.IsNamed(call.Name, "LET") && call.Arguments.Count % 2 == 1:
            {
                var inner = new Dictionary<string, FormulaNode>(names, StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i + 1 < call.Arguments.Count; i += 2)
                    inner[call.Arguments[i].ToFormula().Trim()] = call.Arguments[i + 1];
                return At(call.Arguments[call.Arguments.Count - 1], inner, byColumn, depth + 1);
            }
            case FunctionCallNode call when PassThrough.TryGetValue(call.Name, out var argument)
                                            && argument < call.Arguments.Count
                                            && !(Fallback.TryGetValue(call.Name, out var other)
                                                 && other < call.Arguments.Count
                                                 && call.Arguments[other] is not EmptyArgNode):
                return At(call.Arguments[argument], names, byColumn && KeepsColumns(call), depth + 1);
            default:
                return null;
        }
    }

    /// <summary>What a cell's number format says its numbers are.</summary>
    public static DateKind KindOf(string? numberFormat)
    {
        if (string.IsNullOrEmpty(numberFormat))
            return DateKind.None;
        // Drop quoted text, escaped characters and [colours, locales]; [h] is an elapsed time, a number.
        var f = Regex.Replace(numberFormat, "\"[^\"]*\"|\\\\.|_.|\\*.|\\[[^\\]]*\\]", "");
        if (f.Equals("General", StringComparison.OrdinalIgnoreCase))
            return DateKind.None;
        if (f.IndexOfAny(new[] { 'd', 'D', 'y', 'Y' }) >= 0)
            return DateKind.Date;
        return f.IndexOfAny(new[] { 'h', 'H' }) >= 0 ? DateKind.Time : DateKind.None;
    }

    /// <summary>
    ///     The result's columns as dates or not, from the source columns' kinds: one per column when they
    ///     line up, one for all when every source column is the same kind, else none.
    /// </summary>
    public static IReadOnlyList<DateKind>? Match(IReadOnlyList<DateKind> source, bool byColumn, int resultColumns)
    {
        if (source.Count == 0 || source.All(k => k == DateKind.None))
            return null;
        if (source.Distinct().Count() == 1)
            return new[] { source[0] };
        return byColumn && source.Count == resultColumns ? source : null;
    }

    /// <summary>The result has a number that could be a date (from March 1900 to 9999), or a time.</summary>
    public static bool MayHoldDates(EvalResult result)
    {
        foreach (var v in result.Values)
            if (v is double d and >= 0 and < 2958466 && (d >= 61 || d != Math.Floor(d)))
                return true;
        return false;
    }
}
