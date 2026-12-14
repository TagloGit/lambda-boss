namespace LambdaBoss;

internal enum NameReferenceKind
{
    Spill,
    TableColumn,
    TableColumnWithHeader,
    Table,
    Fixed
}

/// <summary>One reference a name can be given, with the warning that goes with it (or null).</summary>
internal sealed record NameReferenceOption(string RefersTo, NameReferenceKind Kind, string? Warning = null)
{
    /// <summary>How the naming box labels it.</summary>
    public string KindLabel => Label(Kind);

    public static string Label(NameReferenceKind kind) => kind switch
    {
        NameReferenceKind.Spill => "spill",
        NameReferenceKind.TableColumn => "Table column",
        NameReferenceKind.TableColumnWithHeader => "Table column with header",
        NameReferenceKind.Table => "Table",
        _ => "fixed"
    };
}

/// <summary>
///     The reference a name of the selection gets (spec 0022, job 1). Every match is offered,
///     dynamic first and the fixed range last, so Tab can cycle them:
///     <list type="bullet">
///         <item>a spill's anchor alone, or exactly its rectangle: <c>=Sheet!$A$1#</c>;</item>
///         <item>a whole Table column's data body: <c>=Table[Column]</c>;</item>
///         <item>a whole Table column, header and body: <c>=Table[[#All],[Column]]</c>;</item>
///         <item>a whole Table's data body: <c>=Table</c>;</item>
///         <item>always, last: the fixed range as the Name Box writes it, <c>=Sheet!$A$1:$B$9</c>.</item>
///     </list>
///     Several areas get the fixed reference only. The fixed range carries a warning when the
///     selection covers part of a spill or Table, or (a column of two or more rows with nothing
///     dynamic on offer) when data continues below it: the <c>downs</c> case.
/// </summary>
internal static class NameReferenceRules
{
    public static IReadOnlyList<NameReferenceOption> Options(NameSelection s)
    {
        var prefix = A1.SheetPrefix(s.Sheet);
        var fixedRef = "=" + string.Join(",", s.Areas.Select(a => prefix + a.Address()));
        if (s.Areas.Count != 1)
            return new[] { new NameReferenceOption(fixedRef, NameReferenceKind.Fixed) };

        var r = s.Rect;
        var options = new List<NameReferenceOption>();
        var warnings = new List<string>();

        if (s.Spill is { } spill)
        {
            if (r == spill.Anchor || r == spill.Rect)
                options.Add(new NameReferenceOption($"={prefix}{spill.Anchor.Address()}#", NameReferenceKind.Spill));
            else if (r.Intersects(spill.Rect))
                warnings.Add($"Covers part of the spill {spill.Anchor.Address(false)}# ({spill.Rect.Address(false)}).");
        }

        if (s.Table is { } table)
        {
            var before = options.Count;
            if (table.DataBody is { } body)
            {
                foreach (var col in table.Columns)
                {
                    if (r == new CellRect(body.Row, col.Column, body.Rows, 1))
                        options.Add(new NameReferenceOption($"={table.Name}{ColumnRef(col.Name)}", NameReferenceKind.TableColumn));
                    else if (table.Header is { } header && r.Column == col.Column && r.Columns == 1 && r.Row == header.Row)
                    {
                        var allEnd = (table.Totals ?? body).LastRow;
                        if (r.LastRow == allEnd)
                            options.Add(new NameReferenceOption($"={table.Name}[[#All],[{Escape(col.Name)}]]",
                                NameReferenceKind.TableColumnWithHeader));
                        else if (r.LastRow == body.LastRow)
                            options.Add(new NameReferenceOption($"={table.Name}[[#Headers],[#Data],[{Escape(col.Name)}]]",
                                NameReferenceKind.TableColumnWithHeader));
                    }
                }

                if (r == body && options.Count == before)
                    options.Add(new NameReferenceOption($"={table.Name}", NameReferenceKind.Table));
            }

            if (options.Count == before && table.Whole is { } whole && r.Intersects(whole) && !r.Contains(whole))
                warnings.Add($"Covers part of Table {table.Name}.");
        }

        if (options.Count == 0 && r.Rows >= 2 && s.DataBelow is { } below)
            warnings.Add($"{below.Address(false)} below isn't in the name.");

        options.Add(new NameReferenceOption(fixedRef, NameReferenceKind.Fixed,
            warnings.Count == 0 ? null : string.Join(" ", warnings)));
        return options;
    }

    /// <summary>
    ///     <c>[Down]</c>, or <c>[[Net $]]</c> when the column name has characters a single bracket
    ///     can't hold.
    /// </summary>
    internal static string ColumnRef(string column)
    {
        var plain = column.Length > 0 && column.All(c => char.IsLetterOrDigit(c) || c is '_' or ' ')
                    && column[0] != ' ' && column[^1] != ' ';
        return plain ? $"[{column}]" : $"[[{Escape(column)}]]";
    }

    /// <summary>A column name inside a structured reference: <c>' [ ] #</c> take a leading <c>'</c>.</summary>
    internal static string Escape(string column)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var c in column)
        {
            if (c is '\'' or '[' or ']' or '#')
                sb.Append('\'');
            sb.Append(c);
        }

        return sb.ToString();
    }
}
