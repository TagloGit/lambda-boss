using LambdaBoss.Common;

namespace LambdaBoss.FormulaBar;

/// <summary>
///     Closed at Excel's shutdown (<see cref="LambdaBoss.Commands.FormulaBarCommand.ReleaseExcelObjects" />):
///     from then on no formula bar feature calls Excel. Work queued earlier (an evaluation, a names
///     read, a commit) that runs after the last garbage collection would leave its COM objects for a
///     finalizer that never runs, and an automation-started Excel then stays alive after Quit. Each
///     Excel call made from a queued macro asks <see cref="Allows" /> first, when it runs. Any thread.
/// </summary>
internal static class ExcelGate
{
    private static volatile bool _closed;
    private static int _skipped;

    public static bool IsClosed => _closed;

    /// <summary>Excel calls skipped since the gate closed.</summary>
    public static int Skipped => Volatile.Read(ref _skipped);

    /// <summary>The feature started (again): Excel may be called.</summary>
    public static void Open()
    {
        _closed = false;
        Interlocked.Exchange(ref _skipped, 0);
    }

    /// <summary>Excel is shutting down: no more calls.</summary>
    public static void Close() => _closed = true;

    /// <summary>True when Excel may be called for <paramref name="what" />; else counts and logs the skip.</summary>
    public static bool Allows(string what)
    {
        if (!_closed)
            return true;
        Interlocked.Increment(ref _skipped);
        Logger.Info($"FormulaBar: Excel is shutting down: {what} skipped");
        return false;
    }
}
