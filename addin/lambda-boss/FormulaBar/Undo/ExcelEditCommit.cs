using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

using LambdaBoss.Common;
using LambdaBoss.FormulaBar.Editor;

namespace LambdaBoss.FormulaBar.Undo;

/// <summary>A commit through Excel's own edit, and who to tell how it went (both on Excel's thread).</summary>
internal sealed record EditCommit(
    IntPtr ExcelWindow,
    string Text,
    bool Unchanged,
    FinishKey Finish,
    Func<bool> IsWritten,
    Action Succeeded,
    Action<string?> Failed);

/// <summary>
///     Writes a cell the way the user would in Excel's bar: F2, paste, Enter, as real keys (spec 0023,
///     second pass). So Ctrl+Z works, with everything before it still there. The keys go in one
///     piece; a timer then watches Excel work through them. Excel refusing (a dialog, or staying in
///     its edit) is cleared away and reported, and the overlay still has the text. Excel's thread only.
/// </summary>
internal static class ExcelEditCommit
{
    private const int TickMs = 10;

    /// <summary>Ticks (about 15 ms each, none while Excel calculates) before giving up.</summary>
    private const int MaxTicks = 500;

    private static EditCommit? _job;
    private static ClipboardKeeper? _clipboard;
    private static Stopwatch _clock = new();
    private static TimerProc? _timerProc; // kept alive while the timer runs
    private static UIntPtr _timer;
    private static int _ticks;
    private static int _quietTicks;
    private static int _escapes;
    private static bool _changed;
    private static bool _refused;
    private static string? _reason;

    /// <summary>A commit's keys are on their way: selection and cell changes now are its own.</summary>
    public static bool IsRunning => _job is not null;

    /// <summary>Excel says a cell on the sheet changed: the formula is in.</summary>
    public static void NoteChange() => _changed = true;

    /// <summary>
    ///     Starts a commit; the source cell must be active and the key gate holding. False, with
    ///     nothing touched, when the clipboard or the keyboard can't be had: write directly instead.
    /// </summary>
    public static bool Start(EditCommit job)
    {
        if (_job is not null)
            return false;
        _clock = Stopwatch.StartNew();
        ClipboardKeeper? clipboard = null;
        var content = job.Unchanged ? CommitKeys.Content.Unchanged
            : job.Text.Length == 0 ? CommitKeys.Content.Empty
            : CommitKeys.Content.Paste;
        if (content == CommitKeys.Content.Paste)
        {
            clipboard = new ClipboardKeeper();
            if (!clipboard.Borrow(job.Text))
            {
                Logger.Info("FormulaBar: the clipboard is busy: writing directly");
                return false;
            }
        }

        if (!FocusGrid(job.ExcelWindow))
        {
            Logger.Info("FormulaBar: Excel's sheet didn't take the keyboard: writing directly");
            clipboard?.Restore();
            return false;
        }

        _job = job;
        _clipboard = clipboard;
        _ticks = _quietTicks = _escapes = 0;
        _changed = _refused = false;
        _reason = null;

        var modifiers = KeyGate.HeldModifiers();
        // Enter itself is usually still down: let go, so Excel sees a fresh press.
        var down = modifiers.Concat(new[] { CommitKeys.VkReturn, CommitKeys.VkTab }.Where(KeyGate.IsDown));
        KeyGate.SendBatch(CommitKeys.Batch(down, content, job.Finish), modifiers);

        _timerProc = OnTimer;
        _timer = SetTimer(IntPtr.Zero, UIntPtr.Zero, TickMs, _timerProc);
        return true;
    }

    /// <summary>Gives the sheet of <paramref name="excelWindow" /> the keyboard. Excel's thread.</summary>
    public static bool FocusGrid(IntPtr excelWindow)
    {
        var desk = FormulaBarNative.FindWindowEx(excelWindow, IntPtr.Zero, "XLDESK", null);
        var grid = desk == IntPtr.Zero
            ? IntPtr.Zero
            : FormulaBarNative.FindWindowEx(desk, IntPtr.Zero, FormulaBarNative.SheetGridClass, null);
        if (grid == IntPtr.Zero)
            return false;
        if (FormulaBarNative.GetForegroundWindow() != excelWindow)
            FormulaBarNative.SetForegroundWindow(excelWindow);
        if (FormulaBarNative.GetFocus() != grid)
            SetFocus(grid);
        return FormulaBarNative.GetForegroundWindow() == excelWindow && FormulaBarNative.GetFocus() == grid;
    }

    /// <summary>Excel is showing a dialog.</summary>
    public static bool HasDialog(IntPtr excelWindow) => !IsWindowEnabled(excelWindow);

    /// <summary>The feature is stopping mid-commit: give the clipboard back.</summary>
    public static void Abandon()
    {
        StopTimer();
        _clipboard?.Restore();
        _clipboard = null;
        _job = null;
    }

    private static void OnTimer(IntPtr hwnd, uint msg, UIntPtr id, uint time)
    {
        try
        {
            if (_job is { } job)
                Watch(job);
            else
                StopTimer();
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/commit watch", ex);
            if (_ticks > MaxTicks)
                End(_changed);
        }
    }

