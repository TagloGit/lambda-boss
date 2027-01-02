using System.Diagnostics;
using System.Runtime.InteropServices;

using ExcelDna.Integration;

using LambdaBoss.Common;
using LambdaBoss.FormulaBar.Editor;

namespace LambdaBoss.FormulaBar.Undo;

/// <summary>A commit through Excel's own edit, and who to tell how it went (both on Excel's thread).</summary>
internal sealed record EditCommit(
    IntPtr ExcelWindow,
    string Text,
    bool Unchanged,
    FinishKey Finish,
    string Before,
    Func<string?> Now,
    Action Succeeded,
    Action<string?> Failed,
    Action<string> NotIn,
    Action NoEdit,
    Func<bool> IsOnCell,
    Action OtherCell,
    Action Interrupted)
{
    /// <summary>The cell isn't as it was, or has the text.</summary>
    public bool IsWritten() => Now() is var now && (now != Before || now == Text);
}

/// <summary>
///     Writes a cell the way the user would in Excel's bar: F2, paste, Enter, as real keys (spec 0023,
///     second pass). So Ctrl+Z works, with everything before it still there. F2 goes alone; once Excel
///     is seen to be editing, the paste; once the text is seen in the edit, Enter. A timer watches.
///     F2 not opening an edit (a macro has the key) is <see cref="EditCommit.NoEdit" />. Excel refusing (a dialog, or staying in
///     its edit) is cleared away and reported, and the overlay still has the text. F2 is only for the
///     commit's own cell: see <see cref="MayOpen" />. Excel's thread only.
/// </summary>
internal static class ExcelEditCommit
{
    private const int TickMs = 10;

    /// <summary>Ticks (about 15 ms each, none while Excel calculates) before giving up.</summary>
    private const int MaxTicks = 500;

    private static EditCommit? _job;
    private static ClipboardKeeper? _clipboard;
    private static Stopwatch _clock = new();
    private static readonly CommitWaits Waits = new(); // for the log only
    private static TimerProc? _timerProc; // kept alive while the timer runs
    private static UIntPtr _timer;
    private static int _ticks;
    private static int _quietTicks;
    private static int _escapes;
    private static bool _changed;
    private static bool _refused;

    /// <summary>F2 was sent, the rest not yet.</summary>
    private static bool _opening;

    /// <summary>In the edit, and Enter not sent yet.</summary>
    private static bool _filling;

    /// <summary>The paste has to wait: another program has the clipboard.</summary>
    private static bool _fillWaits;

    /// <summary>How long another program may keep the clipboard.</summary>
    private const int FillMs = 2000;

    private static int _fillAge; // but for the time Excel was busy
    private static int _fillLook;
    private static string? _editBefore;
    private static bool _wasInEdit;
    private static CommitCheck.Verdict _verdict; // of the last look at the edit
    private static bool _f2Again;
    private static bool _f2Back;
    private const int ModeEdit = 2; // xlModeEdit

    /// <summary>Another program came in front meanwhile: no more keys until the user is back.</summary>
    private static bool _away;

    /// <summary>The other workbook the user was in when Excel's edit was ended: Excel may leave it for the formula's own.</summary>
    private static IntPtr _backTo;

    /// <summary>Not called off only for another program in front: Excel answered with a dialog, took too long, or Alt never came up.</summary>
    private static bool _isAnswered;

    /// <summary>Since this commit began, Excel has said that it closes or saves a workbook, whichever.</summary>
    private static bool _announced;

    /// <summary>A dialog that is the user's is up, or was until just now.</summary>
    private static bool _isLeft;

    /// <summary>A dialog that isn't ours to close is up: keys pressed now are the user's answer to it. Excel's thread.</summary>
    public static bool IsTheirDialogUp => _isLeft && _job is { } job && IsWindow(job.ExcelWindow) && !IsWindowEnabled(job.ExcelWindow);

