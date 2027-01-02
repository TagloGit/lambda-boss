namespace LambdaBoss.FormulaBar.Commands;

/// <summary>A LET name or LAMBDA parameter to rename, and every place it's written.</summary>
/// <param name="Name">The name as declared (an optional parameter without its brackets).</param>
/// <param name="Occurrences">The declaration and each use bound to it (token spans; an optional parameter's includes its brackets).</param>
internal sealed record RenameTarget(string Name, IReadOnlyList<TextSpan> Occurrences)
{
    internal Binding Binding { get; init; } = null!;
    internal FormulaAst Ast { get; init; } = null!;
}

/// <summary>One LET name or LAMBDA parameter, with where it's visible.</summary>
internal sealed class Binding
{
    public Binding(string name, FormulaToken declaration, bool optional, int scopeStart, int scopeEnd)
    {
        Name = name;
        Declaration = declaration;
        Optional = optional;
        ScopeStart = scopeStart;
        ScopeEnd = scopeEnd;
    }

    public string Name { get; }
    public FormulaToken Declaration { get; }
    public bool Optional { get; }

    /// <summary>The span of text where uses of the name read this binding (before any shadowing).</summary>
    public int ScopeStart { get; }

    public int ScopeEnd { get; }
}

/// <summary>
///     Rename a LET name or LAMBDA parameter in its scope only (#13, Ctrl+Shift+R). Resolves every
///     name token to the binding Excel would read (LET names see the earlier names of their LET;
///     LAMBDA parameters are seen in its body; an inner binding of the same name shadows), so a
///     shadowed name of the same spelling elsewhere isn't touched. Refuses a new name that would
///     capture or be captured by another name. Pure.
/// </summary>
internal static class RenameScope
{
    /// <summary>The binding the token at <paramref name="caret" /> declares or reads; null with <paramref name="error" /> otherwise.</summary>
    public static RenameTarget? Find(string text, int caret, out string? error)
    {
        error = null;
        FormulaAst ast;
        try
        {
            // An unfinished formula reads with its open brackets closed.
            ast = FormulaParser.Parse(text + Assist.FormulaScan.Closers(text));
        }
        catch (FormatException)
        {
            error = "The formula doesn't parse, so names can't be resolved.";
            return null;
        }

        var uses = Resolve(ast);
        var hit = uses.FirstOrDefault(u => u.Token.Start <= caret && caret < u.Token.End)
                  ?? uses.FirstOrDefault(u => u.Token.End == caret);
        if (hit?.Binding is not { } binding)
        {
            error = "Put the caret on a LET name or LAMBDA parameter.";
            return null;
        }

        var spans = uses.Where(u => u.Binding == binding).Select(u => new TextSpan(u.Token.Start, u.Token.Text.Length))
            .OrderBy(s => s.Start).ToList();
        return new RenameTarget(binding.Name, spans) { Binding = binding, Ast = ast };
    }

    /// <summary>
    ///     <paramref name="text" /> with <paramref name="target" /> renamed to
    ///     <paramref name="newName" />; null with <paramref name="error" /> when the name isn't valid
    ///     or would clash.
    /// </summary>
    public static string? Apply(string text, RenameTarget target, string newName, out string? error)
    {
        newName = newName.Trim();
        error = Validate(newName);
        if (error is not null)
            return null;
        if (string.Equals(newName, target.Name, StringComparison.Ordinal))
            return text;

        // Clashes: another binding of the new name visible where the target is declared or read
        // (the renamed name would be read as, or hide, that one), or the new name read inside the
        // target's scope from outside it (it would now read the target).
        var uses = Resolve(target.Ast);
        var targetTokens = new HashSet<int>(target.Occurrences.Select(o => o.Start));
        foreach (var use in uses)
        {
            if (!string.Equals(use.Name, newName, StringComparison.OrdinalIgnoreCase) || targetTokens.Contains(use.Token.Start))
                continue;
            var inScope = target.Binding.ScopeStart <= use.Token.Start && use.Token.End <= target.Binding.ScopeEnd;
            var declaredInside = use.Binding is { } b && target.Binding.ScopeStart <= b.Declaration.Start
                                                      && b.Declaration.End <= target.Binding.ScopeEnd;
            if (inScope && !declaredInside && !(use.IsCall && use.Binding is null && ExcelFunctions.IsNative(use.Name)))
            {
                error = $"'{newName}' is already used inside {target.Name}'s scope.";
                return null;
            }
        }

        foreach (var span in target.Occurrences)
        {
            if (VisibleAt(target.Ast, span.Start).Any(b => b != target.Binding
                                                          && string.Equals(b.Name, newName, StringComparison.OrdinalIgnoreCase)))
            {
                error = $"'{newName}' is already a name there.";
                return null;
            }
        }

        var sb = new System.Text.StringBuilder(text);
        foreach (var span in target.Occurrences.OrderByDescending(s => s.Start))
        {
            var old = text.Substring(span.Start, span.Length);
            var replacement = old.StartsWith("[", StringComparison.Ordinal) ? "[" + newName + "]" : newName;
            sb.Remove(span.Start, span.Length).Insert(span.Start, replacement);
        }

        return sb.ToString();
    }

