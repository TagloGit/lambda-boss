using System.Text;
using System.Text.RegularExpressions;

namespace LambdaBoss.FormulaBar.Text;

/// <summary>Names the chain lexer should know about beyond Excel's native functions.</summary>
internal sealed class ChainOptions
{
    /// <summary>
    ///     True for a workbook-defined name. A defined name containing a dot (<c>my.sum</c>) then
    ///     reads as a name, never as a chain.
    /// </summary>
    public Func<string, bool>? IsDefinedName { get; init; }

    /// <summary>
    ///     True for a callable name that isn't native: library LAMBDAs, LET-bound LAMBDAs. Lets a
    ///     bare link (<c>x.MYFN</c>, no parentheses) count as a chain.
    /// </summary>
    public Func<string, bool>? IsFunction { get; init; }

    internal static readonly ChainOptions None = new();
}

/// <summary>One link of a chain, for evaluating its intermediate value (feature #25).</summary>
/// <param name="Start">Index of the link's dot in the chained text.</param>
/// <param name="End">Index one past the link (its closing parenthesis, or its name when bare).</param>
/// <param name="FunctionName">The link's function as written.</param>
/// <param name="Nested">
///     Ordinary formula text for the chain up to and including this link (no leading <c>=</c>):
///     for <c>A3:A13.FILTER(B3:B13=1).UNIQUE</c> the second link's is
///     <c>UNIQUE(FILTER(A3:A13,B3:B13=1))</c>.
/// </param>
internal sealed record ChainLink(int Start, int End, string FunctionName, string Nested)
{
    /// <summary>Index of the chain's receiver in the chained text (where <see cref="Nested" /> starts replacing it).</summary>
    public int ChainStart { get; init; } = -1;
}

/// <summary>
///     The competitor's dot syntax (features #23, #27, #28, #29): <c>x.F(args)</c> means
///     <c>F(x, args)</c>, a bare <c>x.F</c> means <c>F(x)</c>, and chains read left to right:
///     <c>A3:A13.FILTER(B3:B13=1).UNIQUE.SORT</c> → <c>SORT(UNIQUE(FILTER(A3:A13,B3:B13=1)))</c>.
///     Which argument the piped value fills is <see cref="PipeSlots" />'s.
///     <para><b>What can be piped (the receiver).</b> A chain binds tighter than every operator except
///     the range <c>:</c> and spill <c>#</c>, so the receiver is a reference, a range
///     (<c>A3:A13</c>, <c>'My Sheet'!A1:A5</c>), a spill (<c>A1#</c>), a name (defined, LET or
///     LAMBDA parameter), a number, string, array constant, a call, a parenthesised expression or
///     another chain. <c>-x.ABS</c> is <c>-ABS(x)</c>; <c>a+b.SUM</c> is <c>a+SUM(b)</c>.</para>
///     <para><b>Where a dot is a chain dot.</b> Dots are also part of Excel names and numbers, so a
///     dot is a chain dot only when all of these hold:</para>
///     <list type="number">
///         <item>it comes straight after the end of a receiver: a name, number, string, array
///         constant, error, <c>)</c>, <c>#</c> or <c>%</c>, with no whitespace before it;</item>
///         <item>straight after it comes a link name: a native function that can take an argument
///         (<c>x.UNIQUE</c>), a name <see cref="ChainOptions.IsFunction" /> accepts, or any
///         <c>[A-Za-z_][A-Za-z0-9_.]*</c> directly followed by <c>(</c> (<c>x.MYFN(2)</c>). Dotted
///         native names win over their pieces, longest first: <c>x.BETA.DIST(…)</c> is one link,
///         <c>x.UNIQUE.SORT</c> two. LET, LAMBDA and MAKEARRAY are never links;</item>
///         <item>inside a name token, the dot is not part of the name: a token that is a defined
///         name (<see cref="ChainOptions.IsDefinedName" />) is never split, nor is a native function
///         name followed by <c>(</c> (<c>T.TEST(</c>, <c>F.DIST(</c>). A defined name that is a
///         prefix of the token wins as the receiver (<c>my.name.SUM</c> with <c>my.name</c>
///         defined); otherwise the first dot that starts a valid run of links splits it;</item>
///         <item><c>_xlfn.</c>, <c>_xlws.</c>, <c>_xlpm.</c> and <c>_xludf.</c> prefixes are part of the
///         name, as are dots inside a sheet qualifier (<c>'Q1.2'!A1</c>) and dots followed by a
///         digit (<c>1.5</c>, <c>x.5</c>).</item>
///     </list>
///     <para>So <c>1.5.ROUND(0)</c> is <c>ROUND(1.5,0)</c>, <c>Sheet1.x</c> and <c>A1.B2</c> stay
///     names, <c>"a.b".LEN</c> is <c>LEN("a.b")</c>. A name with a function-named suffix that isn't a
///     known defined name (<c>my.sum</c>) reads as a chain: pass
///     <see cref="ChainOptions.IsDefinedName" /> to stop that.</para>
/// </summary>
internal static class ChainTranspiler
{
    private static readonly Regex LinkNamePattern = new("^[A-Za-z_][A-Za-z0-9_.]*$", RegexOptions.CultureInvariant);

