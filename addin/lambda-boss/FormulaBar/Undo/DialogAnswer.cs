namespace LambdaBoss.FormulaBar.Undo;

/// <summary>
///     A dialog comes up while a commit runs: is it Excel refusing the formula, and ours to close? Any
///     other is the user's. On the save question, a No from us would throw their work away. In doubt it
///     isn't ours. Pure.
/// </summary>
internal static class DialogAnswer
{
    public enum Act
    {
        Esc,
        No,

        /// <summary>Nothing from us, whatever becomes of it.</summary>
        Leave
    }

    /// <summary>Esc a dialog took without closing, before another way is tried.</summary>
    private const int Enough = 3;

    /// <summary>Tries in all: a dialog that isn't in front gets no key.</summary>
    private const int MaxTries = 6;

    /// <summary>
    ///     Excel refuses a formula while its own edit is still open. A save question, a macro's message or
    ///     an add-in's dialog comes when it isn't.
    /// </summary>
    /// <param name="excels">One of Excel's own message boxes, and not one that only warns.</param>
    /// <param name="editOpen">Excel says it is still editing the cell.</param>
    /// <param name="enterSent">The edit was filled, and Enter sent.</param>
    /// <param name="announced">Since the commit began Excel has said that it closes or saves a workbook.</param>
    public static bool IsRefusal(bool excels, bool editOpen, bool enterSent, bool announced) => excels && editOpen && enterSent && !announced;

    /// <summary>What to do next about a refusal.</summary>
    /// <param name="tries">How often this was asked for the dialog before.</param>
    /// <param name="escapes">How often Esc was really sent to it.</param>
    /// <param name="saidNo">It was sent a No.</param>
    /// <param name="buttons">How many it has; null when that can't be read.</param>
    public static Act Next(int tries, int escapes, bool saidNo, int? buttons) =>
        escapes < Enough
            ? tries < MaxTries ? Act.Esc : Act.Leave
            // Esc is Cancel, so a box that stays open has none. With two buttons that's Yes or No (a typo corrected).
            : buttons == 2 && !saidNo ? Act.No : Act.Leave;
}
