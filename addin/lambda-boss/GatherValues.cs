namespace LambdaBoss;

/// <summary>What a gathered row's cells hold now, in a few characters, for showing beside the row (#584).</summary>
internal static class GatherValues
{
    private const int Shown = 3;
    private const int LongestText = 18;

    /// <summary>
    ///     <c>4</c>, <c>"Mon"</c>, or for more than one cell its size and how it starts:
    ///     <c>10 × 2: 4, 7, 9 …</c>. Null when there is nothing plain to show.
    /// </summary>
    public static string? Describe(FormulaRef cells, ICellSource source, Func<CellRef, int, int, CellValues> read)
    {
        int rows = 1, columns = 1;
        if (cells.IsRange)
        {
            rows = cells.End!.Row - cells.Start.Row + 1;
            columns = cells.End.Column - cells.Start.Column + 1;
        }
        else if (cells.IsSpilled && source.GetSpill(cells.Start) is { } spill)
        {
            rows = spill.Rows;
            columns = spill.Columns;
        }

        if (rows < 1 || columns < 1)
            return null;
        // Only as many as are shown are read, whatever the size: along the first row, or down a single column.
        var across = columns > 1;
        var few = Math.Min(Shown, across ? columns : rows);
        var values = read(cells.Start, across ? 1 : few, across ? few : 1).Values;
        if (values == null)
            return null;
        var words = values.Cast<object?>().Select(Word).ToList();
        if (rows * (long)columns == 1)
            return words[0];
        return $"{rows} × {columns}: {string.Join(", ", words)}{(rows * (long)columns > few ? " …" : "")}";
    }

    private static string Word(object? value)
    {
        if (value == null)
            return "blank";
        if (value is string { Length: > LongestText } s)
            return "\"" + s.Substring(0, LongestText).Replace('\n', ' ').Replace('\r', ' ') + "…\"";
        return ValueLiteral.Write(new CellValues(new[,] { { value } })).Text?.Replace('\n', ' ').Replace('\r', ' ') ?? "?";
    }
}
