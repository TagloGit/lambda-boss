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

    private int? _since;

    /// <summary>Whether to call this close off.</summary>
    /// <param name="usersOwn">The user closes it. What a macro or an add-in closes has to close.</param>
    /// <param name="endsSession">Windows is shutting down: nothing may hold that up.</param>
    /// <param name="goingIn">A formula of this workbook was entered, and isn't in its cell yet.</param>
    public bool Holds(bool usersOwn, bool endsSession, bool goingIn, int now)
    {
        if (!usersOwn || endsSession || !goingIn)
            return false;
        if (_since is not { } since || unchecked(now - since) > 3 * LongestMs)
            _since = since = now; // the one before came to nothing
        return unchecked(now - since) < LongestMs;
    }

    /// <summary>The formula is in, or came back to the bar. True: a close was called off for it.</summary>
    public bool End()
    {
        var held = _since is not null;
        _since = null;
        return held;
    }
}
