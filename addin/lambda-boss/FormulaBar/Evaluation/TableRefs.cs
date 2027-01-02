using System.Runtime.InteropServices;
using System.Text;

using LambdaBoss.Common;

using Excel = Microsoft.Office.Interop.Excel;

namespace LambdaBoss.FormulaBar.Evaluation;

/// <summary>A table, as far as a formula in one row needs it.</summary>
/// <param name="Name">The table's name.</param>
/// <param name="Sheet">Its sheet.</param>
/// <param name="FirstRow">First data row.</param>
/// <param name="LastRow">Last data row.</param>
/// <param name="FirstColumn">Its leftmost column.</param>
/// <param name="Columns">How many columns it has.</param>
/// <param name="Place">A column's place in the table, from 1, by its name; null when there is none.</param>
internal sealed record TableShape(string Name, string Sheet, int FirstRow, int LastRow, int FirstColumn, int Columns,
    Func<string, int?> Place);

/// <summary>
///     Writes a formula's table references so that they mean the same outside the table, where it is
///     worked out: <c>[@Qty]</c> becomes the cell's address, and <c>[Qty]</c> gets its table's name.
///     As an address it needs no hidden sheet either, so it doesn't cost the undo list.
/// </summary>
internal static class TableRefs
{
    private const string ThisRow = "#This Row";

    /// <summary>Rewrites <paramref name="formula" />; as it was where nothing needs it or can be told. Macro context.</summary>
    public static string OutsideTable(Excel.Workbook wb, string formula, string? sheetName, string? address)
    {
        if (formula.IndexOf('[') < 0 || string.IsNullOrEmpty(sheetName) || string.IsNullOrWhiteSpace(address))
            return formula;
        try
        {
            var cell = HiddenSheetEvaluator.CellAddress(address);
            var row = int.Parse(new string(cell.SkipWhile(char.IsLetter).ToArray()), System.Globalization.CultureInfo.InvariantCulture);
            var own = new Lazy<TableShape?>(() => TableAt(wb, sheetName!, cell));
            var named = new Dictionary<string, TableShape?>(StringComparer.OrdinalIgnoreCase); // each table is read once
            return Rewrite(formula, row, () => own.Value,
                name => named.TryGetValue(name, out var known) ? known : named[name] = TableNamed(wb, name));
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            Logger.Error("FormulaBar/table references", ex);
            return formula;
        }
    }

    /// <param name="formula">The formula, its leading <c>=</c> included.</param>
    /// <param name="row">The row of the cell it is in.</param>
    /// <param name="own">The table that cell is in, or null.</param>
    /// <param name="named">A table by its name, or null.</param>
    internal static string Rewrite(string formula, int row, Func<TableShape?> own, Func<string, TableShape?> named)
    {
        FormulaNode root;
        try
        {
            root = FormulaParser.Parse(formula).Root;
        }
        catch (FormatException)
        {
            return formula;
        }

        var optional = new HashSet<FormulaNode>(); // LAMBDA([x], …) looks the same as a column
        var changes = new List<(FormulaNode At, string Text)>();
        foreach (var node in StateStepParser.Walk(root)) // a LAMBDA comes before its parameters
            if (node is FunctionCallNode call && StateStepParser.IsNamed(call.Name, "LAMBDA"))
                optional.UnionWith(call.Arguments.Take(call.Arguments.Count - 1));
            else if (node is LeafNode { TokenType: FormulaTokenType.Name } leaf && !optional.Contains(leaf)
                                                                               && One(leaf.Text, row, own, named) is { } text)
                changes.Add((leaf, text));

        var sb = new StringBuilder(formula);
        foreach (var (at, text) in changes.OrderByDescending(c => c.At.Start))
            sb.Remove(at.Start, at.End - at.Start).Insert(at.Start, text);
        return sb.ToString();
    }

    /// <summary>One reference rewritten, or null to leave it.</summary>
    private static string? One(string text, int row, Func<TableShape?> own, Func<string, TableShape?> named)
    {
        var open = text.IndexOf('[');
        if (open < 0 || !text.EndsWith("]", StringComparison.Ordinal) || text.IndexOf('!') >= 0)
            return null;
        var inner = text.Substring(open + 1, text.Length - open - 2).Trim();
        var columns = OwnRow(inner);
        if (columns is null)
            return open == 0 && own() is { } home ? home.Name + text : null;

        if ((open == 0 ? own() : named(text.Substring(0, open))) is not { } table || row < table.FirstRow || row > table.LastRow)
            return null; // #VALUE! in the cell, and it stays one
        int first = 1, last = table.Columns;
        if (columns.Count > 0)
        {
            if (table.Place(columns[0]) is not { } from || table.Place(columns[columns.Count - 1]) is not { } to)
                return null;
            (first, last) = (Math.Min(from, to), Math.Max(from, to));
        }

        var left = $"${Letters(table.FirstColumn + first - 1)}${row}";
        return SubExpressionBuilder.SheetPrefix(table.Sheet)
               + (first == last ? left : $"{left}:${Letters(table.FirstColumn + last - 1)}${row}");
    }

