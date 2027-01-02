using LambdaBoss.FormulaBar.Text;

namespace LambdaBoss.FormulaBar.Assist;

/// <summary>One argument's text span in a call: <see cref="End"/> is exclusive (the comma or bracket after it).</summary>
internal readonly record struct ArgumentSpan(int Start, int End);

/// <summary>
///     A function call found by <see cref="FormulaScan"/>: its name, its brackets and its argument
///     spans. An unfinished formula's calls are closed virtually at the end of the text
///     (<see cref="IsClosed"/> false, the last argument running to the end).
/// </summary>
internal sealed class ScannedCall
{
    public ScannedCall(string name, int nameStart, int openParen, int depth, ScannedCall? parent)
    {
        Name = name;
        NameStart = nameStart;
        OpenParen = openParen;
        Depth = depth;
        Parent = parent;
    }

    /// <summary>The name as typed (<c>_xlfn.</c> and similar prefixes kept).</summary>
    public string Name { get; }

    /// <summary>The name without Excel's storage prefixes, as <see cref="FunctionSignatures"/> keys it.</summary>
    public string BareName => PipeSlots.StripPrefix(Name);

    public int NameStart { get; }

    public int OpenParen { get; }

    /// <summary>The closing bracket's offset, or -1 while the call is still open at the end of the text.</summary>
    public int CloseParen { get; internal set; } = -1;

    /// <summary>Brackets (calls and groups) around the call's name.</summary>
    public int Depth { get; }

    /// <summary>The nearest enclosing call, or null at the top.</summary>
    public ScannedCall? Parent { get; }

    public List<ArgumentSpan> Arguments { get; } = new();

    public bool IsClosed => CloseParen >= 0;

    /// <summary>After the closing bracket, or the end of the text for an open call.</summary>
    public int EndOffset(int textLength) => IsClosed ? CloseParen + 1 : textLength;

    /// <summary>The caret is inside the brackets (after the opening one, up to and on the closing one).</summary>
    public bool Contains(int caret) => caret > OpenParen && (!IsClosed || caret <= CloseParen);

    /// <summary>The arguments given: <c>F()</c> has none, <c>F(a,,c)</c> three (an empty one counts, as in Excel).</summary>
    public int ArgumentCount(string text) =>
        Arguments.Count == 1 && IsBlank(text, Arguments[0]) ? 0 : Arguments.Count;

    /// <summary>The index of the argument the caret is in (the last one when the caret is past them all).</summary>
    public int ArgumentIndexAt(int caret)
    {
        for (var i = 0; i < Arguments.Count; i++)
            if (caret >= Arguments[i].Start && caret <= Arguments[i].End)
                return i;
        return Math.Max(0, Arguments.Count - 1);
    }

    /// <summary>The argument's text without the spaces around it.</summary>
    public string ArgumentText(string text, int index)
    {
        var a = Arguments[index];
        return text.Substring(a.Start, a.End - a.Start).Trim();
    }

    internal static bool IsBlank(string text, ArgumentSpan a)
    {
        for (var i = a.Start; i < a.End; i++)
            if (!char.IsWhiteSpace(text[i]))
                return false;
        return true;
    }

    public override string ToString() => $"{Name}@{NameStart}";
}

/// <summary>
///     A forgiving scan of a formula, finished or not (spec 0023, #3, #12, #24): the calls with their
///     argument spans, the brackets still open, and the literals (strings, quoted sheet names,
///     structured references, array constants) nothing should complete inside. Unlike
///     <see cref="FormulaParser"/> it never throws: an unterminated string runs to the end, and
///     open brackets close virtually at the end of the text.
/// </summary>
internal sealed class FormulaScan
{
    private readonly List<(int Start, int End, bool Open)> _literals = new();
    private readonly List<(int Start, int Length)> _words = new();
    private Dictionary<string, int>? _wordCounts;
    private int _openDepth = 1;

    private FormulaScan(string text) => Text = text;

    public string Text { get; }

    /// <summary>Every call, in order of its name's position.</summary>
    public List<ScannedCall> Calls { get; } = new();

    /// <summary>Bracket groups that aren't calls and are still open: their <c>(</c> offset and depth.</summary>
    public List<(int Open, int Depth)> OpenGroups { get; } = new();

    /// <summary>True when <paramref name="offset"/> is inside a string, quoted name, structured reference or array constant.</summary>
    public bool IsInLiteral(int offset)
    {
        foreach (var (start, end, open) in _literals)
            if (offset > start && (offset < end || (open && offset == end)))
                return true;
        return false;
    }

