namespace LambdaBoss.FormulaBar.Undo;

/// <summary>
///     Whether the overlay opens for a key it took, decided once: open, or left to Excel. Excel's thread
///     gives up after a second, or after five when the overlay has begun. An overlay that comes later
///     than that finds it decided, and takes nothing.
/// </summary>
internal sealed class Opening
{
    public const int StartMs = 1000;
    public const int FinishMs = 5000;

    private const int Asked = 0;
    private const int Started = 1;
    private const int Open = 2;
    private const int Failed = 3;

    private readonly Func<int> _now;
    private readonly int _since;
    private int _state;

    public Opening(Func<int>? now = null)
    {
        _now = now ?? (() => Environment.TickCount);
        _since = _now();
    }

    public bool IsOpen => Volatile.Read(ref _state) == Open;

    /// <summary>The overlay begins. False: too late.</summary>
    public bool Start() => Interlocked.CompareExchange(ref _state, Started, Asked) == Asked;

    /// <summary>The overlay is done. False: it isn't open, or it is too late, and it has to undo what it did.</summary>
    public bool Finish(bool open) =>
        Interlocked.CompareExchange(ref _state, open ? Open : Failed, Started) == Started && open;

    /// <summary>Excel's thread: it is decided, if need be by this call.</summary>
    public bool IsSettled
    {
        get
        {
            var age = _now() - _since;
            if (age > StartMs)
                Interlocked.CompareExchange(ref _state, Failed, Asked);
            if (age > FinishMs)
                Interlocked.CompareExchange(ref _state, Failed, Started);
            return Volatile.Read(ref _state) >= Open;
        }
    }
}
