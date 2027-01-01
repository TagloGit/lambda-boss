using System.Globalization;

namespace LambdaBoss;

/// <summary>
///     Whether a formula needs a variable to be a cell reference (#579). Gather asks before it
///     swaps the reference for its value: <c>OFFSET(x, …)</c>, <c>ROW(x)</c> or the range of a
///     <c>COUNTIF</c> break on a value, and <c>SUM(x)</c> skips text in a cell but not text written
///     out. The reference is followed through LET names, functions that hand a reference on
///     (IF, INDEX, XLOOKUP, …), MAP and its relatives, and the workbook's own LAMBDAs. What this
///     can't see, such as an add-in's function, the check on Save catches.
/// </summary>
internal sealed class ReferenceNeed
{
    private const int MaxDepth = 24;
    // A recursive LAMBDA would otherwise be followed for ever.
    private const int MaxSteps = 20000;

    // Every argument (or the ones listed) must be a reference.
    private static readonly Dictionary<string, Func<int, bool>> NeedsReference = new(StringComparer.OrdinalIgnoreCase)
    {
        ["OFFSET"] = First, ["ROW"] = First, ["COLUMN"] = First, ["AREAS"] = First, ["ISREF"] = First,
        ["ISFORMULA"] = First, ["FORMULATEXT"] = First, ["SHEET"] = First, ["SHEETS"] = First,
        ["PHONETIC"] = First, ["COUNTBLANK"] = First, ["ANCHORARRAY"] = First, ["CELL"] = i => i == 1,
        ["GETPIVOTDATA"] = i => i == 1, ["SUBTOTAL"] = i => i >= 1,
        ["COUNTIF"] = First, ["COUNTIFS"] = i => i % 2 == 0,
        ["SUMIF"] = i => i is 0 or 2, ["AVERAGEIF"] = i => i is 0 or 2,
        ["SUMIFS"] = CriteriaRange, ["AVERAGEIFS"] = CriteriaRange, ["MAXIFS"] = CriteriaRange, ["MINIFS"] = CriteriaRange,
        ["RANK"] = i => i == 1, ["RANK.EQ"] = i => i == 1, ["RANK.AVG"] = i => i == 1,
        ["DSUM"] = Database, ["DCOUNT"] = Database, ["DCOUNTA"] = Database, ["DGET"] = Database, ["DMAX"] = Database,
        ["DMIN"] = Database, ["DAVERAGE"] = Database, ["DPRODUCT"] = Database, ["DSTDEV"] = Database,
        ["DSTDEVP"] = Database, ["DVAR"] = Database, ["DVARP"] = Database,
    };

    // Text, TRUE and FALSE count when written out but are skipped in a cell. The arguments listed
    // are the ones that hold the data.
    private static readonly Dictionary<string, Func<int, bool>> SkipsInCells = Skips(
        (_ => true, "SUM PRODUCT SUMSQ MAX MIN AVERAGE COUNT MEDIAN STDEV STDEVP STDEV.S STDEV.P VAR VARP VAR.S VAR.P "
                    + "MODE MODE.SNGL MODE.MULT GEOMEAN HARMEAN AVEDEV DEVSQ KURT SKEW SKEW.P"),
        (First, "LARGE SMALL TRIMMEAN QUARTILE QUARTILE.INC QUARTILE.EXC PERCENTILE PERCENTILE.INC PERCENTILE.EXC "
                + "PERCENTRANK PERCENTRANK.INC PERCENTRANK.EXC IRR MIRR"),
        (i => i >= 1, "NPV"));

    // These count TRUE and FALSE in a cell too, but not text.
    private static readonly Dictionary<string, Func<int, bool>> SkipsTextInCells = Skips(
        (_ => true, "AND OR XOR AVERAGEA MAXA MINA STDEVA STDEVPA VARA VARPA"));

    private static Dictionary<string, Func<int, bool>> Skips(params (Func<int, bool> Args, string Names)[] groups) =>
        groups.SelectMany(g => g.Names.Split(' ').Select(n => (n, g.Args)))
            .ToDictionary(x => x.n, x => x.Args, StringComparer.OrdinalIgnoreCase);

    private readonly WrittenValue _value;
    private readonly string _name;
    private readonly Func<string, string?> _lambdaOf;
    private string? _problem;
    private int _steps;

    private ReferenceNeed(string name, WrittenValue value, Func<string, string?> lambdaOf)
    {
        _name = name;
        _value = value;
        _lambdaOf = lambdaOf;
    }

