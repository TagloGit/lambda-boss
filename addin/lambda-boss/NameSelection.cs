using System.Text;

namespace LambdaBoss;

/// <summary>A rectangle of cells, 1-based (spec 0022).</summary>
internal readonly record struct CellRect(int Row, int Column, int Rows, int Columns)
{
    public const int MaxRow = 1048576;
    public const int MaxColumn = 16384;

    public int LastRow => Row + Rows - 1;
    public int LastColumn => Column + Columns - 1;
    public bool IsCell => Rows == 1 && Columns == 1;

    /// <summary>The top-left cell.</summary>
    public CellRect TopLeft => new(Row, Column, 1, 1);

    public bool Contains(CellRect o) =>
        o.Row >= Row && o.LastRow <= LastRow && o.Column >= Column && o.LastColumn <= LastColumn;

    public bool Intersects(CellRect o) =>
        o.Row <= LastRow && o.LastRow >= Row && o.Column <= LastColumn && o.LastColumn >= Column;

    /// <summary>
    ///     As the Name Box writes it: <c>$A$1</c>, <c>$A$1:$B$9</c>, a whole column <c>$A:$B</c>,
    ///     a whole row <c>$1:$3</c>. <paramref name="absolute" /> false drops the dollars.
    /// </summary>
    public string Address(bool absolute = true)
    {
        var d = absolute ? "$" : "";
        if (Row == 1 && Rows == MaxRow)
            return $"{d}{A1.ColumnLetters(Column)}:{d}{A1.ColumnLetters(LastColumn)}";
        if (Column == 1 && Columns == MaxColumn)
            return $"{d}{Row}:{d}{LastRow}";
        var first = $"{d}{A1.ColumnLetters(Column)}{d}{Row}";
        return IsCell ? first : $"{first}:{d}{A1.ColumnLetters(LastColumn)}{d}{LastRow}";
    }

    public override string ToString() => Address(false);
}

/// <summary>A spill's rectangle; its anchor is the top-left cell.</summary>
internal sealed record SelectionSpill(CellRect Rect)
{
    public CellRect Anchor => Rect.TopLeft;
}

/// <summary>One column of a Table: its name and its sheet column.</summary>
internal sealed record TableColumnInfo(string Name, int Column);

/// <summary>
///     The Table a selection touches: the header row, data body and totals row (each null when the
///     Table has none) and its columns.
/// </summary>
internal sealed record TableInfo(
    string Name,
    CellRect? Header,
    CellRect? DataBody,
    CellRect? Totals,
    IReadOnlyList<TableColumnInfo> Columns)
{
    /// <summary>The whole Table: header, body and totals.</summary>
    public CellRect? Whole
    {
        get
        {
            var parts = new[] { Header, DataBody, Totals }.Where(p => p is not null).Select(p => p!.Value).ToList();
            if (parts.Count == 0)
                return null;
            var top = parts.Min(p => p.Row);
            var bottom = parts.Max(p => p.LastRow);
            var left = parts.Min(p => p.Column);
            var right = parts.Max(p => p.LastColumn);
            return new CellRect(top, left, bottom - top + 1, right - left + 1);
        }
    }
}

/// <summary>
///     What Ctrl+Shift+N and the Name Box guard know about a selection (spec 0022), read from
///     Excel by <c>NameSelectionReader</c> and kept free of Excel types so the rules can be tested.
/// </summary>
internal sealed record NameSelection
{
    public NameSelection(string sheet, params CellRect[] areas)
    {
        if (areas.Length == 0)
            throw new ArgumentException("A selection has at least one area.", nameof(areas));
        Sheet = sheet;
        Areas = areas;
    }

    /// <summary>The sheet's name, unquoted.</summary>
    public string Sheet { get; init; }

    /// <summary>The selection's areas (more than one when Ctrl-selected).</summary>
    public IReadOnlyList<CellRect> Areas { get; init; }

    /// <summary>The first area: the rectangle the rules look at.</summary>
    public CellRect Rect => Areas[0];

    /// <summary>The spill the selection's top-left (or bottom-right) cell is in, if any.</summary>
    public SelectionSpill? Spill { get; init; }

