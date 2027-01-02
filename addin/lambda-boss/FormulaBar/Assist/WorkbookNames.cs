using System.Diagnostics;
using System.Runtime.InteropServices;

using ExcelDna.Integration;

using LambdaBoss.Common;

namespace LambdaBoss.FormulaBar.Assist;

/// <summary>A defined name as Excel has it. Broken ones are left out.</summary>
internal readonly record struct NameRow(string Name, string RefersTo, string Comment);

/// <summary>
///     Reads a workbook's defined names while the user types: a few milliseconds at a time, with a gap
///     after each slice for Excel's own work. In one go, a thousand names held Excel's thread, and the
///     keys still waiting there, for a good part of a second. Those who ask at the same time share a read.
/// </summary>
internal static class WorkbookNames
{
    private static readonly TimeSpan Slice = TimeSpan.FromMilliseconds(8);
    private const int GapMs = 5;

    /// <summary>A read this recent is used again.</summary>
    private static readonly TimeSpan Reuse = TimeSpan.FromSeconds(3);

    private sealed class Reading
    {
        public readonly List<NameRow> Rows = new();
        public readonly List<Action<IReadOnlyList<NameRow>?>> Waiting = new();
        public int Next = 1;
        public int Slices;
        public double Longest;
    }

    // Excel's thread only.
    private static readonly Dictionary<string, Reading> Running = new(StringComparer.OrdinalIgnoreCase);
    private static (string Workbook, DateTime Utc, IReadOnlyList<NameRow> Rows)? _last;

    /// <summary>
    ///     Any thread: calls <paramref name="done" /> on Excel's thread (macro context) with the names,
    ///     or null when the workbook has gone. Not at all when Excel is shutting down.
    /// </summary>
    public static void Read(string workbook, Action<IReadOnlyList<NameRow>?> done) =>
        ExcelAsyncUtil.QueueAsMacro(() =>
        {
            if (!ExcelGate.Allows("the names read"))
                return;
            if (_last is { } last && last.Workbook == workbook && DateTime.UtcNow - last.Utc < Reuse)
            {
                done(last.Rows);
                return;
            }

            if (Running.TryGetValue(workbook, out var running))
            {
                running.Waiting.Add(done);
                return;
            }

            var reading = new Reading();
            reading.Waiting.Add(done);
            Running[workbook] = reading;
            Go(workbook, reading);
        });

    private static long _hurryUntil; // UTC ticks

    /// <summary>Any thread: Enter is waiting for the names, so for <paramref name="time" /> they're read in one go.</summary>
    public static void Hurry(TimeSpan time) =>
        Interlocked.Exchange(ref _hurryUntil, (DateTime.UtcNow + time).Ticks);

    private static bool Hurried => DateTime.UtcNow.Ticks < Interlocked.Read(ref _hurryUntil);

    private static void Go(string workbook, Reading reading)
    {
        if (!ExcelGate.Allows("the names read"))
        {
            Running.Remove(workbook);
            return;
        }

        var timer = Stopwatch.StartNew();
        var finished = false;
        var gone = false;
        object? books = null;
        object? wb = null;
        object? names = null;
        try
        {
            books = (object)((dynamic)ExcelDnaUtil.Application).Workbooks;
            wb = (object)((dynamic)books)[workbook];
            names = (object)((dynamic)wb).Names;
            var count = Convert.ToInt32(((dynamic)names).Count);
            while (reading.Next <= count && (timer.Elapsed < Slice || Hurried))
                ReadOne(names, reading.Next++, reading.Rows);
            finished = reading.Next > count;
        }
        catch (Exception ex)
        {
            if (ex is not COMException)
                Logger.Error("FormulaBar/names", ex);
            gone = true;
        }
        finally
        {
            Release(names);
            Release(wb);
            Release(books);
        }

        reading.Slices++;
        reading.Longest = Math.Max(reading.Longest, timer.Elapsed.TotalMilliseconds);
        if (!finished && !gone)
        {
            Later(() => Go(workbook, reading));
            return;
        }

        Running.Remove(workbook);
        if (!gone)
            _last = (workbook, DateTime.UtcNow, reading.Rows);
        if (KeyTrace.IsOn)
            Logger.Info($"FormulaBar/keytrace: {reading.Rows.Count} names read in {reading.Slices} slices, the longest {reading.Longest:0} ms");
        foreach (var done in reading.Waiting)
            Later(() => done(gone ? null : reading.Rows));
    }

    private static void ReadOne(object names, int index, List<NameRow> rows)
    {
        object? item = null;
        try
        {
            item = (object)((dynamic)names).Item(index);
            dynamic name = item;
            rows.Add(new NameRow((string)name.Name, (string)name.RefersTo, (string?)name.Comment ?? ""));
        }
        catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            // A broken name: skip it.
        }
        finally
        {
            Release(item);
        }
    }

    /// <summary>
    ///     On Excel's thread after a gap. Queued straight away, one piece would follow the other: posted
    ///     work goes before the keyboard's.
    /// </summary>
    public static void Later(Action action) =>
        Task.Delay(GapMs).ContinueWith(_ => ExcelAsyncUtil.QueueAsMacro(() =>
        {
            if (ExcelGate.Allows("the names read"))
                action();
        }), TaskScheduler.Default);

    private static void Release(object? o)
    {
        if (o is not null && Marshal.IsComObject(o))
            Marshal.ReleaseComObject(o);
    }
}
