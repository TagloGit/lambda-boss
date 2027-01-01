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
/// </summary>
internal static class KeyGate
{
    private const int WhKeyboard = 2;

    /// <summary>Scan codes of our keys: unused on every keyboard we know of.</summary>
    private const ushort BatchScan = 0x6F;
    private const ushort PlayBackScan = 0x6E;

    /// <summary>A hold this old was forgotten: the keyboard must never stay dead.</summary>
    private const int ForgottenMs = 10000;

    private enum Mode
    {
        Open,
        Holding,
        PlayingBack
    }

    private static readonly object Gate = new();
    private static readonly List<KeyStroke> Held = new();

    /// <summary>Keys being played back when a hold began again: typed before any in <see cref="Held" />.</summary>
    private static readonly List<KeyStroke> HeldAgain = new();
    private static readonly List<ushort> Released = new();
    private static volatile Mode _mode = Mode.Open;
    private static int _since;
    private static int _batchLeft;
    private static int _playBackLeft;
    private static bool _releaseAsked;

    private static FormulaBarNative.HookProc? _proc; // kept alive while installed
    private static IntPtr _excelHook;
    private static IntPtr _overlayHook;

    /// <summary>Installs one thread's hook: call on Excel's thread and on the overlay's.</summary>
    public static void Install(bool excelThread)
    {
        lock (Gate)
        {
            _proc ??= Proc;
            ref var hook = ref excelThread ? ref _excelHook : ref _overlayHook;
            if (hook != IntPtr.Zero)
                return;
            hook = FormulaBarNative.SetWindowsHookEx(WhKeyboard, _proc, IntPtr.Zero, FormulaBarNative.GetCurrentThreadId());
            if (hook == IntPtr.Zero)
                Logger.Info($"FormulaBar: key gate not installed (error {Marshal.GetLastWin32Error()}); fast typing after Enter may be lost");
        }
    }

    public static void Uninstall()
    {
        lock (Gate)
        {
            if (_excelHook != IntPtr.Zero)
                FormulaBarNative.UnhookWindowsHookEx(_excelHook);
            if (_overlayHook != IntPtr.Zero)
                FormulaBarNative.UnhookWindowsHookEx(_overlayHook);
            _excelHook = _overlayHook = IntPtr.Zero;
            _mode = Mode.Open;
            _playBackLeft = 0;
            HeldAgain.Clear();
            Held.Clear();
            Released.Clear();
        }
    }

    /// <summary>Keeps every key from now on. Any thread.</summary>
    public static void Hold()
    {
        lock (Gate)
        {
            _since = Environment.TickCount;
            _releaseAsked = false;
            _mode = Mode.Holding;
        }
    }

    /// <summary>Plays the kept keys back to the window that has the keyboard, and opens the gate. Any thread.</summary>
    public static void Release()
    {
        lock (Gate)
        {
            if (_mode != Mode.Holding)
                return;
            // Some of the last play-back may still be on its way: those keys come first.
            if (_playBackLeft > 0)
                _releaseAsked = true;
            else
                PlayBackLocked();
        }
    }

    /// <summary>Opens the gate without the kept keys (a refused formula: they were meant for the next cell). Any thread.</summary>
    public static void Drop()
    {
        lock (Gate)
        {
            var dropped = HeldAgain.Concat(Held).Count(k => !k.Up);
            if (dropped > 0)
                Logger.Info($"FormulaBar: {dropped} key(s) typed after a refused Enter dropped");
            HeldAgain.Clear();
            Held.Clear();
            // Modifiers still held go down again, so the keyboard is as the user has it.
            if (_mode != Mode.Open)
                PlayBackLocked();
        }
    }

    /// <summary>The batch's keys have all reached Excel.</summary>
    public static bool BatchDelivered => Volatile.Read(ref _batchLeft) <= 0;

    /// <summary>
    ///     Sends Excel a commit's keys in one piece. <paramref name="released" /> are the modifiers it
    ///     lets go that the user still holds. Excel's thread, while holding. False when Windows refused.
    /// </summary>
    public static bool SendBatch(IReadOnlyList<KeyStroke> keys, IEnumerable<ushort> released)
    {
        lock (Gate)
        {
            Released.AddRange(released);
            Volatile.Write(ref _batchLeft, keys.Count);
            return Send(keys, BatchScan) == keys.Count;
        }
    }

    /// <summary>The modifiers held down now, as Windows sees them.</summary>
    public static List<ushort> HeldModifiers() =>
        CommitKeys.Modifiers.Where(IsDown).ToList();

    public static bool IsDown(ushort vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    private static void PlayBackLocked()
    {
        var keys = CommitKeys.PlayBack(Released, HeldAgain.Concat(Held).ToList());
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

        _mode = Mode.PlayingBack;
        _playBackLeft = keys.Count;
        if (Send(keys, PlayBackScan) != keys.Count)
        {
            _mode = Mode.Open; // Windows refused (a locked desktop): don't wait for them
            _playBackLeft = 0;
        }
        else if (keys.Any(k => !k.Up && !CommitKeys.IsModifier(k.Vk)))
            Logger.Info($"FormulaBar: {keys.Count(k => !k.Up)} key(s) typed meanwhile played back");
    }

    private static IntPtr Proc(int code, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            var scan = ScanOf(lParam);
            if (code == 0 && (_mode != Mode.Open || scan == BatchScan))
            {
                if (scan == BatchScan)
                {
                    Interlocked.Decrement(ref _batchLeft);
                    return IntPtr.Zero; // to Excel, past every other hook
                }

                lock (Gate)
                {
                    if (_mode == Mode.Holding && Environment.TickCount - _since > ForgottenMs)
                    {
                        Logger.Info("FormulaBar: keys held for 10 s: letting them go");
                        PlayBackLocked();
                    }

                    var ours = scan == PlayBackScan;
                    if (_mode == Mode.Holding || (_mode == Mode.PlayingBack && !ours))
                    {
                        var key = new KeyStroke(SideOf((ushort)wParam.ToInt64(), lParam), (lParam.ToInt64() & 0x80000000L) != 0);
                        (ours ? HeldAgain : Held).Add(key);
                        if (ours && --_playBackLeft <= 0 && _releaseAsked)
                            PlayBackLocked();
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
        var sent = (int)SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(Input)));
        if (sent != inputs.Length)
            Logger.Info($"FormulaBar: SendInput sent {sent} of {inputs.Length} keys (error {Marshal.GetLastWin32Error()})");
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

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);
}