    private static readonly string[] NamePrefixes = { "_xlfn.", "_xlws.", "_xlpm.", "_xludf." };

    // ---------------------------------------------------------------- API

    /// <summary>
    ///     Transpiles every chain in <paramref name="chained" /> to ordinary nested calls (transpile
    ///     on Enter, #27). Text outside chains is kept exactly (whitespace, newlines). Returns
    ///     <c>null</c> when there is no chain, or the text doesn't read as a formula.
    /// </summary>
    public static string? ToNested(string chained, ChainOptions? options = null)
    {
        if (chained is null)
            throw new ArgumentNullException(nameof(chained));

        var doc = Doc.TryRead(chained, options ?? ChainOptions.None);
        if (doc is null || !doc.HasChain)
            return null;
        return doc.Emit(doc.Root, expand: true, doc.Root.Start, doc.Root.End, wholeText: true);
    }

    /// <summary>
    ///     Converts the call under <paramref name="start" />..<paramref name="end" /> to chained form
    ///     with its first-argument nesting (#28 "Chain"): <c>SORT(UNIQUE(FILTER(A3:A13,B3:B13=1)))</c>
    ///     → <c>A3:A13.FILTER(B3:B13=1).UNIQUE.SORT</c>. The call is the outermost one inside a
    ///     selection, or for a caret (or a selection inside one call) the innermost call around it.
    ///     The chain descends through the piped argument while it is a call; it stops where the piped
    ///     argument is something a chain can't start from without new parentheses (<c>A1+B1</c>), or
    ///     the function can't be piped into. Returns <paramref name="nested" /> unchanged when
    ///     nothing converts. <c>ToNested(ToChain(x))</c> equals <c>x</c> up to whitespace in the
    ///     rewritten span.
    /// </summary>
    public static string ToChain(string nested, int start, int end, ChainOptions? options = null)
    {
        if (nested is null)
            throw new ArgumentNullException(nameof(nested));

        var opts = options ?? ChainOptions.None;
        var doc = Doc.TryRead(nested, opts);
        if (doc is null)
            return nested;

        (start, end) = Order(start, end, nested.Length);
        var call = PickCall(doc.Root, start, end);
        if (call is null)
            return nested;

        // The calls the chain runs through, outermost first, and what the innermost one pipes.
        var calls = new List<Call>();
        Node cur = call;
        while (cur is Call c && CanPipeInto(c))
        {
            calls.Add(c);
            cur = c.Args[PipeSlots.Slot(c.Name)!.Value - 1];
        }

        var expected = ToNested(nested, opts) ?? nested;
        while (calls.Count > 0)
        {
            if (IsReceiver(cur))
            {
                var text = nested.Substring(0, call.Start) + BuildChain(nested, cur, calls) +
                           nested.Substring(call.End);
                var back = ToNested(text, opts);
                if (back is not null && Canon(back) == Canon(expected))
                    return text;
            }

            // Leave the innermost call nested and start the chain from it instead.
            cur = calls[calls.Count - 1];
            calls.RemoveAt(calls.Count - 1);
        }

        return nested;
    }

