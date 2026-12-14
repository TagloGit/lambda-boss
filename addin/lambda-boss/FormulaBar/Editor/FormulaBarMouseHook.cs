using System.Runtime.InteropServices;

using LambdaBoss.Common;

namespace LambdaBoss.FormulaBar.Editor;

/// <summary>A step of a pointing gesture on the sheet grid.</summary>
internal enum PointerPhase
{
    Down,
    Move,
    Up
}

/// <summary>
///     Pointing (spec 0023, P3) as a mouse hook on Excel's main thread. While the overlay edits, a
///     left click on a cell of a sheet grid (<c>EXCEL7</c>) never reaches Excel: the hook hands the
///     button down to the handler with its screen point and the grid window clicked, and swallows it
///     only when the handler pointed at a cell (<c>Window.RangeFromPoint</c> found one). Then the
///     moves while it is held and the button up are swallowed and reported too. Anything else (sheet
///     tabs, row and column headers, a click while Excel isn't in Ready mode) reaches Excel, whose
///     selection change points the old way. Such a click (a sheet tab) is never swallowed, neither
///     its button down nor its up: Excel takes it and the focus, and the overlay, still editing,
///     takes the keyboard back on the next selection or sheet change (<c>FormulaBarCommand</c>).
///     (Playing the click again with <c>SendInput</c> after activating Excel didn't reach the tab in
///     the VM, #551.) A right click on the grid is swallowed mid-edit: no context menu, no selection
///     move. Main thread only.
/// </summary>
internal static class FormulaBarMouseHook
{
    private const int WhMouse = 7;
    private const int WmMouseMove = 0x0200;
    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonUp = 0x0202;
    private const int WmLButtonDblClk = 0x0203;
    private const int WmRButtonDown = 0x0204;
    private const int WmRButtonUp = 0x0205;
    private const int WmRButtonDblClk = 0x0206;
    private const int HtClient = 1;
    private const int VkLButton = 0x01;
    private const int VkRButton = 0x02;
    private const int SmSwapButton = 23;

    private static FormulaBarNative.HookProc? _proc; // kept alive while installed
    private static IntPtr _hook;
    private static Func<PointerPhase, int, int, IntPtr, bool>? _handler;
    private static bool _dragging;
    private static int _passUntil;
    private static volatile bool _passing;

    /// <summary>
    ///     For the next <paramref name="ms"/> ms left clicks go to Excel untouched (a replayed tab
    ///     click, which mustn't be read as pointing). Any thread.
    /// </summary>
    public static void PassClicksFor(int ms)
    {
        Volatile.Write(ref _passUntil, Environment.TickCount + ms);
        _passing = true;
    }

    private static bool Passing()
    {
        if (!_passing)
            return false;
        if (unchecked(Environment.TickCount - Volatile.Read(ref _passUntil)) < 0)
            return true;
        _passing = false;
        return false;
    }

    /// <summary>
    ///     Installs the hook. <paramref name="handler"/> runs on Excel's main thread, inside the hook,
    ///     only in Excel's Ready mode, with the phase, the screen point and the grid window under it;
    ///     for <see cref="PointerPhase.Down"/> it returns whether it pointed at a cell (the click is
    ///     then swallowed, else it goes to Excel).
    /// </summary>
    public static void Install(Func<PointerPhase, int, int, IntPtr, bool> handler)
    {
        if (_hook != IntPtr.Zero)
            return;
        _handler = handler;
        _proc = Proc;
        _hook = FormulaBarNative.SetWindowsHookEx(WhMouse, _proc, IntPtr.Zero, FormulaBarNative.GetCurrentThreadId());
        if (_hook == IntPtr.Zero)
            Logger.Info($"FormulaBar: mouse hook not installed (error {Marshal.GetLastWin32Error()}); pointing is off");
    }

    public static void Uninstall()
    {
        if (_hook != IntPtr.Zero)
            FormulaBarNative.UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
        _proc = null;
        _handler = null;
        _dragging = false;
    }

    private static IntPtr Proc(int code, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (code == 0 && _handler is { } handler)
            {
                if (!FormulaBarOverlay.EditingAnyThread)
                {
                    _dragging = false;
                }
                else
                {
                    var msg = (int)wParam.ToInt64();
                    var info = Marshal.PtrToStructure<MouseHookStruct>(lParam);
                    var onGrid = info.HitTestCode == HtClient
                                 && FormulaBarNative.ClassOf(info.Hwnd) == FormulaBarNative.SheetGridClass
                                 && !(msg is WmLButtonDown or WmLButtonUp or WmLButtonDblClk && !_dragging && Passing());
                    switch (msg)
                    {
                        case WmLButtonDown or WmLButtonDblClk when onGrid:
                        {
                            // The object model only in Ready mode: a hook also runs inside Excel's own
                            // message peeks (a long recalc), where a COM call would re-enter Excel.
                            var ready = FormulaBarKeyHook.IsExcelReady();
                            _dragging = ready && handler(PointerPhase.Down, info.X, info.Y, info.Hwnd);
                            if (_dragging)
                                return new IntPtr(1);
                            // No cell under it (a tab, a header, a scroll bar): Excel's, down and up.
                            Logger.Info($"FormulaBar/mouse: click at ({info.X},{info.Y}) not on a cell (ready={ready}): passed to Excel");
                            break;
                        }
                        case WmMouseMove when _dragging:
                            if (!PrimaryButtonDown())
                            {
                                // The button came up somewhere we didn't see (over another window).
                                _dragging = false;
                                handler(PointerPhase.Up, info.X, info.Y, info.Hwnd);
                            }
                            else if (FormulaBarKeyHook.IsExcelReady())
                                handler(PointerPhase.Move, info.X, info.Y, info.Hwnd);

                            return new IntPtr(1);
                        case WmLButtonUp when _dragging:
                            _dragging = false;
                            handler(PointerPhase.Up, info.X, info.Y, info.Hwnd);
                            return new IntPtr(1);
                        case WmRButtonDown or WmRButtonUp or WmRButtonDblClk when onGrid:
                            // Mid-edit a right click would move the selection (pointing) and open the
                            // cell menu, whose Delete or Paste would act on the cells.
                            return new IntPtr(1);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _dragging = false;
            Logger.Error("FormulaBar/mouse hook", ex);
        }

        return FormulaBarNative.CallNextHookEx(_hook, code, wParam, lParam);
    }

    private static bool PrimaryButtonDown()
    {
        var vk = GetSystemMetrics(SmSwapButton) != 0 ? VkRButton : VkLButton;
        return (GetAsyncKeyState(vk) & 0x8000) != 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseHookStruct
    {
        public int X;
        public int Y;
        public IntPtr Hwnd;
        public uint HitTestCode;
        public IntPtr ExtraInfo;
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);
}
