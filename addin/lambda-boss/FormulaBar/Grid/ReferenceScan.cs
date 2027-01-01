using System.Text.RegularExpressions;

using LambdaBoss.FormulaBar.Editor;

namespace LambdaBoss.FormulaBar.OnSheet;

internal enum SheetRefKind
{
    /// <summary>A cell or a range of cells: <c>B2</c>, <c>B2:C5</c>, <c>B2#</c>.</summary>
    Cells,

    /// <summary>Whole columns: <c>B:C</c>.</summary>
    Columns,

    /// <summary>Whole rows: <c>2:5</c>.</summary>
    Rows
}

/// <summary>
///     An A1 reference in a formula. <see cref="Start" /> is where its sheet prefix begins (or the
///     address, with none) and <see cref="AddressStart" /> where the address does.
/// </summary>
internal sealed record SheetRef(int Start, int AddressStart, int End, string Prefix, string Address, SheetRefKind Kind, bool Spill);

/// <summary>
///     Finds the A1 references in formula text, also unfinished text. Skips strings, function names,
///     table columns in square brackets and names that only contain a cell-like part. Pure.
/// </summary>
internal static class ReferenceScan
{
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
    private const string NotAfter = @"(?![A-Za-z0-9_.\\(!\[])";

    private static readonly Regex Cell = new(@"\G\$?([A-Z]{1,3})\$?([1-9]\d{0,6})" + NotAfter, Options);
    private static readonly Regex Columns = new(@"\G\$?([A-Z]{1,3}):\$?([A-Z]{1,3})" + NotAfter, Options);
    private static readonly Regex Rows = new(@"\G\$?([1-9]\d{0,6}):\$?([1-9]\d{0,6})" + NotAfter, Options);

    public static IReadOnlyList<SheetRef> Find(string text)
    {
        var found = new List<SheetRef>();
        var i = 0;
        var prefixStart = -1;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '"')
            {
                i = SkipQuoted(text, i, '"');
                prefixStart = -1;
                continue;
            }

            if (c == '\'')
            {
                var start = i;
                i = SkipQuoted(text, i, '\'');
                prefixStart = -1;
                if (i < text.Length && text[i] == '!')
                {
                    prefixStart = start;
                    i++;
                }

                continue;
            }

            if (c == '[')
            {
                // [Book.xlsx]Sheet1! starts a prefix; a table's [Column] doesn't.
                var start = i;
                i = SkipBrackets(text, i);
                var sheetEnd = NameEnd(text, i);
                prefixStart = -1;
                if (sheetEnd > i && sheetEnd < text.Length && text[sheetEnd] == '!')
                {
                    prefixStart = start;
                    i = sheetEnd + 1;
                }

                continue;
            }

            if (!IsNameChar(c))
            {
                i++;
                prefixStart = -1;
                continue;
            }

            if (TryReference(text, i, prefixStart, out var reference))
            {
                found.Add(reference!);
                i = reference!.End;
                prefixStart = -1;
                continue;
            }

