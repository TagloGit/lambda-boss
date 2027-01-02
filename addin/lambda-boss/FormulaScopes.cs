namespace LambdaBoss;

/// <summary>What kind of binder introduced a <see cref="ScopeBinding" />.</summary>
internal enum BindingKind
{
    /// <summary>A name in <c>LET(name, value, …)</c>.</summary>
    LetName,

    /// <summary>A parameter in <c>LAMBDA(p, …, body)</c>.</summary>
    LambdaParameter,

    /// <summary>An optional parameter, written <c>[p]</c> in the list and used as <c>p</c>.</summary>
    OptionalLambdaParameter,
}

/// <summary>
///     One LET name or LAMBDA parameter in a formula: where its name is written, and the region
///     of the formula it is in scope for.
/// </summary>
internal sealed class ScopeBinding
{
    internal ScopeBinding(string name, BindingKind kind, int nameStart, FunctionCallNode binder,
        int scopeStart, int scopeEnd, int depth, string? context)
    {
        Name = name;
        Kind = kind;
        NameStart = nameStart;
        Binder = binder;
        ScopeStart = scopeStart;
        ScopeEnd = scopeEnd;
        Depth = depth;
        Context = context;
    }

    /// <summary>The name as written, without <c>[ ]</c> or an <c>_xlpm.</c> prefix.</summary>
    public string Name { get; }

    public BindingKind Kind { get; }

    /// <summary>Index of the name's first character in the formula (inside the brackets of <c>[p]</c>).</summary>
    public int NameStart { get; }

    /// <summary>Index one past the name's last character.</summary>
    public int NameEnd => NameStart + Name.Length;

    /// <summary>The <c>LET</c> or <c>LAMBDA</c> call that binds it.</summary>
    public FunctionCallNode Binder { get; }

    /// <summary>
    ///     Start of the region the name is visible in: after its own value for a LET name, the
    ///     body for a LAMBDA parameter. The region runs to the binder's closing parenthesis.
    /// </summary>
    public int ScopeStart { get; }

    /// <summary>End (exclusive) of the region the name is visible in.</summary>
    public int ScopeEnd { get; }

    /// <summary>How many LET/LAMBDA calls enclose the binder (0 for an outermost one).</summary>
    public int Depth { get; }

    /// <summary>
    ///     The nearest thing the binder sits in: <c>in f</c> for the value of LET name <c>f</c>,
    ///     <c>in MAP</c> for an argument of a call. Null at the top of the formula.
    /// </summary>
    public string? Context { get; }

    /// <summary>The bindings visible where this one is written, innermost first (its outer scope).</summary>
    public IReadOnlyList<ScopeBinding> Outer { get; internal set; } = Array.Empty<ScopeBinding>();

    /// <summary>The other names the same <c>LET</c> or <c>LAMBDA</c> binds.</summary>
    public IReadOnlyList<ScopeBinding> Siblings { get; internal set; } = Array.Empty<ScopeBinding>();

    /// <summary>A short description for a pick list: kind, then where.</summary>
    public string Where
    {
        get
        {
            var kind = Kind switch
            {
                BindingKind.LetName => "LET name",
                BindingKind.LambdaParameter => "LAMBDA parameter",
                _ => "optional LAMBDA parameter",
            };
            return Context == null ? kind : $"{kind} {Context}";
        }
    }

    /// <summary>True when <paramref name="position" /> lies in the region the name is visible in.</summary>
    public bool InScope(int position) => position >= ScopeStart && position < ScopeEnd;

    public override string ToString() => $"{Name} ({Where}) @{NameStart}";
}

/// <summary>
///     One name read by a formula: a LET name or LAMBDA parameter (<see cref="Binding" /> set)
///     or a free name (<see cref="Binding" /> null), which Excel reads as a defined name.
///     Cell references, structured references, built-in function calls and <c>TRUE</c>/<c>FALSE</c>
///     are not names and never appear.
/// </summary>
internal sealed class NameUse
{
    internal NameUse(FormulaToken token, string name, int nameStart, bool isCall, string? qualifier,
        ScopeBinding? binding, IReadOnlyList<ScopeBinding> visible)
    {
        Token = token;
        Name = name;
        NameStart = nameStart;
        IsCall = isCall;
        Qualifier = qualifier;
        Binding = binding;
        Visible = visible;
    }

    /// <summary>The whole token, e.g. <c>Sheet1!mp</c>.</summary>
    public FormulaToken Token { get; }

