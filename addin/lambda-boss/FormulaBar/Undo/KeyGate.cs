using System.Runtime.InteropServices;

using LambdaBoss.Common;
using LambdaBoss.FormulaBar.Editor;

namespace LambdaBoss.FormulaBar.Undo;

/// <summary>
///     Keeps typing in order while the keyboard changes hands between the overlay and Excel. From
///     <see cref="Hold" /> every key pressed, in either window, is kept; <see cref="Release" /> plays
///     them back to whichever window has the keyboard by then. A keyboard hook on both threads, in
///     front of the formula bar's other hooks. What to keep and play back is decided in
///     <see cref="GateKeeper" />; here is the Windows side. Our own keys carry a scan code no keyboard sends, so
///     they are told apart from the user's: those of a commit always pass, and those played back pass
///     unless a hold has begun again (an = played back opens the overlay, say), which keeps them.
///     Keys are only ever sent while this Excel is in front; otherwise what is held is given up. Every
///     state ends by itself in the end: the keyboard must never stay dead.
/// </summary>
internal static class KeyGate
{
    private const int WhKeyboard = 2;
    private const ushort VkF10 = 0x79;
    private const int WhGetMessage = 3;

    /// <summary>Scan codes of our keys: none is assigned to a key (0x64 to 0x6E are F13 to F23).</summary>
    private const ushort BatchScan = 0x6F;
    private const ushort PlayBackScan = 0x61;

    /// <summary>The right Shift's: the hook only says Shift, and tells the two apart by scan code.</summary>
    private const ushort PlayBackRightShiftScan = 0x62;

    /// <summary>Modifiers let go for another program: no gate or hook of ours counts them.</summary>
    private const ushort LetGoScan = 0x63;

    /// <summary>A hold this old was forgotten.</summary>
    public const int ForgottenMs = GateKeeper.ForgottenMs;

    private static readonly HookLock Gate = new();
    private static readonly GateKeeper Keeper = new(new Windows());

    private static FormulaBarNative.HookProc? _proc; // kept alive while installed
    private static IntPtr _excelHook;
    private static IntPtr _overlayHook;
    private static FormulaBarNative.HookProc? _messageProc; // kept alive while installed
    private static IntPtr _messageHook;
    private static bool _emptyNext; // Excel's thread only
    private static uint _excelThread;
    private static uint _overlayThread;

    private const int LookMs = 10;
    private const int MaxLooks = 50;
    private static TimerProc? _timerProc; // kept alive while the timer runs
    private static Func<bool>? _ready;
    private static Action<Action>? _release;
    private static string? _dropWhy;
    private static Func<bool>? _andSoon;
    private static int _soonLooks;

    private static int _holdToRelease;
    private static UIntPtr _timer;
    private static int _looks;

    /// <summary>Installs one thread's hook: call on Excel's thread and on the overlay's.</summary>
    public static void Install(bool excelThread)
    {
        using (Gate.Enter())
        {
            _proc ??= Proc;
            if (excelThread)
                _excelThread = FormulaBarNative.GetCurrentThreadId();
            else
                _overlayThread = FormulaBarNative.GetCurrentThreadId();
            ref var hook = ref excelThread ? ref _excelHook : ref _overlayHook;
            if (hook != IntPtr.Zero)
                return;
            hook = FormulaBarNative.SetWindowsHookEx(WhKeyboard, _proc, IntPtr.Zero, FormulaBarNative.GetCurrentThreadId());
            _freeProc ??= OnFreeTimer;
            SetTimer(IntPtr.Zero, UIntPtr.Zero, FreeMs, _freeProc);
            _orderProc ??= OnOrderTimer;
            SetTimer(IntPtr.Zero, UIntPtr.Zero, OrderMs, _orderProc);
            if (hook == IntPtr.Zero)
                Log($"FormulaBar: key gate not installed (error {Marshal.GetLastWin32Error()}); fast typing after Enter may be lost");
            if (!excelThread || hook == IntPtr.Zero)
                return;
            _messageProc ??= OnMessage;
            _messageHook = FormulaBarNative.SetWindowsHookEx(WhGetMessage, _messageProc, IntPtr.Zero, FormulaBarNative.GetCurrentThreadId());
            if (_messageHook == IntPtr.Zero)
                Log($"FormulaBar: message hook not installed (error {Marshal.GetLastWin32Error()}); very fast typing after Enter may come out of order");
        }
    }

    public static void Uninstall()
    {
        using (Gate.Enter())
        {
            if (_excelHook != IntPtr.Zero)
                FormulaBarNative.UnhookWindowsHookEx(_excelHook);
            if (_overlayHook != IntPtr.Zero)
                FormulaBarNative.UnhookWindowsHookEx(_overlayHook);
            if (_messageHook != IntPtr.Zero)
                FormulaBarNative.UnhookWindowsHookEx(_messageHook);
            _excelHook = _overlayHook = _messageHook = IntPtr.Zero;
            StopTimer();
            Keeper.GiveUp("stopping");
            Keeper.Forget();
        }
    }

    /// <summary>
    ///     Keeps every key from now on. Called on the thread that is giving the keyboard away. Returns the
    ///     hold's number, for <see cref="Release" />.
    /// </summary>
    public static int Hold(bool entering = false)
    {
        NoteFree();
        using (Gate.Enter())
        {
            Keeper.Hold(entering);
            return Keeper.HoldNumber;
        }
    }