    /// <summary>The Table the selection touches, if any.</summary>
    public TableInfo? Table { get; init; }

    /// <summary>
    ///     The non-empty cells directly below the selection's columns (the rows from just under the
    ///     selection to the last row of data in any of its columns), or null.
    /// </summary>
    public CellRect? DataBelow { get; init; }

    /// <summary>The values of up to three cells above the top-left cell, nearest first (null = empty).</summary>
    public IReadOnlyList<object?> Above { get; init; } = Array.Empty<object?>();

    /// <summary>The first values of a selected column of several cells, top first.</summary>
    public IReadOnlyList<object?> Inside { get; init; } = Array.Empty<object?>();

    /// <summary>The value of the cell left of the top-left cell (null = empty).</summary>
    public object? Left { get; init; }
}

/// <summary>A1-notation helpers for names (spec 0022).</summary>
internal static class A1
{
    public static string ColumnLetters(int column)
    {
        var sb = new StringBuilder();
        while (column > 0)
        {
            var m = (column - 1) % 26;
            sb.Insert(0, (char)('A' + m));
            column = (column - 1) / 26;
        }

        return sb.ToString();
    }

    /// <summary>The column number of letters such as <c>XFD</c>, or 0 when they aren't letters.</summary>
    public static int ColumnNumber(string letters)
    {
        var n = 0;
        foreach (var ch in letters)
        {
            var c = char.ToUpperInvariant(ch);
            if (c is < 'A' or > 'Z')
                return 0;
            n = n * 26 + (c - 'A' + 1);
            if (n > CellRect.MaxColumn * 26)
                return int.MaxValue; // far past XFD: stop before it overflows
        }

        return n;
    }

    /// <summary>
    ///     The sheet name as a reference writes it: quoted (<c>'My Sheet'</c>, quotes doubled) when it
    ///     isn't a plain identifier or could be read as a cell.
    /// </summary>
    public static string QuoteSheet(string sheet)
    {
        var plain = sheet.Length > 0
                    && (char.IsLetter(sheet[0]) || sheet[0] == '_')
                    && sheet.All(c => char.IsLetterOrDigit(c) || c is '_' or '.')
                    && !NameDefinitionRules.IsCellLike(sheet);
        return plain ? sheet : "'" + sheet.Replace("'", "''") + "'";
    }

    /// <summary><c>Sheet!</c> or <c>'My Sheet'!</c>.</summary>
    public static string SheetPrefix(string sheet) => QuoteSheet(sheet) + "!";

    /// <summary>
    ///     Splits a name as <c>Name.Name</c> gives it (<c>downs</c>, <c>Sheet1!downs</c>,
    ///     <c>'My Sheet'!downs</c>) into its sheet (null for workbook scope, unquoted) and its name.
    /// </summary>
    public static (string? Sheet, string Local) SplitNameKey(string fullName)
    {
        var bang = fullName.LastIndexOf('!');
        if (bang < 0)
            return (null, fullName);
        return (Unquote(fullName[..bang]), fullName[(bang + 1)..]);
    }

    private static string Unquote(string sheet) =>
        sheet.Length >= 2 && sheet[0] == '\'' && sheet[^1] == '\''
            ? sheet[1..^1].Replace("''", "'")
            : sheet;

