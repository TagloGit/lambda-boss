namespace LambdaBoss.FormulaBar.Undo;

/// <summary>
///     The user saves while the formula is still in the bar. Excel's own bar enters it first; ours can't in
///     the middle of a save. So that save is called off once, the formula entered, and the user asked to save
///     again: what kind of save it was, and under which name, Excel doesn't tell. We save ourselves only for
///     Ctrl+S in the bar. Pure.
/// </summary>
internal sealed class SaveHold
{
    public const string NotSaved = "The workbook isn't saved yet.";

    /// <summary>Excel saves right after the click or key that asks for it. Without one, something else saves.</summary>
    public const int ActMs = 1000;

    private int? _told;
    private int? _closingWith;
    private bool _isHeld;
    private string? _toSave;

    /// <summary>Whether to call this save off.</summary>
    /// <param name="mayHold">False for AutoSave, a macro and the end of the session: those have to save.</param>
    /// <param name="goingIn">The formula is on its way: a second save waits for it too, up to <see cref="CloseHold.LongestMs" />.</param>
    /// <param name="actedAt">When the user last clicked or pressed a key in Excel.</param>
    /// <param name="typedAt">When the formula last changed: the message was about what stood there then.</param>
    /// <param name="isRepeat">The key is just held down.</param>
    public bool Holds(bool mayHold, bool goingIn, int actedAt, int typedAt, bool isRepeat, int now)
    {
        if (!mayHold || unchecked(now - actedAt) > ActMs || _closingWith == typedAt)
            return false;
        if (_told is not { } told || unchecked(typedAt - told) > 0)
            _told = told = now;
        if (unchecked(now - told) >= (goingIn || isRepeat ? CloseHold.LongestMs : CloseHold.SeenMs))
            return false;
        return _isHeld = true;
    }

    /// <summary>Ctrl+S in the bar: this workbook is to be saved once the formula is in.</summary>
    public void Ask(string workbook) => _toSave = workbook;

    /// <summary>
    ///     A commit has ended. What to save now, and whether a save of the user's was called off for it. After
    ///     a refusal the next one goes through.
    /// </summary>
    public (string? ToSave, bool WasHeld) End(bool isIn)
    {
        var end = (_toSave, _isHeld);
        _toSave = null;
        _isHeld = false;
        if (isIn)
            _told = null;
        return end;
    }

    /// <summary>The workbook closes with the formula given up: the save Excel offers then is without it.</summary>
    public void NoteClosing(int typedAt) => _closingWith = typedAt;

    /// <summary>Another edit began: what was called off before that was about the last one.</summary>
    public void NoteNewEdit(int beganAt)
    {
        if (_told is not { } told || unchecked(beganAt - told) > 0)
            Forget();
    }

    public void Forget()
    {
        _told = _closingWith = null;
        _isHeld = false;
        _toSave = null;
    }
}