    private static IntPtr _dialog; // the last one seen; what follows is about it
    private static int _dialogTries;
    private static bool _saidNo;

    /// <summary>When Alt or Win was first seen down; null: it's up.</summary>
    private static int? _switchingSince;

    private static CommitKeys.Content _content;
    private static int _notDelivered;
    private static double _cellMs; // to see which cell is active, as Excel takes F2

    /// <summary>Times keys had to be sent again, for a modifier the user pressed just before them.</summary>
    private static int _sentAgain;

    /// <summary>About a second of Excel being ready.</summary>
    private const int MaxSentAgain = 60;
    private static string? _reason;

    /// <summary>Excel didn't object, and still the text isn't in: why.</summary>
    private static string? _notIn;

    /// <summary>A commit's keys are on their way: selection and cell changes now are its own.</summary>
    public static bool IsRunning => _job is not null;

    /// <summary>Excel says a cell on the sheet changed: the formula is in.</summary>
    public static void NoteChange()
    {
        if (!_changed)
            StepTimes.Commit.Step("Excel says changed");
        _changed = true;
    }

    /// <summary>
    ///     Excel closes or saves a workbook: a dialog from now on can be its question about that. For this
    ///     commit only, so a close called off doesn't change how the next one is watched.
    /// </summary>
    public static void NoteClosingOrSaving() => _announced = _job is not null;

    /// <summary>
    ///     Asked as Excel takes the F2, and only then. A click on a sheet tab, or a macro, can have moved the
    ///     selection since it was sent, and the text would go over another cell. Anything but a clear yes is
    ///     a no. Never ask for the active cell while Excel is editing: it hung when we did.
    /// </summary>
    public static bool MayOpen()
    {
        if (_job is not { } job || !IsWindowEnabled(job.ExcelWindow))
            return false;
        if (!FormulaBarKeyHook.IsExcelReady())
            return _f2Again; // the first one has opened the edit after all: this one only switches its mode
        var clock = Stopwatch.StartNew();
        StepTimes.Commit.Step("F2 taken");
        var onCell = job.IsOnCell();
        StepTimes.Commit.Step("cell checked");
        _cellMs = clock.Elapsed.TotalMilliseconds;
        if (!onCell)
            KeyGate.Log($"FormulaBar: not on the formula's cell as Excel takes F2: kept from it (looked in {_cellMs:0.0} ms)");
        return onCell;
    }

    /// <summary>
    ///     The keyboard is in the formula's own workbook window, asked as Excel takes each key. Nowhere is
    ///     fine: with another program in front, Excel's keys still go where they went. Only Windows is asked.
    /// </summary>
    public static bool HasKeyboard() =>
        _job is { } job && IsWindowEnabled(job.ExcelWindow) && FormulaBarNative.TopLevelOf(FormulaBarNative.GetFocus()) is var top && (top == IntPtr.Zero || top == job.ExcelWindow);

    private static bool IsOtherWorkbook(IntPtr front, EditCommit job) =>
        KeyGate.IsOurs(front) && FormulaBarNative.RootOwnerOf(front) != job.ExcelWindow
                              && FormulaBarNative.ClassOf(front) == FormulaBarNative.ExcelMainClass;

