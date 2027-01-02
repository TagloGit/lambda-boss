namespace LambdaBoss.FormulaBar.Undo;

/// <summary>
///     The user closes the formula's workbook right after Enter, and Excel gets to the close first: it sees
///     a workbook without changes, closes it without a question, and the formula is gone. So the close is
///     called off while the formula is on its way. Pure.
/// </summary>
internal sealed class CloseHold
{
    /// <summary>A commit that takes longer doesn't keep the user from closing Excel.</summary>
    public const int LongestMs = 5000;

    /// <summary>The user has had time to see the message. A double click, or Alt+F4 pressed twice in a hurry, hasn't.</summary>
    public const int SeenMs = 500;

    private int? _since;
    private int? _toldOfEdit;

    /// <summary>Whether to call this close off.</summary>
    /// <param name="usersOwn">The user closes it. What a macro or an add-in closes has to close.</param>
    /// <param name="endsSession">Windows is shutting down: nothing may hold that up.</param>
    /// <param name="goingIn">A formula of this workbook was entered, and isn't in its cell yet.</param>
    /// <param name="enteredAt">When Enter was last pressed: a close called off before that was about something else.</param>
    public bool Holds(bool usersOwn, bool endsSession, bool goingIn, int enteredAt, int now)
    {
        if (!usersOwn || endsSession || !goingIn)
            return false;
        if (_since is not { } since || unchecked(enteredAt - since) > 0 || unchecked(now - since) > 3 * LongestMs)
            _since = since = now;
        return unchecked(now - since) < LongestMs;
    }

    /// <summary>
    ///     The same for a formula still being edited: called off once, whoever closes. Closing again, with the
    ///     message there to see, gives it up.
    /// </summary>
    /// <param name="typed">The edit holds something its cell doesn't.</param>
    /// <param name="typedAt">When it last changed: the message was about what stood there then.</param>
    /// <param name="isRepeat">The key is just held down.</param>
    public bool HoldsEdit(bool endsSession, bool typed, int typedAt, bool isRepeat, int now)
    {
        if (endsSession || !typed)
            return false;
        if (_toldOfEdit is not { } told || unchecked(typedAt - told) > 0)
            _toldOfEdit = told = now;
        // A macro that closes again and again never lets Excel hear of the key's release.
        return unchecked(now - told) < (isRepeat ? LongestMs : SeenMs);
    }

    /// <summary>A close asked for then can't be an answer to the message: pressed before it was there to see.</summary>
    public bool IsTooSoon(int pressedAt) => _toldOfEdit is { } told && unchecked(pressedAt - told) < SeenMs;

    /// <summary>Another edit begins: nobody has been told about that one.</summary>
    public void NoteNewEdit() => _toldOfEdit = null;

    /// <summary>The formula is in, or came back to the bar. True: a close was called off for it.</summary>
    public bool End()
    {
        var held = _since is not null;
        _since = _toldOfEdit = null;
        return held;
    }
}
