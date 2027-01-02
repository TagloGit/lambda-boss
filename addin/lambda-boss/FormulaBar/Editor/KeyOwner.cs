namespace LambdaBoss.FormulaBar.Editor;

/// <summary>Who gets a key that comes to Excel's thread while a formula is open in the overlay.</summary>
internal enum KeyOwner
{
    /// <summary>It belongs to the formula.</summary>
    Editor,

    /// <summary>A dialog, the ribbon, the Name Box: the user is typing there.</summary>
    Excel,

    /// <summary>The formula's, but it can't be put in its place any more: lost, and the user is told.</summary>
    Nobody
}

internal static class KeyOwners
{
    /// <summary>
    ///     The keyboard can go to the overlay between Windows giving Excel the key and our looking. Left to
    ///     Excel it would begin an edit of the cell there, and replace what is in it without a word.
    /// </summary>
    /// <param name="onGrid">The sheet has the focus, or nothing for a moment.</param>
    /// <param name="onEditor">The overlay has it by now, or no window at all is in front.</param>
    /// <param name="isCaughtUp">The overlay has taken every key typed before. Else this one would go in front of those.</param>
    public static KeyOwner Of(bool onGrid, bool onEditor, bool isCaughtUp) =>
        onGrid ? KeyOwner.Editor
        : !onEditor ? KeyOwner.Excel
        : isCaughtUp ? KeyOwner.Editor
        : KeyOwner.Nobody;
}
