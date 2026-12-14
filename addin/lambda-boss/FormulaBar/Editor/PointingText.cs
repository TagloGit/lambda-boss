using System.Text.RegularExpressions;

namespace LambdaBoss.FormulaBar.Editor;

/// <summary>A reference the overlay inserted by pointing: where it is in the text, and what it was.</summary>
internal sealed record PointedReference(int Start, string Text)
{
    public int End => Start + Text.Length;
}

/// <summary>The editor's text and caret after a pointing insertion.</summary>
internal sealed record PointingResult(string Text, int Caret, PointedReference Inserted);

/// <summary>
///     Pointing without Excel's edit mode (spec 0023, P3): while the overlay edits, a selection made on
///     the sheet becomes a reference typed at the caret. Pure: the text work and the address
///     formatting, no Excel.
/// </summary>
internal static class PointingText
{
    private static readonly Regex PlainSheet = new(@"^[A-Za-z_\\][A-Za-z0-9_.]*$", RegexOptions.CultureInvariant);
    private static readonly Regex LooksLikeA1 = new(@"^[A-Za-z]{1,3}\d+$", RegexOptions.CultureInvariant);
    private static readonly Regex LooksLikeR1C1 = new(@"^[Rr]\d*([Cc]\d*)?$|^[Cc]\d*$", RegexOptions.CultureInvariant);

    /// <summary>
    ///     The reference to type for a selection: <paramref name="address"/> as Excel gives it
    ///     (relative A1, areas separated by commas), qualified with the sheet when it isn't the
    ///     source cell's sheet, and with the workbook when it isn't the source cell's workbook.
    /// </summary>
    public static string FormatReference(string address, string targetBook, string targetSheet,
        string sourceBook, string sourceSheet)
    {
        var sameBook = string.Equals(targetBook, sourceBook, StringComparison.OrdinalIgnoreCase);
        var sameSheet = sameBook && string.Equals(targetSheet, sourceSheet, StringComparison.OrdinalIgnoreCase);
        if (sameSheet)
            return address;

        var prefix = Qualifier(sameBook ? null : targetBook, targetSheet);
        return string.Join(",", address.Split(',').Select(area => prefix + area.Trim()));
    }

    /// <summary><c>Sheet1!</c>, <c>'My Sheet'!</c>, <c>[Book2.xlsx]Sheet1!</c> or <c>'[Book 2.xlsx]Sheet 1'!</c>.</summary>
    internal static string Qualifier(string? book, string sheet)
    {
        var needsQuotes = NeedsQuotes(sheet) || (book is not null && NeedsQuotes(Path.GetFileNameWithoutExtension(book)));
        var name = book is null ? sheet : $"[{book}]{sheet}";
        return needsQuotes ? $"'{name.Replace("'", "''")}'!" : name + "!";
    }

    /// <summary>A sheet name Excel quotes: not a plain identifier, or one that reads as a cell address.</summary>
    internal static bool NeedsQuotes(string name) =>
        !PlainSheet.IsMatch(name) || LooksLikeA1.IsMatch(name) || LooksLikeR1C1.IsMatch(name);

    /// <summary>
    ///     Types <paramref name="reference"/> at the caret. When the text just before the caret is
    ///     still the reference the last pointing inserted (<paramref name="last"/>), it is replaced, so
    ///     clicking again or dragging a range changes the reference instead of adding another, as
    ///     Excel does. Otherwise the selection (if any) is replaced, or the reference is inserted.
    /// </summary>
    public static PointingResult Insert(string text, int caret, int selectionStart, int selectionLength,
        PointedReference? last, string reference)
    {
        caret = Math.Max(0, Math.Min(caret, text.Length));
        int start, length;
        if (last is not null && caret == last.End && last.End <= text.Length
            && string.CompareOrdinal(text, last.Start, last.Text, 0, last.Text.Length) == 0)
        {
            start = last.Start;
            length = last.Text.Length;
        }
        else if (selectionLength > 0 && selectionStart >= 0 && selectionStart + selectionLength <= text.Length)
        {
            start = selectionStart;
            length = selectionLength;
        }
        else
        {
            start = caret;
            length = 0;
        }

        var newText = text.Substring(0, start) + reference + text.Substring(start + length);
        var inserted = new PointedReference(start, reference);
        return new PointingResult(newText, inserted.End, inserted);
    }
}
