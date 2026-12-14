using System.Text;

namespace LambdaBoss.FormulaBar.Text;

/// <summary>Layout settings for <see cref="FormulaPrettyPrinter" />.</summary>
internal sealed class FormatOptions
{
    /// <summary>A call stays on one line when it ends at or before this column. Default 60.</summary>
    public int MaxLineWidth { get; init; } = 60;

    /// <summary>Spaces per nesting level. Default 2.</summary>
    public int IndentSize { get; init; } = 2;

    internal static readonly FormatOptions Default = new();
}

/// <summary>
///     Lays out a formula for reading in the formula-bar editor (feature #2) and strips that layout
///     again (<see cref="Minify" />). Works on <see cref="FormulaParser" />'s tree, so it changes
///     only whitespace: every token is written as the user wrote it.
///     <para>Layout rules:</para>
///     <list type="bullet">
///         <item><c>LET(</c> always breaks: each name/value pair on its own line one indent in, the
///         body on its own line, the closing <c>)</c> on its own line at the LET's indent.</item>
///         <item><c>LAMBDA(</c> stays on one line when it fits; otherwise its parameters stay on the
///         first line and the body goes on the next line, one indent in, with <c>)</c> below.</item>
///         <item>Any other call (and a parenthesised group) stays on one line when the whole call
///         fits within <see cref="FormatOptions.MaxLineWidth" /> from where it starts and holds no
///         LET; otherwise one argument per line, one indent in, <c>)</c> on its own line.</item>
///         <item>Commas get one space after them (none before). Around operators, the user's
///         spacing is kept, a run of whitespace becoming one space. A space Excel reads as
///         intersection (<c>A1:B5 B2:C3</c>) is kept as one space; no space is ever added between
///         two operands, so no intersection is introduced.</item>
///         <item>Strings, array constants and (structured) references are single tokens and are
///         never touched.</item>
///     </list>
///     <para>
///         <c>Format(Format(x)) == Format(x)</c> and <c>Minify(Format(x)) == Minify(x)</c>. Text the
///         parser can't read (including chained dot syntax, which <see cref="ChainTranspiler" />
///         handles) is returned unchanged.
///     </para>
///     <para>
///         <see cref="FormulaFormatter" /> stays as it is: it writes the LETs and LAMBDAs other
///         features build (4-space indent, Excel's own formula bar). This class reformats any
///         formula for the overlay editor.
///     </para>
/// </summary>
internal static class FormulaPrettyPrinter
{
    /// <summary>Lays out <paramref name="formula" />; returns it unchanged when it doesn't parse.</summary>
    public static string Format(string formula, FormatOptions? o = null)
    {
        if (formula is null)
            throw new ArgumentNullException(nameof(formula));

        var ast = TryParse(formula);
        if (ast is null)
            return formula;

        var opts = o ?? FormatOptions.Default;
        var sb = new StringBuilder();
        if (ast.EqualsToken is not null)
            sb.Append('=');
        var printer = new Printer(opts);
        sb.Append(printer.Render(ast.Root, 0, sb.Length));
        return sb.ToString();
    }

    /// <summary>
    ///     Strips layout whitespace: none around commas, operators or parentheses. Keeps the spaces
    ///     that mean intersection (as one space) and everything inside strings, array constants and
    ///     references. Returns the input unchanged when it doesn't parse.
    /// </summary>
    public static string Minify(string formula)
    {
        if (formula is null)
            throw new ArgumentNullException(nameof(formula));

        var ast = TryParse(formula);
        if (ast is null)
            return formula;

        var sb = new StringBuilder();
        if (ast.EqualsToken is not null)
            sb.Append('=');
        WriteFlat(sb, ast.Root, minify: true);
        return sb.ToString();
    }

    private static FormulaAst? TryParse(string formula)
    {
        try
        {
            return FormulaParser.Parse(formula);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    // ------------------------------------------------------------ flat form

    /// <summary>The whitespace before a node's first token.</summary>
    internal static string LeadOf(FormulaNode node)
    {
        return node switch
        {
            LeafNode l => l.Token.Lead,
            FunctionCallNode c => c.NameToken.Lead,
            BinaryNode b => LeadOf(b.Left),
            UnaryNode u => u.OperatorToken.Lead,
            PostfixNode p => LeadOf(p.Operand),
            ParenNode p => p.OpenParen.Lead,
            _ => ""
        };
    }

    private static string Space(string lead, bool minify) => lead.Length == 0 || minify ? "" : " ";

    private static string Flat(FormulaNode node)
    {
        var sb = new StringBuilder();
        WriteFlat(sb, node, minify: false);
        return sb.ToString();
    }

    private static void WriteFlat(StringBuilder sb, FormulaNode node, bool minify)
    {
        switch (node)
        {
            case LeafNode l:
                sb.Append(l.Text);
                break;
            case FunctionCallNode c:
                sb.Append(c.Name);
                // A space between a name and '(' is kept: the parser reads both as a call, but keeping
                // it means we never change what the user wrote.
                if (c.OpenParen.Lead.Length > 0) sb.Append(' ');
                sb.Append('(');
                WriteFlatList(sb, c.Arguments, minify);
                sb.Append(')');
                break;
            case ParenNode p:
                sb.Append('(');
                WriteFlatList(sb, p.Items, minify);
                sb.Append(')');
                break;
            case BinaryNode b:
                WriteFlat(sb, b.Left, minify);
                if (b.OperatorToken is null)
                {
                    sb.Append(' '); // intersection: always kept
                }
                else
                {
                    sb.Append(Space(b.OperatorToken.Lead, minify)).Append(b.OperatorToken.Text);
                    sb.Append(Space(LeadOf(b.Right), minify));
                }

                WriteFlat(sb, b.Right, minify);
                break;
            case UnaryNode u:
                sb.Append(u.Operator).Append(Space(LeadOf(u.Operand), minify));
                WriteFlat(sb, u.Operand, minify);
                break;
            case PostfixNode p:
                WriteFlat(sb, p.Operand, minify);
                sb.Append(Space(p.OperatorToken.Lead, minify)).Append(p.Operator);
                break;
            case EmptyArgNode:
                break;
        }
    }

    private static void WriteFlatList(StringBuilder sb, IReadOnlyList<FormulaNode> items, bool minify)
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (i > 0)
                sb.Append(minify || items[i] is EmptyArgNode ? "," : ", ");
            WriteFlat(sb, items[i], minify);
        }
    }

