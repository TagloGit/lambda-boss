using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Threading;

namespace LambdaBoss.FormulaBar.Editor;

/// <summary>
///     Names what holds the overlay's thread up, for the log: each piece of work over <see cref="SlowMs" />, and
///     each stretch without a pause over <see cref="BusyMs" />. With the processor's time, which tells work from
///     waiting for Excel or a lock. Never what was typed.
/// </summary>
internal sealed class SlowWork
{
    public const double SlowMs = 100;
    public const double BusyMs = 500;
    private const int LinesAMinute = 30;

    private readonly Func<double> _now;
    private readonly Func<double> _processor;
    private readonly Action<string> _log;
    private readonly List<Piece> _open = new();
    private double _pausedAt;
    private double _processorThen;
    private double _worked;
    private double _longest;
    private int _pieces;
    private double _minute;
    private int _lines;

    /// <param name="now">In ms.</param>
    /// <param name="processor">The time the processor has given this thread, in ms.</param>
    public SlowWork(Func<double> now, Func<double> processor, Action<string> log)
    {
        (_now, _processor, _log) = (now, processor, log);
        (_pausedAt, _processorThen, _minute) = (now(), processor(), now());
    }

    private static SlowWork? _current;
    private static Dispatcher? _watched;

    /// <summary>On the overlay's thread, which it watches from then on.</summary>
    public static void Watch(Dispatcher dispatcher)
    {
        if (_watched == dispatcher)
        {
            _current?.Restart(); // the bar switched off and on again: the thread stays, and nobody looked meanwhile
            return;
        }

        _watched = dispatcher;
        var work = new SlowWork(() => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency, ProcessorMs, m => Undo.KeyGate.Log("FormulaBar: " + m));
        _current = work;
        dispatcher.Hooks.OperationStarted += (_, e) => work.Begin(e.Operation);
        dispatcher.Hooks.OperationCompleted += (_, e) => work.End(e.Operation, () => WorkName.Of(e.Operation));
        // A key isn't an operation: it comes as a message, and goes through here. One that WPF calls off (the mouse
        // leaving the bar) never ends, but doesn't get as far as this first event either.
        InputManager.Current.PreNotifyInput += (_, e) => work.Begin(e.StagingItem);
        InputManager.Current.PostProcessInput += (_, e) => work.End(e.StagingItem, () => e.StagingItem.Input.RoutedEvent?.Name ?? e.StagingItem.Input.GetType().Name);
    }

    /// <summary>The overlay's thread has nothing waiting.</summary>
    public static void NotePause() => _current?.Pause(System.Windows.Interop.ComponentDispatcher.IsThreadModal);

    public void Begin(object work) => _open.Add(new Piece(work, _now(), _processor()));

    /// <param name="name">Only asked for if it was slow.</param>
    public void End(object work, Func<string> name)
    {
        var at = _open.FindLastIndex(p => ReferenceEquals(p.Work, work));
        if (at < 0)
            return;
        var piece = _open[at];
        _open.RemoveRange(at, _open.Count - at); // one begun within it that never ended was called off
        var took = _now() - piece.From;
        var own = took - piece.Within;
        if (at > 0)
            _open[at - 1].Within += took;
        else
            _worked += took;
        _pieces++;
        _longest = Math.Max(_longest, own);
        if (own >= SlowMs)
            Say($"slow on the editor's thread: {name()} took {own:0} ms{(piece.Within >= 1 ? $" and {piece.Within:0} ms in others" : "")}, processor {_processor() - piece.Processor:0} ms in all");
    }

    /// <param name="modal">A dialog of this thread is open: what opened it is still going on.</param>
    public void Pause(bool modal = false)
    {
        if (modal && _open.Count > 0)
            return;
        _open.Clear(); // ended by an exception
        var (now, processor) = (_now(), _processor());
        if (now - _pausedAt >= BusyMs)
            Say($"editor's thread without a pause for {now - _pausedAt:0} ms: {_pieces} pieces of work, {_worked:0} ms in all, the longest {_longest:0} ms, processor {processor - _processorThen:0} ms");
        Restart();
    }

    /// <summary>Counts from now on.</summary>
    public void Restart() => (_pausedAt, _processorThen, _worked, _longest, _pieces) = (_now(), _processor(), 0, 0, 0);

    private void Say(string line)
    {
        if (_now() - _minute >= 60000)
            (_minute, _lines) = (_now(), 0);
        if (_lines++ < LinesAMinute)
            _log(line);
    }

    private static double ProcessorMs() =>
        GetThreadTimes(GetCurrentThread(), out _, out _, out var kernel, out var user) ? (kernel + user) / 10000.0 : 0;

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll")]
    private static extern bool GetThreadTimes(IntPtr thread, out long created, out long ended, out long kernel, out long user);

    private sealed class Piece
    {
        public Piece(object work, double from, double processor) => (Work, From, Processor) = (work, from, processor);

        public object Work { get; }
        public double From { get; }
        public double Processor { get; }
        public double Within { get; set; }
    }
}
