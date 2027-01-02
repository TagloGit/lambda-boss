namespace LambdaBoss.FormulaBar.Undo;

/// <summary>
///     Which thread had the keyboard in turn, since keys are being kept, and so which of two kept keys was typed
///     first. A thread takes a key late when it is busy: all that is known of one is that it was typed after
///     the thread last had none waiting, and before it took it.
/// </summary>
internal sealed class KeyTurns
{
    private readonly List<(bool Excel, int From, int? Until)> _turns = new();

    /// <summary>The user changed windows then: from there on, either thread can have had the keyboard.</summary>
    private int? _looseFrom;

    /// <summary>A kept key: the turns it can have been typed in, and the times it was typed between.</summary>
    internal readonly record struct Typed(bool Excel, int FirstTurn, int LastTurn, int After, int Taken);

    public void Begin(bool excel, int now)
    {
        _turns.Clear();
        _turns.Add((excel, int.MinValue, null));
        _looseFrom = null;
    }

    /// <summary>We begin to move the keyboard to the other thread.</summary>
    public void Move(bool toExcel, int now)
    {
        if (_turns.Count == 0 || _turns[_turns.Count - 1].Excel == toExcel)
            return;
        Arrived(now); // the turn before this last one is over by now
        _turns.Add((toExcel, now, null));
    }

    /// <summary>It has come there.</summary>
    public void Arrived(int now)
    {
        if (_turns.Count > 1 && _turns[_turns.Count - 2] is { Until: null } last)
            _turns[_turns.Count - 2] = (last.Excel, last.From, now);
    }

    /// <summary>Later than every turn of ours, now or to come.</summary>
    private const int Any = int.MaxValue - 1;

    public void Loose(int from) => _looseFrom ??= from;

    public Typed Of(bool excel, int after, int taken)
    {
        var (first, last) = (int.MaxValue, -1);
        for (var i = 0; i < _turns.Count; i++)
        {
            var turn = _turns[i];
            if (turn.Excel != excel || (i > 0 && turn.From - taken > 0) || (turn.Until is { } until && after - until > 0))
                continue;
            first = Math.Min(first, i);
            last = i;
        }

        if (_looseFrom is { } loose && taken - loose >= 0)
        {
            last = Any;
            if (after - loose > 0)
                first = last;
        }

        return last < 0 || first == int.MaxValue ? new Typed(excel, 0, Any, after, taken) : new Typed(excel, first, last, after, taken);
    }

    /// <summary>The first was surely typed before the second.</summary>
    public static bool IsBefore(Typed a, Typed b) => a.Excel == b.Excel ? a.Taken - b.Taken <= 0 : (a.LastTurn < b.FirstTurn && b.Taken - a.After >= 0) || a.Taken - b.After < 0;
}
