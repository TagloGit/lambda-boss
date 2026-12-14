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
///     selection change points the old way; while the overlay holds the keyboard such a click is
///     swallowed and played again once Excel is the active window, as Excel drops a click that only
///     activates it (a tab click then switches the sheet and the overlay keeps editing). A right click on the grid is swallowed mid-edit: no
///     context menu, no selection move. Swallowing matters: a click that activates Excel while the
///     overlay has the focus is eaten by Excel (no selection change), and Excel would take the
///     keyboard. Main thread only.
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

    // A click on the grid that isn't on a cell (a sheet tab) while the overlay has the keyboard:
    // Excel would take it as its window's activation and drop it. It's swallowed, Excel is brought
    // forward, and the click is played again, marked so the hook lets it through; the real
    // button-up is swallowed in its place.
    private static readonly IntPtr ReplayMarker = new(0x4C42_4642); // "LBFB"
    private static bool _eatUp;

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
        _eatUp = false;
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
                    _eatUp = false;
                }
                else
                {
                    var msg = (int)wParam.ToInt64();
                    var info = Marshal.PtrToStructure<MouseHookStruct>(lParam);
                    var onGrid = info.HitTestCode == HtClient
                                 && FormulaBarNative.ClassOf(info.Hwnd) == FormulaBarNative.SheetGridClass;
                    var replayed = info.ExtraInfo == ReplayMarker;
                    switch (msg)
                    {
                        case WmLButtonDown or WmLButtonDblClk or WmLButtonUp when replayed:
                            break; // our replayed click: Excel's
                        case WmLButtonDown or WmLButtonDblClk when onGrid:
                            _eatUp = false; // a new click: any earlier one is over
                            // The object model only in Ready mode: a hook also runs inside Excel's own
                            // message peeks (a long recalc), where a COM call would re-enter Excel.
                            _dragging = FormulaBarKeyHook.IsExcelReady()
                                        && handler(PointerPhase.Down, info.X, info.Y, info.Hwnd);
                            if (_dragging)
                                return new IntPtr(1);
                            // No cell under it (a tab, a header): Excel's. If Excel isn't the
                            // active window it would only activate on this click: activate it now
                            // and play the click again.
                            var root = FormulaBarNative.TopLevelOf(info.Hwnd);
                            if (root != IntPtr.Zero && FormulaBarNative.GetForegroundWindow() != root)
                            {
                                FormulaBarNative.SetForegroundWindow(root);
                                _eatUp = true;
                                ReplayClick();
                                return new IntPtr(1);
                            }

                            break;
                        case WmLButtonUp when _eatUp:
                            _eatUp = false;
                            return new IntPtr(1);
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

    /// <summary>A left click (down and up) at the pointer, marked with <see cref="ReplayMarker"/>.</summary>
    private static void ReplayClick()
    {
        var inputs = new[]
        {
            new Input { Type = InputMouse, Mouse = new MouseInput { Flags = MouseEventLeftDown, ExtraInfo = ReplayMarker } },
            new Input { Type = InputMouse, Mouse = new MouseInput { Flags = MouseEventLeftUp, ExtraInfo = ReplayMarker } }
        };
        if (SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) != inputs.Length)
        {
            _eatUp = false;
            Logger.Info($"FormulaBar: click replay failed (error {Marshal.GetLastWin32Error()})");
        }
    }

    private const uint InputMouse = 0;
    private const uint MouseEventLeftDown = 0x0002;
    private const uint MouseEventLeftUp = 0x0004;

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

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public MouseInput Mouse;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, Input[] pInputs, int cbSize);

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