            var end = NameEnd(text, i);
            if (end < text.Length && text[end] == '!')
            {
                prefixStart = i;
                i = end + 1;
            }
            else
            {
                i = end;
                prefixStart = -1;
            }
        }

        return found;
    }

    private static bool TryReference(string text, int i, int prefixStart, out SheetRef? reference)
    {
        reference = null;
        var start = prefixStart >= 0 ? prefixStart : i;
        var prefix = text.Substring(start, i - start);
        var columns = Columns.Match(text, i);
        if (columns.Success && IsColumn(columns.Groups[1].Value) && IsColumn(columns.Groups[2].Value))
        {
            reference = new SheetRef(start, i, i + columns.Length, prefix, columns.Value, SheetRefKind.Columns, false);
            return true;
        }

        var rows = Rows.Match(text, i);
        if (rows.Success && IsRow(rows.Groups[1].Value) && IsRow(rows.Groups[2].Value))
        {
            reference = new SheetRef(start, i, i + rows.Length, prefix, rows.Value, SheetRefKind.Rows, false);
            return true;
        }

        if (CellAt(text, i) is not { } length)
            return false;
        var end = i + length;
        if (end < text.Length && text[end] == '#')
        {
            reference = new SheetRef(start, i, end + 1, prefix, text.Substring(i, length), SheetRefKind.Cells, true);
            return true;
        }

        if (end + 1 < text.Length && text[end] == ':' && CellAt(text, end + 1) is { } second)
            end += 1 + second;
        reference = new SheetRef(start, i, end, prefix, text.Substring(i, end - i), SheetRefKind.Cells, false);
        return true;
    }

    /// <summary>The length of the cell address at <paramref name="i" />, or null.</summary>
    internal static int? CellAt(string text, int i)
    {
        var m = Cell.Match(text, i);
        return m.Success && IsColumn(m.Groups[1].Value) && IsRow(m.Groups[2].Value) ? m.Length : null;
    }

    private static bool IsColumn(string letters) => CellNames.ColumnNumber(letters) <= EnterSteps.SheetColumns;

    private static bool IsRow(string digits) => int.Parse(digits) <= EnterSteps.SheetRows;

    internal static bool IsNameChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '.' or '$' or '\\' or '?';

    private static int NameEnd(string text, int i)
    {
        while (i < text.Length && IsNameChar(text[i]))
            i++;
        return i;
    }

    /// <summary>Past the closing quote (a doubled quote is part of the text), or the end.</summary>
    internal static int SkipQuoted(string text, int i, char quote)
    {
        for (i++; i < text.Length; i++)
        {
            if (text[i] != quote)
                continue;
            if (i + 1 < text.Length && text[i + 1] == quote)
                i++;
            else
                return i + 1;
        }

        return text.Length;
    }

    /// <summary>Past the matching <c>]</c> (an apostrophe escapes the next character), or the end.</summary>
    internal static int SkipBrackets(string text, int i)
    {
        var depth = 0;
        for (; i < text.Length; i++)
        {
            if (text[i] == '\'')
                i++;
            else if (text[i] == '[')
                depth++;
            else if (text[i] == ']' && --depth == 0)
                return i + 1;
        }

        return text.Length;
    }
}

/// <summary>Row and column numbers to A1 and back. Pure.</summary>
internal static class CellNames
{
    public static int ColumnNumber(string letters)
    {
        var n = 0;
        foreach (var c in letters)
            n = n * 26 + (char.ToUpperInvariant(c) - 'A' + 1);
        return n;
    }

    public static string ColumnLetters(int column)
    {
        var s = "";
        for (; column > 0; column = (column - 1) / 26)
            s = (char)('A' + (column - 1) % 26) + s;
        return s;
    }

    public static (int Row, int Column) Parse(string cell)
    {
        var letters = new string(cell.Where(char.IsLetter).ToArray());
        var digits = new string(cell.Where(char.IsDigit).ToArray());
        return (int.Parse(digits), ColumnNumber(letters));
    }

    /// <summary>A block as Excel writes it: <c>B2</c>, <c>B2:C5</c>, whole columns <c>B:C</c>, whole rows <c>2:5</c>.</summary>
    public static string Address(CellBox box, bool absolute)
    {
        var d = absolute ? "$" : "";
        string Col(int c) => d + ColumnLetters(c);
        string Row(int r) => d + r;
        if (box.Left == 1 && box.Right == EnterSteps.SheetColumns)
            return $"{Row(box.Top)}:{Row(box.Bottom)}";
        if (box.Top == 1 && box.Bottom == EnterSteps.SheetRows)
            return $"{Col(box.Left)}:{Col(box.Right)}";
        var first = Col(box.Left) + Row(box.Top);
        return box.Rows == 1 && box.Columns == 1 ? first : $"{first}:{Col(box.Right)}{Row(box.Bottom)}";
    }
}