    /// <summary>Any thread: keys are being kept or played back.</summary>
    public static bool IsKeeping => !Keeper.IsIdle;

    /// <summary>
    ///     A click on the sheet takes its place behind every key typed before it, and keys typed from now
    ///     on wait behind it. <paramref name="turn" /> gets the turn's number when it comes, and ends it
    ///     with <see cref="EndTurn" /> or <see cref="PutBack(int, bool)" />. It is called under the lock:
    ///     only queue work in it. Excel's thread.
    /// </summary>
    /// <param name="window">The workbook window clicked. When another one has come in front by its turn, the click is lost.</param>
    public static void KeepClick(Action<int> turn, bool committing, IntPtr window)
    {
        using (Gate.Enter())
            Keeper.KeepClick(turn, committing, window.ToInt64());
    }

    /// <summary>The click is done, and the keys after it follow; or it can't be, and they go with it. On the thread that gets them.</summary>
    public static void EndTurn(int turn, bool done)
    {
        using (Gate.Enter())
            Keeper.EndTurn(turn, done);
    }

    /// <summary>
    ///     True when the click must wait again: a key before it has begun a hold of its own since (Enter,
    ///     Esc, an = that opens the overlay), or <paramref name="busy" />. Its turn comes again after that.
    /// </summary>
    public static bool PutBack(int turn, bool busy)
    {
        using (Gate.Enter())
            return Keeper.PutBack(turn, busy);
    }

    /// <inheritdoc cref="GateKeeper.IsDropping" />
    public static bool IsDropping => Keeper.IsDropping;

    /// <summary>No key is kept or on its way. Any thread.</summary>
    public static bool IsIdle => Keeper.IsIdle;

    /// <summary>See <see cref="GateKeeper.LeadTo" />. Excel's thread.</summary>
    public static void LeadTo(IntPtr window)
    {
        using (Gate.Enter())
            Keeper.LeadTo(window.ToInt64());
    }

    /// <summary>See <see cref="GateKeeper.LeadOn" />. Excel's thread.</summary>
    public static void LeadOn(IntPtr window)
    {
        using (Gate.Enter())
            Keeper.LeadOn(window.ToInt64());
    }

    /// <summary>See <see cref="GateKeeper.HasLeftSinceEnter" />.</summary>
    public static bool HasLeftSinceEnter
    {
        get
        {
            using (Gate.Enter())
                return Keeper.HasLeftSinceEnter;
        }
    }

    /// <summary>See <see cref="GateKeeper.EditWindow" />. Excel's thread.</summary>
    public static void EditIn(IntPtr window)
    {
        using (Gate.Enter())
            Keeper.EditWindow = window.ToInt64();
    }

    /// <summary>The same hold goes on, but the keyboard goes back from the overlay to Excel. Before it does.</summary>
    public static void TurnBack()
    {
        NoteFree();
        using (Gate.Enter())
            Keeper.TurnBack();
    }

    /// <summary>The key that began this hold is to be played back too, before all others. False: it is lost. Any thread.</summary>
    public static bool PutBack(ushort vk)
    {
        using (Gate.Enter())
            return Keeper.PutBack(vk);
    }

    /// <inheritdoc cref="GateKeeper.IsClickKept" />
    public static bool IsClickKept()
    {
        using (Gate.Enter())
            return Keeper.IsClickKept;
    }

    /// <summary>Goes on keeping keys, for as long again. Any thread.</summary>
    public static void HoldOn()
    {
        NoteFree();
        using (Gate.Enter())
            Keeper.HoldOn();
    }

    /// <summary>Plays the kept keys back to the window that has the keyboard, and opens the gate. On the thread that gets them.</summary>
    /// <param name="hold">The hold it ends; when another has begun since, nothing happens.</param>
    /// <param name="dropWhy">See <see cref="ReleaseOnceOpen" />.</param>
    public static void Release(int hold, string? dropWhy = null)
    {
        NoteFree();
        using (Gate.Enter())
            Keeper.Release(hold, dropWhy);
    }

    /// <summary>
    ///     For when the overlay has the keyboard, and Excel has taken every key that was still waiting
    ///     for it: released sooner, such a key would come after later ones. Excel's thread.
    /// </summary>
    /// <param name="onOverlay">Runs what it is given on the overlay's thread. See <see cref="ReleaseWhen" />.</param>
    /// <param name="dropWhy">Give up the letters kept, for this reason, instead of playing them back.</param>
    public static void ReleaseOnceOpen(Action<Action> onOverlay, string? dropWhy = null) =>
        ReleaseOnce(() => !FormulaBarOverlay.OpeningAnyThread, onOverlay, dropWhy);

    /// <summary>The same, for when <paramref name="ready" /> says so.</summary>
    public static void ReleaseOnce(Func<bool> ready, Action<Action> onOverlay, string? dropWhy = null) =>
        ReleaseWhen(() => ready() && (!IsKeyWaiting || _looks >= MaxLooks), onOverlay, dropWhy);

