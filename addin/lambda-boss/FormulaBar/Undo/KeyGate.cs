using System.Runtime.InteropServices;

using LambdaBoss.Common;
using LambdaBoss.FormulaBar.Editor;

namespace LambdaBoss.FormulaBar.Undo;

/// <summary>
///     Keeps typing in order while the keyboard changes hands between the overlay and Excel. From
///     <see cref="Hold" /> every key pressed, in either window, is kept; <see cref="Release" /> plays
///     them back to whichever window has the keyboard by then. A keyboard hook on both threads, in
///     front of the formula bar's other hooks. Our own keys carry a scan code no keyboard sends, so
///     they are told apart from the user's: those of a commit always pass, and those played back pass
///     unless a hold has begun again (an = played back opens the overlay, say), which keeps them.
///     Keys are only ever sent while this Excel is in front; otherwise what is held is given up. Every
///     state ends by itself in the end: the keyboard must never stay dead.
/// </summary>
internal static class KeyGate
{
    private const int WhKeyboard = 2;

    /// <summary>Scan codes of our keys: unused on every keyboard we know of.</summary>
    private const ushort BatchScan = 0x6F;
    private const ushort PlayBackScan = 0x6E;

    /// <summary>A hold this old was forgotten.</summary>
    public const int ForgottenMs = 10000;

    /// <summary>Keys played back this long ago, and no longer on their way, went somewhere else.</summary>
    private const int LostMs = 2000;

    private enum Mode
    {
        Open,
        Holding,
        PlayingBack
    }

    private static readonly HookLock Gate = new();
    private static readonly HeldKeys Held = new();

    /// <summary>Keys being played back when a hold began again: typed before any in <see cref="Held" />.</summary>
    private static readonly HeldKeys HeldAgain = new();
    private static readonly List<ushort> Released = new();

    /// <summary>Modifiers down because we pressed them, and not seen going up since.</summary>
    private static readonly HashSet<ushort> PressedByUs = new();

    /// <summary>The modifiers down for the first held key, as far as typing goes.</summary>
    private static readonly HashSet<ushort> DownAtFirst = new();
    private static volatile Mode _mode = Mode.Open;
    private static int _since;
    private static int _batchLeft;
    private static int _playBackLeft;
    private static int _playedAt;

    private const int SwitchLookMs = 20;
    private static readonly Timer Again = new(_ => ReleaseIfAsked(), null, Timeout.Infinite, Timeout.Infinite);
    private static bool _releaseAsked;

    /// <summary>Times in a row a play-back found no window in front.</summary>
    private static int _frontLooks;

    /// <summary>When a release began to wait for Alt or Win to come up; null: none is waiting.</summary>
    private static int? _switchingSince;

    private static FormulaBarNative.HookProc? _proc; // kept alive while installed
    private static IntPtr _excelHook;
    private static IntPtr _overlayHook;
    private static uint _excelThread;

    /// <summary>The keyboard is going from Excel to the overlay, not back.</summary>
    private static bool _fromExcel;

    private const int LookMs = 10;
    private const int MaxLooks = 50;
    private static TimerProc? _timerProc; // kept alive while the timer runs
    private static Func<bool>? _ready;
    private static Action<Action>? _release;

