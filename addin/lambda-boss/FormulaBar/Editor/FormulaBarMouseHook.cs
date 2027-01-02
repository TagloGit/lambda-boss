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
///     Pointing (spec 0023) as a mouse hook on Excel's main thread. While the overlay edits, a left
///     press on a sheet window (<c>EXCEL7</c>: cells, headers and the sheet tabs) goes to the handler
///     with its screen point. When the handler takes it, Excel never sees the press, the moves or the
///     release. What it doesn't take (scroll bars, the tab buttons, a press while Excel is busy) is
///     Excel's. A right click on the sheet is swallowed mid-edit: no cell menu, whose Delete or Paste
///     would act on the cells. Main thread only.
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
                                 && FormulaBarNative.ClassOf(info.Hwnd) == FormulaBarNative.SheetGridClass;
                    // Excel's own edit is writing the formula: a click now would point in it.
                    if (onGrid && !_dragging && FormulaBarOverlay.CommittingAnyThread && msg is >= WmLButtonDown and <= WmRButtonDblClk)
                        return new IntPtr(1);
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
                            // A scroll bar or a tab button: Excel's, down and up.
                            Logger.Info($"FormulaBar/mouse: click at ({info.X},{info.Y}) not ours (ready={ready}): passed to Excel");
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

    internal static bool PrimaryButtonDown()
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