    /// <summary>
    ///     Looks from a timer on Excel's thread, whose message only comes when nothing else waits.
    ///     <paramref name="onReceiver" /> runs the play-back on the thread that gets the keys: sent from
    ///     another while that one is taking a key, Windows lost some and let others through.
    /// </summary>
    /// <param name="ready">Waited for, however long it takes.</param>
    /// <param name="dropWhy">See <see cref="ReleaseOnceOpen" />.</param>
    /// <param name="andSoon">Waited for after that, for half a second or so.</param>
    public static void ReleaseWhen(Func<bool> ready, Action<Action> onReceiver, string? dropWhy = null, Func<bool>? andSoon = null)
    {
        StopTimer();
        _looks = 0;
        _ready = ready;
        _release = onReceiver;
        _dropWhy = dropWhy;
        _andSoon = andSoon;
        _soonLooks = 0;
        _holdToRelease = Keeper.HoldNumber;
        _timerProc ??= OnTimer;
        _timer = SetTimer(IntPtr.Zero, UIntPtr.Zero, LookMs, _timerProc);
        if (_timer == UIntPtr.Zero)
            onReceiver(() => Release(_holdToRelease, dropWhy));
    }

    private static void OnTimer(IntPtr hwnd, uint msg, UIntPtr id, uint time)
    {
        NoteExcelRuns();
        _looks++;
        if (_ready?.Invoke() == false)
            return;
        // Some of the last play-back may still be on its way: those keys come first.
        using (Gate.Enter())
            if (Keeper.IsPlayBackComing)
                return;
        if (_andSoon?.Invoke() == false && _soonLooks++ < MaxLooks)
            return;
        StopTimer();
        var (hold, why) = (_holdToRelease, _dropWhy);
        _release?.Invoke(() => Release(hold, why));
    }

    private static void StopTimer()
    {
        if (_timer != UIntPtr.Zero)
            KillTimer(IntPtr.Zero, _timer);
        _timer = UIntPtr.Zero;
    }

    /// <summary>A key waits for this thread to take it.</summary>
    /// <summary>For this thread.</summary>
    public static bool IsKeyWaiting => (GetQueueStatus(QsKey) >> 16 & QsKey) != 0;

    /// <summary>A key or a click waits for this thread to take it.</summary>
    public static bool IsInputWaiting => GetQueueStatus(QsKey | QsMouseButton) >> 16 != 0;

    /// <summary>
    ///     Opens the gate without the kept keys: a refused formula (they were meant for the next cell),
    ///     or another program in front. Any thread.
    /// </summary>
    public static void Drop(string why)
    {
        using (Gate.Enter())
            Keeper.Drop(why);
    }

    /// <summary>Any thread: a window of this Excel, or the overlay, has the keyboard.</summary>
    public static bool IsOurs(IntPtr window)
    {
        FormulaBarNative.GetWindowThreadProcessId(window, out var process);
        return window != IntPtr.Zero && process == OwnProcess;
    }

    /// <summary>
    ///     A window of the rest of the add-in is in front: the popup, Gather, or the one that catches what is
    ///     typed until they are up. They have a thread of their own. The overlay's thread.
    /// </summary>
    public static bool IsInWindowOfAddIn =>
        FormulaBarNative.GetForegroundWindow() is var front && IsOurs(front)
        && FormulaBarNative.GetWindowThreadProcessId(front, out _) is var thread
        && thread != _excelThread && thread != FormulaBarNative.GetCurrentThreadId();

    /// <summary>The overlay or a workbook's window is in front, with no dialog, and a key goes to the cells or the overlay. Any thread.</summary>
    public static bool IsInCells
    {
        get
        {
            var front = FormulaBarNative.GetForegroundWindow();
            if (front == FormulaBarOverlay.HandleAnyThread)
                return true;
            if (FormulaBarNative.ClassOf(front) != FormulaBarNative.ExcelMainClass || ExcelEditCommit.HasDialog(front))
                return false;
            // The grid, the edit in the cell and the one in the formula bar: EXCEL7, EXCEL6, EXCEL<. Not the Name Box or a pane.
            var focus = FormulaBarNative.FocusOf(_excelThread);
            return focus == IntPtr.Zero || FormulaBarNative.ClassOf(focus) is var name
                && (name.StartsWith("EXCEL", StringComparison.Ordinal) || name.StartsWith("XL", StringComparison.Ordinal));
        }
    }

    /// <summary>The batch's keys have all reached Excel.</summary>
    public static bool BatchDelivered => Keeper.BatchDelivered;

    /// <inheritdoc cref="GateKeeper.IsBatchElsewhere" />
    public static bool IsBatchElsewhere => Keeper.IsBatchElsewhere;

    private static IntPtr _batchFor; // the window in front as the last batch was sent

    /// <summary>The user's own keys go to a dialog of theirs after a pause of this long.</summary>
    private const int DialogPauseMs = 300;

    private static int _dialogPress;

    /// <summary>A dialog came up during a commit, and the user is to answer it. Excel's thread.</summary>
    public static void NoteTheirDialog() => _dialogPress = Environment.TickCount;

    /// <summary>What Excel wasn't given of the batch: see <see cref="GateKeeper.BatchRest" />.</summary>
    public static IReadOnlyList<KeyStroke> BatchRest => Keeper.BatchRest;