    /// <summary>
    ///     Expands only the chain under <paramref name="start" />..<paramref name="end" /> (#28
    ///     "Expand"). For a caret, the innermost chain around it expands whole. A selection inside one
    ///     chain expands that chain up to the last link the selection reaches, so selecting
    ///     <c>A3:A13.FILTER(B3:B13=1)</c> in <c>A3:A13.FILTER(B3:B13=1).UNIQUE.SORT</c> gives
    ///     <c>FILTER(A3:A13,B3:B13=1).UNIQUE.SORT</c>. A selection that covers whole chains expands
    ///     each of them. Chains inside the expanded links' arguments stay chained. Returns the whole
    ///     text, unchanged when no chain is under the span.
    /// </summary>
    public static string ToNestedPart(string text, int start, int end, ChainOptions? options = null)
    {
        if (text is null)
            throw new ArgumentNullException(nameof(text));

        var doc = Doc.TryRead(text, options ?? ChainOptions.None);
        if (doc is null || !doc.HasChain)
            return text;

        (start, end) = Order(start, end, text.Length);
        var chains = doc.Chains();
        Chain? around = null;
        foreach (var ch in chains)
            if (ch.Start <= start && end <= ch.End && (around is null || ch.End - ch.Start < around.End - around.Start))
                around = ch;

        if (around is not null)
        {
            var k = around.Links.Count;
            if (end > start)
                k = Math.Max(1, around.Links.Count(l => l.Start < end));
            var nested = doc.Raw(around.Receiver);
            for (var i = 0; i < k; i++)
                nested = doc.Apply(around.Links[i], nested, expand: false);
            var rest = k < around.Links.Count ? text.Substring(around.Links[k].Start, around.End - around.Links[k].Start) : "";
            return text.Substring(0, around.Start) + nested + rest + text.Substring(around.End);
        }

        // A selection covering whole chains: expand the outermost ones inside it.
        var inside = chains.Where(c => start <= c.Start && c.End <= end).ToList();
        var outer = inside.Where(c => !inside.Any(o => o != c && o.Start <= c.Start && c.End <= o.End)).ToList();
        if (outer.Count == 0)
            return text;

        var sb = new StringBuilder();
        var pos = 0;
        foreach (var c in outer.OrderBy(x => x.Start))
        {
            sb.Append(text, pos, c.Start - pos);
            sb.Append(doc.Emit(c, expand: true, c.Start, c.End, wholeText: false));
            pos = c.End;
        }

        sb.Append(text, pos, text.Length - pos);
        return sb.ToString();
    }

    /// <summary>
    ///     Why <paramref name="text" /> can't be transpiled when it has chain dots but doesn't read
    ///     (<c>A1:A5.FILTER(</c>); null when it reads, or has no chain dot. Lets the editor refuse to
    ///     commit chained text Excel would misread.
    /// </summary>
    public static string? Problem(string text, ChainOptions? options = null)
    {
        if (text is null)
            throw new ArgumentNullException(nameof(text));

        List<Tok> tokens;
        try
        {
            tokens = new Lexer(options ?? ChainOptions.None).Lex(text);
        }
        catch (FormatException)
        {
            return null; // an unterminated string or bracket: Excel says so itself
        }

        if (!tokens.Any(t => t.Kind == K.Link))
            return null;
        try
        {
            new Parser(tokens).ParseFormula();
            return null;
        }
        catch (FormatException ex)
        {
            return ex.Message;
        }
    }

    /// <summary>
    ///     Every link of every chain in <paramref name="chained" /> (outer chains first, then links
    ///     left to right), with the nested formula for the chain up to and including that link.
    ///     Empty when there is no chain or the text doesn't read.
    /// </summary>
    public static IReadOnlyList<ChainLink> ChainLinks(string chained, ChainOptions? options = null)
    {
        if (chained is null)
            throw new ArgumentNullException(nameof(chained));

        var doc = Doc.TryRead(chained, options ?? ChainOptions.None);
        if (doc is null)
            return Array.Empty<ChainLink>();

        var result = new List<ChainLink>();
        foreach (var chain in doc.Chains())
        {
            var acc = doc.Emit(chain.Receiver, expand: true, chain.Receiver.Start, chain.Receiver.End, wholeText: false);
            foreach (var link in chain.Links)
            {
                acc = doc.Apply(link, acc, expand: true);
                result.Add(new ChainLink(link.Start, link.End, link.Name, acc) { ChainStart = chain.Start });
            }
        }

        return result;
    }

    /// <summary>
    ///     The parameters left for the user to fill after the piped one (#24, #29):
    ///     <c>TEXTJOIN</c>, <c>[delimiter, ignore_empty, text1, …]</c> → <c>[delimiter, ignore_empty, …]</c>
    ///     minus <c>text1</c>. A function that can't be piped into gets its list back unchanged.
    /// </summary>
    public static IReadOnlyList<string> PipeArguments(string functionName, IReadOnlyList<string> parameterNames)
    {
        if (functionName is null)
            throw new ArgumentNullException(nameof(functionName));
        if (parameterNames is null)
            throw new ArgumentNullException(nameof(parameterNames));

        var slot = PipeSlots.Slot(functionName);
        if (slot is null || slot.Value > parameterNames.Count)
            return parameterNames;
        return parameterNames.Where((_, i) => i != slot.Value - 1).ToList();
    }

    /// <summary>
    ///     <see cref="PipeArguments(string, IReadOnlyList{string})" /> over
    ///     <see cref="FunctionSignatures" />' parameter names, optional ones in brackets as Excel shows
    ///     them. Empty when the function has no known signature.
    /// </summary>
    public static IReadOnlyList<string> PipeArguments(string functionName)
    {
        var sig = FunctionSignatures.Signature(functionName);
        if (sig is null)
            return Array.Empty<string>();
        return PipeArguments(functionName, sig.Parameters.Select(p => p.Display).ToList());
    }

