namespace LambdaBoss.FormulaBar.OnSheet;

/// <summary>A reference in the text and its colour, by number.</summary>
internal sealed record ColouredReference(SheetRef Reference, int Colour);

/// <summary>
///     Which colour each reference takes, as Excel does it: in the order they come, the same cells
///     the same colour, round again after the last. References to a sheet that isn't on view have none. Pure.
/// </summary>
internal static class RangeColours
{
    /// <summary>Two references with the same key are the same cells.</summary>
    public static string KeyOf(SheetRef r) =>
        (r.Prefix + r.Address + (r.Spill ? "#" : "")).Replace("$", "").ToUpperInvariant();

    /// <summary>The workbook and sheet a prefix names: <c>'[Book 1.xlsx]My Sheet'!</c>. Null for what it leaves out.</summary>
    public static (string? Book, string? Sheet) SheetOf(string prefix)
    {
        var name = prefix.TrimEnd('!');
        if (name.Length == 0)
            return (null, null);
        if (name.Length > 1 && name[0] == '\'' && name[^1] == '\'')
            name = name.Substring(1, name.Length - 2).Replace("''", "'");
        var close = name.IndexOf(']');
        return name[0] == '[' && close > 0 ? (name.Substring(1, close - 1), name.Substring(close + 1)) : (null, name);
    }

    /// <summary>Whether a cell reference in <paramref name="source" />'s formula is to this sheet.</summary>
    public static bool IsOn(SheetRef r, Editor.SourceCell source, string book, string sheet)
    {
        var (b, s) = SheetOf(r.Prefix);
        return string.Equals(b ?? source.Workbook, book, StringComparison.OrdinalIgnoreCase)
               && string.Equals(s ?? source.Sheet, sheet, StringComparison.OrdinalIgnoreCase);
    }

    /// <param name="text">The formula.</param>
    /// <param name="onView">Whether the reference is a range on the sheet on view.</param>
    /// <param name="colours">How many colours there are.</param>
    public static IReadOnlyList<ColouredReference> Assign(string text, Func<SheetRef, bool> onView, int colours)
    {
        var result = new List<ColouredReference>();
        if (!text.TrimStart().StartsWith("=", StringComparison.Ordinal))
            return result;
        var given = new Dictionary<string, int>();
        foreach (var r in ReferenceScan.FindNamed(text))
        {
            if (!onView(r))
                continue;
            var key = KeyOf(r);
            if (!given.TryGetValue(key, out var colour))
                given[key] = colour = given.Count % colours;
            result.Add(new ColouredReference(r, colour));
        }

        return result;
    }

    /// <summary>
    ///     The text's spans with each coloured reference in its range's colour. The other references
    ///     (to another sheet, or not found yet) are plain, as in Excel.
    /// </summary>
    public static IReadOnlyList<Editor.FormulaSpan> Over(IReadOnlyList<Editor.FormulaSpan> spans, IReadOnlyList<ColouredReference> ranges)
    {
        var result = new List<Editor.FormulaSpan>(spans.Count + ranges.Count);
        var r = 0;
        void AddRange()
        {
            var (reference, colour) = ranges[r++];
            result.Add(new Editor.FormulaSpan(reference.Start, reference.End - reference.Start, Editor.FormulaSpanKind.Reference) { Range = colour });
        }

        foreach (var span in spans)
        {
            while (r < ranges.Count && ranges[r].Reference.Start <= span.Start)
                AddRange();
            var covered = r > 0 && ranges[r - 1].Reference.End > span.Start;
            if (!covered && span.Kind != Editor.FormulaSpanKind.Reference)
                result.Add(span);
        }

        while (r < ranges.Count)
            AddRange();
        return result;
    }
}