    /// <summary>
    ///     Why the LET variable <paramref name="name" /> of <paramref name="formula" /> can't hold
    ///     <paramref name="value" /> in place of its reference, or null when it can.
    /// </summary>
    /// <param name="formula">The whole LET.</param>
    /// <param name="name">The variable, bound by the outermost LET.</param>
    /// <param name="value">What it would hold.</param>
    /// <param name="lambdaOf">The definition of a LAMBDA in the workbook, or null when there is none of that name.</param>
    public static string? Find(string formula, string name, WrittenValue value, Func<string, string?> lambdaOf)
    {
        FormulaAst ast;
        try
        {
            ast = FormulaParser.Parse(formula);
        }
        catch (FormatException)
        {
            // Left to the check on Save.
            return null;
        }

        var need = new ReferenceNeed(name, value, lambdaOf);
        need.Eval(ast.Root, null, 0, top: true);
        return need._problem;
    }

    private static bool First(int i) => i == 0;
    private static bool Database(int i) => i is 0 or 2;
    private static bool CriteriaRange(int i) => i == 0 || i % 2 == 1;

    // ---------------------------------------------------------------- values

    // What an expression gives: the hardcoded reference (or one cell of it), a LAMBDA, or neither (null).
    private abstract class Result;

    private sealed class Tracked(bool isPart) : Result
    {
        public bool IsPart { get; } = isPart;
    }

    private sealed class Closure(FunctionCallNode lambda, Env? env) : Result
    {
        public FunctionCallNode Lambda { get; } = lambda;
        public Env? Env { get; } = env;
    }

    private sealed class BuiltIn(string name) : Result
    {
        public string Name { get; } = name;
    }

    private sealed class Env(string name, Result? value, Env? parent)
    {
        public string Name { get; } = name;
        public Result? Value { get; } = value;
        public Env? Parent { get; } = parent;
    }

    private static readonly Tracked Whole = new(false);
    private static readonly Tracked Part = new(true);

    private static bool Lookup(string name, Env? env, out Result? value)
    {
        for (var e = env; e != null; e = e.Parent)
            if (FormulaScopes.NameEquals(e.Name, name))
            {
                value = e.Value;
                return true;
            }

        value = null;
        return false;
    }

    private static string Plain(string name)
    {
        if (name.StartsWith("_xlfn.", StringComparison.OrdinalIgnoreCase)) name = name["_xlfn.".Length..];
        if (name.StartsWith("_xlws.", StringComparison.OrdinalIgnoreCase)) name = name["_xlws.".Length..];
        if (name.StartsWith("_xlpm.", StringComparison.OrdinalIgnoreCase)) name = name["_xlpm.".Length..];
        return name;
    }

    private void Refuse(string where) =>
        _problem ??= $"{where} needs the cell itself, not its value.";

    private void RefuseText(string function) =>
        _problem ??= $"{function} skips {(_value.HasText ? "text" : "TRUE/FALSE")} in a cell, but not when it is written in the formula.";

    // ------------------------------------------------------------------ walk

    private Result? Eval(FormulaNode node, Env? env, int depth, bool top = false)
    {
        if (_problem != null || depth > MaxDepth || ++_steps > MaxSteps) return null;
        switch (node)
        {
            case LeafNode { TokenType: FormulaTokenType.Name } leaf:
                if (Lookup(Plain(leaf.Text), env, out var bound)) return bound;
                if (ExcelFunctions.IsNative(Plain(leaf.Text))) return new BuiltIn(Plain(leaf.Text));
                return LambdaIn(Plain(leaf.Text));

            case ParenNode paren:
                Result? last = null;
                foreach (var item in paren.Items)
                {
                    last = Eval(item, env, depth);
                    if (paren.IsUnion && last is Tracked) Refuse("Joining ranges with a comma");
                }

                return paren.IsUnion ? null : last;

            case UnaryNode unary:
                var operand = Eval(unary.Operand, env, depth);
                if (unary.Operator != "@") return null;
                if (operand is Tracked && _value.IsArray) Refuse("@");
                return operand;

            case PostfixNode postfix:
                if (Eval(postfix.Operand, env, depth) is Tracked && postfix.Operator == "#") Refuse("#");
                return null;

            case BinaryNode binary:
                var left = Eval(binary.Left, env, depth);
                // A LAMBDA called on the spot, LAMBDA(r, …)(A2), parses as two things side by side.
                if (left is Closure && binary.Right is ParenNode called && string.IsNullOrWhiteSpace(binary.Operator))
                    return Apply(left, called.Items.Select(a => Eval(a, env, depth)).ToList(), depth);
                var right = Eval(binary.Right, env, depth);
                if ((left is Tracked || right is Tracked) && (binary.Operator == ":" || string.IsNullOrWhiteSpace(binary.Operator)))
                    Refuse(binary.Operator == ":" ? "A range written with :" : "Crossing two ranges");
                return null;

            case FunctionCallNode call:
                return Call(call, env, depth, top);

            default:
                return null;
        }
    }

