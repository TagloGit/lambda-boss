using LambdaBoss.FormulaBar.Editor;

namespace LambdaBoss.FormulaBar.OnSheet;

/// <summary>A table on a sheet: its whole block and its column names, left to right.</summary>
internal sealed record TableShape(string Name, CellBox Box, bool HasHeaders, bool HasTotals, IReadOnlyList<string> Columns)
{
    public int FirstDataRow => Box.Top + (HasHeaders ? 1 : 0);

    public int LastDataRow => Box.Bottom - (HasTotals ? 1 : 0);
}

/// <summary>
///     The structured reference Excel writes when you point at part of a table (measured, #543), or
///     null when it writes plain cells. Pure.
/// </summary>
internal static class TableReference
{
    // Names with one of these take a second pair of square brackets.
    private const string Special = "\t\n\r,:.[]#'\"{}$^&*+=-><;/@!%()|~`?\\";

    /// <param name="block">What is pointed at.</param>
    /// <param name="table">The table it lies in.</param>
    /// <param name="sourceRow">The edited cell's row when it is on the table's sheet, else 0.</param>
    /// <param name="sourceColumn">Its column, else 0.</param>
    public static string? For(CellBox block, TableShape table, int sourceRow, int sourceColumn)
    {
        var box = table.Box;
        if (block.Left < box.Left || block.Right > box.Right || block.Top < box.Top || block.Bottom > box.Bottom)
            return null;

        // A cell just right of the table counts as in it: Excel would grow the table over it.
        var onDataRow = sourceRow >= table.FirstDataRow && sourceRow <= table.LastDataRow;
        var inside = onDataRow && sourceColumn >= box.Left && sourceColumn <= box.Right + 1;

        var wide = block.Left == box.Left && block.Right == box.Right;
        var single = block.Columns == 1;
        var first = table.Columns[block.Left - box.Left];
        var columns = single
            ? $"[{Escape(first)}]"
            : $"[{Escape(first)}]:[{Escape(table.Columns[block.Right - box.Left])}]";

        if (onDataRow && block.Top == sourceRow && block.Bottom == sourceRow)
        {
            if (single)
                return (inside ? "" : table.Name) + "[@" + (IsSimple(first) ? first : columns) + "]";
            return table.Name + "[@" + (wide && !inside ? "" : columns) + "]";
        }

        if (block.Top == table.FirstDataRow && block.Bottom == table.LastDataRow)
        {
            if (single)
                return (inside ? "" : table.Name) + (NeedsSecondPair(first) ? $"[{columns}]" : columns);
            return wide ? table.Name : $"{table.Name}[{columns}]";
        }

        var part = (block.Top, block.Bottom) switch
        {
            var (t, b) when t == box.Top && b == box.Bottom => "#All",
            var (t, b) when table.HasHeaders && t == box.Top && b == box.Top => "#Headers",
            var (t, b) when table.HasTotals && t == box.Bottom && b == box.Bottom => "#Totals",
            _ => null
        };
        if (part is null)
            return null;
        return wide ? $"{table.Name}[{part}]" : $"{table.Name}[[{part}],{columns}]";
    }

    private static bool IsSimple(string name) => name.All(c => char.IsLetterOrDigit(c) || c == '_');

    private static bool NeedsSecondPair(string name) => name.IndexOfAny(Special.ToCharArray()) >= 0;

    private static string Escape(string name) =>
        string.Concat(name.Select(c => c is '[' or ']' or '#' or '\'' or '@' ? "'" + c : c.ToString()));

    /// <summary>
    ///     A reference to the formula's own row of a table, without the row: <c>Tbl[@Qty]</c> is
    ///     <c>Tbl[Qty]</c> in this row. Any other reference as it is.
    /// </summary>
    public static (string Text, bool ThisRow) WithoutRow(string reference)
    {
        const string ThisRowItem = "[#This Row],";
        var at = reference.IndexOf(ThisRowItem, StringComparison.OrdinalIgnoreCase);
        if (at >= 0)
            return (reference.Remove(at, ThisRowItem.Length), true);
        var open = reference.IndexOf("[@", StringComparison.Ordinal);
        if (open < 0 || reference[^1] != ']')
            return (reference, false);
        var inside = reference.Substring(open + 2, reference.Length - open - 3);
        return (reference.Substring(0, open) + (inside.Length == 0 ? "" : $"[{inside}]"), true);
    }
}
