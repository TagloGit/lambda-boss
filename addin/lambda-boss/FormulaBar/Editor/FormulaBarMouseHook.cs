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
///     left click on the sheet grid (<c>EXCEL7</c>) never reaches Excel: the hook swallows the button
///     down, the moves while it is held and the button up, and reports each with its screen point.
///     The handler finds the cell (<c>ActiveWindow.RangeFromPoint</c>) and types its reference in
///     the overlay. Swallowing matters: a click that activates Excel while the overlay has the focus
///     is eaten by Excel (no selection change), and Excel would take the keyboard. Main thread only.
/// </summary>
internal static class FormulaBarMouseHook
{
    private const int WhMouse = 7;
    private const int WmMouseMove = 0x0200;
    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonUp = 0x0202;
    private const int WmLButtonDblClk = 0x0203;
    private const int HtClient = 1;
    private const int VkLButton = 0x01;
    private const int VkRButton = 0x02;
    private const int SmSwapButton = 23;

    private static FormulaBarNative.HookProc? _proc; // kept alive while installed
    private static IntPtr _hook;
    private static Action<PointerPhase, int, int>? _handler;
    private static bool _dragging;

    /// <summary>Installs the hook. <paramref name="handler"/> runs on Excel's main thread, inside the hook.</summary>
    public static void Install(Action<PointerPhase, int, int> handler)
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
                    switch (msg)
                    {
                        case WmLButtonDown or WmLButtonDblClk
                            when info.HitTestCode == HtClient
                                 && FormulaBarNative.ClassOf(info.Hwnd) == FormulaBarNative.SheetGridClass:
                            _dragging = true;
                            handler(PointerPhase.Down, info.X, info.Y);
                            return new IntPtr(1);
                        case WmMouseMove when _dragging:
                            if (!PrimaryButtonDown())
                            {
                                // The button came up somewhere we didn't see (over another window).
                                _dragging = false;
                                handler(PointerPhase.Up, info.X, info.Y);
                            }
                            else
                                handler(PointerPhase.Move, info.X, info.Y);

                            return new IntPtr(1);
                        case WmLButtonUp when _dragging:
                            _dragging = false;
                            handler(PointerPhase.Up, info.X, info.Y);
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