    /// <summary>
    ///     Sends Excel a commit's keys in one piece. <paramref name="released" /> are the modifiers it
    ///     lets go that the user still holds. Excel's thread, while holding. False, with nothing sent,
    ///     when <paramref name="front" /> is not the window in front, or Windows refused.
    /// </summary>
    public static bool SendBatch(IReadOnlyList<KeyStroke> keys, IEnumerable<ushort> released, IntPtr front)
    {
        using (Gate.Enter())
        {
            if (front == IntPtr.Zero || IsSwitching || FormulaBarNative.GetForegroundWindow() != front)
                return false;
            _batchFor = front;
            return Keeper.SendBatch(keys, released);
        }
    }

    /// <summary>The modifiers held down now, as Windows sees them.</summary>
    public static List<ushort> HeldModifiers() =>
        CommitKeys.Modifiers.Where(IsDown).ToList();

    /// <summary>The modifiers this thread still has as down.</summary>
    public static IEnumerable<ushort> ModifiersTaken() =>
        CommitKeys.Modifiers.Where(m => FormulaBarNative.GetKeyState(m) < 0);

    /// <summary>Modifiers let go while the gate held: Excel has to hear of it before the next key.</summary>
    public static List<ushort> UpsHeldBack()
    {
        using (Gate.Enter())
            return Keeper.UpsHeldBack();
    }

    /// <summary>Alt or Win is down: letting it go, or any key with it, could act on another program.</summary>
    public static bool IsSwitching => CommitKeys.Switching.Any(IsDown);