    /// <summary>
    ///     The columns named in <c>@Qty</c>, <c>@[Qty]:[Price]</c> or <c>[#This Row],[Qty]</c> (one or two,
    ///     none for the whole row); null when it isn't about the formula's own row.
    /// </summary>
    internal static List<string>? OwnRow(string inner)
    {
        string rest;
        if (inner.StartsWith("@", StringComparison.Ordinal))
            rest = inner.Substring(1).Trim();
        else if (inner.Equals(ThisRow, StringComparison.OrdinalIgnoreCase))
            rest = "";
        else if (inner.StartsWith("[" + ThisRow + "]", StringComparison.OrdinalIgnoreCase))
        {
            rest = inner.Substring(ThisRow.Length + 2).Trim();
            if (rest.Length > 0)
            {
                if (rest[0] != ',')
                    return null;
                rest = rest.Substring(1).Trim();
            }
        }
        else
            return null;

        var columns = new List<string>();
        if (rest.Length == 0)
            return columns;
        if (rest[0] != '[')
        {
            columns.Add(Plain(rest));
            return columns;
        }

        for (var i = 0; i < rest.Length;)
        {
            if (rest[i] != '[')
                return null;
            var end = i + 1;
            while (end < rest.Length && rest[end] != ']')
                end += rest[end] == '\'' ? 2 : 1;
            if (end >= rest.Length)
                return null;
            columns.Add(Plain(rest.Substring(i + 1, end - i - 1)));
            i = end + 1;
            while (i < rest.Length && rest[i] == ' ')
                i++;
            if (i == rest.Length)
                break;
            if (rest[i] != ':')
                return null; // [#This Row],[#Totals] and the like
            i++;
            while (i < rest.Length && rest[i] == ' ')
                i++;
            if (i == rest.Length)
                return null;
        }

        return columns.Count <= 2 && !columns.Any(c => c.StartsWith("#", StringComparison.Ordinal)) ? columns : null;
    }

    /// <summary>A column's name without the <c>'</c> that Excel writes before its special characters.</summary>
    private static string Plain(string name)
    {
        var sb = new StringBuilder(name.Length);
        for (var i = 0; i < name.Length; i++)
        {
            if (name[i] == '\'' && i + 1 < name.Length)
                i++;
            sb.Append(name[i]);
        }

        return sb.ToString();
    }

    private static string Letters(int column)
    {
        var text = "";
        for (; column > 0; column = (column - 1) / 26)
            text = (char)('A' + (column - 1) % 26) + text;
        return text;
    }

    // ------------------------------------------------------------ Excel

    private static TableShape? TableAt(Excel.Workbook wb, string sheetName, string cell)
    {
        object? sheets = null, sheet = null, range = null, table = null;
        try
        {
            sheets = wb.Worksheets;
            sheet = ((Excel.Sheets)sheets)[sheetName];
            range = ((Excel.Worksheet)sheet).Range[cell];
            table = ((Excel.Range)range).ListObject;
            return table is Excel.ListObject list ? Shape(list, sheetName) : null;
        }
        finally
        {
            HiddenSheetEvaluator.Release(table);
            HiddenSheetEvaluator.Release(range);
            HiddenSheetEvaluator.Release(sheet);
            HiddenSheetEvaluator.Release(sheets);
        }
    }

    private static TableShape? TableNamed(Excel.Workbook wb, string name)
    {
        var sheets = wb.Worksheets;
        try
        {
            foreach (var o in sheets)
            {
                Excel.ListObjects? tables = null;
                try
                {
                    if (o is not Excel.Worksheet ws)
                        continue;
                    tables = ws.ListObjects;
                    foreach (var t in tables)
                    {
                        try
                        {
                            if (t is Excel.ListObject list && string.Equals(list.Name, name, StringComparison.OrdinalIgnoreCase))
                                return Shape(list, ws.Name);
                        }
                        finally
                        {
                            HiddenSheetEvaluator.Release(t);
                        }
                    }
                }
                finally
                {
                    HiddenSheetEvaluator.Release(tables);
                    HiddenSheetEvaluator.Release(o);
                }
            }

            return null;
        }
        finally
        {
            HiddenSheetEvaluator.Release(sheets);
        }
    }

    /// <summary>Reads what is needed now, so that nothing of Excel is held: the column names too.</summary>
    private static TableShape? Shape(Excel.ListObject list, string sheetName)
    {
        object? body = null, rows = null, columns = null;
        try
        {
            body = list.DataBodyRange;
            if (body is not Excel.Range data)
                return null; // an empty table
            rows = data.Rows;
            columns = list.ListColumns;
            var places = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in (Excel.ListColumns)columns)
            {
                try
                {
                    if (c is Excel.ListColumn column)
                        places[column.Name] = column.Index;
                }
                finally
                {
                    HiddenSheetEvaluator.Release(c);
                }
            }

            return new TableShape(list.Name, sheetName, data.Row, data.Row + ((Excel.Range)rows).Count - 1, data.Column,
                places.Count, n => places.TryGetValue(n, out var at) ? at : null);
        }
        finally
        {
            HiddenSheetEvaluator.Release(columns);
            HiddenSheetEvaluator.Release(rows);
            HiddenSheetEvaluator.Release(body);
        }
    }
}
