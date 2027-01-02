using System.Diagnostics;
using System.Globalization;

namespace LambdaBoss.FormulaBar;

/// <summary>
///     Where the time goes between a key and what the user waits for: each step notes when it's done, and
///     the log gets one line. Any thread.
/// </summary>
internal sealed class StepTimes
{
    /// <summary>From F2 or = in the grid to the first key drawn in the overlay.</summary>
    public static readonly StepTimes Opening = new();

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
    public void Start()
    {
        lock (_lock)
        {
            _steps.Clear();
            _from = _now();
            _running = true;
        }
    }

    /// <summary><paramref name="what" /> is done; nothing when none was started.</summary>
    public void Step(string what)
    {
        lock (_lock)
            if (_running)
                _steps.Add((what, _now()));
    }

    /// <summary>The line for the log, each step with the time since the one before; null when none was started.</summary>
    public string? End(string how)
    {
        lock (_lock)
        {
            if (!_running)
                return null;
            _running = false;
            var total = Ms(_now() - _from);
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

    private static string Ms(double ms) => ms.ToString("0.0", CultureInfo.InvariantCulture);
}
