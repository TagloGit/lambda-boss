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
///     first time it's made, and the first Enter of a session had to wait for all of them. The steps go
///     through the same methods as a commit, since each call in the code is worked out for itself. They
///     only read: nothing here may touch the clipboard, the selection, the undo list or the workbook.
/// </summary>
internal static partial class FormulaBarCommand
{
    private const uint WarmUpGapMs = 50;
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

    private static IReadOnlyList<(string, Func<bool>)> WarmUpList()
    {
        // Each step finds the active cell for itself: the user may have moved on, or closed the workbook.
        static (string, Func<bool>) OnCell(string name, Action<Excel.Range, SourceCell> read) => (name, () =>
        {
            if (ActiveSource() is not { } source || Resolve(source) is not { } cell)
                return false;
            try
            {
                read(cell, source);
                return true;
            }
            finally
            {
                HiddenSheetEvaluator.Release(cell);
            }
        });

        return new (string, Func<bool>)[]
        {
            ("active cell", () => ActiveSource() is not null),
            OnCell("cell found", (_, _) => { }),
            OnCell("windows", (cell, _) => OtherWorkbookInFront(cell)),
            OnCell("selection", (_, source) => IsSelected(source, null)),
            OnCell("locked", (cell, _) => IsLocked(cell)),
            OnCell("Excel's window", (cell, _) => OwnWindow(cell, out var _)),
            OnCell("cell text", (cell, _) => CellText(cell)),
            ("locale", () => LocaleOf(_app!) is not null),
            OnCell("format", (cell, _) => FormatOf(cell)),
            OnCell("still on the cell", (_, source) => IsActive(source)),
            ("Enter's option", () => EnterOption(_app!) is var _)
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
