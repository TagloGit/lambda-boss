using LambdaBoss.FormulaBar.Editor;

namespace LambdaBoss.FormulaBar.Results;

/// <summary>What the editor held at a key press.</summary>
internal sealed record EditorAt(string Text, int SelectionStart, int SelectionLength, int Caret, SourceCell? Source);

/// <summary>
///     Which keys only close the result shown. Excel's F9 replaces the text, and Ctrl+Z or Esc brings
///     it back; ours changes nothing, so the same Ctrl+Z from habit must not undo the last typing. Pure.
/// </summary>
internal sealed class ResultClosing
{
    private EditorAt? _askedAt; // F9 was the last thing done, here
    private bool _closed; // by the key that is down now

    /// <summary>F9 was pressed.</summary>
    public void Asked(EditorAt at) => _askedAt = at;

    /// <summary>F9 was the last thing done: see <see cref="Moved" />.</summary>
    public bool IsWatching => _askedAt is not null;

    /// <summary>The text, the caret or the selection may have changed.</summary>
    public void Moved(EditorAt now)
    {
        if (_askedAt != now)
            _askedAt = null;
    }

    /// <summary>
    ///     Ctrl+Z: true when it closes the result instead of undoing. <paramref name="open" />: one that
    ///     was asked for is shown or on its way.
    /// </summary>
    public bool OnUndo(bool open, bool repeat) => Press(open && IsWatching, repeat);

    /// <summary>Esc: true when it closes the result instead of ending the edit.</summary>
    public bool OnEscape(bool open, bool repeat) => Press(open, repeat);

    // Held down, the key that closed the result does nothing more, and one that closed something else stops at it.
    private bool Press(bool closes, bool repeat)
    {
        if (repeat)
            return _closed || closes;
        _closed = closes;
        if (closes)
            _askedAt = null;
        return closes;
    }
}