    /// <summary>The literal <see cref="IsInLiteral" /> finds at <paramref name="offset" />: where it starts and whether it's closed.</summary>
    public (int Start, bool Open)? LiteralAt(int offset)
    {
        foreach (var (start, end, open) in _literals)
            if (offset > start && (offset < end || (open && offset == end)))
                return (start, open);
        return null;
    }

    /// <summary>How often each name, function or cell reference is written (any case), outside literals.</summary>
    public IReadOnlyDictionary<string, int> WordCounts
    {
        get
        {
            if (_wordCounts is not null)
                return _wordCounts;
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var (start, length) in _words)
            {
                var word = Text.Substring(start, length);
                counts[word] = counts.TryGetValue(word, out var n) ? n + 1 : 1;
            }

            return _wordCounts = counts;
        }
    }

    /// <summary>Every bracket that was opened is closed.</summary>
    public bool IsBalanced => OpenLiteral is null && OpenGroups.Count == 0 && Calls.All(c => c.IsClosed);

    /// <summary>What closes the literal still open at the end, enough for a tokenizer to read the text; empty when none is.</summary>
    public string LiteralCloser => OpenLiteral switch
    {
        '"' => "\"",
        '\'' => "'!A1",
        '[' => new string(']', _openDepth),
        '{' => "}",
        _ => ""
    };

    /// <summary>The character that opened a literal still open at the end (<c>"</c>, <c>'</c>, <c>[</c>, <c>{</c>), or null.</summary>
    public char? OpenLiteral { get; private set; }

    /// <summary>
    ///     What closes an unfinished formula, as Excel offers on Enter: the open string, array constant
    ///     or structured reference, then a <c>)</c> per open bracket. Empty for a finished formula or a
    ///     constant (text not starting with <c>=</c>). An open quoted sheet name can't be closed sensibly:
    ///     nothing then.
    /// </summary>
    public static string Closers(string text)
    {
        if (text is null || !text.TrimStart().StartsWith("=", StringComparison.Ordinal))
            return "";
        var scan = Scan(text);
        string literal;
        switch (scan.OpenLiteral)
        {
            case null:
                literal = "";
                break;
            case '"':
                literal = "\"";
                break;
            case '{':
                literal = "}";
                break;
            case '[':
                literal = new string(']', scan._openDepth);
                break;
            default:
                return "";
        }

        var open = scan.Calls.Count(c => !c.IsClosed) + scan.OpenGroups.Count;
        return literal + new string(')', open);
    }

    private Dictionary<int, ScannedCall>? _byNameStart;
    private AssistCatalog? _signatureCatalog;
    private Dictionary<ScannedCall, CallSignature?>? _signatures;

    /// <summary>The call whose name starts at <paramref name="nameStart"/>, or null.</summary>
    public ScannedCall? CallAt(int nameStart)
    {
        _byNameStart ??= Calls.ToDictionary(c => c.NameStart);
        return _byNameStart.TryGetValue(nameStart, out var call) ? call : null;
    }

    /// <summary>The call's signature with the names in scope at it, resolved once per scan and catalogue.</summary>
    public CallSignature? SignatureOf(ScannedCall call, AssistCatalog catalog)
    {
        if (!ReferenceEquals(catalog, _signatureCatalog) || _signatures is null)
        {
            _signatureCatalog = catalog;
            _signatures = new Dictionary<ScannedCall, CallSignature?>();
        }

        if (!_signatures.TryGetValue(call, out var sig))
        {
            sig = catalog.Resolve(call.Name, ScopeNames.ForCall(this, call));
            _signatures[call] = sig;
        }

        return sig;
    }

    /// <summary>The innermost call whose brackets contain <paramref name="offset"/>, or null.</summary>
    public ScannedCall? InnermostAt(int offset) =>
        Calls.Where(c => c.Contains(offset)).OrderByDescending(c => c.Depth).FirstOrDefault();

    /// <summary>Characters a name runs over: letters, digits, <c>_ . \ ?</c>.</summary>
    public static bool IsNameChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '.' or '\\' or '?';

    /// <summary>The dot of a trimmed range, <c>A1:.B9</c>: the operator's, not the start of a name or a chain.</summary>
    public static bool IsAfterColon(string text, int i) => text[i] == '.' && i > 0 && text[i - 1] == ':';

    /// <summary>A plain identifier (a LET name or LAMBDA parameter).</summary>
    public static bool IsIdentifier(string s)
    {
        if (string.IsNullOrEmpty(s) || !(char.IsLetter(s[0]) || s[0] == '_' || s[0] == '\\'))
            return false;
        foreach (var c in s)
            if (!IsNameChar(c))
                return false;
        return true;
    }

    public static FormulaScan Scan(string text)
    {
        if (text is null)
            throw new ArgumentNullException(nameof(text));

        var scan = new FormulaScan(text);
        var n = text.Length;
        // Open brackets: a call, or null for a group.
        var stack = new List<(ScannedCall? Call, int Open)>();
        var i = 0;
        while (i < n)
        {
            var c = text[i];
            switch (c)
            {
                case '"':
                case '\'':
                    i = scan.SkipQuoted(i, c);
                    continue;
                case '[':
                    i = scan.SkipNested(i, '[', ']');
                    continue;
                case '{':
                    i = scan.SkipNested(i, '{', '}');
                    continue;
                case '(':
                    stack.Add((null, i));
                    i++;
                    continue;
                case ',':
                    if (stack.Count > 0 && stack[stack.Count - 1].Call is { } inCall)
                    {
                        var last = inCall.Arguments[inCall.Arguments.Count - 1];
                        inCall.Arguments[inCall.Arguments.Count - 1] = new ArgumentSpan(last.Start, i);
                        inCall.Arguments.Add(new ArgumentSpan(i + 1, i + 1));
                    }

                    i++;
                    continue;
                case ')':
                    if (stack.Count > 0)
                    {
                        var top = stack[stack.Count - 1];
                        stack.RemoveAt(stack.Count - 1);
                        if (top.Call is { } closed)
                        {
                            var last = closed.Arguments[closed.Arguments.Count - 1];
                            closed.Arguments[closed.Arguments.Count - 1] = new ArgumentSpan(last.Start, i);
                            closed.CloseParen = i;
                        }
                    }

                    i++;
                    continue;
            }

            if (IsNameChar(c) && !IsAfterColon(text, i))
            {
                var j = i;
                while (j < n && IsNameChar(text[j]))
                    j++;
                scan._words.Add((i, j - i));
                var name = text.Substring(i, j - i);
                if (j < n && text[j] == '(' && IsCallName(name))
                {
                    ScannedCall? parent = null;
                    for (var k = stack.Count - 1; k >= 0 && parent is null; k--)
                        parent = stack[k].Call;
                    var call = new ScannedCall(name, i, j, stack.Count, parent);
                    call.Arguments.Add(new ArgumentSpan(j + 1, j + 1));
                    scan.Calls.Add(call);
                    stack.Add((call, j));
                    i = j + 1;
                }
                else
                {
                    i = j;
                }

                continue;
            }

            i++;
        }

        for (var k = 0; k < stack.Count; k++)
        {
            if (stack[k].Call is { } open)
            {
                var last = open.Arguments[open.Arguments.Count - 1];
                open.Arguments[open.Arguments.Count - 1] = new ArgumentSpan(last.Start, n);
            }
            else
            {
                scan.OpenGroups.Add((stack[k].Open, k));
            }
        }

        return scan;
    }

    /// <summary>A name that can be called: it starts with a letter, <c>_</c>, <c>\</c> or a chaining dot.</summary>
    private static bool IsCallName(string name)
    {
        var first = name[0] == '.' && name.Length > 1 ? name[1] : name[0];
        return char.IsLetter(first) || first is '_' or '\\';
    }

    private int SkipQuoted(int start, char quote)
    {
        var n = Text.Length;
        var j = start + 1;
        while (j < n)
        {
            if (Text[j] == quote)
            {
                if (j + 1 < n && Text[j + 1] == quote)
                {
                    j += 2;
                    continue;
                }

                _literals.Add((start, j + 1, false));
                return j + 1;
            }

            j++;
        }

        _literals.Add((start, n, true));
        OpenLiteral = quote;
        return n;
    }

    private int SkipNested(int start, char open, char close)
    {
        var n = Text.Length;
        var depth = 0;
        var j = start;
        while (j < n)
        {
            var c = Text[j];
            if (c == '"' && open == '{')
            {
                // A string inside an array constant: its brackets don't count.
                j++;
                while (j < n && !(Text[j] == '"' && (j + 1 >= n || Text[j + 1] != '"')))
                    j += Text[j] == '"' ? 2 : 1;
                j++;
                continue;
            }

            if (c == '\'' && open == '[')
            {
                j += 2; // in a column name ' escapes the next character
                continue;
            }

            if (c == open)
                depth++;
            else if (c == close && --depth == 0)
            {
                _literals.Add((start, j + 1, false));
                return j + 1;
            }

            j++;
        }

        _literals.Add((start, n, true));
        OpenLiteral = open;
        _openDepth = Math.Max(1, depth);
        return n;
    }
}