    // ---------------------------------------------------------- ToChain help

    private static (int, int) Order(int start, int end, int length)
    {
        if (end < start) (start, end) = (end, start);
        return (Math.Max(0, Math.Min(start, length)), Math.Max(0, Math.Min(end, length)));
    }

    private static Call? PickCall(Node root, int start, int end)
    {
        var all = Walk(root).OfType<Call>().ToList();
        if (end > start)
        {
            var inside = all.Where(c => start <= c.Start && c.End <= end).ToList();
            if (inside.Count > 0)
                return inside.OrderByDescending(c => c.End - c.Start).First();
        }

        return all.Where(c => c.Start <= start && end <= c.End)
            .OrderBy(c => c.End - c.Start)
            .FirstOrDefault();
    }

    private static bool CanPipeInto(Call c)
    {
        if (!LinkNamePattern.IsMatch(c.Name) || HasNamePrefix(c.Name))
            return false;
        var slot = PipeSlots.Slot(c.Name);
        return slot is not null && c.Args.Count >= slot.Value && c.Args[slot.Value - 1] is not Empty;
    }

    /// <summary>What a chain can start from without adding parentheses.</summary>
    private static bool IsReceiver(Node n)
    {
        return n switch
        {
            Leaf => true,
            Call => true,
            Paren => true,
            Chain => true,
            Postfix p => p.Op.Text == "#",
            Binary b => b.Op is not null && b.Op.IsRange,
            _ => false
        };
    }

    private static string BuildChain(string src, Node receiver, List<Call> calls)
    {
        var sb = new StringBuilder(src.Substring(receiver.Start, receiver.End - receiver.Start));
        for (var i = calls.Count - 1; i >= 0; i--)
        {
            var c = calls[i];
            var slot = PipeSlots.Slot(c.Name)!.Value;
            var others = c.Args.Where((_, j) => j != slot - 1)
                .Select(a => src.Substring(a.Start, a.End - a.Start))
                .ToList();
            sb.Append('.').Append(c.Name);
            if (others.Count > 0)
                sb.Append('(').Append(string.Join(",", others)).Append(')');
        }

        return sb.ToString();
    }

    /// <summary>Token texts without the whitespace between them, for comparing formulas.</summary>
    private static string Canon(string formula)
    {
        try
        {
            return string.Concat(FormulaParser.Tokenize(formula).Select(t => t.Text));
        }
        catch (FormatException)
        {
            return formula;
        }
    }

    private static bool HasNamePrefix(string name) =>
        NamePrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<Node> Walk(Node n)
    {
        yield return n;
        foreach (var c in n.Children())
        foreach (var d in Walk(c))
            yield return d;
    }

    // ------------------------------------------------------------- tokens

    private enum K
    {
        Number,
        String,
        Error,
        Name,
        Array,
        Op,
        LParen,
        RParen,
        Comma,
        Link,
        Eof
    }

    private sealed class Tok
    {
        public Tok(K kind, string lead, string text, int start)
        {
            Kind = kind;
            Lead = lead;
            Text = text;
            Start = start;
        }

        public K Kind { get; }
        public string Lead { get; }

        /// <summary>The token's text; for a link, the dot and the function name.</summary>
        public string Text { get; }

        public int Start { get; }
        public int End => Start + Text.Length;

        /// <summary>As <see cref="FormulaToken.IsRange" />: also the colon of a trimmed range.</summary>
        public bool IsRange => Kind == K.Op && Text is ":" or ":." or ".:" or ".:.";
    }

    /// <summary>
    ///     Re-reads <see cref="FormulaParser.Tokenize" />'s tokens with chain dots split out as
    ///     <see cref="K.Link" /> tokens (the class doc has the rules).
    /// </summary>
    private sealed class Lexer
    {
        private readonly ChainOptions _o;

        public Lexer(ChainOptions o) => _o = o;

