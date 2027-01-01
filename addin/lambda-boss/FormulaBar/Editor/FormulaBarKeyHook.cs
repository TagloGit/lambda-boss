using System.Runtime.InteropServices;

using ExcelDna.Integration;

using LambdaBoss.Common;

namespace LambdaBoss.FormulaBar.Editor;

/// <summary>A key in Excel's Ready mode that opens the overlay for editing.</summary>
internal enum OverlayKey
{
    None,

    /// <summary>F2: edit the active cell's formula, caret at the end.</summary>
    F2,

    /// <summary>The <c>=</c> key: start a new formula (option <c>open-with</c>).</summary>
    Equals
}

/// <summary>Which keys open the overlay. Pure.</summary>
internal static class OverlayKeys
{
    public const int VkF2 = 0x71;

    /// <summary>
    ///     The overlay key for a key-down of <paramref name="vk"/> with these modifiers.
    ///     <paramref name="equalsScan"/> is <c>VkKeyScan('=')</c> for the keyboard layout (low byte
    ///     the key, high byte 1 shift, 2 ctrl, 4 alt), so <c>=</c> is found on any layout.
    /// </summary>
    public static OverlayKey Classify(int vk, bool ctrl, bool shift, bool alt, short equalsScan, bool equalsEnabled)
    {
        if (vk == VkF2 && !ctrl && !shift && !alt)
            return OverlayKey.F2;

        if (equalsEnabled && equalsScan != -1 && vk == (equalsScan & 0xFF))
        {
            var mods = (equalsScan >> 8) & 0xFF;
            if (((mods & 1) != 0) == shift && ((mods & 2) != 0) == ctrl && ((mods & 4) != 0) == alt)
                return OverlayKey.Equals;
        }

        return OverlayKey.None;
    }
}

/// <summary>An editing key that reached Excel's grid while the overlay edits, to hand to the overlay.</summary>
internal enum ForwardedKey
{
    None,
    Text,
    Backspace,
    Delete,
    Enter,

    /// <summary>Shift+Enter: commit and move back (up), as Excel does.</summary>
    ShiftEnter,
    Escape,
    Tab,

    /// <summary>Any other key, pressed again in the overlay: arrows, F2, F4, Ctrl+V, Ctrl+Z.</summary>
    Press
}

/// <summary>Which keys reaching Excel's grid mid-edit belong to the overlay. Pure.</summary>
internal static class EditingKeys
{
    public const int VkBack = 0x08;
    public const int VkTab = 0x09;
    public const int VkReturn = 0x0D;
    public const int VkEscape = 0x1B;
    public const int VkDelete = 0x2E;
    public const int VkPageUp = 0x21;
    public const int VkPageDown = 0x22;

    /// <summary>
    ///     What a key-down on the grid means while the overlay edits. <paramref name="typed"/> is what
    ///     the key types (<c>ToUnicode</c>), or null. Everything goes to the overlay, so nothing acts
    ///     on the cells behind the formula, but the modifiers themselves and Alt (the ribbon's keys).
    /// </summary>
    public static ForwardedKey Classify(int vk, bool ctrl, bool alt, string? typed)
    {
        // AltGr is Ctrl+Alt and types a character: the character decides.
        if (!string.IsNullOrEmpty(typed) && typed!.All(c => c >= 0x20 && c != 0x7F))
            return ForwardedKey.Text;
        if (IsModifier(vk))
            return ForwardedKey.None;
        if (alt)
            return !ctrl && (vk is VkReturn or VkPageUp or VkPageDown) ? ForwardedKey.Press : ForwardedKey.None;
        if (ctrl)
            return ForwardedKey.Press;
        return vk switch
        {
            VkBack => ForwardedKey.Backspace,
            VkDelete => ForwardedKey.Delete,
            VkReturn => ForwardedKey.Enter,
            VkEscape => ForwardedKey.Escape,
            VkTab => ForwardedKey.Tab,
            _ => ForwardedKey.Press
        };
    }

    /// <summary>Shift, Ctrl, Alt, the Windows keys, Caps, Num and Scroll Lock.</summary>
    private static bool IsModifier(int vk) =>
        vk is >= 0x10 and <= 0x12 or >= 0xA0 and <= 0xA5 or 0x5B or 0x5C or 0x14 or 0x90 or 0x91;
}

