namespace LambdaBoss.FormulaBar.Undo;

/// <summary>
///     The user saves while the formula is still in the bar. Excel's own bar enters it first. Ours can't in
///     the middle of the save, so that save is called off, the formula entered, and the workbook saved then.
///     Pure.
/// </summary>
internal sealed class SaveHold
{
    public const string NotSaved = "The workbook isn't saved yet.";

    /// <summary>Excel saves right after the click or key that asks for it. Without one, something else saves.</summary>
    public const int ActMs = 1000;

    /// <summary>A formula that takes longer to go in doesn't keep the user from saving.</summary>
    public const int LongestMs = 5000;

    /// <summary>The save to make once the formula is in.</summary>
    /// <param name="AsUi">It was Save As.</param>
    public sealed record Pending(string Workbook, bool AsUi);

    private Pending? _pending;
    private int _since;
    private int? _closingWith;
    private int? _ownSave;

    /// <summary>Whether to call this save off and enter the formula first.</summary>
    /// <param name="isOpen">A formula of this workbook is in the bar or on its way, and its cell doesn't have it.</param>
    /// <param name="autoSaves">AutoSave is on: it saves again once the formula is in, and may never be held up.</param>
    /// <param name="byMacro">What a macro saves has to be saved.</param>
    /// <param name="actedAt">When the user last clicked or pressed a key in Excel.</param>
    /// <param name="typedAt">When the formula last changed.</param>
    public bool Holds(bool isOpen, bool autoSaves, bool byMacro, bool endsSession, int actedAt, int typedAt, int now)
    {
        if (!isOpen || autoSaves || byMacro || endsSession || unchecked(now - actedAt) > ActMs || _closingWith == typedAt)
            return false;
        return _pending is null || unchecked(now - _since) < LongestMs;
    }

    /// <summary>To be saved once the formula is in.</summary>
    public void Ask(string workbook, bool asUi, int now)
    {
        if (_pending is null)
            _since = now;
        _pending = new Pending(workbook, asUi || (_pending?.AsUi ?? false));
    }

    /// <summary>The formula is in, or won't go in. What was to be saved for it.</summary>
    public Pending? End()
    {
        var pending = _pending;
        _pending = null;
        return pending;
    }

    /// <summary>The workbook closes with the formula given up: the save Excel offers then is without it.</summary>
    public void NoteClosing(int typedAt) => _closingWith = typedAt;

    /// <summary>The next save is ours.</summary>
    public void NoteOwnSave(int now) => _ownSave = now;

    /// <summary>This save is the one we asked for. Once only.</summary>
    public bool TakeOwnSave(int now)
    {
        var own = _ownSave is { } at && unchecked(now - at) < LongestMs;
        _ownSave = null;
        return own;
    }
}
