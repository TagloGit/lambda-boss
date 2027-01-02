using System.Globalization;

namespace LambdaBoss.FormulaBar.Undo;

/// <summary>How this Excel reads typed text (its list separator and so on).</summary>
internal sealed record TypingLocale(string ListSeparator, string DecimalSeparator, bool R1C1, bool English);

/// <summary>Whether a formula can be pasted into Excel's edit, or must be written directly. Pure.</summary>
internal static class CommitRoute
{
    /// <summary>
    ///     Why <paramref name="text" /> must be written directly, or null to go through Excel's edit.
    ///     The overlay holds a formula in its US form; pasted, Excel reads it in the user's.
    /// </summary>
    public static string? WhyDirect(string text, string commitOption, TypingLocale locale, string numberFormat)
    {
        if (commitOption == "direct")
            return "the option says so";
        if (locale.R1C1)
            return "Excel uses R1C1 references";
        if (text.StartsWith("=", StringComparison.Ordinal))
        {
            if (!locale.English)
                return "Excel's function names aren't English";
            return locale.ListSeparator != "," || locale.DecimalSeparator != "." ? "the separators aren't , and ." : null;
        }

        if (!IsNumber(text))
            return null;
        if (locale.DecimalSeparator != ".")
            return "the decimal separator isn't .";
        // 1.5 typed in a percent cell means 1.5%, but the overlay shows 150% as 1.5.
        return numberFormat.Contains("%") ? "a number in a percent cell" : null;
    }

    /// <summary>
    ///     Text to be read in the user's own way when written directly: Formula2 takes 01/02/2027 as 2 January.
    /// </summary>
    public static bool IsLocal(string text) =>
        text.Length > 0 && !text.StartsWith("=", StringComparison.Ordinal) && !IsNumber(text);

    private static bool IsNumber(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
}
