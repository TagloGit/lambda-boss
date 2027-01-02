using System.Text;

namespace LambdaBoss.FormulaBar.Evaluation;

/// <summary>
///     Shortens a formula without changing what it means, for <c>Worksheet.Evaluate</c>'s 255
///     characters: no layout, no LET names nothing reads, no sheet name where it is the sheet
///     evaluated on and, if that isn't enough, one-letter LET and LAMBDA names. Pure.
/// </summary>
internal static class EvalShortener
{
    /// <summary>The longest text <c>Worksheet.Evaluate</c> takes.</summary>
    public const int MaxLength = 255;

    /// <summary>The formula without its <c>=</c>, short enough, or null when it can't be (or doesn't parse).</summary>
    public static string? Shorten(string formula, string? sheetName)
    {
        try
        {
            var root = FormulaParser.Parse(formula).Root;
            var prefix = SubExpressionBuilder.SheetPrefix(sheetName);
            var text = new Writer(root, prefix, rename: false).Text();
            if (text.Length > MaxLength)
                text = new Writer(root, prefix, rename: true).Text();
            return text.Length <= MaxLength ? text : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private sealed class Writer
    {
        private readonly FormulaNode _root;
        private readonly string _prefix;
        private readonly bool _rename;
        private readonly HashSet<string> _taken = new(StringComparer.OrdinalIgnoreCase) { "R", "C" }; // Excel refuses these two
        private readonly StringBuilder _sb = new();
        private int _next;

        public Writer(FormulaNode root, string prefix, bool rename)
        {
            _root = root;
            _prefix = prefix;
            _rename = rename;
            foreach (var node in StateStepParser.Walk(root))
            {
                var name = node switch
                {
                    LeafNode { TokenType: FormulaTokenType.Name } leaf => leaf.Text,
                    FunctionCallNode call => call.Name,
                    _ => null
                };
                if (name is not null)
                    _taken.Add(name.Substring(name.LastIndexOf('!') + 1).Trim('$', '[', ']'));
            }
        }

        public string Text()
        {
            Write(_root, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), alone: true);
            return _sb.ToString();
        }

        /// <param name="node">What to write.</param>
        /// <param name="names">The names in scope, and what each is written as.</param>
        /// <param name="alone">Nothing binds to it: a LET that falls away needs no brackets.</param>
        private void Write(FormulaNode node, Dictionary<string, string> names, bool alone = false)
        {
            switch (node)
            {
                case LeafNode leaf:
                    _sb.Append(LeafText(leaf, names));
                    break;
                case FunctionCallNode call when StateStepParser.IsNamed(call.Name, "LET"):
                    WriteLet(call, names, alone);
                    break;
                case FunctionCallNode call when StateStepParser.IsNamed(call.Name, "LAMBDA"):
                    WriteLambda(call, names);
                    break;
                case FunctionCallNode call:
                    _sb.Append(CallName(call.Name, names)).Append('(');
                    WriteList(call.Arguments, names);
                    _sb.Append(')');
                    break;
                case ParenNode paren:
                    _sb.Append('(');
                    WriteList(paren.Items, names);
                    _sb.Append(')');
                    break;
                case BinaryNode binary:
                    Write(binary.Left, names);
                    _sb.Append(binary.OperatorToken?.Text ?? " "); // a space that means intersection
                    Write(binary.Right, names);
                    break;
                case UnaryNode unary:
                    _sb.Append(unary.Operator);
                    Write(unary.Operand, names);
                    break;
                case PostfixNode postfix:
                    Write(postfix.Operand, names);
                    _sb.Append(postfix.Operator);
                    break;
            }
        }

        private void WriteList(IReadOnlyList<FormulaNode> items, Dictionary<string, string> names)
        {
            for (var i = 0; i < items.Count; i++)
            {
                if (i > 0)
                    _sb.Append(',');
                Write(items[i], names, alone: true);
            }
        }

        private void WriteLet(FunctionCallNode let, Dictionary<string, string> names, bool alone)
        {
            var args = let.Arguments;
            if (args.Count < 3 || args.Count % 2 == 0 || args[args.Count - 1] is EmptyArgNode)
                throw new FormatException("A LET that isn't finished.");

            // From the last pair back: kept when the body, or a kept value after it, reads it.
            var body = args[args.Count - 1];
            var read = SubExpressionBuilder.FreeNames(body);
            var kept = new List<int>();
            for (var i = args.Count - 3; i >= 0; i -= 2)
            {
                if (!read.Remove(NameOf(args[i])))
                    continue;
                read.UnionWith(SubExpressionBuilder.FreeNames(args[i + 1]));
                kept.Insert(0, i);
            }

            if (kept.Count == 0)
            {
                if (!alone)
                    _sb.Append('(');
                Write(body, names, alone: true);
                if (!alone)
                    _sb.Append(')');
                return;
            }

            _sb.Append("LET(");
            var inner = names;
            foreach (var i in kept)
            {
                var name = NameOf(args[i]);
                var written = NewName(name);
                _sb.Append(written).Append(',');
                Write(args[i + 1], inner, alone: true);
                _sb.Append(',');
                inner = new Dictionary<string, string>(inner, StringComparer.OrdinalIgnoreCase) { [name] = written };
            }

            Write(body, inner, alone: true);
            _sb.Append(')');
        }

        private void WriteLambda(FunctionCallNode lambda, Dictionary<string, string> names)
        {
            var args = lambda.Arguments;
            var inner = new Dictionary<string, string>(names, StringComparer.OrdinalIgnoreCase);
            _sb.Append("LAMBDA(");
            for (var i = 0; i < args.Count - 1; i++)
            {
                var name = NameOf(args[i]);
                var optional = name.StartsWith("[", StringComparison.Ordinal);
                var bare = name.Trim('[', ']');
                var written = NewName(bare);
                inner[bare] = written;
                _sb.Append(optional ? $"[{written}]" : written).Append(',');
            }

            if (args.Count > 0)
                Write(args[args.Count - 1], inner, alone: true);
            _sb.Append(')');
        }

        private static string NameOf(FormulaNode node) =>
            node is LeafNode { TokenType: FormulaTokenType.Name } leaf ? leaf.Text : throw new FormatException("Not a name.");

        private string LeafText(LeafNode leaf, Dictionary<string, string> names)
        {
            var text = leaf.Text;
            if (leaf.TokenType != FormulaTokenType.Name)
                return text;
            if (names.TryGetValue(text, out var written))
                return written;
            if (_prefix.Length == 0 || !text.StartsWith(_prefix, StringComparison.OrdinalIgnoreCase))
                return text;
            // Sheet1!d:d mustn't become a LET's d.
            var local = text.Substring(_prefix.Length);
            return names.Keys.Any(k => string.Equals(k, local.Trim('$'), StringComparison.OrdinalIgnoreCase)) ? text : local;
        }

        private string CallName(string name, Dictionary<string, string> names)
        {
            if (!names.TryGetValue(name, out var written))
                return name;
            // n(…) inside LAMBDA(n, …) may be the parameter or Excel's N: renaming could pick the wrong one.
            if (_rename && ExcelFunctions.IsNative(name))
                throw new FormatException("A name that is also a function.");
            return _rename ? written : name;
        }

        private string NewName(string name)
        {
            if (!_rename)
                return name;
            while (true)
            {
                var n = _next++;
                var letter = (char)('a' + n % 26);
                var candidate = n < 26 ? letter.ToString() : new string('_', n / 26) + letter;
                if (_taken.Add(candidate))
                    return candidate;
            }
        }
    }
}
