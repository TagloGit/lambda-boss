namespace LambdaBoss.FormulaBar.OnSheet;

/// <summary>What pointing at a cell does with the caret where it is.</summary>
internal enum PointSpot
{
    /// <summary>A finished value is before the caret: Excel enters the formula instead.</summary>
    Finished,

    /// <summary>A reference can go here: after an operator, a comma, an opening bracket, a space.</summary>
    Open,

    /// <summary>Inside a string or a table's square brackets: neither.</summary>
    Inside
}

/// <summary>Where a pointed reference can go (measured in Excel, #543). Pure.</summary>
internal static class PointSpots
{
    private const string Before = "=+-*/^&<>,(;{:@!";

    /// <summary>The spot at <paramref name="offset" /> (the selection's start, when there is one).</summary>
    public static PointSpot At(string text, int offset)
    {
        if (!text.TrimStart().StartsWith("=", StringComparison.Ordinal))
            return PointSpot.Finished;
        offset = Math.Min(offset, text.Length);
        for (var i = 0; i < offset;)
        {
            var c = text[i];
            var end = c switch
            {
                '"' or '\'' => ReferenceScan.SkipQuoted(text, i, c),
                '[' => ReferenceScan.SkipBrackets(text, i),
                _ => i + 1
            };
            // Past the caret, or never closed: the caret is in it.
            if (c is '"' or '\'' or '[' && (end > offset || (end == offset && !Closed(text, i, end))))
                return PointSpot.Inside;
            i = end;
        }

        if (offset == 0)
            return PointSpot.Inside; // before the =
        var previous = text[offset - 1];
        if (offset > 1 && previous == '.' && text[offset - 2] == ':')
            return PointSpot.Open; // A1:.
        return char.IsWhiteSpace(previous) || Before.IndexOf(previous) >= 0 ? PointSpot.Open : PointSpot.Finished;
    }

    /// <summary>
    ///     A name is being typed at the caret (<c>=SU</c>), where Excel's list would be open and keep
    ///     Up and Down. Not a cell, a number, or a name already closed.
    /// </summary>
    public static bool NameIsOpen(string text, int caret)
    {
        var start = caret;
        while (start > 0 && ReferenceScan.IsNameChar(text[start - 1]) && !ReferenceScan.IsTrimDot(text, start - 1))
            start--;
        return start < caret && (char.IsLetter(text[start]) || text[start] == '_')
                             && !(ReferenceScan.CellAt(text, start) is { } length && start + length == caret);
    }

    private static bool Closed(string text, int start, int end) =>
        end - start > 1 && text[end - 1] == (text[start] == '[' ? ']' : text[start]);
}
