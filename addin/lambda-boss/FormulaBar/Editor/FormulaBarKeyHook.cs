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

    /// <summary>The <c>=</c> key: start a new formula (the <c>FormulaBarEqualsStartsEdit</c> setting).</summary>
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

/// <summary>
///     A keyboard hook on Excel's main thread (like <c>LambdaSkeletonCommand</c>'s): in Ready mode,
///     with the sheet grid focused, F2 or <c>=</c> opens the overlay for editing instead of Excel's
///     own cell edit. The key is swallowed only when the overlay takes it. Also a thread timer that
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
    private static TimerProc? _timerProc; // kept alive while the timer runs
    private static UIntPtr _timer;
    private static volatile bool _excelEditing;

    /// <summary>
    ///     Any thread: Excel is in its own edit mode (Enter, Edit or Point), as last seen by the timer
    ///     (every 150 ms). False when the timer can't tell.
    /// </summary>
    public static bool ExcelEditingAnyThread => _excelEditing;

    /// <summary>
    ///     Installs the hook. <paramref name="handler"/> runs on Excel's main thread, must return fast
    ///     and make no COM calls; it returns true when the overlay takes the key.
    /// </summary>
    public static void Install(Func<OverlayKey, bool> handler)
    {
        if (_hook != IntPtr.Zero)
            return;
        _handler = handler;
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
        if (_timer != UIntPtr.Zero)
            KillTimer(IntPtr.Zero, _timer);
        _timer = UIntPtr.Zero;
        _timerProc = null;
        _excelEditing = false;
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
            if (code == 0 && (lParam.ToInt64() & 0xC0000000L) == 0 && _handler is { } handler)
            {
                var key = OverlayKeys.Classify((int)wParam.ToInt64(), IsDown(VkControl), IsDown(VkShift), IsDown(VkMenu),
                    FormulaBarNative.VkKeyScan('='), Settings.Current.FormulaBarEqualsStartsEdit);
                if (key != OverlayKey.None && IsReadyOnGrid() && handler(key))
                    return new IntPtr(1); // swallow: Excel doesn't start its own edit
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
        if (FormulaBarNative.ClassOf(FormulaBarNative.GetFocus()) != FormulaBarNative.SheetGridClass)
            return false;

        var info = new XlCall.FmlaInfo();
        var rc = XlCall.PenHelper(XlCall.xlGetFmlaInfo, ref info);
        return rc == 0 && info.wPointMode == 0; // xlModeReady
    }

    private static bool IsDown(int vk) => (FormulaBarNative.GetKeyState(vk) & 0x8000) != 0;

    private delegate void TimerProc(IntPtr hwnd, uint msg, UIntPtr id, uint time);

    [DllImport("user32.dll")]
    private static extern UIntPtr SetTimer(IntPtr hWnd, UIntPtr nIDEvent, uint uElapse, TimerProc lpTimerFunc);

    [DllImport("user32.dll")]
    private static extern bool KillTimer(IntPtr hWnd, UIntPtr uIDEvent);
}
