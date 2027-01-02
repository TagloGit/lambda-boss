using System.Diagnostics;
using System.Globalization;

namespace LambdaBoss.FormulaBar;

/// <summary>
///     Work done ahead of its first use, one step per turn and only on a turn when nobody needs Excel.
///     A step that fails is not tried again: it's only for speed. Says at the end what each one took. Pure.
/// </summary>
internal sealed class WarmUpSteps
{
    private readonly IReadOnlyList<(string Name, Func<bool> Run)> _steps;
    private readonly Func<double> _now;
    private readonly List<string> _took = new();

    /// <param name="steps">False: it couldn't be done now, and is tried again.</param>
    /// <param name="now">A clock in milliseconds.</param>
    public WarmUpSteps(IReadOnlyList<(string Name, Func<bool> Run)> steps, Func<double>? now = null)
    {
        _steps = steps;
        _now = now ?? (() => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency);
    }

    public int Done => _took.Count;
    public int Count => _steps.Count;
    public bool IsFinished => Done == Count;

    /// <summary>One turn: runs the next step when <paramref name="idle" />. False when it ran none.</summary>
    public bool Turn(bool idle)
    {
        if (!idle || IsFinished)
            return false;
        var (name, run) = _steps[Done];
        var from = _now();
        var failed = "";
        try
        {
            if (!run())
                return false;
        }
        catch (Exception ex)
        {
            failed = $" (failed: {ex.Message})";
        }

        _took.Add($"{name} {(_now() - from).ToString("0.0", CultureInfo.InvariantCulture)}{failed}");
        return true;
    }

    public override string ToString() => $"{Done} of {Count} steps, in ms: {string.Join(", ", _took)}";
}