        public List<Tok> Lex(string text)
        {
            var src = FormulaParser.Tokenize(text);
            var res = new List<Tok>();
            for (var i = 0; i < src.Count; i++)
            {
                var t = src[i];
                var next = i + 1 < src.Count ? src[i + 1] : null;
                var afterNext = i + 2 < src.Count ? src[i + 2] : null;
                var prevEnds = res.Count > 0 && EndsReceiver(res[res.Count - 1]);

                // "1.SUM": the number reader took the dot.
                if (t.Type == FormulaTokenType.Number && t.Text.Length > 1 && t.Text.EndsWith(".") &&
                    next is { Type: FormulaTokenType.Name, Lead.Length: 0 })
                {
                    var links = Decompose(next.Text, ParenFollows(afterNext));
                    if (links is not null)
                    {
                        res.Add(new Tok(K.Number, t.Lead, t.Text.Substring(0, t.Text.Length - 1), t.Start));
                        AddLinks(res, links, next.Start);
                        i++;
                        continue;
                    }
                }

                // ").UNIQUE", "\"a\".LEN", "A1#.SUM", "1.5.ROUND": a lone dot after a receiver.
                if (t.Type == FormulaTokenType.Operator && t.Text == "." && t.Lead.Length == 0 && prevEnds &&
                    next is { Type: FormulaTokenType.Name, Lead.Length: 0 })
                {
                    var links = Decompose(next.Text, ParenFollows(afterNext));
                    if (links is not null)
                    {
                        AddLinks(res, links, next.Start);
                        i++;
                        continue;
                    }
                }

                // "x.UNIQUE.SORT", "A13.FILTER": the name reader took the dots.
                if (t.Type == FormulaTokenType.Name && t.Text.IndexOf('.') >= 0 &&
                    TrySplitName(t.Text, ParenFollows(next), out var receiverLength, out var nameLinks))
                {
                    res.Add(new Tok(K.Name, t.Lead, t.Text.Substring(0, receiverLength), t.Start));
                    AddLinks(res, nameLinks!, t.Start + receiverLength + 1);
                    continue;
                }

                res.Add(new Tok(Map(t.Type), t.Lead, t.Text, t.Start));
            }

            return res;
        }

        private static bool ParenFollows(FormulaToken? t) => t is { Type: FormulaTokenType.LParen, Lead.Length: 0 };

        private static bool EndsReceiver(Tok t)
        {
            return t.Kind is K.Number or K.String or K.Error or K.Name or K.Array or K.RParen or K.Link
                   || (t.Kind == K.Op && t.Text is "#" or "%");
        }

        /// <summary>Adds link tokens; <paramref name="wordStart" /> is where the word after the first dot begins.</summary>
        private static void AddLinks(List<Tok> res, List<(int Offset, string Name)> links, int wordStart)
        {
            foreach (var (offset, name) in links)
                res.Add(new Tok(K.Link, "", "." + name, wordStart + offset - 1));
        }

        private static K Map(FormulaTokenType t)
        {
            return t switch
            {
                FormulaTokenType.Number => K.Number,
                FormulaTokenType.String => K.String,
                FormulaTokenType.Error => K.Error,
                FormulaTokenType.Name => K.Name,
                FormulaTokenType.Array => K.Array,
                FormulaTokenType.LParen => K.LParen,
                FormulaTokenType.RParen => K.RParen,
                FormulaTokenType.Comma => K.Comma,
                FormulaTokenType.Eof => K.Eof,
                _ => K.Op
            };
        }

        private bool IsDefinedName(string name) => _o.IsDefinedName?.Invoke(name) == true;

        /// <summary>A name that can be a bare link: pipeable native, or a function the caller knows.</summary>
        private bool IsKnownLink(string name)
        {
            if (PipeSlots.Slot(name) is null)
                return false;
            return ExcelFunctions.IsNative(name) || _o.IsFunction?.Invoke(name) == true;
        }

        /// <summary>
        ///     Splits <paramref name="word" /> (the text after a chain dot) into link names, or null
        ///     when it isn't a run of links. <paramref name="parenFollows" />: a <c>(</c> comes straight
        ///     after the word, so its last piece may be any name.
        /// </summary>
        public List<(int Offset, string Name)>? Decompose(string word, bool parenFollows)
        {
            var links = new List<(int, string)>();
            var pos = 0;
            while (true)
            {
                if (pos >= word.Length || !(char.IsLetter(word[pos]) || word[pos] == '_'))
                    return null;

                var best = -1;
                var end = pos;
                while (true)
                {
                    var dot = word.IndexOf('.', end + 1);
                    end = dot < 0 ? word.Length : dot;
                    var cand = word.Substring(pos, end - pos);
                    if (!IsIdentifierRun(cand))
                        break;
                    if (IsKnownLink(cand))
                        best = end;
                    else if (best < 0 && end == word.Length && parenFollows && PipeSlots.Slot(cand) is not null &&
                             LinkNamePattern.IsMatch(cand))
                        best = end;
                    if (dot < 0)
                        break;
                }

                if (best < 0)
                    return null;
                links.Add((pos, word.Substring(pos, best - pos)));
                if (best == word.Length)
                    return links;
                pos = best + 1;
            }
        }

