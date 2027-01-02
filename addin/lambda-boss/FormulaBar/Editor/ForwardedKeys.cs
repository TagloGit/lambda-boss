namespace LambdaBoss.FormulaBar.Editor;

/// <summary>
///     Keys of the open formula that came to Excel's thread, on their way into the overlay. Run as they come, they'd
///     overtake keys typed before them that a busy overlay hasn't taken yet: an Enter would leave those out of the
///     formula. Never one of them before another. On the overlay's thread.
/// </summary>
internal sealed class ForwardedKeys
{
    private readonly Queue<Action> _keys = new();
    private bool _isWaiting;

    /// <param name="isBehind">
    ///     Keys wait for the overlay, and it isn't in front: they are older. In front, they can be newer, and waiting
    ///     for them would let them overtake this one.
    /// </param>
    /// <param name="afterInput">Runs something once no key is waiting.</param>
    public void Add(Action key, bool isBehind, Action<Action> afterInput)
    {
        _keys.Enqueue(key);
        if (_isWaiting)
            return;
        if (!isBehind)
        {
            RunAll();
            return;
        }

        _isWaiting = true;
        afterInput(() =>
        {
            _isWaiting = false;
            RunAll();
        });
    }

    private void RunAll()
    {
        while (_keys.Count > 0)
            _keys.Dequeue()();
    }
}