    /// <summary>Counts the holds: a release meant for one before this mustn't end it.</summary>
    private static int _hold;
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
            ref var hook = ref excelThread ? ref _excelHook : ref _overlayHook;
            if (hook != IntPtr.Zero)
                return;
            hook = FormulaBarNative.SetWindowsHookEx(WhKeyboard, _proc, IntPtr.Zero, FormulaBarNative.GetCurrentThreadId());
            if (hook == IntPtr.Zero)
                Log($"FormulaBar: key gate not installed (error {Marshal.GetLastWin32Error()}); fast typing after Enter may be lost");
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
            _excelHook = _overlayHook = IntPtr.Zero;
            StopTimer();
            GiveUpLocked();
        }
    }

    /// <summary>Keeps every key from now on. Called on the thread that is giving the keyboard away.</summary>
    public static void Hold()
    {
        using (Gate.Enter())
        {
            _fromExcel = FormulaBarNative.GetCurrentThreadId() == _excelThread;
            _hold++;
            HeldAgain.HandOver();
            Held.HandOver();
            HoldOn();
        }
    }

    /// <summary>Goes on keeping keys, for as long again. Any thread.</summary>
    public static void HoldOn()
    {
        using (Gate.Enter())
        {
            if (_mode != Mode.Holding)
            {
                DownAtFirst.Clear();
                DownAtFirst.UnionWith(CommitKeys.Modifiers.Where(m => FormulaBarNative.GetKeyState(m) < 0));
            }

            _since = Environment.TickCount;
            _releaseAsked = false;
            _switchingSince = null;
            _mode = Mode.Holding;
        }
    }

    /// <summary>Plays the kept keys back to the window that has the keyboard, and opens the gate. On the thread that gets them.</summary>
    private static void Release(int hold)
    {
        // Between two windows none is in front for a moment. Waited for out here: the other thread's
        // hook may want the gate.
        for (var i = 0; i < 10 && FormulaBarNative.GetForegroundWindow() == IntPtr.Zero; i++)
            Thread.Sleep(5);
        using (Gate.Enter())
            if (_mode == Mode.Holding && _hold == hold)
                PlayBackLocked();
    }

    /// <summary>
    ///     For when the overlay has the keyboard, and Excel has taken every key that was still waiting
    ///     for it: released sooner, such a key would come after later ones. Excel's thread.
    /// </summary>
    /// <param name="onOverlay">Runs what it is given on the overlay's thread. See <see cref="ReleaseWhen" />.</param>
    public static void ReleaseOnceOpen(Action<Action> onOverlay) =>
        ReleaseWhen(() => !FormulaBarOverlay.OpeningAnyThread && (!IsKeyWaiting || _looks >= MaxLooks), onOverlay);

    /// <summary>
    ///     Looks from a timer on Excel's thread, whose message only comes when nothing else waits.
    ///     <paramref name="onReceiver" /> runs the play-back on the thread that gets the keys: sent from
    ///     another while that one is taking a key, Windows lost some and let others through.
    /// </summary>
    public static void ReleaseWhen(Func<bool> ready, Action<Action> onReceiver)
    {
        StopTimer();
        _looks = 0;
        _ready = ready;
        _release = onReceiver;
        _holdToRelease = _hold;
        _timerProc ??= OnTimer;
        _timer = SetTimer(IntPtr.Zero, UIntPtr.Zero, LookMs, _timerProc);
        if (_timer == UIntPtr.Zero)
            onReceiver(() => Release(_holdToRelease));
    }

    private static void OnTimer(IntPtr hwnd, uint msg, UIntPtr id, uint time)
    {
        _looks++;
        if (_ready?.Invoke() == false)
            return;
        // Some of the last play-back may still be on its way: those keys come first.
        using (Gate.Enter())
            if (_playBackLeft > 0 && !PlayBackLost())
                return;
        StopTimer();
        var hold = _holdToRelease;
        _release?.Invoke(() => Release(hold));
    }

    private static void StopTimer()
    {
        if (_timer != UIntPtr.Zero)
            KillTimer(IntPtr.Zero, _timer);
        _timer = UIntPtr.Zero;
    }

    /// <summary>A key waits for this thread to take it.</summary>
    private static bool IsKeyWaiting => (GetQueueStatus(QsKey) >> 16 & QsKey) != 0;

    private static void ReleaseIfAsked()
    {
        using (Gate.Enter())
            if (_mode == Mode.Holding && _releaseAsked && _playBackLeft <= 0)
                PlayBackLocked();
    }

    /// <summary>
    ///     Opens the gate without the kept keys: a refused formula (they were meant for the next cell),
    ///     or another program in front. Any thread.
    /// </summary>
    public static void Drop()
    {
        using (Gate.Enter())
        {
            var dropped = HeldAgain.Concat(Held).Count(k => !k.Up);
            if (dropped > 0)
                Log($"FormulaBar: {dropped} key(s) typed meanwhile dropped");
            GiveUpLocked();
        }
    }

    /// <summary>Any thread: a window of this Excel, or the overlay, has the keyboard.</summary>
    public static bool IsOurs(IntPtr window)
    {
        FormulaBarNative.GetWindowThreadProcessId(window, out var process);
        return window != IntPtr.Zero && process == OwnProcess;
    }

    /// <summary>
    ///     Opens the gate and forgets everything. No key is pressed: the only ones sent let go of a
    ///     modifier the user has released, which we pressed or whose release we kept.
    /// </summary>
    private static void GiveUpLocked()
    {
        var let = CommitKeys.StillDownByUs(PressedByUs, Held).Where(IsDown);
        if (IsOurs(FormulaBarNative.GetForegroundWindow()))
            let = let.Union(CommitKeys.UpsHeldBack(HeldAgain.Concat(Held)));
        var up = let.Select(m => new KeyStroke(m, true)).ToList();
        _mode = Mode.Open;
        _releaseAsked = false;
        _switchingSince = null;
        _playBackLeft = 0;
        HeldAgain.Clear();
        Held.Clear();
        Released.Clear();
        if (up.Count > 0)
            Send(up, PlayBackScan);
        PressedByUs.Clear();
        Again.Change(Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>
    ///     Keys played back haven't come and aren't waiting on this thread. While Excel is busy they
    ///     do wait, behind it, and are not lost.
    /// </summary>
    private static bool PlayBackLost()
    {
        var age = Environment.TickCount - _playedAt;
        return _playBackLeft > 0 && (age > ForgottenMs || (age > LostMs && !IsKeyWaiting));
    }

    /// <summary>The batch's keys have all reached Excel.</summary>
    public static bool BatchDelivered => Volatile.Read(ref _batchLeft) <= 0;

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
            Released.AddRange(released);
            Volatile.Write(ref _batchLeft, keys.Count);
            return Send(keys, BatchScan) == keys.Count;
        }
    }

    /// <summary>The modifiers held down now, as Windows sees them.</summary>
    public static List<ushort> HeldModifiers() =>
        CommitKeys.Modifiers.Where(IsDown).ToList();

    /// <summary>Modifiers let go while the gate held: Excel has to hear of it before the next key.</summary>
    public static List<ushort> UpsHeldBack()
    {
        using (Gate.Enter())
            return CommitKeys.UpsHeldBack(HeldAgain.Concat(Held));
    }

    /// <summary>Alt or Win is down: letting it go, or any key with it, could act on another program.</summary>
    public static bool IsSwitching => CommitKeys.Switching.Any(IsDown);

    public static bool IsDown(ushort vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    private static void PlayBackLocked()
    {
        var down = new HashSet<ushort>(DownAtFirst);
        var keys = CommitKeys.PlayBack(down, HeldAgain.Concat(Held).ToList(), IsDown, Released);
        if (keys.Count > 0 && IsSwitching)
        {
            // Windows can think Alt or Win is down when it isn't (its release went to a locked screen).
            var now = Environment.TickCount;
            _switchingSince ??= now;
            if (now - _switchingSince > ForgottenMs)
            {
                Log("FormulaBar: Alt or Win down for 10 s: the keyboard is the user's again");
                GiveUpLocked();
                return;
            }

            // Look again once it's up, and see then who is in front.
            _releaseAsked = true;
            _mode = Mode.Holding;
            Again.Change(SwitchLookMs, Timeout.Infinite);
            return;
        }

        var front = FormulaBarNative.GetForegroundWindow();
        if (keys.Count > 0 && front == IntPtr.Zero && _frontLooks++ < 10)
        {
            _releaseAsked = true;
            _mode = Mode.Holding;
            Again.Change(5, Timeout.Infinite);
            return;
        }

        _frontLooks = 0;

        // A modifier let go while another program had the keyboard. Only then: otherwise its release is
        // on its way, behind other keys, and here would come too soon (=SuM).
        if (_switchingSince is not null)
            foreach (var m in CommitKeys.LeftDown(keys, Released, IsDown))
            {
                keys.Add(new KeyStroke(m, true));
                down.Remove(m);
            }

        DownAtFirst.Clear();
        DownAtFirst.UnionWith(down);
        _switchingSince = null;
        Released.Clear();
        HeldAgain.Clear();
        Held.Clear();
        _releaseAsked = false;
        _playBackLeft = 0;
        if (keys.Count == 0)
        {
            _mode = Mode.Open;
            return;
        }

        if (!IsOurs(front))
        {
            Log($"FormulaBar: another program is in front: {keys.Count(k => !k.Up)} key(s) typed meanwhile dropped");
            GiveUpLocked();
            return;
        }

        _mode = Mode.PlayingBack;
        _playedAt = Environment.TickCount;
        _playBackLeft = keys.Count;
        if (Send(keys, PlayBackScan) != keys.Count)
        {
            _mode = Mode.Open; // Windows refused (a locked desktop): don't wait for them
            _playBackLeft = 0;
        }
        else if (keys.Any(k => !k.Up && !CommitKeys.IsModifier(k.Vk)))
            Log($"FormulaBar: {keys.Count(k => !k.Up)} key(s) typed meanwhile played back");
    }

    private static IntPtr Proc(int code, IntPtr wParam, IntPtr lParam)
    {
        using var quiet = QuietWaits.Begin();
        try
        {
            var scan = ScanOf(lParam);
            if (code == 0 && _mode == Mode.Open && PressedByUs.Count > 0 && (lParam.ToInt64() & 0x80000000L) != 0)
                using (Gate.Enter())
                    PressedByUs.Remove(SideOf((ushort)wParam.ToInt64(), lParam));
            if (code == 0 && (_mode != Mode.Open || scan == BatchScan))
            {
                if (scan == BatchScan)
                {
                    Interlocked.Decrement(ref _batchLeft);
                    return IntPtr.Zero; // to Excel, past every other hook
                }

                using (Gate.Enter())
                {
                    if (_mode == Mode.Holding && Environment.TickCount - _since > ForgottenMs)
                    {
                        Log("FormulaBar: keys held for 10 s: letting them go");
                        if (IsSwitching)
                            GiveUpLocked();
                        else
                            PlayBackLocked();
                    }

                    var ours = scan == PlayBackScan;
                    if (!ours && PlayBackLost() && (_mode == Mode.PlayingBack || _releaseAsked))
                    {
                        Log($"FormulaBar: {_playBackLeft} key(s) played back never came: the keyboard is the user's again");
                        GiveUpLocked();
                    }

                    if (_mode == Mode.Holding || (_mode == Mode.PlayingBack && !ours))
                    {
                        var key = new KeyStroke(SideOf((ushort)wParam.ToInt64(), lParam), (lParam.ToInt64() & 0x80000000L) != 0);
                        (ours ? HeldAgain : Held).Add(key, (FormulaBarNative.GetCurrentThreadId() == _excelThread) == _fromExcel);
                        if (ours)
                            _playBackLeft--; // the last one: the timer plays them back
                        return new IntPtr(1);
                    }

                    if (_mode == Mode.PlayingBack && --_playBackLeft <= 0)
                        PlayBackLocked(); // what was typed during the play-back; none: the gate opens
                }
            }
        }
        catch (Exception ex)
        {
            _mode = Mode.Open;
            Logger.Error("FormulaBar/key gate", ex);
        }

        return FormulaBarNative.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    /// <summary>Not from the hook itself: the log is a file with a lock of its own.</summary>
    private static void Log(string message) => ThreadPool.QueueUserWorkItem(_ => Logger.Info(message));

    private static ushort ScanOf(IntPtr lParam) => (ushort)((lParam.ToInt64() >> 16) & 0xFF);

    /// <summary>The hook says Shift, Ctrl or Alt: which one, by its scan code and the extended bit.</summary>
    private static ushort SideOf(ushort vk, IntPtr lParam)
    {
        var extended = (lParam.ToInt64() & 0x01000000L) != 0;
        return vk switch
        {
            CommitKeys.VkShift => ScanOf(lParam) == 0x36 ? CommitKeys.VkRShift : CommitKeys.VkLShift,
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
                        Scan = scan,
                        Flags = (keys[i].Up ? 2u : 0u) | (IsExtended(keys[i].Vk) ? 1u : 0u)
                    }
                }
            };
        foreach (var k in keys.Where(k => Array.IndexOf(CommitKeys.Modifiers, k.Vk) >= 0))
            if (k.Up)
                PressedByUs.Remove(k.Vk);
            else
                PressedByUs.Add(k.Vk);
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

    private const uint QsKey = 0x0001;

    private static readonly uint OwnProcess = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;

    private delegate void TimerProc(IntPtr hwnd, uint msg, UIntPtr id, uint time);

    [DllImport("user32.dll")]
    private static extern UIntPtr SetTimer(IntPtr hWnd, UIntPtr id, uint elapse, TimerProc proc);

    [DllImport("user32.dll")]
    private static extern bool KillTimer(IntPtr hWnd, UIntPtr id);

    [DllImport("user32.dll")]
    private static extern uint GetQueueStatus(uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);
}