    /// <summary>The name part, without a qualifier or <c>_xlpm.</c> prefix.</summary>
    public string Name { get; }

    /// <summary>Index of the name part's first character in the formula.</summary>
    public int NameStart { get; }

    /// <summary>Index one past the name part.</summary>
    public int NameEnd => NameStart + Name.Length;

    /// <summary>True for a call, <c>f(1)</c>.</summary>
    public bool IsCall { get; }

    /// <summary>The sheet or book qualifier before <c>!</c> (<c>Sheet1</c>, <c>'My Sheet'</c>), or null.</summary>
    public string? Qualifier { get; }

    /// <summary>The LET name or LAMBDA parameter it reads, or null for a free (defined) name.</summary>
    public ScopeBinding? Binding { get; }

    /// <summary>True when it reads a defined name rather than a binding.</summary>
    public bool IsFree => Binding == null;

    /// <summary>Every binding in scope here, innermost first.</summary>
    public IReadOnlyList<ScopeBinding> Visible { get; }

    public override string ToString() => $"{Token.Text}@{Token.Start} -> {(Binding?.ToString() ?? "free")}";
}

/// <summary>
///     Scope analysis of one formula over the <see cref="FormulaParser" /> tree (spec 0022, job 3):
///     every LET name and LAMBDA parameter with the region it is in scope for, and every name
///     use resolved to the binding it reads, or to "free" (a defined name).
///     Rules, all case-insensitive:
///     <list type="bullet">
///         <item>In <c>LET(n1, v1, n2, v2, …, body)</c> each name is visible in later values and the body, not its own value.</item>
///         <item>In <c>LAMBDA(p1, …, body)</c> the parameters are visible in the body; <c>[p]</c> is used as <c>p</c>.</item>
///         <item>An inner binding shadows an outer one.</item>
///         <item>A call <c>f(1)</c> resolves like any name. A native function name in call position is the built-in
///             unless its spelling matches a binding in scope exactly (Excel writes built-ins in capitals,
///             so <c>LET(max, 5, MAX(max, 1))</c> calls the built-in), as <see cref="LetToLambdaBuilder.ApplyRenames" /> does.</item>
///         <item>Sheet- or book-qualified names and structured references are never bound; cell references are
///             names only when a binding of that spelling is in scope (Excel lets <c>LET(x1, 5, x1)</c> shadow the cell).</item>
///         <item><c>LET</c>/<c>LAMBDA</c> are recognised with or without <c>_xlfn.</c>; <c>_xlpm.</c> on a name is ignored.</item>
///     </list>
/// </summary>
internal sealed class FormulaScopes
{
    private const string XlpmPrefix = "_xlpm.";
    private const string XlfnPrefix = "_xlfn.";

    private readonly List<ScopeBinding> _bindings = new();
    private readonly List<NameUse> _uses = new();
    private readonly HashSet<int> _qualifiedRangeEnds = new();
    private readonly List<string> _bareColumns = new();
    private readonly List<string> _bareFunctions = new();

    private FormulaScopes(string formula, FormulaAst ast)
    {
        Formula = formula;
        Ast = ast;
    }

    public string Formula { get; }

    public FormulaAst Ast { get; }

    /// <summary>Every LET name and LAMBDA parameter, in source order.</summary>
    public IReadOnlyList<ScopeBinding> Bindings => _bindings;

    /// <summary>Every name use, bound and free, in source order.</summary>
    public IReadOnlyList<NameUse> Uses => _uses;

    /// <summary>The uses that read a defined name.</summary>
    public IEnumerable<NameUse> FreeUses => _uses.Where(u => u.IsFree);

    /// <summary>The columns read as <c>B</c> in <c>B:B</c>, on the formula's own sheet: a binding <c>b</c> around them would win.</summary>
    public IReadOnlyList<string> BareColumns => _bareColumns;

    /// <summary>The built-ins passed by name to a helper (<c>BYROW(r, SUM)</c>).</summary>
    public IReadOnlyList<string> BareFunctions => _bareFunctions;

    /// <summary>
    ///     Where a name is written as the right end of a qualified range (<c>foo</c> in
    ///     <c>Sheet1!A1:foo</c>): a column- or cell-like spelling there would read as the sheet's.
    /// </summary>
    public bool IsQualifiedRangeEnd(int position) => _qualifiedRangeEnds.Contains(position);

