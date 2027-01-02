using System.Diagnostics;

namespace LambdaBoss.FormulaBar.Undo;

/// <summary>
///     Whether the overlay opens for a key it took, decided once: open, or left to Excel. Excel's thread
///     gives up when the overlay hasn't gone for the keyboard in time: until then Excel's thread has every
///     key typed since, and Excel's own edit can have them all. Time in which Excel itself was busy doesn't count: the overlay may have been waiting for it. An overlay
///     that comes later finds it decided, and undoes what it began. Once it takes the keyboard, what is
///     typed waits for the overlay, and only the overlay can still say that it didn't open.
/// </summary>
internal sealed class Opening
{
    public const int UsualLimitMs = 600;

    /// <summary>With a click kept: it can't be done while Excel is editing, so it and the keys after it would be lost.</summary>
    public const int ClickLimitMs = 5000;

    /// <summary>After it is given up, Excel's edit has begun by then, and can be seen.</summary>
    private const int HandOverMs = 1000;

    /// <summary>Excel looks every 10 ms or so; a longer gap is Excel being busy.</summary>
    private const int LookMsAtMost = 50;

    private const int Asked = 0;
    private const int Started = 1;
    private const int Focusing = 2;
    private const int Open = 3;
    private const int Failed = 4;

    private readonly int _limitMs;
    private readonly Func<bool> _isClickKept;
    private int _failedAt;
    private readonly Func<int> _now;
    private readonly Func<double> _clock;
    private readonly double _askedAt;
    private double _startedAt = double.NaN;
    private double _takingAt = double.NaN;
    private double _shownAt = double.NaN;
    private double _keyboardAt = double.NaN;
    private int _lookedAt;
    private int _age;
    private int _state;
    private volatile bool _tookKeyboard;

    /// <param name="clock">In ms, for the log only: finer than <paramref name="now" />.</param>
    public Opening(Func<int>? now = null, Func<double>? clock = null, int limitMs = UsualLimitMs, Func<bool>? isClickKept = null)
    {
        _limitMs = limitMs;
        _isClickKept = isClickKept ?? (() => false);
        _clock = clock ?? (() => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency);
        _askedAt = _clock();
        _now = now ?? (() => Environment.TickCount);
        _lookedAt = _now();
    }

    /// <summary>For the log.</summary>
    public string State => Volatile.Read(ref _state) switch { Asked => "asked", Started => "started", Focusing => "taking the keyboard", Open => "open", _ => "failed" };

    /// <summary>For the log: how long after the key the overlay had its turn, went for the keyboard, was shown, and had it.</summary>
    public string Times => $"its turn {After(ref _startedAt)}, goes for the keyboard {After(ref _takingAt)}, shown {After(ref _shownAt)}, has it {After(ref _keyboardAt)}";

    private string After(ref double at)
    {
        var then = Volatile.Read(ref at);
        return double.IsNaN(then) ? "never" : FormattableString.Invariant($"after {then - _askedAt:0.0} ms");
    }

    public bool IsOpen => Volatile.Read(ref _state) == Open;

    /// <summary>Excel has the keys: nothing may go to this edit any more, even before the overlay has ended it.</summary>
    public bool IsGivenUp => Volatile.Read(ref _state) == Failed;

    /// <summary>Given up just now: Excel is about to edit.</summary>
    public bool IsHandedOver => IsGivenUp && unchecked(_now() - Volatile.Read(ref _failedAt)) < HandOverMs;

    /// <summary>The overlay begins. False: too late.</summary>
    public bool Start()
    {
        Volatile.Write(ref _startedAt, _clock());
        return Interlocked.CompareExchange(ref _state, Started, Asked) == Asked;
    }

    /// <summary>The overlay is about to take the keyboard. False: too late, it may not.</summary>
    public bool TakeKeyboard()
    {
        Volatile.Write(ref _takingAt, _clock());
        return _tookKeyboard = Interlocked.CompareExchange(ref _state, Focusing, Started) == Started;
    }

    /// <summary>It took the keyboard, even if it didn't open: keys may wait for it.</summary>
    public bool TookKeyboard => _tookKeyboard;

    /// <summary>For the log: its window is there, and the keyboard moves next.</summary>
    public void Shown() => Volatile.Write(ref _shownAt, _clock());

    /// <summary>It has the keyboard, and is open.</summary>
    public void Opened()
    {
        Volatile.Write(ref _keyboardAt, _clock());
        Interlocked.CompareExchange(ref _state, Open, Focusing);
    }

    /// <summary>The overlay couldn't open, and has undone what it began.</summary>
    public void Fail()
    {
        if (IsOpen || IsGivenUp)
            return;
        Volatile.Write(ref _failedAt, _now());
        Volatile.Write(ref _state, Failed);
    }

    /// <summary>Asked time and again on Excel's thread: it is decided, if need be by this call.</summary>
    public bool IsSettled
    {
        get
        {
            var now = _now();
            _age += Math.Min(unchecked(now - _lookedAt), LookMsAtMost);
            _lookedAt = now;
            if (_age > _limitMs && (_age > ClickLimitMs || !_isClickKept()))
            {
                GiveUpFrom(Asked);
                GiveUpFrom(Started);
            }

            return Volatile.Read(ref _state) >= Open;
        }
    }

    private void GiveUpFrom(int state)
    {
        if (Volatile.Read(ref _state) != state)
            return;
        Volatile.Write(ref _failedAt, _now());
        Interlocked.CompareExchange(ref _state, Failed, state);
    }
}