        private static bool IsIdentifierRun(string s)
        {
            if (s.Length == 0)
                return false;
            foreach (var seg in s.Split('.'))
            {
                if (seg.Length == 0 || !(char.IsLetter(seg[0]) || seg[0] == '_'))
                    return false;
                if (seg.Any(ch => !(char.IsLetterOrDigit(ch) || ch == '_')))
                    return false;
            }

            return true;
        }

        /// <summary>Splits a name token at its first chain dot (class doc, rule 3).</summary>
        private bool TrySplitName(string text, bool parenFollows, out int receiverLength,
            out List<(int Offset, string Name)>? links)
        {
            receiverLength = 0;
            links = null;
            if (IsDefinedName(text))
                return false;
            if (parenFollows && ExcelFunctions.IsNative(PipeSlots.StripPrefix(text)))
                return false;

            // Dots inside a qualifier or brackets aren't candidates; nor are those of a name prefix.
            var q = Math.Max(text.LastIndexOf('!'), text.LastIndexOf(']')) + 1;
            var skipped = true;
            while (skipped)
            {
                skipped = false;
                foreach (var p in NamePrefixes)
                    if (string.Compare(text, q, p, 0, p.Length, StringComparison.OrdinalIgnoreCase) == 0)
                    {
                        q += p.Length;
                        skipped = true;
                    }
            }

            var dots = new List<int>();
            for (var p = q; p < text.Length; p++)
                if (text[p] == '.' && p > 0 && text[p - 1] != '!')
                    dots.Add(p);

            // A defined name that is a prefix wins (longest first), then the first dot that works.
            var order = dots.Where(d => IsDefinedName(text.Substring(0, d))).Reverse().Concat(dots);
            foreach (var p in order)
            {
                var found = Decompose(text.Substring(p + 1), parenFollows);
                if (found is null)
                    continue;
                receiverLength = p;
                links = found;
                return true;
            }

            return false;
        }
    }

    // --------------------------------------------------------------- tree

    private abstract class Node
    {
        public abstract int Start { get; }
        public abstract int End { get; }
        public abstract IEnumerable<Node> Children();
    }

    private sealed class Leaf : Node
    {
        public Leaf(Tok t) => T = t;
        public Tok T { get; }
        public override int Start => T.Start;
        public override int End => T.End;
        public override IEnumerable<Node> Children() => Array.Empty<Node>();
    }

    private sealed class Empty : Node
    {
        private readonly int _pos;
        public Empty(int pos) => _pos = pos;
        public override int Start => _pos;
        public override int End => _pos;
        public override IEnumerable<Node> Children() => Array.Empty<Node>();
    }

    private sealed class Call : Node
    {
        public Call(Tok name, List<Node> args, Tok close)
        {
            NameTok = name;
            Args = args;
            Close = close;
        }

        public Tok NameTok { get; }
        public string Name => NameTok.Text;
        public List<Node> Args { get; }
        public Tok Close { get; }
        public override int Start => NameTok.Start;
        public override int End => Close.End;
        public override IEnumerable<Node> Children() => Args;
    }

    private sealed class Paren : Node
    {
        public Paren(Tok open, List<Node> items, Tok close)
        {
            Open = open;
            Items = items;
            Close = close;
        }

        public Tok Open { get; }
        public List<Node> Items { get; }
        public Tok Close { get; }
        public override int Start => Open.Start;
        public override int End => Close.End;
        public override IEnumerable<Node> Children() => Items;
    }

    private sealed class Binary : Node
    {
        public Binary(Node left, Tok? op, Node right)
        {
            Left = left;
            Op = op;
            Right = right;
        }

        public Node Left { get; }
        public Tok? Op { get; }
        public Node Right { get; }
        public override int Start => Left.Start;
        public override int End => Right.End;
        public override IEnumerable<Node> Children() => new[] { Left, Right };
    }

    private sealed class Unary : Node
    {
        public Unary(Tok op, Node operand)
        {
            Op = op;
            Operand = operand;
        }

        public Tok Op { get; }
        public Node Operand { get; }
        public override int Start => Op.Start;
        public override int End => Operand.End;
        public override IEnumerable<Node> Children() => new[] { Operand };
    }

    private sealed class Postfix : Node
    {
        public Postfix(Node operand, Tok op)
        {
            Operand = operand;
            Op = op;
        }

        public Node Operand { get; }
        public Tok Op { get; }
        public override int Start => Operand.Start;
        public override int End => Op.End;
        public override IEnumerable<Node> Children() => new[] { Operand };
    }

    private sealed class Link : Node
    {
        public Link(Tok tok, Tok? open, List<Node> args, Tok? close)
        {
            Tok = tok;
            Open = open;
            Args = args;
            Close = close;
        }