    /// <summary>The uses that read <paramref name="binding" />.</summary>
    public IEnumerable<NameUse> UsesOf(ScopeBinding binding) => _uses.Where(u => u.Binding == binding);

    /// <summary>The binding whose name is written at <paramref name="nameStart" />, or null.</summary>
    public ScopeBinding? BindingAt(int nameStart) => _bindings.FirstOrDefault(b => b.NameStart == nameStart);

    /// <summary>
    ///     The binding named <paramref name="name" /> that <paramref name="position" /> refers to:
    ///     the one written there, or the one a use there reads, or the innermost one in scope there.
    ///     Null when there is none.
    /// </summary>
    public ScopeBinding? Find(string name, int position)
    {
        var written = _bindings.FirstOrDefault(b =>
            NameEquals(b.Name, name) && position >= b.NameStart && position <= b.NameEnd);
        if (written != null) return written;

        var use = _uses.FirstOrDefault(u =>
            u.Binding != null && NameEquals(u.Name, name) && position >= u.NameStart && position <= u.NameEnd);
        if (use != null) return use.Binding;

        return _bindings
            .Where(b => NameEquals(b.Name, name) && b.InScope(position))
            .OrderByDescending(b => b.ScopeStart)
            .FirstOrDefault();
    }

    /// <summary>Analyses <paramref name="formula" /> (with or without a leading <c>=</c>).</summary>
    /// <exception cref="FormatException">The formula can't be parsed.</exception>
    public static FormulaScopes Analyze(string formula)
    {
        if (formula is null) throw new ArgumentNullException(nameof(formula));
        var scopes = new FormulaScopes(formula, FormulaParser.Parse(formula));
        scopes.Visit(scopes.Ast.Root, null, null, 0, inRange: false);
        foreach (var group in scopes._bindings.GroupBy(b => b.Binder))
            foreach (var b in group)
                b.Siblings = group.Where(o => o != b).ToList();
        return scopes;
    }