/// <summary>
///     A keyboard hook on Excel's main thread (like <c>LambdaSkeletonCommand</c>'s): in Ready mode,
///     with the sheet grid focused, F2 or <c>=</c> opens the overlay for editing instead of Excel's
///     own cell edit. The key is swallowed only when the overlay takes it. While the overlay edits,
///     an editing key that reaches the grid anyway (focus lost to Excel) is swallowed and handed to
///     the overlay, so Excel never clears or edits a cell mid-edit (<see cref="EditingKeys"/>). Also a thread timer that
///     notes when Excel itself is editing a cell (a double-click, or typing a constant), so the
///     overlay can step aside and show Excel's own edit line. Main thread only.
/// </summary>
internal static class FormulaBarKeyHook
{
    private const int WhKeyboard = 2;
    private const int VkShift = 0x10;
    private const int VkControl = 0x11;
    private const int VkMenu = 0x12;

    private static FormulaBarNative.HookProc? _proc; // kept alive while installed
    private static IntPtr _hook;
    private static Func<OverlayKey, bool>? _handler;
    private static Action<ForwardedKey, string?, int>? _forward;
    private static TimerProc? _timerProc; // kept alive while the timer runs
    private static UIntPtr _timer;
    private static volatile bool _excelEditing;
    private static volatile bool _opening;
    private static int _openingSince;

    /// <summary>
    ///     Any thread: the editor has opened, or wouldn't. Until then the keys after <c>=</c> or F2 are
    ///     kept for it: it opens on its own thread, slowly the first time, and Excel would take them.
    /// </summary>
    public static void Opened() => _opening = false;

    /// <summary>The editor is on its way. Never longer than two seconds, whatever went wrong.</summary>
    private static bool Opening => _opening && unchecked(Environment.TickCount - _openingSince) < 2000;

    /// <summary>
    ///     Any thread: Excel is in its own edit mode (Enter, Edit or Point), as last seen by the timer
    ///     (every 150 ms). False when the timer can't tell.
    /// </summary>
    public static bool ExcelEditingAnyThread => _excelEditing;

    /// <summary>
    ///     Installs the hook. <paramref name="handler"/> runs on Excel's main thread, must return fast
    ///     and make no COM calls; it returns true when the overlay takes the key.
    /// </summary>
    public static void Install(Func<OverlayKey, bool> handler, Action<ForwardedKey, string?, int> forward)
    {
        if (_hook != IntPtr.Zero)
            return;
        _handler = handler;
        _forward = forward;
        _proc = Proc;
        _hook = FormulaBarNative.SetWindowsHookEx(WhKeyboard, _proc, IntPtr.Zero, FormulaBarNative.GetCurrentThreadId());
        if (_hook == IntPtr.Zero)
            Logger.Info($"FormulaBar: keyboard hook not installed (error {Marshal.GetLastWin32Error()}); F2 and = stay Excel's");

        // A thread timer: Excel's edit-mode message loop still dispatches it, and xlGetFmlaInfo is
        // made to be called mid-edit (ExcelDna.IntelliSense does).
        _timerProc = OnTimer;
        _timer = SetTimer(IntPtr.Zero, UIntPtr.Zero, 150, _timerProc);
    }

    public static void Uninstall()
    {
        if (_hook != IntPtr.Zero)
            FormulaBarNative.UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
        _proc = null;
        _handler = null;
        _forward = null;
        if (_timer != UIntPtr.Zero)
            KillTimer(IntPtr.Zero, _timer);
        _timer = UIntPtr.Zero;
        _timerProc = null;
        _excelEditing = false;
        _opening = false;
    }

    private static void OnTimer(IntPtr hwnd, uint msg, UIntPtr id, uint time)
    {
        try
        {
            var info = new XlCall.FmlaInfo();
            var rc = XlCall.PenHelper(XlCall.xlGetFmlaInfo, ref info);
            _excelEditing = rc == 0 && info.wPointMode != 0;
        }
        catch (Exception ex)
        {
            _excelEditing = false;
            Logger.Error("FormulaBar/timer", ex);
        }
    }

