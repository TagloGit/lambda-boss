using System.Runtime.InteropServices;

using LambdaBoss.Common;
using LambdaBoss.FormulaBar.OnSheet;
using LambdaBoss.FormulaBar.Undo;

namespace LambdaBoss.FormulaBar.Editor;

/// <summary>A step of a pointing gesture on the sheet grid.</summary>
internal enum PointerPhase
{
    Down,

    /// <summary>The second press of a double click.</summary>
    DoubleDown,

    /// <summary>The right button, only while keys are kept.</summary>
    RightDown,
    Move,
    Up
}

/// <summary>
///     Pointing (spec 0023) as a mouse hook on Excel's main thread. While the overlay edits, a left
///     press on a sheet window (<c>EXCEL7</c>: cells, headers and the sheet tabs) goes to the handler
///     with its screen point. When the handler takes it, Excel never sees the press, the moves or the
///     release. What it doesn't take (scroll bars, the tab buttons) is Excel's. A right click on the sheet is swallowed mid-edit: no cell menu, whose Delete or Paste
///     would act on the cells. While typed keys are kept (<see cref="Undo.KeyGate" />) every press on
///     the sheet is the handler's, so it takes its turn among them. Main thread only.
/// </summary>
internal static class FormulaBarMouseHook
{
    private const int WhMouse = 7;
    private const int WmNcLButtonDown = 0x00A1; // the title bar
    private const int WmNcLButtonUp = 0x00A2;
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
    private static bool _isFirstLost;

    /// <summary>
    ///     A press was lost: if a double click began with it, the second press is lost too, also once
    ///     nothing is kept any more. Alone, Excel would act on it.
    /// </summary>
    public static void LoseSecondPress() => _isFirstLost = true;

    private static bool _keepsSecond;

    /// <summary>
    ///     A press on the fill handle was ours, and Excel never saw it: if a double click began with it, the
    ///     second press is the handler's too, also once nothing is kept any more.
    /// </summary>
    public static void KeepSecondPress() => _keepsSecond = true;

    /// <summary>A press or release of our own came by, in the grid window at the screen point: true lets Excel have it.</summary>
    public static Func<int, IntPtr, int, int, bool>? Played { get; set; }

    /// <summary>
    ///     Installs the hook. <paramref name="handler"/> runs on Excel's main thread, inside the hook,
    ///     with the phase, the screen point and the grid window under it. For a press it returns whether
    ///     it took it (the click is then swallowed, else it goes to Excel).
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
        Played = null;
    }

    private static IntPtr Proc(int code, IntPtr wParam, IntPtr lParam)
    {
        using var quiet = QuietWaits.Begin();
        try
        {
            if (code == 0 && wParam.ToInt64() is WmLButtonDown or WmLButtonUp or WmLButtonDblClk && Marshal.PtrToStructure<MouseHookStruct>(lParam) is var played && played.ExtraInfo == PlayedDoubleClick.Mark)
            {
                // A late one of a double click given up finds no one to let it through.
                return Played?.Invoke((int)wParam.ToInt64(), played.Hwnd, played.X, played.Y) == true
                    ? FormulaBarNative.CallNextHookEx(_hook, code, wParam, lParam)
                    : new IntPtr(1);
            }

            if (code == 0 && wParam.ToInt64() is WmLButtonDown or WmRButtonDown)
                KeyGate.NoteClick();
            if (code == 0 && wParam.ToInt64() is WmLButtonDown or WmLButtonUp or WmNcLButtonDown or WmNcLButtonUp)
                KeyGate.NoteMouse();
            if (code == 0 && wParam.ToInt64() is WmLButtonDown)
                _isFirstLost = false;
            if (code == 0 && _isFirstLost && wParam.ToInt64() is WmLButtonDblClk)
            {
                _isFirstLost = false;
                Logger.Info("FormulaBar/mouse: the second press of a double click whose first was lost: not used");
                return new IntPtr(1);
            }

            var isSecond = code == 0 && _keepsSecond && wParam.ToInt64() is WmLButtonDblClk;
            if (code == 0 && wParam.ToInt64() is WmLButtonDown or WmLButtonDblClk)
                _keepsSecond = false;
            if (code == 0 && _handler is { } handler)
            {
                var keeping = KeyGate.IsKeeping;
                if (!FormulaBarOverlay.EditingAnyThread && !keeping && !isSecond)
                {
                    _dragging = false;
                }
                else
                {
                    var msg = (int)wParam.ToInt64();
                    var info = Marshal.PtrToStructure<MouseHookStruct>(lParam);
                    var onGrid = info.HitTestCode == HtClient
                                 && FormulaBarNative.ClassOf(info.Hwnd) == FormulaBarNative.SheetGridClass;
                    switch (msg)
                    {
                        case WmLButtonDown or WmLButtonDblClk when onGrid:
                        {
                            var phase = msg == WmLButtonDblClk ? PointerPhase.DoubleDown : PointerPhase.Down;
                            _dragging = handler(phase, info.X, info.Y, info.Hwnd);
                            if (_dragging)
                                return new IntPtr(1);
                            // A scroll bar or a tab button: Excel's, down and up.
                            Logger.Info($"FormulaBar/mouse: click at ({info.X},{info.Y}) not ours: passed to Excel");
                            break;
                        }
                        case WmMouseMove when _dragging:
                            if (!PrimaryButtonDown() && !IsMouseWaiting)
                            {
                                // The button came up somewhere we didn't see (over another window).
                                _dragging = false;
                                handler(PointerPhase.Up, info.X, info.Y, info.Hwnd);
                            }
                            else
                            {
                                handler(PointerPhase.Move, info.X, info.Y, info.Hwnd);
                            }

                            return new IntPtr(1);
                        case WmLButtonUp when _dragging:
                            _dragging = false;
                            handler(PointerPhase.Up, info.X, info.Y, info.Hwnd);
                            return new IntPtr(1);
                        case WmRButtonDown or WmRButtonUp or WmRButtonDblClk when onGrid:
                            // Mid-edit a right click would move the selection (pointing) and open the
                            // cell menu, whose Delete or Paste would act on the cells.
                            if (keeping && msg == WmRButtonDown)
                                handler(PointerPhase.RightDown, info.X, info.Y, info.Hwnd);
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

    /// <summary>
    ///     A move or a button message waits for this thread. When Excel is slow the button can be up
    ///     already while the end of the drag is still in the queue: it ends there, not here.
    /// </summary>
    internal static bool IsMouseWaiting => (GetQueueStatus(QsMouse) >> 16 & QsMouse) != 0;

    private const uint QsMouse = 0x0006; // moves and buttons

    [DllImport("user32.dll")]
    private static extern uint GetQueueStatus(uint flags);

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