    /// <summary>
    ///     Starts a commit; the source cell must be active and the key gate holding. False, with
    ///     nothing touched, when the keyboard can't be had: write directly instead.
    /// </summary>
    public static bool Start(EditCommit job)
    {
        if (_job is not null)
            return false;
        _clock = Stopwatch.StartNew();
        Waits.Start(Environment.TickCount);
        ClipboardKeeper? clipboard = null;
        var content = job.Unchanged ? CommitKeys.Content.Unchanged
            : job.Text.Length == 0 ? CommitKeys.Content.Empty
            : CommitKeys.Content.Paste;
        if (content == CommitKeys.Content.Paste)
        {
            clipboard = new ClipboardKeeper();
            clipboard.Borrow(job.Text); // busy: there is time until Excel's edit is open
            StepTimes.Commit.Step("clipboard");
            Waits.Did("the clipboard, before F2", Environment.TickCount);
        }

        // Gone there since the caller looked: taking the keyboard would pull the user back.
        var left = IsOtherWorkbook(FormulaBarNative.GetForegroundWindow(), job);
        if (left || !FocusGrid(job.ExcelWindow))
        {
            Logger.Info(left ? "FormulaBar: another workbook came in front before the commit: writing directly" : "FormulaBar: Excel's sheet didn't take the keyboard: writing directly");
            clipboard?.Restore();
            return false;
        }

        var modifiers = KeyGate.HeldModifiers();
        if (!KeyGate.SendBatch(CommitKeys.OpenEdit(Down(modifiers)), modifiers, job.ExcelWindow))
        {
            clipboard?.Restore();
            return false;
        }

        StepTimes.Commit.Step("F2 sent");
        Waits.Did("the keyboard back to the sheet", Environment.TickCount);
        Waits.Because("F2");
        _job = job;
        _clipboard = clipboard;
        _content = content;
        _opening = true;
        _ticks = _quietTicks = _escapes = _notDelivered = _sentAgain = _dialogTries = 0;
        _announced = _isLeft = _saidNo = false;
        _dialog = IntPtr.Zero;
        _changed = _refused = _away = _isAnswered = _filling = _fillWaits = _wasInEdit = false;
        _editBefore = null;
        _verdict = CommitCheck.Verdict.Done;
        _f2Again = _f2Back = false;
        _switchingSince = null;
        _backTo = IntPtr.Zero;
        _reason = _notIn = null;
        _timerProc = OnTimer;
        _timer = SetTimer(IntPtr.Zero, UIntPtr.Zero, TickMs, _timerProc);
        return true;
    }

    /// <summary>
    ///     What to let go first. Enter itself is usually still down: let go, so Excel sees a fresh press.
    /// </summary>
    private static List<ushort> Down(IEnumerable<ushort> modifiers) =>
        modifiers.Concat(KeyGate.UpsHeldBack()).Concat(KeyGate.ModifiersTaken())
            .Concat(new[] { CommitKeys.VkReturn, CommitKeys.VkTab }.Where(KeyGate.IsDown)).Distinct().ToList();

