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
    Rows,

    /// <summary>Part of a table (<c>Tbl[Qty]</c>, <c>[@Qty]</c>) or a name that may be a range. Only from <see cref="ReferenceScan.FindNamed" />.</summary>
    Named
}

/// <summary>
///     An A1 reference in a formula. <see cref="Start" /> is where its sheet prefix begins (or the
///     address, with none) and <see cref="AddressStart" /> where the address does.
/// </summary>
internal sealed record SheetRef(int Start, int AddressStart, int End, string Prefix, string Address, SheetRefKind Kind, bool Spill)
{
    /// <summary>The address without the dots of a trimmed range (<c>A1:.B9</c>): all the cells it looks at, as the object model takes it.</summary>
    public string Cells => Kind == SheetRefKind.Named ? Address : Address.Replace(".", "");
}

/// <summary>
///     Finds the A1 references in formula text, also unfinished text. Skips strings, function names,
///     table columns in square brackets and names that only contain a cell-like part. Pure.
/// </summary>
internal static class ReferenceScan
{
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
    private const string NotAfter = @"(?![A-Za-z0-9_\\(!\[]|\.(?!:))"; // the dot of A1.:B9 is the operator's

    private static readonly Regex Cell = new(@"\G\$?([A-Z]{1,3})\$?([1-9]\d{0,6})" + NotAfter, Options);
    private static readonly Regex Columns = new(@"\G\$?([A-Z]{1,3})\.?:\.?\$?([A-Z]{1,3})" + NotAfter, Options);
    private static readonly Regex Rows = new(@"\G\$?([1-9]\d{0,6})\.?:\.?\$?([1-9]\d{0,6})" + NotAfter, Options);

    public static IReadOnlyList<SheetRef> Find(string text) => Find(text, named: false);

    /// <summary>The A1 references, and the table parts and names besides them: what may be a range on a sheet.</summary>
    public static IReadOnlyList<SheetRef> FindNamed(string text) => Find(text, named: true);

    private static IReadOnlyList<SheetRef> Find(string text, bool named)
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
                else if (named)
                {
                    found.Add(Named(text, start, start, i));
                }

                continue;
            }

            if (!IsNameChar(c) || IsTrimDot(text, i))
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
                continue;
            }

            if (end < text.Length && text[end] == '[')
                end = SkipBrackets(text, end);
            if (named && (char.IsLetter(c) || c is '_' or '\\') && !(end < text.Length && text[end] == '('))
                found.Add(Named(text, prefixStart >= 0 ? prefixStart : i, i, end));
            i = end;
            prefixStart = -1;
        }

        return found;
    }

    private static SheetRef Named(string text, int start, int nameStart, int end) =>
        new(start, nameStart, end, text.Substring(start, nameStart - start), text.Substring(nameStart, end - nameStart), SheetRefKind.Named, false);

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

        if (RangeAt(text, end) is > 0 and var range && CellAt(text, end + range) is { } second)
            end += range + second;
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

    /// <summary>A dot that belongs to the range operator beside it, not to a name: <c>A1.:B9</c>, <c>A1:.B9</c>.</summary>
    internal static bool IsTrimDot(string text, int i) =>
        text[i] == '.' && ((i + 1 < text.Length && text[i + 1] == ':') || (i > 0 && text[i - 1] == ':'));

    /// <summary>The length of the range operator at <paramref name="i" />, with its dots; 0: none.</summary>
    internal static int RangeAt(string text, int i)
    {
        var colon = i < text.Length && text[i] == '.' ? i + 1 : i;
        if (colon >= text.Length || text[colon] != ':')
            return 0;
        return colon + 1 - i + (colon + 1 < text.Length && text[colon + 1] == '.' ? 1 : 0);
    }

    private static int NameEnd(string text, int i)
    {
        while (i < text.Length && IsNameChar(text[i]) && !IsTrimDot(text, i))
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
