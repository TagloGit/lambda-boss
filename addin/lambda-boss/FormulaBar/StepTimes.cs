using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace LambdaBoss.FormulaBar;

/// <summary>
///     Where the time goes between a key and what the user waits for: each step notes when it's done, and
///     the log gets one line. Any thread.
/// </summary>
internal sealed class StepTimes
{
    /// <summary>
    ///     From F2 or = in the grid until the overlay is open, or, with keys kept meanwhile, until the first of
    ///     them is drawn. Logged only when it took over <see cref="SlowMs" />.
    /// </summary>
    public static readonly StepTimes Opening = new();

    public const double SlowMs = 500;

    /// <summary>From Enter in the overlay to the value in the cell.</summary>
    public static readonly StepTimes Commit = new();

    private readonly Func<double> _now;
    private readonly object _lock = new();
    private readonly List<(string What, double At)> _steps = new();
    private double _from;
    private bool _running;

    /// <param name="now">A clock in milliseconds.</param>
    public StepTimes(Func<double>? now = null) =>
        _now = now ?? (() => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency);

    /// <summary>The key. An earlier one that came to nothing is forgotten.</summary>
    /// <param name="waited">How long ago it was pressed, in ms: a busy Excel takes it late.</param>
    public void Start(double waited = 0)
    {
        lock (_lock)
        {
            _steps.Clear();
            _from = _now() - waited;
            _running = true;
            if (waited > 0)
                _steps.Add(("waited for Excel", _from + waited));
        }
    }

    /// <summary>The key came to nothing: no line for it, whatever follows.</summary>
    public void Forget()
    {
        lock (_lock)
            _running = false;
    }

    /// <summary><paramref name="what" /> is done; nothing when none was started.</summary>
    public void Step(string what)
    {
        lock (_lock)
            if (_running)
                _steps.Add((what, _now()));
    }

    /// <summary>The line for the log, each step with the time since the one before; null when none was started.</summary>
    /// <param name="over">Null also when it all took no longer than this.</param>
    public string? End(string how, double over = -1)
    {
        lock (_lock)
        {
            if (!_running)
                return null;
            _running = false;
            var took = _now() - _from;
            if (took <= over)
                return null;
            var total = Ms(took);
            var last = _from;
            var parts = new List<string>();
            foreach (var (what, at) in _steps)
            {
                parts.Add($"{what} {Ms(at - last)}");
                last = at;
            }

            return $"{how} {total} ms after the key: {string.Join(", ", parts)}";
        }
    }

    /// <summary>How long ago Windows made the message this thread is handling. Whole ticks of its clock, some 15 ms.</summary>
    public static int MessageAge => Math.Max(0, unchecked(Environment.TickCount - GetMessageTime()));

    [DllImport("user32.dll")]
    private static extern int GetMessageTime();

    private static string Ms(double ms) => ms.ToString("0.0", CultureInfo.InvariantCulture);
}