        public Tok Tok { get; }
        public string Name => Tok.Text.Substring(1);
        public Tok? Open { get; }
        public List<Node> Args { get; }
        public Tok? Close { get; }
        public override int Start => Tok.Start;
        public override int End => Close?.End ?? Tok.End;
        public override IEnumerable<Node> Children() => Args;
    }

    private sealed class Chain : Node
    {
        public Chain(Node receiver, List<Link> links)
        {
            Receiver = receiver;
            Links = links;
        }

        public Node Receiver { get; }
        public List<Link> Links { get; }
        public override int Start => Receiver.Start;
        public override int End => Links[Links.Count - 1].End;
        public override IEnumerable<Node> Children() => new[] { Receiver }.Concat(Links);
    }

    /// <summary>A read text: its tokens, tree, and the emitters.</summary>
    private sealed class Doc
    {
        private Doc(string text, Node root, bool hasChain)
        {
            Text = text;
            Root = root;
            HasChain = hasChain;
        }

        public string Text { get; }
        public Node Root { get; }
        public bool HasChain { get; }

        public static Doc? TryRead(string text, ChainOptions o)
        {
            try
            {
                var tokens = new Lexer(o).Lex(text);
                var root = new Parser(tokens).ParseFormula();
                return new Doc(text, root, tokens.Any(t => t.Kind == K.Link));
            }
            catch (FormatException)
            {
                return null;
            }
        }

        public List<Chain> Chains() => Walk(Root).OfType<Chain>().ToList();

        public string Raw(Node n) => Text.Substring(n.Start, n.End - n.Start);

        /// <summary>
        ///     The text from <paramref name="from" /> to <paramref name="to" /> with each child of
        ///     <paramref name="n" /> written by <see cref="Emit(Node, bool)" />. With
        ///     <paramref name="wholeText" />, the range is the whole text (the root plus the <c>=</c> and
        ///     whitespace around it).
        /// </summary>
        public string Emit(Node n, bool expand, int from, int to, bool wholeText)
        {
            if (wholeText)
                return Text.Substring(0, n.Start) + Emit(n, expand) + Text.Substring(n.End);
            return Text.Substring(from, n.Start - from) + Emit(n, expand) + Text.Substring(n.End, to - n.End);
        }

        /// <summary>The node's text with every chain inside it nested (when <paramref name="expand" />).</summary>
        private string Emit(Node n, bool expand)
        {
            if (n is Chain chain && expand)
            {
                var acc = Emit(chain.Receiver, true);
                foreach (var link in chain.Links)
                    acc = Apply(link, acc, true);
                return acc;
            }

            return Splice(n.Start, n.End, n.Children(), expand);
        }

        private string Splice(int from, int to, IEnumerable<Node> children, bool expand)
        {
            var sb = new StringBuilder();
            var pos = from;
            foreach (var c in children.OrderBy(x => x.Start))
            {
                if (c.Start < pos || c.End > to)
                    continue;
                sb.Append(Text, pos, c.Start - pos);
                sb.Append(Emit(c, expand));
                pos = c.End;
            }

            sb.Append(Text, pos, to - pos);
            return sb.ToString();
        }

        /// <summary><c>F(receiver, args)</c> for one link, the receiver at the function's pipe slot.</summary>
        public string Apply(Link link, string receiver, bool expand)
        {
            var parts = new List<string>();
            if (link.Open is not null && link.Close is not null &&
                !(link.Args.Count == 1 && link.Args[0] is Empty &&
                  Text.Substring(link.Open.End, link.Close.Start - link.Open.End).Trim().Length == 0))
            {
                // Each argument with the whitespace around it, as written.
                var bounds = new List<int> { link.Open.End };
                for (var i = 1; i < link.Args.Count; i++)
                    bounds.Add(CommaBefore(link.Args[i], bounds[bounds.Count - 1]) + 1);
                for (var i = 0; i < link.Args.Count; i++)
                {
                    var lo = bounds[i];
                    var hi = i + 1 < link.Args.Count ? bounds[i + 1] - 1 : link.Close.Start;
                    parts.Add(expand ? Splice(lo, hi, new[] { link.Args[i] }, true) : Text.Substring(lo, hi - lo));
                }
            }

            var slot = PipeSlots.Slot(link.Name) ?? 1;
            while (parts.Count < slot - 1)
                parts.Add("");
            parts.Insert(slot - 1, receiver);
            return link.Name + "(" + string.Join(",", parts) + ")";
        }

        /// <summary>The index of the comma that ends the argument before <paramref name="arg" />.</summary>
        private int CommaBefore(Node arg, int notBefore)
        {
            // An argument's leading whitespace sits between that comma and its Start.
            var i = arg.Start - 1;
            while (i >= notBefore && Text[i] != ',')
                i--;
            return i;
        }
    }

    // ------------------------------------------------------------- parser