    private static string BareName(string name)
    {
        var n = name;
        if (n.StartsWith("_xlfn.", StringComparison.OrdinalIgnoreCase))
            n = n.Substring(6);
        return n;
    }

    private static bool IsCall(FormulaNode node, string name) =>
        node is FunctionCallNode c && string.Equals(BareName(c.Name), name, StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the node holds a LET anywhere, so it can never be laid out on one line.</summary>
    private static bool MustBreak(FormulaNode node)
    {
        return node switch
        {
            FunctionCallNode c => IsCall(c, "LET") || c.Arguments.Any(MustBreak),
            ParenNode p => p.Items.Any(MustBreak),
            BinaryNode b => MustBreak(b.Left) || MustBreak(b.Right),
            UnaryNode u => MustBreak(u.Operand),
            PostfixNode p => MustBreak(p.Operand),
            _ => false
        };
    }

    // --------------------------------------------------------------- layout

    private sealed class Printer
    {
        private readonly FormatOptions _o;

        public Printer(FormatOptions o) => _o = o;

        private static int ColumnAfter(int col, string text)
        {
            var nl = text.LastIndexOf('\n');
            return nl < 0 ? col + text.Length : text.Length - nl - 1;
        }

        private bool Fits(FormulaNode node, int col, out string flat)
        {
            flat = Flat(node);
            return !MustBreak(node) && col + flat.Length <= _o.MaxLineWidth;
        }

        /// <summary>
        ///     Renders <paramref name="node" /> starting at column <paramref name="col" /> on a line
        ///     indented by <paramref name="indent" />. Never emits the node's leading whitespace.
        /// </summary>
        public string Render(FormulaNode node, int indent, int col)
        {
            switch (node)
            {
                case FunctionCallNode c:
                    return RenderCall(c, indent, col);
                case ParenNode p:
                    if (Fits(p, col, out var flatParen))
                        return flatParen;
                    return "(" + RenderArgLines(p.Items, indent) + ")";
                case BinaryNode b:
                {
                    var sb = new StringBuilder();
                    sb.Append(Render(b.Left, indent, col));
                    if (b.OperatorToken is null)
                        sb.Append(' ');
                    else
                        sb.Append(Space(b.OperatorToken.Lead, false)).Append(b.OperatorToken.Text)
                            .Append(Space(LeadOf(b.Right), false));
                    sb.Append(Render(b.Right, indent, ColumnAfter(col, sb.ToString())));
                    return sb.ToString();
                }
                case UnaryNode u:
                {
                    var head = u.Operator + Space(LeadOf(u.Operand), false);
                    return head + Render(u.Operand, indent, col + head.Length);
                }
                case PostfixNode p:
                {
                    var body = Render(p.Operand, indent, col);
                    return body + Space(p.OperatorToken.Lead, false) + p.Operator;
                }
                default:
                    return Flat(node);
            }
        }

        private string RenderCall(FunctionCallNode c, int indent, int col)
        {
            var head = c.Name + (c.OpenParen.Lead.Length > 0 ? " (" : "(");
            var args = c.Arguments;

            if (IsCall(c, "LET") && args.Count >= 3 && args.Count % 2 == 1)
            {
                var inner = indent + _o.IndentSize;
                var pad = new string(' ', inner);
                var sb = new StringBuilder(head).Append('\n');
                for (var i = 0; i + 1 < args.Count; i += 2)
                {
                    var name = Flat(args[i]);
                    sb.Append(pad).Append(name).Append(", ");
                    sb.Append(Render(args[i + 1], inner, inner + name.Length + 2)).Append(",\n");
                }

                sb.Append(pad).Append(Render(args[args.Count - 1], inner, inner)).Append('\n');
                sb.Append(' ', indent).Append(')');
                return sb.ToString();
            }

            if (Fits(c, col, out var flat) || args.Count == 0)
                return flat;

            if (IsCall(c, "LAMBDA"))
            {
                var inner = indent + _o.IndentSize;
                var sb = new StringBuilder(head);
                for (var i = 0; i + 1 < args.Count; i++)
                    sb.Append(i > 0 ? ", " : "").Append(Flat(args[i]));
                if (args.Count > 1)
                    sb.Append(',');
                sb.Append('\n').Append(' ', inner);
                sb.Append(Render(args[args.Count - 1], inner, inner)).Append('\n');
                sb.Append(' ', indent).Append(')');
                return sb.ToString();
            }

            return head + RenderArgLines(args, indent) + ")";
        }

        /// <summary>One argument per line one indent in, then a newline back to <paramref name="indent" />.</summary>
        private string RenderArgLines(IReadOnlyList<FormulaNode> args, int indent)
        {
            var inner = indent + _o.IndentSize;
            var sb = new StringBuilder("\n");
            for (var i = 0; i < args.Count; i++)
            {
                sb.Append(' ', inner).Append(Render(args[i], inner, inner));
                sb.Append(i + 1 < args.Count ? ",\n" : "\n");
            }

            sb.Append(' ', indent);
            return sb.ToString();
        }
    }
}