    public static bool IsDown(ushort vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    /// <summary>
    ///     What a keyboard hook returns for a key its window isn't to get. Excel looks at a key first,
    ///     then asks for the next message of that kind, press or release. Swallowed, the same call would
    ///     go on through all others of that kind, past those of the other kind between them: the 1 of
    ///     =C6+1 came before Shift was up. So on Excel's thread the key goes through, emptied: the call
    ///     ends with it, and Excel has nothing to do.
    /// </summary>
    public static IntPtr Swallow()
    {
        if (_messageHook == IntPtr.Zero || FormulaBarNative.GetCurrentThreadId() != _excelThread)
            return new IntPtr(1);
        _emptyNext = true;
        return IntPtr.Zero;
    }

    private static volatile int _userActed = Environment.TickCount - 60000;
    private static volatile bool _isRepeat;
    private static volatile int _enterAt = Environment.TickCount - 60000;
    private static volatile int _overlayKeyAt = Environment.TickCount - 60000;

    /// <summary>
    ///     Since then the user has done what closing takes: a click in Excel, a key with Alt or Ctrl, or a
    ///     window told to close. Without any of that, a macro or an add-in closes the workbook. Excel's thread.
    /// </summary>
    public static bool CanUserHaveClosedSince(int then) => _userActed - then >= 0;

    /// <summary>The last key pressed, in Excel or the overlay, is held down and repeats. Any thread.</summary>
    public static bool IsKeyRepeating => _isRepeat;

    /// <summary>When the overlay's thread last got an Enter or Tab. Any thread.</summary>
    public static int EnterAt => _enterAt;

    /// <summary>The overlay's thread is still at work on the last key it got: it may not be in the text yet. Any thread.</summary>
    public static bool IsOverlayAtKey => _overlayKeyAt - _overlayFree >= 0;

    /// <summary>A mouse button was pressed in Excel: no key is being held down for a close.</summary>
    public static void NoteMouse()
    {
        _isRepeat = false;
        NoteUserActs();
    }

    /// <summary>See <see cref="CanUserHaveClosedSince" />. Any thread.</summary>
    public static void NoteUserActs()
    {
        _userActed = Environment.TickCount;
        if (FormulaBarNative.GetCurrentThreadId() == _excelThread)
            _excelActed = _userActed;
    }

    private static volatile int _excelActed = Environment.TickCount - 60000;

    /// <summary>When the user last clicked or pressed a key in Excel itself, not in the overlay. Any thread.</summary>
    public static int ExcelActedAt => _excelActed;

    /// <summary>Typed keys are kept or on their way back, or the overlay's thread got an Enter just now. Any thread.</summary>
    public static bool IsTypingOnItsWay
    {
        get
        {
            if (FormulaBarOverlay.EditingAnyThread && Environment.TickCount - _enterAt < 1000)
                return true;
            using (Gate.Enter())
                return Keeper.IsTypingKept;
        }
    }

    /// <summary>Called as Excel's thread is given a message, right after the keyboard hooks if it is a key.</summary>
    private static IntPtr OnMessage(int code, IntPtr wParam, IntPtr lParam)
    {
        const int removed = 1; // PM_REMOVE
        // The taskbar's Close, say: no press of ours to see. And a finger or a pen.
        if (code == 0 && Marshal.ReadInt32(lParam, IntPtr.Size) is var message
            && (message is 0x10 or 0x242 or 0x246 || (message == FormulaBarNative.WmSysCommand && (Marshal.ReadIntPtr(lParam, 2 * IntPtr.Size).ToInt64() & 0xFFF0) == FormulaBarNative.ScClose)))
            NoteUserActs();
        if (code == 0 && _emptyNext && (wParam.ToInt64() & removed) != 0
            && Marshal.ReadInt32(lParam, IntPtr.Size) is 0x100 or 0x101 or 0x104 or 0x105)
        {
            _emptyNext = false;
            Marshal.WriteInt32(lParam, IntPtr.Size, 0); // WM_NULL
            Marshal.WriteIntPtr(lParam, 2 * IntPtr.Size, IntPtr.Zero);
            Marshal.WriteIntPtr(lParam, 3 * IntPtr.Size, IntPtr.Zero);
        }

        return FormulaBarNative.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    private static IntPtr Proc(int code, IntPtr wParam, IntPtr lParam)
    {
        using var quiet = QuietWaits.Begin();
        try
        {
            if (code == 0)
            {
                if (FormulaBarNative.GetCurrentThreadId() == _excelThread)
                    _emptyNext = false;
                var scan = ScanOf(lParam);
                if (scan == LetGoScan)
                    return FormulaBarNative.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
                var withAlt = (lParam.ToInt64() & 0x20000000L) != 0;
                if (scan == BatchScan)
                {
                    var ofBatch = new KeyStroke((ushort)wParam.ToInt64(), (lParam.ToInt64() & 0x80000000L) != 0);
                    var refused = ofBatch is { Vk: CommitKeys.VkF2, Up: false } && !ExcelEditCommit.MayOpen();
                    // An Esc is for the window it was sent to, which can be a dialog: another can have come up since.
                    var elsewhere = ofBatch.Vk == CommitKeys.VkEscape
                        ? FormulaBarNative.GetForegroundWindow() is var now && now != IntPtr.Zero && now != _batchFor
                        : !ExcelEditCommit.HasKeyboard();
                    using (Gate.Enter())
                        if (Keeper.TakesBatchKey(ofBatch, withAlt, refused, elsewhere))
                            return Swallow();
                    return IntPtr.Zero; // to Excel, past every other hook
                }

                var down = (lParam.ToInt64() & 0x80000000L) == 0;
                _isRepeat = down && (lParam.ToInt64() & 0x40000000L) != 0;
                if (down && (CommitKeys.KindOf((ushort)wParam.ToInt64()) is CommitKeys.VkMenu or CommitKeys.VkControl || wParam.ToInt64() == VkF10 || IsDown(CommitKeys.VkMenu) || IsDown(CommitKeys.VkControl)))
                    NoteUserActs();
                // Not for Alt+F4: that types nothing. With Ctrl too it is AltGr, which does.
                if (down && FormulaBarNative.GetCurrentThreadId() != _excelThread && CommitKeys.KindOf((ushort)wParam.ToInt64()) == 0
                    && (!IsDown(CommitKeys.VkMenu) || IsDown(CommitKeys.VkControl)))
                    _overlayKeyAt = Environment.TickCount;
                if (down && FormulaBarNative.GetCurrentThreadId() == _excelThread && !IsPlayBackScan(scan))
                    _excelActed = Environment.TickCount;
                if (down && FormulaBarNative.GetCurrentThreadId() != _excelThread && wParam.ToInt64() is CommitKeys.VkReturn or CommitKeys.VkTab)
                    _enterAt = Environment.TickCount;

                if (!IsPlayBackScan(scan) && FormulaBarNative.GetCurrentThreadId() == _excelThread && ExcelEditCommit.IsTheirDialogUp)
                {
                    var vk = (ushort)wParam.ToInt64();
                    // Typed before the user can have seen it, or right on from there: not an answer to it.
                    if ((lParam.ToInt64() & 0x80000000L) == 0 && CommitKeys.KindOf(vk) == 0 && !CommitKeys.IsLock(vk) && _excelFree - _dialogPress < DialogPauseMs)
                    {
                        _dialogPress = Environment.TickCount;
                        Log("FormulaBar: a key typed as a dialog came up: dropped");
                        return Swallow();
                    }

                    return FormulaBarNative.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
                }

                if (down && !IsPlayBackScan(scan) && (!Keeper.IsIdle || wParam.ToInt64() is CommitKeys.VkReturn or CommitKeys.VkTab or CommitKeys.VkEscape))
                    using (Gate.Enter())
                        Keeper.NoteTyped(new KeyStroke((ushort)wParam.ToInt64(), false));

                if (!Keeper.IgnoresKeys)
                {
                    if (CommitKeys.IsLock((ushort)wParam.ToInt64()) && (lParam.ToInt64() & 0xC0000000L) == 0x40000000L && !IsPlayBackScan(scan))
                        return Swallow(); // held down it repeats, and turns nothing over
                    var key = new KeyStroke(SideOf((ushort)wParam.ToInt64(), lParam), (lParam.ToInt64() & 0x80000000L) != 0);
                    using (Gate.Enter())
                        if (Keeper.Takes(key, IsPlayBackScan(scan), withAlt))
                            return Swallow();
                }
            }
        }
        catch (Exception ex)
        {
            using (Gate.Enter())
                Keeper.Fail();
            Logger.Error("FormulaBar/key gate", ex);
        }

        return FormulaBarNative.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    /// <summary>Not from the hook itself: the log is a file with a lock of its own.</summary>
    public static void Log(string message) => ThreadPool.QueueUserWorkItem(_ => Logger.Info(message));

    /// <summary>The hook is told of a key that was played back.</summary>
    public static bool IsPlayedBack(IntPtr lParam) => IsPlayBackScan(ScanOf(lParam));

    private static bool IsPlayBackScan(ushort scan) => scan is PlayBackScan or PlayBackRightShiftScan;

    private static ushort ScanOf(IntPtr lParam) => (ushort)((lParam.ToInt64() >> 16) & 0xFF);

    /// <summary>The hook says Shift, Ctrl or Alt: which one, by its scan code and the extended bit.</summary>
    private static ushort SideOf(ushort vk, IntPtr lParam)
    {
        var extended = (lParam.ToInt64() & 0x01000000L) != 0;
        return vk switch
        {
            CommitKeys.VkShift => ScanOf(lParam) is 0x36 or PlayBackRightShiftScan ? CommitKeys.VkRShift : CommitKeys.VkLShift,
            CommitKeys.VkControl => extended ? CommitKeys.VkRControl : CommitKeys.VkLControl,
            CommitKeys.VkMenu => extended ? CommitKeys.VkRMenu : CommitKeys.VkLMenu,
            _ => vk
        };
    }

    private static int Send(IReadOnlyList<KeyStroke> keys, ushort scan)
    {
        var inputs = new Input[keys.Count];
        for (var i = 0; i < inputs.Length; i++)
            inputs[i] = new Input
            {
                Type = 1,
                U = new InputUnion
                {
                    Ki = new KeyboardInput
                    {
                        Vk = keys[i].Vk,
                        Scan = scan == PlayBackScan && keys[i].Vk == CommitKeys.VkRShift ? PlayBackRightShiftScan : scan,
                        Flags = (keys[i].Up ? 2u : 0u) | (IsExtended(keys[i].Vk) ? 1u : 0u)
                    }
                }
            };
        var sent = (int)SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(Input)));
        if (sent != inputs.Length)
            Log($"FormulaBar: SendInput sent {sent} of {inputs.Length} keys (error {Marshal.GetLastWin32Error()})");
        return sent;
    }

    // Without the flag these are the number pad's, and with Num Lock on Ctrl+Shift+Home selects nothing (#527).
    private static bool IsExtended(ushort vk) =>
        vk is >= 0x21 and <= 0x28 or 0x2D or 0x2E or CommitKeys.VkRControl or CommitKeys.VkRMenu
            or CommitKeys.VkLWin or CommitKeys.VkRWin or 0x6F;

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort Vk;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mi;
        [FieldOffset(0)] public KeyboardInput Ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion U;
    }

