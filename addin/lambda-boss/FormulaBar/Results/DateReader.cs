using System.Runtime.CompilerServices;

using ExcelDna.Integration;

using LambdaBoss.Common;
using LambdaBoss.FormulaBar.Evaluation;

using Excel = Microsoft.Office.Interop.Excel;

namespace LambdaBoss.FormulaBar.Results;

/// <summary>Reads the number formats of the cells a result came from (<see cref="DateSources" />). Any thread.</summary>
internal static class DateReader
{
    private const int MaxColumns = 40;

    /// <summary>Which of the result's columns are dates, or null when none is (or it can't be told).</summary>
    public static async Task<IReadOnlyList<DateKind>?> ReadAsync(EvalResult result, string workbook)
    {
        if (result.IsRefused || result.IsFunction || !DateSources.MayHoldDates(result) || DateSources.Of(result.Formula) is not { } source)
            return null;
        var kinds = await Queue(workbook, source);
        return kinds is null ? null : DateSources.Match(kinds, source.ByColumn, result.Cols);
    }

    [MethodImpl(MethodImplOptions.NoInlining)] // keeps ExcelDna's runtime out of the unit tests
    private static Task<IReadOnlyList<DateKind>?> Queue(string workbook, DateSources.Source source)
    {
        var done = new TaskCompletionSource<IReadOnlyList<DateKind>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        ExcelAsyncUtil.QueueAsMacro(() =>
        {
            try
            {
                done.TrySetResult(ExcelGate.Allows("reading number formats") ? Read(workbook, source) : null);
            }
            catch (Exception ex)
            {
                Logger.Info("FormulaBar: number formats not read: " + ex.Message);
                done.TrySetResult(null);
            }
        });
        // Excel busy or in a dialog: show the numbers as they are rather than wait.
        Task.Delay(500).ContinueWith(_ => done.TrySetResult(null), TaskScheduler.Default);
        return done.Task;
    }

    private static IReadOnlyList<DateKind> Read(string workbook, DateSources.Source source)
    {
        var held = new List<object?>();
        T Hold<T>(T o)
        {
            held.Add(o);
            return o;
        }

        try
        {
            var app = (Excel.Application)ExcelDnaUtil.Application;
            var book = Hold(Hold(app.Workbooks)[workbook]);
            var sheet = (Excel.Worksheet)Hold((object)Hold(book.Worksheets)[source.Sheet]);
            var range = Hold(sheet.Range[source.Address]);
            var columns = Hold(range.Columns);
            var rows = Hold(range.Rows).Count;
            if (columns.Count > MaxColumns)
                return Array.Empty<DateKind>();
            var kinds = new List<DateKind>();
            for (var c = 1; c <= columns.Count; c++)
            {
                var column = (Excel.Range)Hold((object)columns[c]);
                // Mixed formats give no string, and no dates: a number there might not be one. Under a
                // heading (a text, so never taken for a date) the rest decides.
                object? format = (object?)column.NumberFormat;
                if (format is not string && rows > 1
                    && (object?)((Excel.Range)Hold((object)column.Cells[1, 1])).Value2 is string)
                    format = ((Excel.Range)Hold((object)((Excel.Range)Hold((object)column.Offset[1, 0])).Resize[rows - 1, 1])).NumberFormat;
                kinds.Add(DateSources.KindOf(format as string));
            }

            return kinds;
        }
        finally
        {
            for (var i = held.Count - 1; i >= 0; i--)
                HiddenSheetEvaluator.Release(held[i]);
        }
    }
}
