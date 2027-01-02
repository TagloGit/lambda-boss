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

/// <summary>A window that has the focus or is in front.</summary>
internal enum WindowKind
{
    None,
    Sheet,
    ExcelMain,

    /// <summary>The overlay.</summary>
    Editor,

    /// <summary>Another window of the overlay's thread: options, a result, a popup.</summary>
    EditorThread,
    OtherProgram,

    /// <summary>Excel's own: a dialog, the ribbon, a pane.</summary>
    Other
}

internal static class KeyOwners
{
    /// <summary>
    ///     The focus can move between Windows giving Excel the key and our looking. Left to Excel, a key meant for
    ///     the formula would begin an edit of the cell there, and replace what is in it without a word.
    /// </summary>
    /// <param name="dialog">Excel shows one.</param>
    /// <param name="isCaughtUp">The overlay has taken every key typed before. Else this one would go in front of those.</param>
    public static KeyOwner Of(WindowKind focus, WindowKind front, bool dialog, bool isCaughtUp)
    {
        var isNowhere = focus is WindowKind.None or WindowKind.ExcelMain;
        if (focus == WindowKind.Sheet || (isNowhere && front == WindowKind.ExcelMain && !dialog))
            return KeyOwner.Editor;
        if (focus == WindowKind.Editor || front == WindowKind.Editor || (focus == WindowKind.None && front == WindowKind.None))
            return isCaughtUp ? KeyOwner.Editor : KeyOwner.Nobody;
        if (focus == WindowKind.EditorThread || front == WindowKind.EditorThread)
            return KeyOwner.Nobody;
        return isNowhere && front is WindowKind.None or WindowKind.OtherProgram && !dialog ? KeyOwner.Nobody : KeyOwner.Excel;
    }
}
