using System.Diagnostics;
using System.Globalization;
using System.Windows.Input;
using System.Windows.Threading;

using LambdaBoss.Common;
using LambdaBoss.FormulaBar.Editor;

namespace LambdaBoss.FormulaBar.Assist;

/// <summary>
///     How long a key takes to reach the screen, for the log (spec 0023, latency). Off unless the
///     environment variable <c>LAMBDABOSS_KEYTRACE</c> is 1 or settings.json has <c>"key-trace": "on"</c>
///     among the formula bar's changed options. Times each key that changes the text from its arrival
///     to the end of the render pass that draws it, and writes one line when the edit ends.
/// </summary>
internal sealed class KeyTrace
{
    private readonly List<double> _painted = new();
    private readonly List<double> _queued = new();
    private readonly List<double> _edits = new();
    private readonly List<double> _passes = new();
    private readonly FormulaBarOverlay _overlay;
    private readonly List<(double Ms, string What)> _slow = new();
    private readonly List<(double Ms, string What)> _waits = new();
    private long _keyAt;
    private bool _changed;

    // The opening of an edit: from the F2 or = that Excel's thread took, by step.
    private static readonly List<(long At, string What)> Steps = new();
    private static long _gcAt;
    private int _longest;

    private KeyTrace(FormulaBarOverlay overlay)
    {
        _overlay = overlay;
        overlay.PreviewKeyDown += OnKey;
        overlay.Editor.TextChanged += (_, _) =>
        {
            if (_keyAt == 0 || _changed)
                return;
            _changed = true;
            _longest = Math.Max(_longest, overlay.Editor.Document.TextLength);
            var from = _keyAt;
            _edits.Add(Since(from));
            // Loaded is the priority straight after Render: this runs when the change has been drawn.
            overlay.Dispatcher.BeginInvoke(new Action(() =>
            {
                _painted.Add(Since(from));
                if (_painted.Count == 1)
                    Step("first drawn");
            }), DispatcherPriority.Loaded);
        };
        overlay.EditEnded += (_, _) => Write();

        // What else held the thread up: the longest pieces of work, by name.
        var started = 0L;
        overlay.Dispatcher.Hooks.OperationStarted += (_, _) => started = Now;
        overlay.Dispatcher.Hooks.OperationCompleted += (_, e) =>
        {
            var took = Since(started);
            if (took > 30 && overlay.IsEditing)
                _slow.Add((took, NameOf(e.Operation)));
        };
    }

    public static bool IsOn =>
        Environment.GetEnvironmentVariable("LAMBDABOSS_KEYTRACE") == "1"
        || (Settings.Current.FormulaBar?.Changed.TryGetValue("key-trace", out var on) == true && on == "on");

    public static KeyTrace? Attach(FormulaBarOverlay overlay) => IsOn ? new KeyTrace(overlay) : null;

    /// <summary>A step in opening an edit. Any thread; <paramref name="first" /> starts the list again.</summary>
    public static void Step(string what, bool first = false)
    {
        if (!IsOn)
            return;
        lock (Steps)
        {
            if (first)
            {
                Steps.Clear();
                _gcAt = GC.CollectionCount(0);
            }

            Steps.Add((Now, what));
        }
    }

    /// <summary>The time a pass after the drawing (list, tip, markers) took.</summary>
    public void Pass(long from) => _passes.Add(Since(from));

    public static long Now => Stopwatch.GetTimestamp();

    private void OnKey(object sender, KeyEventArgs e)
    {
        _keyAt = Now;
        _changed = false;
        // Esc comes with the time of the key before it: that gap is the user's, not a wait.
        var waited = e.Key == Key.Escape ? 0 : Math.Max(0, Environment.TickCount - e.Timestamp);
        _queued.Add(waited);
        if (waited > 50)
            _waits.Add((waited, $"{e.Key} (key {_queued.Count})"));
        if (_queued.Count == 1)
            Step("first key");
    }

    private static double Since(long from) => (Stopwatch.GetTimestamp() - from) * 1000.0 / Stopwatch.Frequency;

    private void Write()
    {
        if (_painted.Count > 0)
            Logger.Info($"FormulaBar/keytrace: {_painted.Count} keys, up to {_longest} characters; key to drawn {Stats(_painted)}; "
                        + $"of which the edit {Stats(_edits)}; waiting before it {Stats(_queued)}; list and tip after it {Stats(_passes)}");
        if (_slow.Count > 0)
            Logger.Info("FormulaBar/keytrace: slow work: " + string.Join("; ", _slow.OrderByDescending(s => s.Ms).Take(6)
                .Select(s => $"{s.Ms.ToString("0", CultureInfo.InvariantCulture)} ms {s.What}")));
        if (_waits.Count > 0)
            Logger.Info("FormulaBar/keytrace: waits: " + string.Join("; ", _waits.OrderByDescending(s => s.Ms).Take(6)
                .Select(s => $"{s.Ms.ToString("0", CultureInfo.InvariantCulture)} ms {s.What}")));
        lock (Steps)
        {
            if (Steps.Count > 0)
                Logger.Info("FormulaBar/keytrace: opening: " + string.Join(", ", Steps.Select(s =>
                    $"{((s.At - Steps[0].At) * 1000.0 / Stopwatch.Frequency).ToString("0", CultureInfo.InvariantCulture)} {s.What}"))
                    + $"; {GC.CollectionCount(0) - _gcAt} collections");
            Steps.Clear();
        }

        _waits.Clear();
        _slow.Clear();
        foreach (var list in new[] { _painted, _queued, _edits, _passes })
            list.Clear();
        _longest = 0;
        _keyAt = 0;
    }

    private static string NameOf(DispatcherOperation operation)
    {
        var method = typeof(DispatcherOperation).GetField("_method", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?.GetValue(operation) as Delegate;
        return $"{method?.Method.DeclaringType?.Name}.{method?.Method.Name} ({operation.Priority})";
    }

    private static string Stats(List<double> values)
    {
        if (values.Count == 0)
            return "-";
        var sorted = values.OrderBy(v => v).ToList();
        string At(double share) => sorted[Math.Min(sorted.Count - 1, (int)(sorted.Count * share))].ToString("0.0", CultureInfo.InvariantCulture);
        return $"{At(0.5)} / {At(0.95)} / {At(1)} ms (median / 95% / worst)";
    }
}
