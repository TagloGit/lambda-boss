using System.Runtime.InteropServices;

using Microsoft.Win32.SafeHandles;

namespace LambdaBoss.FormulaBar.OnSheet;

/// <summary>
///     A pointing key on its way from the editor to Excel's thread and back. The editor never waits
///     for it unless another key is typed first, and then only for <see cref="MostWaitMs" />.
/// </summary>
internal sealed class PointRequest
{
    public const int MostWaitMs = 250;

    private readonly ManualResetEvent _done = new(false);
    private volatile bool _cancelled;
    private volatile string? _reference;

    public PointRequest(PointKey key, bool ctrl, bool extend, bool live)
    {
        Key = key;
        Ctrl = ctrl;
        Extend = extend;
        Live = live;
    }

    public PointKey Key { get; }
    public bool Ctrl { get; }
    public bool Extend { get; }

    /// <summary>The caret is right after the reference last pointed at: carry on from there.</summary>
    public bool Live { get; }

    /// <summary>The editor gave up waiting: leave the formula alone.</summary>
    public bool Cancelled => _cancelled;

    /// <summary>The reference to write, or null for none.</summary>
    public string? Reference => _reference;

    public void Cancel() => _cancelled = true;

    public void Finish(string? reference)
    {
        _reference = reference;
        _done.Set();
    }

    /// <summary>
    ///     Waits without handling messages. .NET's own wait on a window thread takes keys in meanwhile:
    ///     the next ones came in the middle of this one, so ) lost its Shift and Enter was lost.
    /// </summary>
    public bool Wait() => WaitForSingleObject(_done.SafeWaitHandle, MostWaitMs) == 0;

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(SafeWaitHandle handle, uint milliseconds);
}
