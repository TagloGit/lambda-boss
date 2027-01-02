using System.Runtime.InteropServices;

using LambdaBoss.Common;
using LambdaBoss.FormulaBar;
using LambdaBoss.FormulaBar.Editor;
using LambdaBoss.FormulaBar.Evaluation;
using LambdaBoss.FormulaBar.Undo;

using Excel = Microsoft.Office.Interop.Excel;

namespace LambdaBoss.Commands;

/// <summary>
///     The first commit's reads from Excel, done once ahead: .NET works out how to make each call the
///     first time it's made, and the first Enter of a session had to wait for all of them. Each step makes
///     one or two calls that the steps before it didn't, so that none holds Excel for long; the commit's own
///     methods come after their parts. They only read: nothing here may set a property, call a method of
///     Excel's that does something, or run as a macro. So the copy border, the clipboard, the selection, the
///     undo list and the workbook's "changed" mark stay as they are.
/// </summary>
internal static partial class FormulaBarCommand
{
    private const uint WarmUpGapMs = 20;
    private const uint WarmUpWaitMs = 300; // also how long there must have been no key and no mouse

    private static WarmUpSteps? _warmUp;
    private static UIntPtr _warmUpTimer;
    private static TimerProc? _warmUpProc; // kept alive while the timer runs

    /// <summary>Excel's thread. A plain timer: its message comes when nothing else waits, and it starts no macro.</summary>
    private static void StartWarmUp()
    {
        if (!_started || _warmUp is not null)
            return;
        _warmUp = new WarmUpSteps(WarmUpList());
        _warmUpProc ??= OnWarmUpTimer;
        _warmUpTimer = SetTimer(IntPtr.Zero, UIntPtr.Zero, WarmUpWaitMs, _warmUpProc);
    }

    private static void StopWarmUp()
    {
        if (_warmUpTimer != UIntPtr.Zero)
            KillTimer(IntPtr.Zero, _warmUpTimer);
        _warmUpTimer = UIntPtr.Zero;
    }

    private static void OnWarmUpTimer(IntPtr hwnd, uint msg, UIntPtr id, uint time)
    {
        StopWarmUp(); // none while a step runs
        if (!_started || ExcelGate.IsClosed || _warmUp is not { } steps)
            return;
        var ran = false;
        try
        {
            ran = steps.Turn(IsNobodyBusy());
            if (steps.IsFinished)
            {
                KeyGate.Log($"FormulaBar: warmed up, {steps}");
                return;
            }
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/warm-up", ex);
            return;
        }

        _warmUpTimer = SetTimer(IntPtr.Zero, UIntPtr.Zero, ran ? WarmUpGapMs : WarmUpWaitMs, _warmUpProc!);
    }

    /// <summary>Excel in front and ready, no edit, no dialog, and no key or mouse just now. Only Windows is asked.</summary>
    private static bool IsNobodyBusy()
    {
        if (FormulaBarOverlay.EditingAnyThread || ExcelEditCommit.IsRunning || KeyGate.IsInputWaiting)
            return false;
        var front = FormulaBarNative.GetForegroundWindow();
        if (!KeyGate.IsOurs(front) || FormulaBarNative.ClassOf(front) != FormulaBarNative.ExcelMainClass || ExcelEditCommit.HasDialog(front))
            return false;
        var last = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        return GetLastInputInfo(ref last) && unchecked((uint)Environment.TickCount - last.Time) >= WarmUpWaitMs
                                          && !KeyGate.IsDown(VkLeftButton) && FormulaBarKeyHook.IsExcelReady();
    }

    /// <summary>Notes what a step got from Excel, to be released after it.</summary>
    private sealed class Taken : IDisposable
    {
        private readonly List<object?> _all = new();

        public T Take<T>(T o)
        {
            _all.Add(o);
            return o;
        }

        public void Dispose() => _all.ForEach(HiddenSheetEvaluator.Release);
    }