    private Result? Call(FunctionCallNode call, Env? env, int depth, bool top)
    {
        var args = call.Arguments;
        switch (FormulaScopes.Keyword(call.Name))
        {
            case "LET":
                var local = env;
                var i = 0;
                for (; i + 1 < args.Count; i += 2)
                {
                    var name = args[i] is LeafNode n ? Plain(n.Text) : "";
                    var value = top && FormulaScopes.NameEquals(name, _name) ? Whole : Eval(args[i + 1], local, depth);
                    local = new Env(name, value, local);
                }

                return i < args.Count ? Eval(args[i], local, depth) : null;

            case "LAMBDA":
                return new Closure(call, env);
        }

        var function = Plain(call.Name);
        var results = args.Select(a => Eval(a, env, depth)).ToList();
        if (_problem != null) return null;

        if (!ExcelFunctions.IsNative(function))
        {
            var target = Lookup(function, env, out var callee) ? callee : LambdaIn(function);
            return Apply(target, results, depth);
        }

        return Native(function, args, results, depth);
    }

    private Result? Native(string function, IReadOnlyList<FormulaNode> args, IReadOnlyList<Result?> results, int depth)
    {
        for (var i = 0; i < results.Count; i++)
        {
            if (results[i] is not Tracked tracked) continue;
            if (NeedsReference.TryGetValue(function, out var needs) && needs(i)) Refuse(function);
            // AGGREGATE's forms from 14 up (LARGE, SMALL, …) take an array.
            if (function.Equals("AGGREGATE", StringComparison.OrdinalIgnoreCase) && i >= 2
                && !(args[0] is LeafNode { TokenType: FormulaTokenType.Number } form
                     && double.TryParse(form.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && number >= 14))
                Refuse(function);
            // Inside an array they are skipped as in a range, so only a single value differs.
            if ((tracked.IsPart || !_value.IsArray)
                && ((SkipsInCells.TryGetValue(function, out var skips) && skips(i) && (_value.HasText || _value.HasLogical))
                    || (SkipsTextInCells.TryGetValue(function, out skips) && skips(i) && _value.HasText)))
                RefuseText(function);
        }

        if (_problem != null) return null;
        Result? At(int i) => i < results.Count ? results[i] : null;
        Result? AnyOf(IEnumerable<int> indexes)
        {
            Result? found = null;
            foreach (var i in indexes)
                if (At(i) is { } r && (found == null || r is Tracked { IsPart: true }))
                    found = r;
            return found;
        }

        static Result? PartOf(Result? r) => r is Tracked ? Part : r;

        var all = Enumerable.Range(0, results.Count);
        switch (function.ToUpperInvariant())
        {
            // These hand a reference on.
            case "IF": return AnyOf(all.Skip(1));
            case "IFS": return AnyOf(all.Where(i => i % 2 == 1));
            case "SWITCH": return AnyOf(all.Skip(1));
            case "CHOOSE": return AnyOf(all.Skip(1));
            case "XLOOKUP": return PartOf(AnyOf(new[] { 2, 3 }));
            case "INDEX":
            case "TAKE":
            case "DROP": return PartOf(At(0));
            case "TRIMRANGE":
            case "SINGLE": return At(0);

            case "MAP":
                return Apply(At(results.Count - 1), results.Take(results.Count - 1).Select(PartOf).ToList(), depth, helper: true);
            case "BYROW":
            case "BYCOL":
                return Apply(At(1), new[] { At(0) }, depth, helper: true);
            case "REDUCE":
            case "SCAN":
                return Apply(At(results.Count - 1), new[] { null, results.Count == 3 ? PartOf(At(1)) : null }, depth, helper: true);
            case "MAKEARRAY":
                return Apply(At(2), new Result?[] { null, null }, depth, helper: true);
            default:
                return null;
        }
    }

    private Result? LambdaIn(string name)
    {
        var definition = _lambdaOf(name);
        if (definition == null) return null;
        try
        {
            return FormulaParser.Parse(definition).Root is FunctionCallNode call && FormulaScopes.Keyword(call.Name) == "LAMBDA"
                ? new Closure(call, null)
                : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>Follows a call's arguments into the LAMBDA it calls. What a helper such as MAP makes is values, never a reference.</summary>
    private Result? Apply(Result? target, IReadOnlyList<Result?> args, int depth, bool helper = false)
    {
        Result? result = null;
        if (target is BuiltIn builtIn && args.Any(a => a is Tracked))
        {
            result = Native(builtIn.Name, args.Select(_ => (FormulaNode)new EmptyArgNode(0)).ToList(), args, depth + 1);
        }
        else if (target is Closure closure)
        {
            var parameters = closure.Lambda.Arguments;
            var env = closure.Env;
            for (var i = 0; i < parameters.Count - 1; i++)
            {
                var name = parameters[i] is LeafNode leaf ? Plain(leaf.Text).TrimStart('[').TrimEnd(']') : "";
                env = new Env(name, i < args.Count ? args[i] : null, env);
            }

            if (parameters.Count > 0) result = Eval(parameters[^1], env, depth + 1);
        }

        return helper ? null : result;
    }
}
