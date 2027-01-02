namespace LambdaBoss.FormulaBar.Evaluation;

/// <summary>
///     What a formula holds that <c>Worksheet.Evaluate</c> works out differently from a cell (spec
///     0023, second pass), and the names it reads that could hide more of it. Pure.
/// </summary>
internal sealed class EvalSafety
{
    /// <summary>Different or refused there, or depending on the cell in ways it doesn't know.</summary>
    private static readonly HashSet<string> Unsafe = new(StringComparer.OrdinalIgnoreCase)
    {
        "INDIRECT", "CELL", "INFO", "SHEET", "SHEETS", "GETPIVOTDATA", "HYPERLINK", "IMAGE", "RTD", "PY", "WEBSERVICE",
        "STOCKHISTORY", "TRANSLATE", "DETECTLANGUAGE", "COPILOT", "FIELDVALUE", "CALL", "REGISTER.ID", "EVALUATE"
    };

    /// <summary>Gives a value that belongs to the sheet it's on: wrong on the hidden sheet, whatever the cell.</summary>
    private static readonly HashSet<string> SheetBound = new(StringComparer.OrdinalIgnoreCase)
    {
        "INDIRECT", "CELL", "INFO", "SHEET", "SHEETS", "PY"
    };

    /// <summary>The same, old macro functions that a name can still call.</summary>
    private static readonly HashSet<string> SheetBoundMacros = new(StringComparer.OrdinalIgnoreCase)
    {
        "EVALUATE", "GET.CELL", "GET.DOCUMENT", "GET.WORKBOOK", "GET.FORMULA", "ACTIVE.CELL", "CALLER", "SELECTION", "TEXTREF", "ABSREF"
    };

    private EvalSafety(string? why, bool readsPosition, IReadOnlyCollection<string> calls, IReadOnlyCollection<string> names)
    {
        Why = why;
        ReadsPosition = readsPosition;
        Calls = calls;
        Names = names;
    }

    /// <summary>What rules Evaluate out, or null.</summary>
    public string? Why { get; }

    /// <summary>It couldn't be read at all, so nothing here says what it holds.</summary>
    public bool IsUnread { get; private init; }

    /// <summary>What it holds that depends on the sheet it is on (<c>INDIRECT</c>), or null.</summary>
    public string? OnItsSheet { get; private init; }

    /// <summary>It takes its cell's row or column out of a range or table (<c>@</c>, <c>[@Price]</c>).</summary>
    public bool ReadsOwnRow { get; private init; }

    /// <summary>Depends on which cell it is in (<c>ROW()</c>): right only when that cell is active.</summary>
    public bool ReadsPosition { get; }

    /// <summary>Functions called that aren't Excel's: a workbook LAMBDA, or an add-in's function.</summary>
    public IReadOnlyCollection<string> Calls { get; }

    /// <summary>Names read as values: a defined name or a table.</summary>
    public IReadOnlyCollection<string> Names { get; }

