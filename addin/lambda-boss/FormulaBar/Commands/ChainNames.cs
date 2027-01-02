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

    /// <summary>
    ///     A defined name, table or library LAMBDA, bare or qualified the way Excel writes it from
    ///     another sheet (<c>Sheet1!my.sum</c>, <c>'My Sheet'!my.sum</c>): the part after the last
    ///     <c>!</c> decides. A name in another workbook (<c>Book1.xlsx!my.sum</c>,
    ///     <c>[1]Sheet1!x.y</c>) can't be checked, so it counts as one: it's never split.
    /// </summary>
    public bool IsDefinedName(string name)
    {
        if (_defined.Contains(name))
            return true;
        var bang = name.LastIndexOf('!');
        if (bang < 0)
            return false;
        var qualifier = name.Substring(0, bang);
        if (qualifier.IndexOf('[') >= 0 || qualifier.IndexOf(".xl", StringComparison.OrdinalIgnoreCase) >= 0)
            return true;
        return _defined.Contains(name.Substring(bang + 1));
    }

    /// <summary>
    ///     Options for <paramref name="text" />: these names plus the LET names and LAMBDA parameters
    ///     the text binds, as names (a dotted LET name is never split) and as functions (a binding
    ///     can hold a LAMBDA).
    /// </summary>
    public ChainOptions OptionsFor(string text)
    {
        var bound = BoundNames(text);
        return new ChainOptions
        {
            IsDefinedName = n => IsDefinedName(n) || bound.Contains(n),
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

/// <summary>What Enter does with the text, as far as dot chaining goes (#27).</summary>
internal enum ChainCommitKind
{
    /// <summary>Write the text as it is (no chain, chaining off, or no names to read it with).</summary>
    AsTyped,

    /// <summary>Write <see cref="ChainCommit.Text" />, the nested formula.</summary>
    Transpiled,

    /// <summary>This edit's names haven't arrived yet: wait for them, then decide again.</summary>
    WaitForNames,

    /// <summary>Chained text that doesn't read: stay in edit mode and say why.</summary>
    Refuse
}

/// <summary>The decision on Enter: what to write, or why not. Pure.</summary>
internal sealed record ChainCommit(ChainCommitKind Kind, string Text, string? Message = null)
{
    /// <summary>
    ///     Decides for <paramref name="text" />. <paramref name="namesArrived" /> is false while this
    ///     edit's names snapshot is still being read; <paramref name="names" /> is null when it was
    ///     given up on (read failed, or too slow). Without the names nothing is transpiled: a dotted
    ///     defined name (<c>array.BIROW</c>, <c>my.sum</c>) would otherwise read as a chain. Written
    ///     as typed it could be a different formula from the one a moment later, so the edit stays open
    ///     and says so; <paramref name="told" />: it has, and the user pressed Enter again.
    /// </summary>
    public static ChainCommit Decide(string text, bool chaining, bool namesArrived, ChainNames? names, bool told = false)
    {
        if (!chaining || !MayBeChain(text))
            return new ChainCommit(ChainCommitKind.AsTyped, text);
        if (!namesArrived)
            return new ChainCommit(ChainCommitKind.WaitForNames, text);
        if (names is null)
            return told
                ? new ChainCommit(ChainCommitKind.AsTyped, text)
                : new ChainCommit(ChainCommitKind.Refuse, text, NamesMissing);

        var options = names.OptionsFor(text);
        if (ChainTranspiler.ToNested(text, options) is { } nested)
            return new ChainCommit(ChainCommitKind.Transpiled, nested);
        if (ChainTranspiler.Problem(text, options) is { } problem)
            return new ChainCommit(ChainCommitKind.Refuse, text,
                $"Chain not understood: {problem} Excel would store it as a #NAME? formula. Fix it, or Esc to discard.");
        return new ChainCommit(ChainCommitKind.AsTyped, text);
    }

    internal const string NamesMissing =
        "Not written yet: a chain needs the workbook's names, and they're still being read. Enter tries again, and then writes it as typed.";

    /// <summary>Whatever the workbook's names are, could this be a chain? Not <c>1.5</c> or <c>EXPON.DIST(</c>.</summary>
    private static bool MayBeChain(string text)
    {
        if (text.IndexOf('.') < 0)
            return false;
        var open = new ChainOptions { IsDefinedName = _ => false, IsFunction = _ => true };
        return ChainTranspiler.ToNested(text, open) is not null || ChainTranspiler.Problem(text, open) is not null;
    }
}
