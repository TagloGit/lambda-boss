namespace LambdaBoss.FormulaBar.Undo;

/// <summary>
///     A lock for keyboard hooks. C#'s own <c>lock</c> takes messages while it waits, on a thread with
///     windows: the next key's hook then runs inside this one's, and the keys arrive in reverse order
///     or not at all. This one only waits. Hold it briefly. The same thread may enter it again.
/// </summary>
internal sealed class HookLock
{
    private int _owner;
    private int _depth;

    /// <summary>Use with <c>using</c>.</summary>
    public Held Enter()
    {
        var me = Environment.CurrentManagedThreadId;
        if (Volatile.Read(ref _owner) != me)
        {
            for (var tries = 0; Interlocked.CompareExchange(ref _owner, me, 0) != 0; tries++)
                if (tries < 100)
                    Thread.SpinWait(50);
                else
                    Thread.Sleep(tries < 200 ? 0 : 1); // takes no messages
        }

        _depth++;
        return new Held(this);
    }

    private void Exit()
    {
        if (--_depth == 0)
            Volatile.Write(ref _owner, 0);
    }

    public readonly struct Held : IDisposable
    {
        private readonly HookLock _lock;

        internal Held(HookLock entered) => _lock = entered;

        public void Dispose() => _lock.Exit();
    }
}