    /// <summary>
    ///     Reads a plain range RefersTo such as <c>=Case!$A$1:$A$10</c>, <c>='My Sheet'!$B$2</c>,
    ///     <c>=Case!$A:$A</c> or a multi-area <c>=S!$A$1,S!$C$3</c>. False for anything else (a
    ///     formula, a constant, a spill <c>#</c>, a structured reference, another workbook), and when
    ///     the areas are on different sheets.
    /// </summary>
    public static bool TryParseRefersTo(string? refersTo, out string sheet, out IReadOnlyList<CellRect> areas)
    {
        sheet = "";
        areas = Array.Empty<CellRect>();
        if (string.IsNullOrWhiteSpace(refersTo))
            return false;
        var text = refersTo!.Trim();
        if (!text.StartsWith("=", StringComparison.Ordinal))
            return false;
        text = text[1..];

        var list = new List<CellRect>();
        string? common = null;
        var i = 0;
        while (i < text.Length)
        {
            // Sheet: 'quoted' or bare up to '!'.
            string sh;
            if (text[i] == '\'')
            {
                var sb = new StringBuilder();
                i++;
                while (true)
                {
                    if (i >= text.Length)
                        return false;
                    if (text[i] == '\'')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '\'')
                        {
                            sb.Append('\'');
                            i += 2;
                            continue;
                        }

                        i++;
                        break;
                    }

                    sb.Append(text[i++]);
                }

                sh = sb.ToString();
                if (i >= text.Length || text[i] != '!')
                    return false;
                i++;
            }
            else
            {
                var bang = text.IndexOf('!', i);
                if (bang < 0)
                    return false;
                sh = text[i..bang];
                if (sh.Length == 0 || sh.Any(c => c is '[' or ']' or ',' or '(' or ')' or ' '))
                    return false;
                i = bang + 1;
            }

            var comma = text.IndexOf(',', i);
            var end = comma < 0 ? text.Length : comma;
            if (!TryParseRange(text[i..end], out var rect))
                return false;
            if (common is null)
                common = sh;
            else if (!string.Equals(common, sh, StringComparison.OrdinalIgnoreCase))
                return false;
            list.Add(rect);
            i = comma < 0 ? text.Length : comma + 1;
            if (comma >= 0 && i >= text.Length)
                return false;
        }

        if (common is null || list.Count == 0)
            return false;
        sheet = common;
        areas = list;
        return true;
    }

    /// <summary><c>$A$1</c>, <c>A1:B9</c>, <c>$A:$B</c>, <c>$1:$3</c>.</summary>
    public static bool TryParseRange(string text, out CellRect rect)
    {
        rect = default;
        var parts = text.Split(':');
        if (parts.Length is < 1 or > 2)
            return false;
        if (parts.Length == 1)
        {
            if (!TryParseCell(parts[0], out var r, out var c) || r == 0 || c == 0)
                return false;
            rect = new CellRect(r, c, 1, 1);
            return true;
        }

        if (!TryParseCell(parts[0], out var r1, out var c1) || !TryParseCell(parts[1], out var r2, out var c2))
            return false;
        // A whole column has no rows, a whole row no column; both ends must agree.
        if (r1 == 0 && r2 == 0 && c1 > 0 && c2 > 0)
        {
            r1 = 1;
            r2 = CellRect.MaxRow;
        }
        else if (c1 == 0 && c2 == 0 && r1 > 0 && r2 > 0)
        {
            c1 = 1;
            c2 = CellRect.MaxColumn;
        }
        else if (r1 == 0 || r2 == 0 || c1 == 0 || c2 == 0)
            return false;

        var top = Math.Min(r1, r2);
        var left = Math.Min(c1, c2);
        rect = new CellRect(top, left, Math.Abs(r2 - r1) + 1, Math.Abs(c2 - c1) + 1);
        return true;
    }

    /// <summary>A cell, a column (<c>$A</c>, row 0) or a row (<c>$3</c>, column 0).</summary>
    private static bool TryParseCell(string text, out int row, out int column)
    {
        row = column = 0;
        var i = 0;
        if (i < text.Length && text[i] == '$') i++;
        var start = i;
        while (i < text.Length && char.IsLetter(text[i]) && text[i] < 128) i++;
        var letters = text[start..i];
        var dollar = false;
        if (i < text.Length && text[i] == '$' && letters.Length > 0)
        {
            dollar = true;
            i++;
        }

        var digitsStart = i;
        while (i < text.Length && char.IsDigit(text[i])) i++;
        var digits = text[digitsStart..i];
        if (i != text.Length || (letters.Length == 0 && digits.Length == 0) || (dollar && digits.Length == 0))
            return false;
        if (letters.Length > 0)
        {
            column = ColumnNumber(letters);
            if (column is < 1 or > CellRect.MaxColumn)
                return false;
        }

        if (digits.Length > 0)
        {
            if (!int.TryParse(digits, out row) || row is < 1 or > CellRect.MaxRow)
                return false;
        }

        return true;
    }
}