    /// <summary>
    ///     <see cref="FormulaParser" />'s grammar with one extra level: links bind to a range-level
    ///     receiver (<c>A1:A5#</c>), tighter than intersection and every other operator.
    /// </summary>
    private sealed class Parser
    {
        private readonly List<Tok> _t;
        private int _pos;

        public Parser(List<Tok> tokens) => _t = tokens;

        private Tok Peek => _t[_pos];
        private Tok Advance() => _t[_pos++];
        private bool IsOp(string s) => Peek.Kind == K.Op && Peek.Text == s;

        public Node ParseFormula()
        {
            if (IsOp("=")) Advance();
            var root = Expr();
            if (Peek.Kind != K.Eof)
                throw new FormatException($"Unexpected '{Peek.Text}' at {Peek.Start}.");
            return root;
        }

        private Node Expr() => Comparison();

        private Node Left(Func<Node> next, Func<bool> isOp)
        {
            var left = next();
            while (isOp())
            {
                var op = Advance();
                left = new Binary(left, op, next());
            }

            return left;
        }

        private Node Comparison() =>
            Left(Concat, () => Peek.Kind == K.Op && Peek.Text is "=" or "<>" or "<" or "<=" or ">" or ">=");

        private Node Concat() => Left(Additive, () => IsOp("&"));
        private Node Additive() => Left(Multiplicative, () => IsOp("+") || IsOp("-"));
        private Node Multiplicative() => Left(Exponent, () => IsOp("*") || IsOp("/"));

        private Node Exponent() => Left(Percent, () => IsOp("^"));

        private Node Percent()
        {
            var operand = Sign();
            while (IsOp("%"))
                operand = new Postfix(operand, Advance());
            return operand;
        }

        /// <summary>Excel takes a sign before % and ^ (#620).</summary>
        private Node Sign()
        {
            if (IsOp("+") || IsOp("-"))
            {
                var op = Advance();
                return new Unary(op, Sign());
            }

            return At();
        }

        private Node At()
        {
            if (IsOp("@"))
            {
                var op = Advance();
                return new Unary(op, At());
            }

            return Intersection();
        }

        private Node Intersection()
        {
            var left = ChainExpr();
            while (Peek.Kind is K.Number or K.String or K.Error or K.Name or K.Array or K.LParen)
                left = new Binary(left, null, ChainExpr());
            return left;
        }

        private Node ChainExpr()
        {
            var receiver = Spill();
            while (Peek.IsRange)
            {
                var op = Advance();
                receiver = new Binary(receiver, op, RangeEnd());
            }

            if (Peek.Kind != K.Link)
                return receiver;

            var links = new List<Link>();
            while (Peek.Kind == K.Link)
            {
                var tok = Advance();
                if (Peek.Kind == K.LParen && Peek.Lead.Length == 0)
                {
                    var (open, args, close) = ArgList();
                    links.Add(new Link(tok, open, args, close));
                }
                else
                {
                    links.Add(new Link(tok, null, new List<Node>(), null));
                }
            }

            return new Chain(receiver, links);
        }

        private Node RangeEnd()
        {
            // B1:@INDEX(…): the @ takes only what follows it.
            if (!IsOp("@"))
                return Spill();
            var at = Advance();
            return new Unary(at, RangeEnd());
        }

        private Node Spill()
        {
            var operand = Primary();
            while (IsOp("#"))
                operand = new Postfix(operand, Advance());
            return operand;
        }

        private Node Primary()
        {
            var t = Peek;
            switch (t.Kind)
            {
                case K.Number:
                case K.String:
                case K.Error:
                case K.Array:
                    Advance();
                    return new Leaf(t);
                case K.Name:
                    Advance();
                    if (Peek.Kind == K.LParen)
                    {
                        var (_, args, close) = ArgList();
                        return new Call(t, args, close);
                    }

                    return new Leaf(t);
                case K.LParen:
                {
                    var (open, items, close) = ArgList();
                    return new Paren(open, items, close);
                }
                default:
                    throw new FormatException($"Unexpected '{t.Text}' at {t.Start}.");
            }
        }

        private (Tok Open, List<Node> Args, Tok Close) ArgList()
        {
            var open = Advance();
            var items = new List<Node>();
            if (Peek.Kind == K.RParen)
                return (open, items, Advance());

            while (true)
            {
                items.Add(Peek.Kind is K.Comma or K.RParen ? new Empty(Peek.Start) : Expr());
                if (Peek.Kind == K.Comma)
                {
                    Advance();
                    continue;
                }

                if (Peek.Kind == K.RParen)
                    return (open, items, Advance());

                throw new FormatException($"Expected ',' or ')' at {Peek.Start}.");
            }
        }
    }
}