    /// <summary>As <see cref="Analyze" />, but null when the formula can't be parsed.</summary>
    public static FormulaScopes? TryAnalyze(string formula)
    {
        try
        {
            return Analyze(formula);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    internal static bool NameEquals(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ walk

    private sealed class Env
    {
        public Env(ScopeBinding binding, Env? parent)
        {
            Binding = binding;
            Parent = parent;
        }

        public ScopeBinding Binding { get; }
        public Env? Parent { get; }
    }

    private static List<ScopeBinding> ToList(Env? env)
    {
        var list = new List<ScopeBinding>();
        for (var e = env; e != null; e = e.Parent) list.Add(e.Binding);
        return list;
    }

    private void Visit(FormulaNode node, Env? env, string? context, int depth, bool inRange)
    {
        switch (node)
        {
            case LeafNode { TokenType: FormulaTokenType.Name } leaf:
                VisitName(leaf.Token, isCall: false, env, inRange);
                break;

            case FunctionCallNode call when Keyword(call.Name) == "LET":
                VisitLet(call, env, context, depth);
                break;

            case FunctionCallNode call when Keyword(call.Name) == "LAMBDA":
                VisitLambda(call, env, context, depth);
                break;

            case FunctionCallNode call:
                VisitName(call.NameToken, isCall: true, env, inRange: false);
                var callContext = $"in {call.Name}";
                for (var i = 0; i < call.Arguments.Count; i++)
                {
                    var arg = call.Arguments[i];
                    // A bare built-in in a helper's function slot (=BYROW(r, SUM)) is the function,
                    // not a defined name. Elsewhere a native spelling (map, rate) is still a name.
                    if (IsFunctionSlot(call.Name, i, call.Arguments.Count)
                        && arg is LeafNode { TokenType: FormulaTokenType.Name } bare
                        && ExcelFunctions.IsNative(bare.Text)
                        && Resolve(bare.Text, isCall: false, env, out _) == null)
                    {
                        _bareFunctions.Add(bare.Text);
                        continue;
                    }

                    Visit(arg, env, callContext, depth, inRange: false);
                }

                break;

            case BinaryNode { Operator: ":" } range:
                Visit(range.Left, env, context, depth, inRange: true);
                if (range.Left is LeafNode { TokenType: FormulaTokenType.Name } qualified && qualified.Text.Contains('!')
                    && range.Right is LeafNode { TokenType: FormulaTokenType.Name } end)
                    _qualifiedRangeEnds.Add(end.Token.Start);
                // The end of a qualified range (B in Data!A:B, B5 in Data!A1:B5) is on the sheet too,
                // even when a binding has that spelling (spec 0011). Any other name there is still read.
                if (!(range.Left is LeafNode { TokenType: FormulaTokenType.Name } left && left.Text.Contains('!')
                      && range.Right is LeafNode { TokenType: FormulaTokenType.Name } right
                      && (IsColumn(right.Text) || LetToLambdaBuilder.IsGridCell(right.Text))))
                    Visit(range.Right, env, context, depth, inRange: true);
                break;

            case BinaryNode binary:
                Visit(binary.Left, env, context, depth, inRange: false);
                Visit(binary.Right, env, context, depth, inRange: false);
                break;

            case UnaryNode unary:
                Visit(unary.Operand, env, context, depth, inRange: false);
                break;

            case PostfixNode postfix:
                Visit(postfix.Operand, env, context, depth, inRange: false);
                break;

            case ParenNode paren:
                foreach (var item in paren.Items) Visit(item, env, context, depth, inRange: false);
                break;
        }
    }

    private void VisitLet(FunctionCallNode call, Env? env, string? context, int depth)
    {
        var args = call.Arguments;
        var local = env;
        var i = 0;
        for (; i + 1 < args.Count; i += 2)
        {
            var value = args[i + 1];
            var binding = MakeBinding(args[i], BindingKind.LetName, call,
                scopeStart: value.End, depth, context);

            if (binding == null) Visit(args[i], local, context, depth + 1, inRange: false);

            // The name isn't visible in its own value.
            var valueContext = binding == null ? context : $"in {binding.Name}";
            Visit(value, local, valueContext, depth + 1, inRange: false);

            if (binding != null)
            {
                binding.Outer = ToList(local);
                local = new Env(binding, local);
            }
        }

        if (i < args.Count) Visit(args[i], local, context, depth + 1, inRange: false);
    }

    private void VisitLambda(FunctionCallNode call, Env? env, string? context, int depth)
    {
        var args = call.Arguments;
        if (args.Count == 0) return;

        var body = args[^1];
        var bodyStart = call.Commas.Count > 0 ? call.Commas[^1].End : call.OpenParen.End;
        var local = env;
        for (var i = 0; i < args.Count - 1; i++)
        {
            var binding = MakeBinding(args[i], BindingKind.LambdaParameter, call, bodyStart, depth, context);
            if (binding == null)
            {
                Visit(args[i], local, context, depth + 1, inRange: false);
                continue;
            }

            binding.Outer = ToList(local);
            local = new Env(binding, local);
        }

        Visit(body, local, context, depth + 1, inRange: false);
    }

    private ScopeBinding? MakeBinding(FormulaNode node, BindingKind kind, FunctionCallNode call, int scopeStart,
        int depth, string? context)
    {
        if (node is not LeafNode { TokenType: FormulaTokenType.Name } leaf) return null;

        var text = leaf.Text;
        var start = leaf.Start;
        if (kind == BindingKind.LambdaParameter && text.Length > 2 && text[0] == '[' && text[^1] == ']')
        {
            kind = BindingKind.OptionalLambdaParameter;
            text = text[1..^1];
            start++;
        }

        if (text.StartsWith(XlpmPrefix, StringComparison.OrdinalIgnoreCase))
        {
            text = text[XlpmPrefix.Length..];
            start += XlpmPrefix.Length;
        }

        if (text.Length == 0 || !IsPlainName(text)) return null;

        var binding = new ScopeBinding(text, kind, start, call, scopeStart, call.CloseParen.Start, depth, context);
        _bindings.Add(binding);
        return binding;
    }

    private void VisitName(FormulaToken token, bool isCall, Env? env, bool inRange)
    {
        var text = token.Text;
        var bang = LastBang(text);

        if (bang >= 0)
        {
            // Qualified: never bound. A defined name only when the part after ! is a plain name.
            var namePart = text[(bang + 1)..];
            if (namePart.Length == 0 || !IsPlainName(namePart) || LetToLambdaBuilder.IsGridCell(namePart)
                || IsBoolean(namePart) || (inRange && IsColumn(namePart)))
                return;
            if (isCall && ExcelFunctions.IsNative(namePart)) return;
            _uses.Add(new NameUse(token, namePart, token.Start + bang + 1, isCall, text[..bang], null,
                ToList(env)));
            return;
        }

        var name = text;
        var nameStart = token.Start;
        if (name.StartsWith(XlpmPrefix, StringComparison.OrdinalIgnoreCase))
        {
            name = name[XlpmPrefix.Length..];
            nameStart += XlpmPrefix.Length;
        }

        if (name.Length == 0 || !IsPlainName(name)) return;

        // _xlfn./_xlws. calls are built-ins Excel writes with a prefix.
        if (isCall && name.StartsWith("_xl", StringComparison.OrdinalIgnoreCase)) return;

        var binding = Resolve(name, isCall, env, out var builtIn);
        if (builtIn) return;

        if (binding == null)
        {
            if (IsBoolean(name) || LetToLambdaBuilder.IsGridCell(name)) return;
            // A bare column in A:A is a reference, not a name.
            if (inRange && IsColumn(name))
            {
                _bareColumns.Add(name);
                return;
            }
        }

        _uses.Add(new NameUse(token, name, nameStart, isCall, null, binding, ToList(env)));
    }

    private static ScopeBinding? Resolve(string name, bool isCall, Env? env, out bool builtIn)
    {
        builtIn = false;
        var native = isCall && ExcelFunctions.IsNative(name);
        for (var e = env; e != null; e = e.Parent)
        {
            if (!NameEquals(e.Binding.Name, name)) continue;
            // A built-in wins over a binding of the same spelling unless the case matches exactly.
            if (native && !string.Equals(e.Binding.Name, name, StringComparison.Ordinal)) break;
            return e.Binding;
        }

        builtIn = native;
        return null;
    }

    /// <summary>
    ///     True for the argument slot where a LAMBDA helper takes its function, which may be an
    ///     eta-reduced built-in: the last argument of BYROW, BYCOL, MAP, REDUCE, SCAN, MAKEARRAY;
    ///     GROUPBY's third; PIVOTBY's fourth.
    /// </summary>
    private static bool IsFunctionSlot(string callName, int index, int count)
    {
        var name = callName.StartsWith(XlfnPrefix, StringComparison.OrdinalIgnoreCase)
            ? callName[XlfnPrefix.Length..]
            : callName;
        if (name.StartsWith("_xlws.", StringComparison.OrdinalIgnoreCase)) name = name["_xlws.".Length..];
        return name.ToUpperInvariant() switch
        {
            "BYROW" or "BYCOL" or "MAP" or "REDUCE" or "SCAN" or "MAKEARRAY" => index == count - 1,
            "GROUPBY" => index == 2,
            "PIVOTBY" => index == 3,
            _ => false,
        };
    }

    /// <summary>LET or LAMBDA for a call to either (with or without <c>_xlfn.</c>), else null.</summary>
    internal static string? Keyword(string callName)
    {
        var name = callName.StartsWith(XlfnPrefix, StringComparison.OrdinalIgnoreCase)
            ? callName[XlfnPrefix.Length..]
            : callName;
        if (NameEquals(name, "LET")) return "LET";
        if (NameEquals(name, "LAMBDA")) return "LAMBDA";
        return null;
    }

    /// <summary>A name with no qualifier, brackets, quotes or <c>$</c>.</summary>
    internal static bool IsPlainName(string text)
    {
        var first = text[0];
        if (!char.IsLetter(first) && first != '_' && first != '\\') return false;
        foreach (var c in text)
            if (!char.IsLetterOrDigit(c) && c != '_' && c != '.' && c != '?' && c != '\\')
                return false;
        return true;
    }

    private static bool IsBoolean(string text) => NameEquals(text, "TRUE") || NameEquals(text, "FALSE");

    internal static bool IsColumn(string text)
    {
        if (text.Length > 3 || !text.All(c => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z'))) return false;
        var number = text.Aggregate(0, (n, c) => n * 26 + char.ToUpperInvariant(c) - 'A' + 1);
        return number <= 16384;
    }

    /// <summary>Index of the <c>!</c> that ends a qualifier, skipping quoted and bracketed parts; -1 if none.</summary>
    private static int LastBang(string text)
    {
        var last = -1;
        var i = 0;
        while (i < text.Length)
        {
            switch (text[i])
            {
                case '\'':
                    i = FormulaParser.SkipSingleQuoted(text, i);
                    break;
                case '[':
                    i = FormulaParser.SkipBrackets(text, i);
                    break;
                case '!':
                    last = i;
                    i++;
                    break;
                default:
                    i++;
                    break;
            }
        }

        return last;
    }
}
