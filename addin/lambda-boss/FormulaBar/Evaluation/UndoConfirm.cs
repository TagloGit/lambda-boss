namespace LambdaBoss.FormulaBar.Evaluation;

/// <summary>
///     The <c>eval-undo</c> option's <c>ask</c>: the first request for a value that would clear
///     Excel's undo list is answered with a question, and asking again within a few seconds is the
///     yes. Only what the user asked for counts, not a value refreshed by itself. Pure; one thread.
/// </summary>
internal sealed class UndoConfirm
{
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(5);

    /// <summary>Sooner than this is the same gesture asking for several values, not a second press.</summary>
    public static readonly TimeSpan SameGesture = TimeSpan.FromMilliseconds(200);

    private string? _book;
    private DateTime _askedAt;

    /// <summary>True to go ahead; false to put the question.</summary>
    public bool GoesAhead(string book, bool asked, DateTime now)
    {
        if (!asked)
            return false;
        var since = now - _askedAt;
        if (_book == book && since >= SameGesture && since <= Window)
        {
            _book = null;
            return true;
        }

        if (_book != book || since > Window)
        {
            _book = book;
            _askedAt = now;
        }

        return false;
    }
}