    /// <summary>Windows, as the gate sees it. Under the gate's lock.</summary>
    private sealed class Windows : IKeyWorld
    {
        public int Now => Environment.TickCount;

        public bool OnExcelThread => FormulaBarNative.GetCurrentThreadId() == _excelThread;

        public FrontWindow Front =>
            FormulaBarNative.GetForegroundWindow() is var front && front == IntPtr.Zero ? FrontWindow.None
            : IsOurs(front) ? FrontWindow.Ours : FrontWindow.Other;

        public bool IsInCells => KeyGate.IsInCells;

        public int ExcelRunsSince => Environment.TickCount - _excelRan > ExcelGapMs ? Environment.TickCount : _excelBack;

        public bool IsKeyWaiting => KeyGate.IsKeyWaiting;

        public bool IsDown(ushort vk) => KeyGate.IsDown(vk);

        public bool WasDown(ushort vk) => FormulaBarNative.GetKeyState(vk) < 0;

        public int Send(IReadOnlyList<KeyStroke> keys, bool playBack) => KeyGate.Send(keys, playBack ? PlayBackScan : BatchScan);

        public void LetGo(IReadOnlyList<KeyStroke> keys) => KeyGate.Send(keys, LetGoScan);

        // A timer of this thread: the one that gets the keys is to send them.
        public void LookAgainIn(int ms) => SetTimer(IntPtr.Zero, UIntPtr.Zero, (uint)ms, LookProc);

        public void Dropped(IReadOnlyList<KeyStroke> keys, string why)
        {
            KeyGate.Log($"FormulaBar: {keys.Count} key(s) or click(s) made meanwhile dropped ({why})");
        }

        public void Lost(int keys, bool afterEnter)
        {
            if (!_beeped)
                MessageBeep(0xFFFFFFFF);
            _beeped = true;
            Tell?.Invoke(LostText(afterEnter, IsEntryOpen && !FormulaBarOverlay.CommittingAnyThread));
        }

        public long Window => FormulaBarNative.RootOwnerOf(FormulaBarNative.GetForegroundWindow()).ToInt64();

        public long LastWindow => NoteWindow().Last.ToInt64();

        public int WindowSince => NoteWindow().Since;

        public long WindowBefore => NoteWindow().Before.ToInt64();

        public bool IsSettled => !FormulaBarOverlay.OpeningAnyThread && !ExcelEditCommit.IsRunning;

        // Excel's own mode only on its thread, and only what may be asked at any time.
        public bool IsEntryOpen => FormulaBarOverlay.EditingAnyThread || (OnExcelThread && !FormulaBarKeyHook.IsExcelReady());

        public bool IsOverlayOpen => FormulaBarOverlay.EditingAnyThread && !FormulaBarOverlay.CommittingAnyThread;