    /// <summary>Why <paramref name="name" /> can't be a LET name, or null.</summary>
    internal static string? Validate(string name)
    {
        var check = ExcelNameValidator.Validate(name);
        if (!check.IsValid)
            return check.Error;
        if (name.IndexOf('\\') >= 0 || name.IndexOf('.') >= 0)
            return $"'{name}' can't be a LET name (no dots or backslashes).";
        return null;
    }

    // ------------------------------------------------------------ resolution

    /// <summary>A name token: what it is and which binding it reads (null: not bound in the formula).</summary>
    internal sealed record Use(FormulaToken Token, string Name, Binding? Binding, bool IsCall);

    internal static List<Use> Resolve(FormulaAst ast)
    {
        var uses = new List<Use>();
        Walk(ast.Root, new List<Binding>(), uses);
        return uses;
    }

    /// <summary>The bindings visible at <paramref name="offset" /> (outermost first).</summary>
    private static List<Binding> VisibleAt(FormulaAst ast, int offset)
    {
        var all = new List<Binding>();
        Collect(ast.Root, all);
        return all.Where(b => (b.ScopeStart <= offset && offset < b.ScopeEnd) || b.Declaration.Start == offset).ToList();

        static void Collect(FormulaNode node, List<Binding> into)
        {
            var dummy = new List<Use>();
            Walk(node, new List<Binding>(), dummy, into);
        }
    }

    private static void Walk(FormulaNode node, List<Binding> env, List<Use> uses, List<Binding>? declared = null)
    {
        switch (node)
        {
            case FunctionCallNode call when IsCall(call, "LET") && call.Arguments.Count >= 3:
            {
                var scope = new List<Binding>(env);
                var args = call.Arguments;
                var pairs = (args.Count - 1) / 2;
                for (var i = 0; i < pairs; i++)
                {
                    var value = args[2 * i + 1];
                    Walk(value, scope, uses, declared);
                    if (NameToken(args[2 * i]) is { } tok)
                    {
                        var b = new Binding(tok.Text, tok, optional: false, value.End, call.CloseParen.Start);
                        uses.Add(new Use(tok, tok.Text, b, IsCall: false));
                        declared?.Add(b);
                        scope = new List<Binding>(scope) { b };
                    }
                    else
                    {
                        Walk(args[2 * i], scope, uses, declared);
                    }
                }

                for (var i = 2 * pairs; i < args.Count; i++)
                    Walk(args[i], scope, uses, declared);
                break;
            }
            case FunctionCallNode call when IsCall(call, "LAMBDA") && call.Arguments.Count >= 1:
            {
                var args = call.Arguments;
                var body = args[args.Count - 1];
                var scope = new List<Binding>(env);
                for (var i = 0; i < args.Count - 1; i++)
                {
                    if (NameToken(args[i]) is { } tok)
                    {
                        var optional = tok.Text.StartsWith("[", StringComparison.Ordinal) && tok.Text.EndsWith("]", StringComparison.Ordinal);
                        var name = optional ? tok.Text.Substring(1, tok.Text.Length - 2) : tok.Text;
                        var b = new Binding(name, tok, optional, body.Start, body.End);
                        uses.Add(new Use(tok, name, b, IsCall: false));
                        declared?.Add(b);
                        scope.Add(b);
                    }
                    else
                    {
                        Walk(args[i], env, uses, declared);
                    }
                }

                Walk(body, scope, uses, declared);
                break;
            }
            case FunctionCallNode call:
            {
                // A built-in wins over a LET name of the same spelling (LET(max, 5, MAX(max, 1)) is 5);
                // Excel writes a binding's call in the binding's case, a built-in in capitals.
                var bound = Lookup(env, call.Name);
                if (bound is not null && ExcelFunctions.IsNative(call.Name)
                                      && !string.Equals(bound.Name, call.Name, StringComparison.Ordinal))
                    bound = null;
                uses.Add(new Use(call.NameToken, call.Name, bound, IsCall: true));
            }

                foreach (var a in call.Arguments)
                    Walk(a, env, uses, declared);
                break;
            case LeafNode { TokenType: FormulaTokenType.Name } leaf:
                uses.Add(new Use(leaf.Token, leaf.Text, Lookup(env, leaf.Text), IsCall: false));
                break;
            default:
                foreach (var c in StateStepParser.Children(node))
                    Walk(c, env, uses, declared);
                break;
        }
    }

    private static Binding? Lookup(List<Binding> env, string name)
    {
        for (var i = env.Count - 1; i >= 0; i--)
            if (string.Equals(env[i].Name, name, StringComparison.OrdinalIgnoreCase))
                return env[i];
        return null;
    }

    private static FormulaToken? NameToken(FormulaNode node) =>
        node is LeafNode { TokenType: FormulaTokenType.Name } leaf ? leaf.Token : null;

    private static bool IsCall(FunctionCallNode call, string name) =>
        string.Equals(PipeName(call.Name), name, StringComparison.OrdinalIgnoreCase);

    private static string PipeName(string name) =>
        name.StartsWith("_xlfn.", StringComparison.OrdinalIgnoreCase) ? name.Substring(6) : name;
}
