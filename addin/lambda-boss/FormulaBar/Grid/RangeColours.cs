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
}
