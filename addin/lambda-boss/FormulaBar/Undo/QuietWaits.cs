using System.Runtime.InteropServices;

namespace LambdaBoss.FormulaBar.Undo;

/// <summary>
///     For the length of a hook callback: no wait on this thread takes messages, also not one inside
///     .NET or WPF (posting to the overlay's thread takes a lock of WPF's). Otherwise the next key's
///     hook could run inside this one's. See <see cref="HookLock" />.
/// </summary>
internal sealed class QuietWaits : SynchronizationContext
{
    private static readonly QuietWaits Instance = new();

    private QuietWaits() => SetWaitNotificationRequired();

    /// <summary>Use with <c>using</c>.</summary>
    public static Scope Begin()
    {
        var before = Current;
        SetSynchronizationContext(Instance);
        return new Scope(before);
    }

    public override SynchronizationContext CreateCopy() => this;

    public override int Wait(IntPtr[] waitHandles, bool waitAll, int millisecondsTimeout) =>
        WaitForMultipleObjectsEx((uint)waitHandles.Length, waitHandles, waitAll, unchecked((uint)millisecondsTimeout), false);

    public readonly struct Scope : IDisposable
    {
        private readonly SynchronizationContext? _before;

        internal Scope(SynchronizationContext? before) => _before = before;

        public void Dispose() => SetSynchronizationContext(_before);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int WaitForMultipleObjectsEx(uint count, IntPtr[] handles, bool all, uint ms, bool alertable);
}