        public bool HasOverlayKeyboard => FormulaBarNative.GetForegroundWindow() is var front && front != IntPtr.Zero && front == FormulaBarOverlay.HandleAnyThread;

        public void LookOnOverlay(bool takeKeyboard) => OnOverlay?.Invoke(takeKeyboard);

        public int ExcelFreeAt => _excelFree;

        public int OverlayFreeAt => _overlayFree;

        public void Kept(int missing, int typedOn, bool again)
        {
            if (typedOn == 0 && !again)
                MessageBeep(0xFFFFFFFF);
            Tell?.Invoke("Keys or clicks were lost here. Check it, then press Enter again."
                         + (typedOn == 0 ? "" : " (What you typed after Enter was dropped.)"));
        }

        public void Log(string message) => KeyGate.Log(message);
    }

    /// <param name="isOpen">There is an entry that the keys can be missing from.</param>
    /// <remarks>Without a number: it can't always be known, and one too low has the user look for too little.</remarks>
    internal static string LostText(bool afterEnter, bool isOpen) =>
        afterEnter ? "Keys or clicks after Enter were dropped."
        : isOpen ? "Keys or clicks were lost. Check the formula before you press Enter."
        : "Keys or clicks were lost. If something didn't happen, do it again.";

    /// <summary>Told what the user has to know of keys that are gone. Any thread, under the gate's lock.</summary>
    public static Action<string>? Tell { get; set; }

    /// <summary>On the overlay's thread: take the keyboard, if true, and then <see cref="LookSoon" />. Any thread, under the gate's lock: only queue work in it.</summary>
    public static Action<bool>? OnOverlay { get; set; }

    /// <summary>A play-back that waits looks again, on the thread now running.</summary>
    public static void LookSoon() => SetTimer(IntPtr.Zero, UIntPtr.Zero, LookMs, LookProc);

    /// <summary>The mouse was pressed in a window of ours: see <see cref="GateKeeper.NoteClick" />. Any thread.</summary>
    public static void NoteClick()
    {
        if (Keeper.IgnoresKeys)
            return;
        using (Gate.Enter())
            Keeper.NoteClick();
    }

    /// <summary>See <see cref="GateKeeper.KeepsMove" />. The overlay's thread.</summary>
    public static bool KeepsMove()
    {
        using (Gate.Enter())
            return Keeper.KeepsMove();
    }

    private const int FreeMs = 100;
    private static TimerProc? _freeProc; // kept alive while a timer runs

    /// <summary>The order of keys on two threads hangs on how lately each was seen with none waiting.</summary>
    private const int OrderMs = 30;
    private static TimerProc? _orderProc;

    private static void OnOrderTimer(IntPtr hwnd, uint msg, UIntPtr id, uint time)
    {
        if ((FormulaBarNative.GetCurrentThreadId() == _excelThread ? _excelHook : _overlayHook) == IntPtr.Zero)
            KillTimer(IntPtr.Zero, id);
        else if (IsKeeping || FormulaBarOverlay.EditingAnyThread)
            NoteFree();
    }

    /// <summary>Our own work begins on one of the two threads: does a key or click wait there?</summary>
    private static bool NoteFree()
    {
        var now = Environment.TickCount; // first: a key that comes between the two is not older than the note
        if (IsInputWaiting)
            return false;
        var thread = FormulaBarNative.GetCurrentThreadId();
        if (thread == _excelThread)
            _excelFree = now;
        else if (thread == _overlayThread)
            _overlayFree = now;
        return true;
    }
    private static volatile int _excelFree;
    private static volatile int _overlayFree;
    private static volatile bool _beeped;
    private static readonly object AwayLock = new();
    private static int? _leftAt;
    private static int? _backAt;

    /// <summary>See <see cref="GateKeeper.OriginOf" />: of the click Excel's thread takes now.</summary>
    public static ClickOrigin OriginOfClick()
    {
        NoteFront();
        lock (AwayLock)
            return GateKeeper.OriginOf(_leftAt, _backAt, _excelFree, Environment.TickCount);
    }

    /// <inheritdoc cref="GateKeeper.LoseClick" />
    public static void LoseClick()
    {
        using (Gate.Enter())
            Keeper.LoseClick();
    }

    /// <summary>A key of the formula's that can't be put in its place.</summary>
    public static void LoseKey(ushort vk)
    {
        using (Gate.Enter())
            Keeper.LoseKey(new KeyStroke(vk, false));
    }

    /// <summary>The workbook's window in front, or the last one that was. Any thread.</summary>
    public static IntPtr LastExcelWindow => NoteWindow().Last;

    private const int CaughtUpMs = 3 * FreeMs;

    /// <summary>
    ///     The overlay's thread has come round with no key waiting, just now and since this workbook came in
    ///     front: what was typed before is in the formula. Any thread.
    /// </summary>
    public static bool IsOverlayCaughtUp
    {
        get
        {
            var since = NoteWindow().Since;
            var free = _overlayFree;
            return free - since > 0 && Environment.TickCount - free <= CaughtUpMs;
        }
    }