    private static IReadOnlyList<(string, Func<bool>)> WarmUpList()
    {
        // Each step starts from the active cell of that moment: the user may have moved on, or closed the workbook.
        static (string, Func<bool>) OnCell(string name, Action<Taken, Excel.Range> read) => (name, () =>
        {
            using var taken = new Taken();
            if (taken.Take<Excel.Range?>(App.ActiveCell) is not { } cell)
                return false;
            read(taken, cell);
            return true;
        });

        static (string, Func<bool>) OnBook(string name, Action<Taken, Excel.Workbook, Excel.Worksheet> read) =>
            OnCell(name, (taken, cell) =>
            {
                var sheet = taken.Take(cell.Worksheet);
                read(taken, taken.Take(BookOf(sheet)), sheet);
            });

        static (string, Func<bool>) OnSource(string name, Action<Excel.Range, SourceCell> read) => (name, () =>
        {
            using var taken = new Taken();
            if (ActiveSource() is not { } source || taken.Take(Resolve(source)) is not { } cell)
                return false;
            read(cell, source);
            return true;
        });

        static (string, Func<bool>) OnExcel(string name, Action<Taken, Excel.Application> read) => (name, () =>
        {
            using var taken = new Taken();
            read(taken, App);
            return true;
        });

        return new (string, Func<bool>)[]
        {
            OnExcel("Excel's window", (taken, app) => _ = app.Hwnd),
            OnCell("active cell", (_, _) => { }),
            OnCell("its sheet", (taken, cell) => taken.Take(cell.Worksheet)),
            OnBook("its workbook", (_, _, _) => { }),
            OnBook("workbook's name", (taken, book, sheet) => _ = book.Name),
            OnBook("sheet's name", (taken, book, sheet) => _ = sheet.Name),
            OnCell("address", (taken, cell) => _ = cell.Address[false, false]),
            ("active cell, all", () => ActiveSource() is not null),
            OnExcel("workbooks", (taken, app) => taken.Take(app.Workbooks)),
            OnBook("workbook by name", (taken, book, _) => taken.Take(taken.Take(App.Workbooks)[book.Name])),
            OnBook("sheets", (taken, book, _) => taken.Take(book.Worksheets)),
            OnBook("sheet by name", (taken, book, sheet) => taken.Take((Excel.Worksheet)taken.Take(book.Worksheets)[sheet.Name])),
            OnSource("cell found", (_, _) => { }),
            OnBook("windows", (taken, book, _) => taken.Take(book.Windows)),
            OnBook("how many", (taken, book, unused) => _ = taken.Take(book.Windows).Count),
            OnBook("a window", (taken, book, unused) => _ = taken.Take(taken.Take(book.Windows)[1]).Hwnd),
            OnSource("workbook in front", (cell, _) => OtherWorkbookInFront(cell)),
            OnSource("own window", (cell, _) => OwnWindow(cell, out var _)),
            OnExcel("selection", (_, _) => CellsSelected()),
            OnSource("selected", (_, source) => IsSelected(source, null)),
            OnBook("protected", (taken, book, sheet) => _ = sheet.ProtectContents),
            OnCell("may be edited", (taken, cell) => _ = cell.AllowEdit),
            OnSource("locked", (cell, _) => IsLocked(cell)),
            OnSource("cell text", (cell, _) => CellText(cell)),
            OnExcel("separators", (taken, app) => _ = app.International[5]),
            OnExcel("reference style", (taken, app) => _ = app.ReferenceStyle),
            OnExcel("language settings", (taken, app) => taken.Take(app.LanguageSettings)),
            OnExcel("locale", (_, app) => LocaleOf(app)),
            OnSource("format", (cell, _) => FormatOf(cell)),
            OnSource("still on the cell", (_, source) => IsActive(source)),
            OnExcel("moves after Enter", (taken, app) => _ = app.MoveAfterReturn),
            OnExcel("Enter's option", (_, app) => EnterOption(app))
        };
    }

    private const ushort VkLeftButton = 0x01;

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);
}