    private static IntPtr Proc(int code, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            // HC_ACTION, a key going down (bit 31 clear), not an auto-repeat (bit 30 clear).
            if (code == 0 && (lParam.ToInt64() & 0x80000000L) == 0 && (FormulaBarOverlay.EditingAnyThread || Opening)
                && _forward is { } forward
                && FormulaBarNative.ClassOf(FormulaBarNative.GetFocus()) == FormulaBarNative.SheetGridClass)
            {
                // Mid-edit, the grid has the keyboard: editing keys belong to the overlay.
                var vk = (int)wParam.ToInt64();
                var typed = Typed(vk, lParam);
                var kind = EditingKeys.Classify(vk, IsDown(VkControl), IsDown(VkMenu), typed);
                if (kind == ForwardedKey.Enter && IsDown(VkShift))
                    kind = ForwardedKey.ShiftEnter;
                if (kind != ForwardedKey.None)
                {
                    forward(kind, kind == ForwardedKey.Text ? typed : null, vk);
                    return new IntPtr(1);
                }
            }
            else if (code == 0 && (lParam.ToInt64() & 0xC0000000L) == 0 && _handler is { } handler)
            {
                var key = OverlayKeys.Classify((int)wParam.ToInt64(), IsDown(VkControl), IsDown(VkShift), IsDown(VkMenu),
                    FormulaBarNative.VkKeyScan('='), Options.FormulaBarOptions.Is(Options.FormulaBarOptions.OpenWith, "f2-equals"));
                if (key != OverlayKey.None && IsReadyOnGrid())
                {
                    _openingSince = Environment.TickCount;
                    _opening = true; // before the handler: the editor may be open when it returns
                    if (handler(key))
                        return new IntPtr(1); // swallow: Excel doesn't start its own edit
                    _opening = false;
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/hook", ex);
        }

        return FormulaBarNative.CallNextHookEx(_hook, code, wParam, lParam);
    }

    /// <summary>Excel is in Ready mode (not editing a cell) and the sheet grid has the focus.</summary>
    private static bool IsReadyOnGrid()
    {
        return FormulaBarNative.ClassOf(FormulaBarNative.GetFocus()) == FormulaBarNative.SheetGridClass
               && IsExcelReady();
    }

    /// <summary>
    ///     Excel is in Ready mode (not editing a cell itself), so an object-model call is safe. Main
    ///     thread; <c>xlGetFmlaInfo</c> is made to be called at any time, also from a hook.
    /// </summary>
    internal static bool IsExcelReady()
    {
        var info = new XlCall.FmlaInfo();
        var rc = XlCall.PenHelper(XlCall.xlGetFmlaInfo, ref info);
        return rc == 0 && info.wPointMode == 0; // xlModeReady
    }

    private static bool IsDown(int vk) => (FormulaBarNative.GetKeyState(vk) & 0x8000) != 0;

    /// <summary>What the key types on the current layout, without touching dead-key state; null if nothing.</summary>
    private static string? Typed(int vk, IntPtr lParam)
    {
        var state = new byte[256];
        if (!GetKeyboardState(state))
            return null;
        var buffer = new char[8];
        var scan = (uint)((lParam.ToInt64() >> 16) & 0xFF);
        // Flag 4: don't change the keyboard state (Windows 10 1607+), so dead keys still work in Excel.
        var n = ToUnicodeEx((uint)vk, scan, state, buffer, buffer.Length, 4, GetKeyboardLayout(0));
        return n > 0 ? new string(buffer, 0, n) : null;
    }

    [DllImport("user32.dll")]
    private static extern bool GetKeyboardState(byte[] lpKeyState);

    [DllImport("user32.dll")]
    private static extern IntPtr GetKeyboardLayout(uint idThread);

    [DllImport("user32.dll")]
    private static extern int ToUnicodeEx(uint wVirtKey, uint wScanCode, byte[] lpKeyState,
        [Out, MarshalAs(UnmanagedType.LPArray)] char[] pwszBuff, int cchBuff, uint wFlags, IntPtr dwhkl);

    private delegate void TimerProc(IntPtr hwnd, uint msg, UIntPtr id, uint time);

    [DllImport("user32.dll")]
    private static extern UIntPtr SetTimer(IntPtr hWnd, UIntPtr nIDEvent, uint uElapse, TimerProc lpTimerFunc);

    [DllImport("user32.dll")]
    private static extern bool KillTimer(IntPtr hWnd, UIntPtr uIDEvent);
}
