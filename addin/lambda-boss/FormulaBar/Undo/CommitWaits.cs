namespace LambdaBoss.FormulaBar.Undo;

/// <summary>
///     What a commit waited for, for the log. <see cref="ExcelEditCommit" /> looks at Excel every 15 ms or
///     so; the time until the next look goes to the reason this one gave. Excel's thread only.
/// </summary>
internal sealed class CommitWaits
{
    /// <summary>Longer between two looks, and Excel was busy: the timer only gets its turn when Excel has nothing else to do.</summary>
    public const int BusyMs = 60;

    /// <summary>Commits quicker than this get no line.</summary>
    public const int SlowMs = 300;

    private readonly Dictionary<string, (int Ms, int Longest)> _waits = new();
    private int _from;
    private int _last;
    private string _why = "";

    /// <param name="now">In milliseconds; may wrap, as Environment.TickCount does.</param>
    public void Start(int now, string why = "")
    {
        _waits.Clear();
        _from = _last = now;
        _why = why;
    }

    /// <summary>A look begins.</summary>
    public void Look(int now)
    {
        var ms = unchecked(now - _last);
        _last = now;
        Add(ms > BusyMs ? _why + " while Excel was busy" : _why, ms);
    }

    /// <summary>What was done since the last look or step, which the commit itself was at.</summary>
    public void Did(string what, int now)
    {
        Add(what, unchecked(now - _last));
        _last = now;
    }

    private void Add(string why, int ms)
    {
        _waits.TryGetValue(why, out var sum);
        _waits[why] = (sum.Ms + ms, Math.Max(sum.Longest, ms));
    }

    /// <summary>Why this look leaves it at that.</summary>
    public void Because(string why) => _why = why;

    /// <summary>The line for the log, the longest wait first; null when the commit was quick.</summary>
    public string? End(int now)
    {
        if (now != _last)
            Did("the rest", now);
        var took = unchecked(now - _from);
        return took < SlowMs
            ? null
            : $"slow commit, {took} ms: " + string.Join(", ", _waits.Where(w => w.Value.Ms > 0).OrderByDescending(w => w.Value.Ms)
                .Select(w => $"{w.Key} {w.Value.Ms} ms" + (w.Value.Longest > BusyMs ? $" (at most {w.Value.Longest} at a time)" : "")));
    }
}
