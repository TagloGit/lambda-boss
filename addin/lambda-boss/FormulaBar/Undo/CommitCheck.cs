namespace LambdaBoss.FormulaBar.Undo;

/// <summary>
///     Whether what was meant is what Excel has: in its edit before Enter goes, and in the cell after.
///     A paste can bring nothing, or another program's text, and Excel reports a change all the same.
/// </summary>
internal static class CommitCheck
{
    public enum Verdict
    {
        /// <summary>It is there.</summary>
        Done,

        /// <summary>Something is there, and Excel may have made it of what was typed. Goes on, and is logged.</summary>
        Unsure,

        /// <summary>It isn't there. Never counts as written.</summary>
        Missing
    }

    /// <summary>Excel's edit after the paste, before Enter.</summary>
    /// <param name="edit">The edit's text; null: Excel doesn't say.</param>
    /// <param name="editBefore">The same before the paste.</param>
    /// <param name="ours">The clipboard still has our text, so the paste can't have brought another.</param>
    public static Verdict InEdit(string text, string? edit, string? editBefore, bool ours)
    {
        // Still the old text: nothing has come, however like the new one it is ("yes" made "Yes").
        if (edit is not null && editBefore is not null && IsExactly(edit, editBefore) && !IsExactly(text, edit))
            return Verdict.Missing;
        if (edit is not null && IsLike(text, edit))
            return Verdict.Done;
        return ours && edit is not { Length: 0 } ? Verdict.Unsure : Verdict.Missing;
    }

    /// <summary>The cell after Enter.</summary>
    /// <param name="now">Null: the cell is gone; a macro deleted its row, say.</param>
    /// <param name="wasInEdit">Seen in the edit before Enter: an unchanged cell then had the same in it (5.0 over 5).</param>
    public static Verdict InCell(string text, string before, string? now, bool wasInEdit)
    {
        if (now is null || (IsExactly(now, before) && !IsExactly(text, now)))
            return wasInEdit && now is not { Length: 0 } ? Verdict.Unsure : Verdict.Missing;
        if (IsLike(text, now))
            return Verdict.Done;
        return now.Length > 0 ? Verdict.Unsure : Verdict.Missing;
    }

    /// <summary>But for case, spaces and line ends, which Excel sets its own way.</summary>
    private static bool IsLike(string a, string b) =>
        string.Equals(Bare(a), Bare(b), StringComparison.OrdinalIgnoreCase);

    private static bool IsExactly(string a, string b) => Lines(a) == Lines(b);

    private static string Lines(string s) => s.Replace("\r\n", "\n").Replace('\r', '\n');

    private static string Bare(string s) => new(s.Where(c => !char.IsWhiteSpace(c)).ToArray());
}