    private static void NoteFront()
    {
        var front = FormulaBarNative.GetForegroundWindow();
        if (front == IntPtr.Zero)
            return;
        var ours = IsOurs(front);
        lock (AwayLock)
        {
            var isAway = _leftAt is not null && _backAt is null;
            if (ours && isAway)
                _backAt = Environment.TickCount;
            else if (!ours && !isAway)
                (_leftAt, _backAt) = (Environment.TickCount, null);
        }
    }

    private static readonly object WindowLock = new();
    private static IntPtr _window;
    private static IntPtr _windowBefore;
    private static int _windowSince;

    /// <summary>
    ///     Looks which of Excel's windows is in front, or last was, since when, and which before it. Any
    ///     thread: the overlay's does while Excel is busy.
    /// </summary>
    private static (IntPtr Last, int Since, IntPtr Before) NoteWindow()
    {
        lock (WindowLock)
        {
            var front = FormulaBarNative.GetForegroundWindow();
            // A window of our own with no workbook behind it (a list, say) is not another workbook.
            if (IsOurs(front) && FormulaBarNative.RootOwnerOf(front) is var now && now != _window && FormulaBarNative.GetWindowThreadProcessId(now, out _) == _excelThread)
                (_windowBefore, _window, _windowSince) = (_window, now, Environment.TickCount);
            return (_window, _windowSince, _windowBefore);
        }
    }

    /// <summary>On each of the two threads: it has come round, with no key and no click waiting.</summary>
    private static void OnFreeTimer(IntPtr hwnd, uint msg, UIntPtr id, uint time)
    {
        NoteWindow();
        var onExcel = FormulaBarNative.GetCurrentThreadId() == _excelThread;
        if ((onExcel ? _excelHook : _overlayHook) == IntPtr.Zero)
        {
            KillTimer(IntPtr.Zero, id);
            return;
        }

        NoteFront();
        if (onExcel)
            NoteLongHold();
        else
        {
            _overlayRan = Environment.TickCount;
            SlowWork.NotePause();
        }

        if (IsKeeping)
            using (Gate.Enter())
                Keeper.LookAway();
        if (onExcel && IsKeeping)
            using (Gate.Enter())
                Keeper.LookForStall(ExcelEditCommit.IsRunning || FormulaBarOverlay.CommittingAnyThread || ExcelEditCommit.IsTheirDialogUp,
                    hung: Environment.TickCount - _overlayRan > 500);
        if (!NoteFree())
            return;
        if (!Keeper.IsDropping)
            _beeped = false;
        if (!Keeper.IsLosing)
            return;

        using (Gate.Enter())
            Keeper.LookForPause();
    }

    private static volatile int _overlayRan;
    private static int _holdSeen = -1;
    private static int _holdSince;
    private static bool _holdSaid;

    /// <summary>Keys that wait for seconds: the log says for what.</summary>
    private static void NoteLongHold()
    {
        var number = Keeper.IsIdle ? -1 : Keeper.HoldNumber;
        if (number != _holdSeen)
            (_holdSeen, _holdSince, _holdSaid) = (number, Environment.TickCount, false);
        if (number < 0 || _holdSaid || Environment.TickCount - _holdSince < 3000)
            return;
        _holdSaid = true;
        var front = FormulaBarNative.GetForegroundWindow();
        Log($"FormulaBar: keys kept for 3 s: {Keeper.State}, opening {FormulaBarOverlay.OpeningAnyThread} ({FormulaBarOverlay.OpeningState}), editing {FormulaBarOverlay.EditingAnyThread}, editor's thread {Environment.TickCount - _overlayRan} ms ago, "
            + $"committing {ExcelEditCommit.IsRunning}, timer {_timer != UIntPtr.Zero}, looks {_looks}, key waiting {IsKeyWaiting}, Alt or Win {IsSwitching}, "
            + $"front {FormulaBarNative.ClassOf(front)} ours {IsOurs(front)} overlay {front == FormulaBarOverlay.HandleAnyThread}");
    }

    private const int ExcelGapMs = 1000;
    private static volatile int _excelRan;
    private static volatile int _excelBack;

    /// <summary>Excel's thread comes round: called from its timers, every 150 ms or so.</summary>
    public static void NoteExcelRuns()
    {
        var now = Environment.TickCount;
        if (now - _excelRan > ExcelGapMs)
            _excelBack = now;
        _excelRan = now;
    }

    private static readonly TimerProc LookProc = (_, _, id, _) =>
    {
        KillTimer(IntPtr.Zero, id);
        LookAgain();
    };

    private static void LookAgain()
    {
        NoteFree();
        using (Gate.Enter())
            Keeper.LookAgain();
    }

    private const uint QsKey = 0x0001;
    private const uint QsMouseButton = 0x0004;

    private static readonly uint OwnProcess = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;

    private delegate void TimerProc(IntPtr hwnd, uint msg, UIntPtr id, uint time);

    [DllImport("user32.dll")]
    private static extern UIntPtr SetTimer(IntPtr hWnd, UIntPtr id, uint elapse, TimerProc proc);

    [DllImport("user32.dll")]
    private static extern bool KillTimer(IntPtr hWnd, UIntPtr id);

    [DllImport("user32.dll")]
    private static extern uint GetQueueStatus(uint flags);

    [DllImport("user32.dll")]
    private static extern bool MessageBeep(uint type);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);
}