    /// <summary>Gives the sheet of <paramref name="excelWindow" /> the keyboard. Excel's thread.</summary>
    public static bool FocusGrid(IntPtr excelWindow)
    {
        var desk = FormulaBarNative.FindWindowEx(excelWindow, IntPtr.Zero, "XLDESK", null);
        var grid = desk == IntPtr.Zero
            ? IntPtr.Zero
            : FormulaBarNative.FindWindowEx(desk, IntPtr.Zero, FormulaBarNative.SheetGridClass, null);
        if (grid == IntPtr.Zero)
            return false;
        // Never over another program; the focus below is then what the user comes back to.
        var front = FormulaBarNative.GetForegroundWindow();
        if (front != excelWindow && KeyGate.IsOurs(front))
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
                End(_changed && _wasInEdit);
        }
    }

    /// <summary>
    ///     One look at Excel. A timer message only comes once the queue is empty, so when the batch has
    ///     been delivered Excel has dealt with it, unless it put up a dialog.
    /// </summary>
    private static void Watch(EditCommit job)
    {
        Waits.Look(Environment.TickCount);
        if (_isLeft)
        {
            Waits.Because("a dialog of the user's");
            AfterTheirDialog(job);
            return;
        }

        var front = FormulaBarNative.GetForegroundWindow();
        if (front == IntPtr.Zero)
        {
            Waits.Because("no window in front");
            return; // between two windows
        }

        var ours = KeyGate.IsOurs(front);
        if (!ours)
        {
            if (!_away)
            {
                _away = true;
                Logger.Info("FormulaBar: another program came in front during a commit");
            }

            KeyGate.HoldOn(); // what was typed after Enter is dropped once the overlay has its text again

            if (_opening || _filling || KeyGate.BatchDelivered)
                _clipboard?.Restore(); // Excel has pasted already, or won't
        }

        if (!_away && (KeyGate.IsBatchElsewhere || IsOtherWorkbook(front, job)))
        {
            _away = true;
            Logger.Info("FormulaBar: another workbook came in front during a commit");
        }

        if (KeyGate.IsSwitching)
        {
            // Wait for Alt or Win to come up, and see who is in front then.
            var now = Environment.TickCount;
            _switchingSince ??= now;
            if (ours && now - _switchingSince > KeyGate.ForgottenMs)
                GiveUp(job);
            Waits.Because("Alt or Win down");
            return;
        }

        _switchingSince = null;
        if (ours)
            _ticks++;
        if (_ticks > MaxTicks)
        {
            Logger.Info("FormulaBar: Excel didn't finish the edit in time");
            _isAnswered = true; // a write would wait for the edit's end, and could go over something newer
            End(!_filling && _changed && IsIn(job));
            return;
        }

        // A tick comes when Excel has no more keys waiting: keys not seen after many went elsewhere.
        if (!KeyGate.BatchDelivered && _notDelivered++ < 50)
        {
            Waits.Because($"our keys to reach Excel ({(_opening ? "F2" : _filling ? "paste" : "finishing key")})");
            return;
        }

        if (!IsWindowEnabled(job.ExcelWindow))
        {
            Waits.Because("Excel's dialog");
            WatchDialog(job, front);
            return;
        }

        var editing = !FormulaBarKeyHook.IsExcelReady();
        if (KeyGate.BatchRest is { Count: > 0 } rest && !_refused && !_away)
        {
            if (_opening && !editing && !job.IsOnCell())
            {
                StopTimer();
                _job = null;
                _clipboard?.Restore();
                _clipboard = null;
                LogWaits();
                job.OtherCell();
                return;
            }

            if (_sentAgain++ < MaxSentAgain)
            {
                _notDelivered = _quietTicks = 0;
                KeyGate.HoldOn();
                var modifiers = KeyGate.HeldModifiers();
                Waits.Because("keys sent again");
                // Not sent: the next tick tries again.
                KeyGate.SendBatch(CommitKeys.LetGo(Down(modifiers)).Concat(rest).ToList(), modifiers, job.ExcelWindow);
                return;
            }

            _refused = true;
            _reason = "Shift, Ctrl or Alt seems to be held down. Tap it, then press Enter again.";
        }

        if (_opening && !_refused && !_away)
        {
            if (editing)
            {
                // The first F2 had opened it after all, and the second switched its mode: there Ctrl+End moves.
                if (_f2Again && !_f2Back && ReadEdit().Mode != ModeEdit)
                {
                    _f2Back = true;
                    Send(job, CommitKeys.OpenEdit);
                    return;
                }

                _opening = false;
                StepTimes.Commit.Step("edit open");
                _notDelivered = 0;
                KeyGate.HoldOn(); // after a long wait for Alt it may have opened
                if (_content == CommitKeys.Content.Unchanged)
                {
                    Send(job, down => CommitKeys.Finish(down, job.Finish));
                    return;
                }

                _filling = true;
                _fillAge = 0;
                _fillLook = Environment.TickCount;
                _editBefore = ReadEdit().Text;
                Fill(job);
                return;
            }

            Waits.Because("the edit to open");
            if (_quietTicks++ < 3)
                return;
            if (!_f2Again)
            {
                _f2Again = true;
                Logger.Info("FormulaBar: F2 didn't open Excel's edit: once more");
                Send(job, CommitKeys.OpenEdit);
                return;
            }

            StopTimer();
            _job = null;
            _clipboard?.Restore();
            _clipboard = null;
            LogWaits();
            job.NoEdit();
            return;
        }

        if (editing && _filling && !_refused && !_away)
        {
            if (_fillWaits || !IsFilled(job))
                Fill(job);
            else
                Send(job, down => CommitKeys.Finish(down, job.Finish));
            return;
        }

        if (editing)
        {
            Waits.Because("Excel still in its edit");
            if (!KeyGate.IsOurs(front))
                return; // Esc would go to the other program: once the user is back
            // Still in the edit. Once can be a moment in between; twice isn't.
            if (_quietTicks++ < 2)
                return;
            _refused = true;
            _quietTicks = 0;
            if (IsOtherWorkbook(front, job))
            {
                _backTo = front; // Esc ends the edit from there too
                Press(CommitKeys.VkEscape, front);
            }
            else if (front == job.ExcelWindow || FocusGrid(job.ExcelWindow))
                Press(CommitKeys.VkEscape, job.ExcelWindow);
            return;
        }

        // After a dialog only the cell tells: one that warned leaves the formula in it, and a
        // refused value (validation) is announced as a change and then taken back.
        End(_refused || _away ? !_opening && !_filling && job.IsWritten()
            : job.Unchanged || ((_changed || job.IsWritten()) && IsIn(job)));
    }

    /// <summary>Excel shows a dialog. Only its refusal of the formula is ours to close: see <see cref="DialogAnswer" />.</summary>
    private static void WatchDialog(EditCommit job, IntPtr front)
    {
        var dialog = Dialog(job.ExcelWindow);
        var mode = ReadEdit().Mode;
        var isNew = dialog != _dialog;
        if (isNew)
        {
            // Esc that closed the one before says nothing about this one.
            _dialog = dialog;
            _escapes = _dialogTries = _quietTicks = 0;
            _saidNo = false;
        }

        var text = isNew || _reason is null ? DialogText.Of(dialog) : _reason;
        // Excel draws its own message boxes; a macro's or an add-in's, and the one to pick a file, are of other classes.
        var isExcels = FormulaBarNative.ClassOf(dialog) == "NUIDialog";
        var isWarning = text?.IndexOf("circular reference", StringComparison.OrdinalIgnoreCase) >= 0; // to be read: the formula goes in
        if (!DialogAnswer.IsRefusal(isExcels && !isWarning, mode != 0, !_opening && !_filling, _announced))
        {
            LeaveDialog(dialog, mode);
            return;
        }

        _reason ??= text;
        if (isNew)
            Logger.Info($"FormulaBar: Excel answered with a dialog ({FormulaBarNative.ClassOf(dialog)}, edit mode {mode}): {text}");
        _refused = _isAnswered = true;

        if (_quietTicks++ % 5 != 0)
            return; // give the last Esc time
        int? buttons = _escapes > 0 ? DialogText.Buttons(dialog) : null;
        switch (DialogAnswer.Next(_dialogTries++, _escapes, _saidNo, buttons))
        {
            case DialogAnswer.Act.Esc:
                if (dialog != IntPtr.Zero && front == dialog && Press(CommitKeys.VkEscape, front))
                    _escapes++;
                break;
            case DialogAnswer.Act.No:
                _saidNo = true;
                Logger.Info("FormulaBar: Esc didn't close it: No");
                PostMessage(dialog, WmCommand, new IntPtr(IdNo), IntPtr.Zero);
                break;
            default:
                LeaveDialog(dialog, mode);
                break;
        }
    }

    /// <summary>The user answers it: the keyboard is theirs again, and the commit waits without touching anything.</summary>
    private static void LeaveDialog(IntPtr dialog, int mode)
    {
        Logger.Info($"FormulaBar: a dialog during the commit ({FormulaBarNative.ClassOf(dialog)}, edit mode {mode}"
                    + $"{(_announced ? ", Excel closes or saves" : "")}): left to the user");
        _isLeft = _isAnswered = true;
        _clipboard?.Restore();
        KeyGate.NoteTheirDialog();
        KeyGate.Drop("a dialog came up");
    }

    /// <summary>Once the user has answered: the cell tells whether the formula is in. If not, the overlay keeps it.</summary>
    private static void AfterTheirDialog(EditCommit job)
    {
        if (!IsWindow(job.ExcelWindow))
        {
            // Closed by that answer. Excel had said the cell changed: then it went with the workbook.
            var wasIn = _changed && !_opening && !_filling;
            if (!wasIn)
                _notIn = "its window was closed";
            End(wasIn);
            return;
        }

        if (!IsWindowEnabled(job.ExcelWindow))
            return;
        _ticks++;
        if (!FormulaBarKeyHook.IsExcelReady())
        {
            // It was about the formula after all, or came before Enter: out of the edit, as for a refusal.
            _isLeft = false;
            _refused = true;
            _quietTicks = 0;
            KeyGate.HoldOn();
            return;
        }

        var written = !_opening && !_filling && (job.Unchanged || job.IsWritten());
        if (!written)
            _notIn = "Excel was showing a dialog";
        End(written);
    }

    /// <summary>Pastes the text, or waits for the clipboard; too long, and the commit is refused.</summary>
    private static void Fill(EditCommit job)
    {
        var now = Environment.TickCount;
        _fillAge += Math.Min(unchecked(now - _fillLook), 50);
        _fillLook = now;
        if (_fillAge > FillMs)
        {
            _refused = true;
            _notIn = _fillWaits ? "another program is using the clipboard" : "pasting it into Excel's edit didn't work";
            Logger.Info($"FormulaBar: the text didn't get into Excel's edit: {_notIn}");
            return;
        }

        var waited = _fillWaits;
        _fillWaits = _content == CommitKeys.Content.Paste && !_clipboard!.Ready(job.Text);
        if (_fillWaits && !waited)
            Waits.Because($"the clipboard, open in {ClipboardKeeper.OpenedBy()}");
        if (!_fillWaits)
            Send(job, down => CommitKeys.Fill(down, _content), entering: false);
    }

    private static bool IsFilled(EditCommit job)
    {
        if (_content == CommitKeys.Content.Empty)
            return true;
        var edit = ReadEdit().Text;
        var verdict = CommitCheck.InEdit(job.Text, edit, _editBefore, _clipboard!.IsOurs);
        if (verdict != CommitCheck.Verdict.Done && verdict != _verdict)
            Logger.Info($"FormulaBar: after the paste Excel's edit has {edit?.Length.ToString() ?? "unknown"} characters, not {job.Text.Length} ({verdict})");
        _verdict = verdict;
        _wasInEdit = verdict == CommitCheck.Verdict.Done;
        return verdict != CommitCheck.Verdict.Missing;
    }

    /// <summary>After Enter: the cell has it.</summary>
    private static bool IsIn(EditCommit job)
    {
        var verdict = CommitCheck.InCell(job.Text, job.Before, job.Now(), _wasInEdit);
        if (verdict == CommitCheck.Verdict.Missing)
        {
            Logger.Info("FormulaBar: after Enter the cell doesn't have the text");
            _notIn = "Excel took it, but the cell doesn't show it";
        }
        else if (verdict == CommitCheck.Verdict.Unsure && !_wasInEdit)
            Logger.Info("FormulaBar: after Enter the cell has something else than the text: taken as Excel's form of it");
        return verdict != CommitCheck.Verdict.Missing;
    }

    /// <param name="entering">False: Enter is still to come.</param>
    private static void Send(EditCommit job, Func<List<ushort>, List<KeyStroke>> keys, bool entering = true)
    {
        _notDelivered = _quietTicks = 0;
        var modifiers = KeyGate.HeldModifiers();
        if (KeyGate.SendBatch(keys(Down(modifiers)), modifiers, job.ExcelWindow))
        {
            _filling = !entering;
            StepTimes.Commit.Step(!entering ? "paste sent" : _opening ? "F2 sent again" : "finishing key sent");
            Waits.Because(!entering ? "the paste" : _opening ? "F2" : "the finishing key");
            return;
        }

        _refused = true; // leave the edit, and say so
        _reason = "Excel lost the keyboard before it was in.";
    }

    /// <summary>What Excel's edit has in it; null when it doesn't say.</summary>
    private static (int Mode, string? Text) ReadEdit()
    {
        var info = new XlCall.FmlaInfo();
        if (XlCall.PenHelper(XlCall.xlGetFmlaInfo, ref info) != 0 || info.wPointMode == 0)
            return (0, null);
        return (info.wPointMode, info.lpch == IntPtr.Zero ? null : Marshal.PtrToStringUni(info.lpch, Math.Max(0, info.cch)));
    }

    /// <summary>
    ///     Alt or Win has seemed down for so long that its release was lost. With it, a real Esc could
    ///     switch programs, so Excel's edit window is posted one; the overlay still has the text.
    /// </summary>
    private static void GiveUp(EditCommit job)
    {
        Logger.Info("FormulaBar: Alt or Win down for 10 s during a commit: given up");
        var editing = !FormulaBarKeyHook.IsExcelReady();
        if (editing && IsWindowEnabled(job.ExcelWindow)) // with a dialog up, that would get it
            PostMessage(FormulaBarNative.GetFocus(), WmKeyDown, new IntPtr(CommitKeys.VkEscape), new IntPtr(1));
        _isAnswered = true;
        _reason = "Alt or the Windows key seems to be held down. Tap it, then press Enter again.";
        End(!editing && !_opening && !_filling && (_changed || job.IsWritten()) && IsIn(job));
    }

    /// <summary>One key to <paramref name="front" />, a window of Excel's own thread. False when it isn't in front.</summary>
    private static bool Press(ushort vk, IntPtr front) =>
        FormulaBarNative.GetWindowThreadProcessId(front, out _) == FormulaBarNative.GetCurrentThreadId()
        && KeyGate.HeldModifiers() is var modifiers
        && KeyGate.SendBatch(CommitKeys.LetGo(Down(modifiers)).Concat(new[] { new KeyStroke(vk, false), new KeyStroke(vk, true) }).ToList(), modifiers, front);

    private static void LogWaits()
    {
        if (Waits.End(Environment.TickCount) is { } line)
            Logger.Info($"FormulaBar: {line}");
    }

    private static void End(bool written)
    {
        StopTimer();
        StepTimes.Commit.Step("outcome seen");
        Waits.Did("a look at the cell", Environment.TickCount);
        var job = _job;
        _job = null;
        _clipboard?.Restore();
        _clipboard = null;
        if (job is null)
            return;
        StepTimes.Commit.Step("clipboard given back");
        Waits.Did("the clipboard given back", Environment.TickCount);
        LogWaits();
        if (_backTo != IntPtr.Zero && FormulaBarNative.GetForegroundWindow() == job.ExcelWindow)
            FormulaBarNative.SetForegroundWindow(_backTo);
        Logger.Info($"FormulaBar: commit through Excel's edit {(written ? "done" : _away && !_isAnswered ? "interrupted" : "refused")} in {_clock.ElapsedMilliseconds} ms "
                    + $"({job.Text.Length} characters, {job.Finish}; cell checked in {_cellMs:0.0} ms)");
        // Excel can have entered it itself as the other window came in front: then only in the active cell.
        var fillsAll = _away && !_isAnswered && job.Finish is FinishKey.CtrlEnter or FinishKey.CtrlShiftEnter;
        if (written && !fillsAll)
            job.Succeeded();
        else if (_notIn is not null)
            job.NotIn(_notIn);
        else if (_away && !_isAnswered)
            job.Interrupted();
        else
            job.Failed(_reason ?? (_away ? "another program came in front before it was in." : null));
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

    private const uint WmKeyDown = 0x0100;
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
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool EnumThreadWindows(uint thread, EnumProc proc, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
}
