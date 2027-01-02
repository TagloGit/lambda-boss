using System.Text;
using System.Text.RegularExpressions;

namespace LambdaBoss;

/// <summary>A cell that a LET's steps or result read directly, and the first place that does.</summary>
/// <param name="Cell">As written, less any dollars: <c>G171</c>, <c>Case!G171</c>.</param>
/// <param name="ReadBy">The step's name, or null for the result.</param>
internal sealed record LetCell(string Cell, string? ReadBy);

/// <summary>
///     The single cells a LET reads outside its inputs (#584). Turned into a LAMBDA they stay fixed, so
///     a call made in another row reads this row's cell: LET to LAMBDA offers each as an input. A
///     cell written <c>$A$1</c> is meant to stay, and isn't offered; nor is a range or a spill.
/// </summary>
internal static class LetCells
{
    private static readonly Regex OneCell = new(@"^((?:'(?:[^':]|'')+'|[^'!:\[\]]+)!)?(\$?)([A-Za-z]{1,3})(\$?)([0-9]{1,7})$");

    public static IReadOnlyList<LetCell> In(ParsedLet parsed)
    {
        var found = new List<LetCell>();
        foreach (var (name, text, names) in Texts(parsed))
            foreach (var (cell, _, _) in Find(text, names, fixedToo: false))
                if (!found.Any(f => Same(f.Cell, cell)))
                    found.Add(new LetCell(cell, name));
        return found;
    }

    /// <summary>The LET with an input of that name for the cell, and the name wherever a step or the result read the cell.</summary>
    public static ParsedLet WithInput(ParsedLet parsed, string name, string cell)
    {
        var texts = Texts(parsed).ToDictionary(t => t.Name ?? "", t => t, StringComparer.OrdinalIgnoreCase);
        string Written(string key, string text) => texts.TryGetValue(key, out var t) ? Replace(text, t.Names, cell, name) : text;
        return parsed with
        {
            Bindings = parsed.Bindings.Select(b => b with { RhsText = Written(b.Name, b.RhsText) })
                .Prepend(new LetBinding(name, cell, IsCalculation: false)).ToList(),
            Body = Written("", parsed.Body)
        };
    }

    private static string Replace(string text, IReadOnlyCollection<string> names, string cell, string name)
    {
        var made = new StringBuilder();
        var copied = 0;
        foreach (var (_, start, end) in Find(text, names, fixedToo: true).Where(f => Same(f.Cell, cell)))
        {
            made.Append(text, copied, start - copied).Append(name);
            copied = end;
        }

        return made.Append(text, copied, text.Length - copied).ToString();
    }

    // The steps and the result (named null), each with the names bound before it.
    private static IEnumerable<(string? Name, string Text, IReadOnlyCollection<string> Names)> Texts(ParsedLet parsed)
    {
        var names = new List<string>();
        foreach (var b in parsed.Bindings)
        {
            if (b.IsCalculation)
                yield return (b.Name, b.RhsText, names.ToList());
            names.Add(b.Name);
        }

        yield return (null, parsed.Body, names);
    }

    private static List<(string Cell, int Start, int End)> Find(string text, IReadOnlyCollection<string> names, bool fixedToo)
    {
        var found = new List<(string, int, int)>();
        IReadOnlyList<FormulaToken> tokens;
        try
        {
            tokens = FormulaParser.Tokenize(text);
        }
        catch (FormatException)
        {
            return found;
        }

        var isBound = LetToLambdaBuilder.BoundNames(text, tokens, names);
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Type != FormulaTokenType.Name || isBound(i) || (i > 0 && tokens[i - 1].IsRange)
                || (i + 1 < tokens.Count && (tokens[i + 1].IsRange || tokens[i + 1].Type == FormulaTokenType.LParen))
                || (token.End < text.Length && text[token.End] == '#'))
                continue;
            var match = OneCell.Match(token.Text);
            if (match.Success && LetToLambdaBuilder.IsGridCell(match.Groups[3].Value + match.Groups[5].Value) && (fixedToo || match.Groups[2].Length == 0 || match.Groups[4].Length == 0))
                found.Add((match.Groups[1].Value + match.Groups[3].Value.ToUpperInvariant() + match.Groups[5].Value, token.Start, token.End));
        }

        return found;
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
