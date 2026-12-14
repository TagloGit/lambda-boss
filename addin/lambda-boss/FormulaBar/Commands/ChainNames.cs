using LambdaBoss.FormulaBar.Text;

namespace LambdaBoss.FormulaBar.Commands;

/// <summary>
///     The workbook's names as dot chaining needs them (#23, #27), captured on Excel's thread when
///     editing starts: every defined name (workbook- and sheet-scoped, bare), table and library
///     LAMBDA, so a dotted name such as <c>array.BIROW</c> reads as a name, never as a chain; and the
///     callable ones (workbook and library LAMBDAs) for bare links (<c>x.MYFN</c>). Pure.
/// </summary>
internal sealed class ChainNames
{
    public static readonly ChainNames Empty = new(Array.Empty<(string, string)>(), Array.Empty<string>(), Array.Empty<string>());

    private readonly HashSet<string> _defined = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _functions = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="names">Each defined name as Excel lists it (<c>Sheet1!x</c> or <c>x</c>) and what it refers to.</param>
    /// <param name="tables">Table names.</param>
    /// <param name="libraryLambdas">Library LAMBDA names, bare and prefixed (<c>BIROW</c>, <c>array.BIROW</c>).</param>
    public ChainNames(IEnumerable<(string Name, string RefersTo)> names, IEnumerable<string> tables,
        IEnumerable<string> libraryLambdas)
    {
        foreach (var (full, refersTo) in names)
        {
            var bang = full.LastIndexOf('!');
            var bare = bang >= 0 ? full.Substring(bang + 1) : full;
            if (bare.Length == 0 || bare.StartsWith("_xl", StringComparison.OrdinalIgnoreCase))
                continue;
            _defined.Add(bare);
            if ((refersTo ?? "").TrimStart('=', ' ').StartsWith("LAMBDA(", StringComparison.OrdinalIgnoreCase))
                _functions.Add(bare);
        }

        foreach (var t in tables)
            _defined.Add(t);
        foreach (var l in libraryLambdas)
        {
            _defined.Add(l);
            _functions.Add(l);
        }
    }

    public bool IsDefinedName(string name) => _defined.Contains(name);

    /// <summary>
    ///     Options for <paramref name="text" />: these names plus the LET names and LAMBDA parameters
    ///     the text binds (for <see cref="ChainOptions.IsFunction" />: a binding can hold a LAMBDA).
    /// </summary>
    public ChainOptions OptionsFor(string text)
    {
        var bound = BoundNames(text);
        return new ChainOptions
        {
            IsDefinedName = IsDefinedName,
            IsFunction = n => _functions.Contains(n) || bound.Contains(n)
        };
    }

    /// <summary>
    ///     Names a LET or LAMBDA in <paramref name="text" /> binds, read from tokens so chained text
    ///     (which <see cref="FormulaParser.Parse" /> can't read) works: a name token right after
    ///     <c>LET(</c> or a comma, followed by a comma, at the LET's own depth and in a name slot; for a
    ///     LAMBDA every such token before its last argument. Over-approximates "in scope".
    /// </summary>
    internal static HashSet<string> BoundNames(string text)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<FormulaToken> tokens;
        try
        {
            tokens = FormulaParser.Tokenize(text);
        }
        catch (FormatException)
        {
            return result;
        }

        // Per open bracket: the call's name (null for a group) and the argument index.
        var stack = new List<(string? Call, int Arg)>();
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            switch (t.Type)
            {
                case FormulaTokenType.LParen:
                    var call = i > 0 && tokens[i - 1].Type == FormulaTokenType.Name && tokens[i - 1].End == t.Start
                        ? tokens[i - 1].Text
                        : null;
                    stack.Add((call, 0));
                    break;
                case FormulaTokenType.RParen:
                    if (stack.Count > 0)
                        stack.RemoveAt(stack.Count - 1);
                    break;
                case FormulaTokenType.Comma:
                    if (stack.Count > 0)
                        stack[stack.Count - 1] = (stack[stack.Count - 1].Call, stack[stack.Count - 1].Arg + 1);
                    break;
                case FormulaTokenType.Name when stack.Count > 0:
                    var (owner, arg) = stack[stack.Count - 1];
                    var prev = tokens[i - 1].Type;
                    var next = i + 1 < tokens.Count ? tokens[i + 1].Type : FormulaTokenType.Eof;
                    if (prev is not (FormulaTokenType.LParen or FormulaTokenType.Comma) || next != FormulaTokenType.Comma)
                        break;
                    if (Is(owner, "LET") && arg % 2 == 0)
                        result.Add(t.Text);
                    else if (Is(owner, "LAMBDA"))
                        result.Add(t.Text.Trim('[', ']'));
                    break;
            }
        }

        return result;
    }

    private static bool Is(string? call, string name) =>
        call is not null && (string.Equals(call, name, StringComparison.OrdinalIgnoreCase)
                             || string.Equals(call, "_xlfn." + name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Which chain link a caret or click is on (#25). Pure.</summary>
internal static class ChainLinkTarget
{
    /// <summary>The innermost link whose span (its dot to its end) holds <paramref name="offset" />.</summary>
    public static ChainLink? At(IReadOnlyList<ChainLink> links, int offset) =>
        links.Where(l => l.Start <= offset && offset <= l.End).OrderBy(l => l.End - l.Start).FirstOrDefault();

    /// <summary>The occurrence of <paramref name="part" /> in <paramref name="text" /> nearest <paramref name="near" />, or -1.</summary>
    public static int NearestIndex(string text, string part, int near)
    {
        var best = -1;
        for (var i = text.IndexOf(part, StringComparison.Ordinal); i >= 0; i = text.IndexOf(part, i + 1, StringComparison.Ordinal))
            if (best < 0 || Math.Abs(i - near) < Math.Abs(best - near))
                best = i;
        return best;
    }
}