    /// <param name="formula">A formula, or what a defined name refers to.</param>
    /// <param name="isName">A defined name's: a relative reference in it then depends on the cell.</param>
    public static EvalSafety Of(string formula, bool isName = false)
    {
        FormulaNode root;
        try
        {
            root = FormulaParser.Parse(formula).Root;
        }
        catch (FormatException)
        {
            return new EvalSafety("it doesn't parse", false, Array.Empty<string>(), Array.Empty<string>()) { IsUnread = true };
        }

        string? why = null;
        var position = false;
        var ownRow = false;
        string? onItsSheet = null;
        var ends = new HashSet<FormulaNode>(); // the A and C of A:C
        var notEnds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in StateStepParser.Walk(root))
            switch (node)
            {
                case FunctionCallNode call:
                    var name = Bare(call.Name);
                    // Even where a LET name or parameter is spelled like it: LET(cell, B2, CELL("row", cell)).
                    if (SheetBound.Contains(name) || SheetBoundMacros.Contains(name))
                        onItsSheet ??= name.ToUpperInvariant();
                    if (Unsafe.Contains(name) || name.StartsWith("CUBE", StringComparison.OrdinalIgnoreCase))
                        why ??= name;
                    position |= name.ToUpperInvariant() is "ROW" or "COLUMN" && call.Arguments.All(a => a is EmptyArgNode);
                    break;
                case BinaryNode { Operator: ":" } range:
                    var (left, right) = (IsRelativeEnd(range.Left), IsRelativeEnd(range.Right));
                    position |= isName && (left || right);
                    if (left)
                        ends.Add(range.Left);
                    if (right)
                        ends.Add(range.Right);
                    break;
                case UnaryNode { Operator: "@" }:
                    ownRow = true;
                    why ??= "@"; // it gives a range's first value, not the one on the cell's row
                    break;
                case LeafNode { TokenType: FormulaTokenType.Name } leaf:
                    if (!ends.Contains(leaf)) // a range comes before its ends
                        notEnds.Add(leaf.Text);
                    if (leaf.Text.Contains("[@") || leaf.Text.IndexOf("#This Row", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        ownRow = true;
                        why ??= "a table's own row";
                    }

                    if (leaf.Text.StartsWith("!", StringComparison.Ordinal))
                        onItsSheet = leaf.Text; // in a name: a cell of whichever sheet uses it
                    if (IsOtherWorkbook(leaf.Text))
                        why ??= "another workbook"; // #REF! here while it's closed; a cell keeps its last value
                    if (isName && IsRelative(leaf.Text))
                        position = true;
                    break;
            }

        var reads = SubExpressionBuilder.FreeReads(root);
        // Without brackets too: MAP(a, INDIRECT). Not a LET name or parameter called cell or sheet.
        onItsSheet ??= reads.Names.Select(Bare).FirstOrDefault(SheetBound.Contains)?.ToUpperInvariant();
        return new EvalSafety(why, position,
            reads.Calls.Where(c => !ExcelFunctions.IsNative(Bare(c))).ToList(),
            reads.Names.Where(n => notEnds.Contains(n) && IsDefinedName(n)).ToList())
        {
            OnItsSheet = onItsSheet,
            ReadsOwnRow = ownRow
        };
    }

    private static string Bare(string name)
    {
        foreach (var prefix in new[] { "_xlfn.", "_xlws." })
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                name = name.Substring(prefix.Length);
        return name;
    }

    /// <summary><c>[Book.xlsx]Sheet!A1</c>, <c>'C:\x\[Book.xlsx]Sheet'!A1</c>, <c>Book.xlsx!name</c>.</summary>
    private static bool IsOtherWorkbook(string text)
    {
        var sheet = text.LastIndexOf('!');
        return sheet > 0 && (text.IndexOf('[', 0, sheet) >= 0 || text.IndexOf(".xl", 0, sheet, StringComparison.OrdinalIgnoreCase) >= 0);
    }

    /// <summary>One end of <c>A:A</c> or <c>1:1</c> without its $.</summary>
    private static bool IsRelativeEnd(FormulaNode end)
    {
        if (end is not LeafNode leaf)
            return false;
        var text = leaf.Text.Substring(leaf.Text.LastIndexOf('!') + 1);
        return text.Length > 0 && (text.All(char.IsDigit) || (text.Length <= 3 && text.All(char.IsLetter)));
    }

    private static bool IsRelative(string text)
    {
        var address = text.Substring(text.LastIndexOf('!') + 1);
        return LetToLambdaBuilder.IsGridCell(address.Replace("$", "")) && address.Count(c => c == '$') < 2;
    }

    private static bool IsDefinedName(string text) =>
        text.IndexOfAny(new[] { '[', '$' }) < 0
        && !text.EndsWith("!", StringComparison.Ordinal) // the sheet of Data!#REF!
        && !LetToLambdaBuilder.IsGridCell(text.Substring(text.LastIndexOf('!') + 1))
        && !text.Equals("TRUE", StringComparison.OrdinalIgnoreCase)
        && !text.Equals("FALSE", StringComparison.OrdinalIgnoreCase);
}
