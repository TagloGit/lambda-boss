using System.Diagnostics;
using System.Runtime.InteropServices;

using ExcelDna.Integration;

using LambdaBoss.Common;

namespace LambdaBoss.FormulaBar.Assist;

/// <summary>A defined name as Excel has it. Broken ones are left out.</summary>
internal readonly record struct NameRow(string Name, string RefersTo, string Comment);

/// <summary>What the typing help and chaining know of a workbook: names, tables with their columns, visible sheets.</summary>
internal sealed class WorkbookParts
{
    public List<NameRow> Names { get; } = new();
    public List<(string Name, IReadOnlyList<string> Columns)> Tables { get; } = new();
    public List<string> Sheets { get; } = new();
}

/// <summary>
///     Reads a workbook's names, sheets and tables while the user types: a few milliseconds at a time, with a gap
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
        public WorkbookParts Parts = new();
        public readonly List<Action<WorkbookParts?>> Waiting = new();

        /// <summary>Those who need only the names of names and tables: Enter may be waiting for them.</summary>
        public readonly List<Action<WorkbookParts?>> WaitingForNames = new();

        // The next to read, from 1. NextTable 0: the sheet itself.
        public int NextName = 1;
        public int NextSheet = 1;
        public int NextTable;

        /// <summary>Where each table is, and the next one (from 0) to read the columns of.</summary>
        public readonly List<(int Sheet, int Table)> Places = new();
        public int NextColumns;
        public bool NamesDone;

        // How many there were: another count between two slices moves the places, so it starts again.
        public int? NameCount;
        public int? SheetCount;
        public readonly Dictionary<int, int> TableCounts = new();
        public int Restarts;

        public void Restart()
        {
            Parts = new WorkbookParts();
            (NextName, NextSheet, NextTable, NextColumns) = (1, 1, 0, 0);
            (NameCount, SheetCount) = (null, null);
            Places.Clear();
            TableCounts.Clear();
            Restarts++;
        }

        public int Slices;
        public double Longest;
    }

    // Excel's thread only.
    private static readonly Dictionary<string, Reading> Running = new(StringComparer.OrdinalIgnoreCase);
    private static (string Workbook, DateTime Utc, WorkbookParts Parts)? _last;

    /// <summary>
    ///     Any thread: calls <paramref name="done" /> on Excel's thread (macro context) with what it read,
    ///     or null when the workbook has gone. Not at all when Excel is shutting down. With
    ///     <paramref name="namesOnly" /> it comes sooner, and the tables' columns may be missing.
    /// </summary>
    public static void Read(string workbook, Action<WorkbookParts?> done, bool namesOnly = false) =>
        ExcelAsyncUtil.QueueAsMacro(() =>
        {
            if (!ExcelGate.Allows("the names read"))
                return;
            if (_last is { } last && last.Workbook == workbook && DateTime.UtcNow - last.Utc < Reuse)
            {
                done(last.Parts);
                return;
            }

            if (Running.TryGetValue(workbook, out var running))
            {
                if (namesOnly && running.NamesDone)
                    done(running.Parts);
                else
                    (namesOnly ? running.WaitingForNames : running.Waiting).Add(done);
                return;
            }

            var reading = new Reading();
            (namesOnly ? reading.WaitingForNames : reading.Waiting).Add(done);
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
        object? sheets = null;
        try
        {
            books = (object)((dynamic)ExcelDnaUtil.Application).Workbooks;
            wb = (object)((dynamic)books)[workbook];
            names = (object)((dynamic)wb).Names;
            var count = Convert.ToInt32(((dynamic)names).Count);
            sheets = (object)((dynamic)wb).Worksheets;
            var sheetCount = Convert.ToInt32(((dynamic)sheets).Count);
            if ((reading.NameCount is { } n && n != count) || (reading.SheetCount is { } s && s != sheetCount))
                reading.Restart();
            (reading.NameCount, reading.SheetCount) = (count, sheetCount);
            while (reading.NextName <= count && More())
                ReadOne(names, reading.NextName++, reading.Parts.Names);
            while (reading.NextName > count && reading.NextSheet <= sheetCount && More())
                ReadSheet(sheets, reading, More);
            reading.NamesDone = reading.NextName > count && reading.NextSheet > sheetCount;
            while (reading.NamesDone && reading.NextColumns < reading.Places.Count && More())
                ReadColumns(sheets, reading);
            finished = reading.NamesDone && reading.NextColumns >= reading.Places.Count;
            bool More() => timer.Elapsed < Slice || Hurried;
        }
        catch (Exception ex)
        {
            if (ex is not COMException)
                Logger.Error("FormulaBar/names", ex);
            gone = true;
        }
        finally
        {
            Release(sheets);
            Release(names);
            Release(wb);
            Release(books);
        }

        if (reading.NamesDone || gone)
        {
            StepTimes.Opening.Step("names read");
            var parts = gone ? null : reading.Parts;
            foreach (var done in reading.WaitingForNames)
                done(parts);
            reading.WaitingForNames.Clear();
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
            _last = (workbook, DateTime.UtcNow, reading.Parts);
        if (KeyTrace.IsOn)
            Logger.Info($"FormulaBar/keytrace: {reading.Parts.Names.Count} names and {reading.Parts.Tables.Count} tables read in {reading.Slices} slices, the longest {reading.Longest:0} ms, started again {reading.Restarts} times");
        foreach (var done in reading.Waiting)
            Later(() => done(gone ? null : reading.Parts));
    }

    /// <summary>Reads on in the next sheet, one table at a time, while there's <paramref name="more" /> time.</summary>
    private static void ReadSheet(object sheets, Reading reading, Func<bool> more)
    {
        object? sheet = null;
        object? tables = null;
        try
        {
            sheet = (object)((dynamic)sheets).Item(reading.NextSheet);
            if (reading.NextTable == 0)
            {
                if (Convert.ToInt32(((dynamic)sheet).Visible) == -1)
                    reading.Parts.Sheets.Add((string)((dynamic)sheet).Name);
                reading.NextTable = 1;
            }

            tables = (object)((dynamic)sheet).ListObjects;
            var count = Convert.ToInt32(((dynamic)tables).Count);
            if (reading.TableCounts.TryGetValue(reading.NextSheet, out var before) && before != count)
            {
                reading.Restart();
                return;
            }

            reading.TableCounts[reading.NextSheet] = count;
            while (reading.NextTable <= count && more())
            {
                object? table = null;
                try
                {
                    table = (object)((dynamic)tables).Item(reading.NextTable);
                    reading.Parts.Tables.Add(((string)((dynamic)table).Name, Array.Empty<string>()));
                    reading.Places.Add((reading.NextSheet, reading.NextTable++));
                }
                finally
                {
                    Release(table);
                }
            }

            if (reading.NextTable > count)
            {
                reading.NextSheet++;
                reading.NextTable = 0;
            }
        }
        finally
        {
            Release(tables);
            Release(sheet);
        }
    }

    /// <summary>The next table's columns. Another table in its place: it all starts again.</summary>
    private static void ReadColumns(object sheets, Reading reading)
    {
        var (sheetAt, tableAt) = reading.Places[reading.NextColumns];
        object? sheet = null;
        object? tables = null;
        object? table = null;
        try
        {
            sheet = (object)((dynamic)sheets).Item(sheetAt);
            tables = (object)((dynamic)sheet).ListObjects;
            if (Convert.ToInt32(((dynamic)tables).Count) == reading.TableCounts[sheetAt])
            {
                table = (object)((dynamic)tables).Item(tableAt);
                var name = (string)((dynamic)table).Name;
                if (name == reading.Parts.Tables[reading.NextColumns].Name)
                {
                    reading.Parts.Tables[reading.NextColumns++] = (name, ColumnsOf(table));
                    return;
                }
            }

            reading.NamesDone = false;
            reading.Restart();
        }
        finally
        {
            Release(table);
            Release(tables);
            Release(sheet);
        }
    }

    /// <summary>The header row in one call; column by column when it's hidden.</summary>
    private static IReadOnlyList<string> ColumnsOf(object table)
    {
        object? header = null;
        try
        {
            header = (object?)((dynamic)table).HeaderRowRange;
            if (header is not null)
                return (object?)((dynamic)header).Value2 switch
                {
                    object[,] cells => cells.Cast<object?>().Select(c => c?.ToString() ?? "").ToList(),
                    { } one => new[] { one.ToString() ?? "" },
                    _ => Array.Empty<string>()
                };
        }
        finally
        {
            Release(header);
        }

        object? columns = null;
        try
        {
            columns = (object)((dynamic)table).ListColumns;
            var names = new List<string>();
            var count = Convert.ToInt32(((dynamic)columns).Count);
            for (var i = 1; i <= count; i++)
            {
                object? column = null;
                try
                {
                    column = (object)((dynamic)columns).Item(i);
                    names.Add((string)((dynamic)column).Name);
                }
                finally
                {
                    Release(column);
                }
            }

            return names;
        }
        finally
        {
            Release(columns);
        }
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