    /// <summary>
    ///     One look at Excel. A timer message only comes once the queue is empty, so when the batch has
    ///     been delivered Excel has dealt with it, unless it put up a dialog.
    /// </summary>
    private static void Watch(EditCommit job)
    {
        _ticks++;
        if (_ticks > MaxTicks)
        {
            Logger.Info("FormulaBar: Excel didn't finish the edit in time");
            End(_changed);
            return;
        }

        if (!KeyGate.BatchDelivered)
            return;

        if (!IsWindowEnabled(job.ExcelWindow))
        {
            if (_changed)
            {
                // The formula is in, and Excel has something to say about it (a circular
                // reference): that's for the user to read.
                End(true);
                return;
            }

            var dialog = Dialog(job.ExcelWindow);
            if (!_refused)
            {
                _refused = true;
                _reason = TextOf(dialog);
                Logger.Info($"FormulaBar: Excel answered with a dialog ({FormulaBarNative.ClassOf(dialog)}): {_reason}");
            }

            if (_quietTicks++ % 5 != 0)
                return; // give the last Esc time
            _escapes++;
            if (_escapes <= 3)
                Press(CommitKeys.VkEscape);
            else if (dialog != IntPtr.Zero)
                PostMessage(dialog, _escapes % 2 == 0 ? WmCommand : WmClose, new IntPtr(IdNo), IntPtr.Zero);
            return;
        }

        if (!FormulaBarKeyHook.IsExcelReady())
        {
            // Still in the edit. Once can be a moment in between; twice isn't.
            if (_quietTicks++ < 2)
                return;
            _refused = true;
            _quietTicks = 0;
            Press(CommitKeys.VkEscape);
            return;
        }

        if (_refused)
        {
            End(false);
            return;
        }

        End(_changed || job.Unchanged || job.IsWritten());
    }

    private static void Press(ushort vk) =>
        KeyGate.SendBatch(new[] { new KeyStroke(vk, false), new KeyStroke(vk, true) }, Array.Empty<ushort>());

    private static void End(bool written)
    {
        StopTimer();
        var job = _job;
        _job = null;
        _clipboard?.Restore();
        _clipboard = null;
        if (job is null)
            return;
        Logger.Info($"FormulaBar: commit through Excel's edit {(written ? "done" : "refused")} in {_clock.ElapsedMilliseconds} ms "
                    + $"({job.Text.Length} characters, {job.Finish})");
        if (written)
            job.Succeeded();
        else
            job.Failed(_reason);
    }

    private static void StopTimer()
    {
        if (_timer != UIntPtr.Zero)
            KillTimer(IntPtr.Zero, _timer);
        _timer = UIntPtr.Zero;
    }

    /// <summary>The dialog Excel is showing: in front, or the first window of this thread that isn't Excel's or ours.</summary>
    private static IntPtr Dialog(IntPtr excelWindow)
    {
        var front = FormulaBarNative.GetForegroundWindow();
        if (IsDialog(front))
            return front;
        var found = IntPtr.Zero;
        EnumThreadWindows(FormulaBarNative.GetCurrentThreadId(), (h, _) =>
        {
            if (!IsDialog(h))
                return true;
            found = h;
            return false;
        }, IntPtr.Zero);
        return found;

        bool IsDialog(IntPtr h) =>
            h != IntPtr.Zero && h != excelWindow && h != FormulaBarOverlay.HandleAnyThread
            && FormulaBarNative.IsWindowVisible(h) && IsWindowEnabled(h)
            && FormulaBarNative.GetWindowThreadProcessId(h, out _) == FormulaBarNative.GetCurrentThreadId()
            && FormulaBarNative.ClassOf(h) != FormulaBarNative.ExcelMainClass;
    }

    /// <summary>A dialog's title and what its labels say, or null when it can't be read.</summary>
    private static string? TextOf(IntPtr dialog)
    {
        if (dialog == IntPtr.Zero)
            return null;
        var parts = new List<string>();
        var title = TitleOf(dialog);
        if (title.Length > 0 && !title.StartsWith("Microsoft Excel", StringComparison.Ordinal))
            parts.Add(title);
        if (FormulaBarNative.ClassOf(dialog) == "#32770")
            EnumChildWindows(dialog, (h, _) =>
            {
                if (FormulaBarNative.ClassOf(h) == "Static" && TitleOf(h) is { Length: > 3 } text)
                    parts.Add(text);
                return true;
            }, IntPtr.Zero);
        return parts.Count == 0 ? null : string.Join(" ", parts);
    }

    private static string TitleOf(IntPtr window)
    {
        var sb = new StringBuilder(1024);
        GetWindowText(window, sb, sb.Capacity);
        return sb.ToString().Trim();
    }

    private const uint WmClose = 0x0010;
    private const uint WmCommand = 0x0111;
    private const int IdNo = 7;

    private delegate void TimerProc(IntPtr hwnd, uint msg, UIntPtr id, uint time);

    private delegate bool EnumProc(IntPtr hwnd, IntPtr param);

    [DllImport("user32.dll")]
    private static extern UIntPtr SetTimer(IntPtr hWnd, UIntPtr id, uint elapse, TimerProc proc);

    [DllImport("user32.dll")]
    private static extern bool KillTimer(IntPtr hWnd, UIntPtr id);

    [DllImport("user32.dll")]
    private static extern IntPtr SetFocus(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool EnumThreadWindows(uint thread, EnumProc proc, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr parent, EnumProc proc, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);
}
