using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;

using LambdaBoss.Common;

namespace LambdaBoss.FormulaBar.Editor;

/// <summary>Win32 calls the formula bar overlay uses (spec 0023, P1).</summary>
internal static class FormulaBarNative
{
    /// <summary>The formula bar's text area: a direct child of <c>XLMAIN</c>.</summary>
    public const string FormulaBarClass = "EXCEL<";

    public const string ExcelMainClass = "XLMAIN";

    /// <summary>The sheet grid, which has the keyboard focus in Ready mode.</summary>
    public const string SheetGridClass = "EXCEL7";

    /// <summary>The formula bar's window under <paramref name="xlMain"/>, or zero.</summary>
    public static IntPtr FindFormulaBar(IntPtr xlMain) =>
        xlMain == IntPtr.Zero ? IntPtr.Zero : FindWindowEx(xlMain, IntPtr.Zero, FormulaBarClass, null);

    /// <summary>The window's screen rect in physical pixels, or null.</summary>
    public static PixelRect? RectOf(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !NativeMethods.GetWindowRect(hwnd, out var r))
            return null;
        return new PixelRect(r.Left, r.Top, r.Width, r.Height);
    }

    /// <summary>The bottom of the work area of the monitor the window is on.</summary>
    public static int WorkAreaBottom(IntPtr hwnd)
    {
        var monitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MonitorDefaultToNearest);
        var info = NativeMethods.Monitorinfo.Create();
        return NativeMethods.GetMonitorInfo(monitor, ref info) ? info.rcWork.Bottom : int.MaxValue;
    }

    /// <summary>The work area of the monitor the window is on, in physical pixels.</summary>
    public static PixelRect WorkArea(IntPtr hwnd)
    {
        var monitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MonitorDefaultToNearest);
        var info = NativeMethods.Monitorinfo.Create();
        NativeMethods.GetMonitorInfo(monitor, ref info);
        return new PixelRect(info.rcWork.Left, info.rcWork.Top, info.rcWork.Width, info.rcWork.Height);
    }

    /// <summary>The whole screen the window is on, and every screen, in physical pixels.</summary>
    public static (PixelRect Screen, List<PixelRect> All) Screens(IntPtr hwnd)
    {
        var all = new List<PixelRect>();
        var mine = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MonitorDefaultToNearest);
        var screen = default(PixelRect);
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
        {
            var info = NativeMethods.Monitorinfo.Create();
            if (NativeMethods.GetMonitorInfo(monitor, ref info))
            {
                var r = new PixelRect(info.rcMonitor.Left, info.rcMonitor.Top, info.rcMonitor.Width, info.rcMonitor.Height);
                all.Add(r);
                if (monitor == mine)
                    screen = r;
            }

            return true;
        }, IntPtr.Zero);
        return (screen, all);
    }

    private delegate bool MonitorProc(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorProc proc, IntPtr data);

    public static string ClassOf(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
            return "";
        var sb = new StringBuilder(64);
        return GetClassName(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : "";
    }

    /// <summary>The foreground window when it is an <c>XLMAIN</c> of this process, else zero.</summary>
    public static IntPtr ForegroundExcelMain()
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero)
            return IntPtr.Zero;
        GetWindowThreadProcessId(fg, out var pid);
        if (pid != (uint)System.Diagnostics.Process.GetCurrentProcess().Id)
            return IntPtr.Zero;
        return ClassOf(fg) == ExcelMainClass ? fg : IntPtr.Zero;
    }

    /// <summary>The top-level window <paramref name="hwnd"/> sits in (a grid's <c>XLMAIN</c>), or zero.</summary>
    public static IntPtr TopLevelOf(IntPtr hwnd) => hwnd == IntPtr.Zero ? IntPtr.Zero : GetAncestor(hwnd, GaRoot);

    /// <summary>The same, and from there on to its owner: for the overlay or a dialog, the workbook's window.</summary>
    public static IntPtr RootOwnerOf(IntPtr hwnd)
    {
        // Not GA_ROOTOWNER: it only knows the owner of a popup window, and the overlay isn't one.
        var top = TopLevelOf(hwnd);
        for (var i = 0; i < 10 && GetWindow(top, 4) is var owner && owner != IntPtr.Zero; i++) // GW_OWNER
            top = owner;
        return top;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);

    private const uint GaRoot = 2;

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    /// <summary>In front of this program's other windows, without the keyboard.</summary>
    public static void Raise(IntPtr hwnd) =>
        NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, NativeMethods.SwpNoSize | SwpNoMove | NativeMethods.SwpNoActivate);

    /// <summary>
    ///     An owned window can end up behind its owner (see the overlay's StayInFront). Looks down from
    ///     <paramref name="hwnd" />, where the owner is nearly always the next one.
    /// </summary>
    public static bool IsBehind(IntPtr hwnd, IntPtr owner)
    {
        for (var at = GetWindow(hwnd, 2); at != IntPtr.Zero; at = GetWindow(at, 2)) // GW_HWNDNEXT
        {
            if (at == owner)
                return false;
        }

        return true;
    }

    /// <summary>Right in front of <paramref name="other" />, so behind a dialog of Excel's that is open. Without the keyboard.</summary>
    public static void PutInFrontOf(IntPtr hwnd, IntPtr other) =>
        NativeMethods.SetWindowPos(hwnd, GetWindow(other, 3), 0, 0, 0, 0, // GW_HWNDPREV; none: to the top
            NativeMethods.SwpNoSize | SwpNoMove | NativeMethods.SwpNoActivate);

    private const uint SwpNoMove = 0x2;

    public static void MoveTo(IntPtr hwnd, PixelRect rect) =>
        NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, rect.Left, rect.Top, rect.Width, rect.Height,
            NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);

    /// <summary>Windows is shutting down, or the user is logging off.</summary>
    public static bool IsSessionEnding => GetSystemMetrics(0x2000) != 0; // SM_SHUTTINGDOWN

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    public const int WmSysCommand = 0x112;
    public const int ScClose = 0xF060;

    [DllImport("user32.dll")]
    public static extern bool PostMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool IsWindowEnabled(IntPtr hwnd);

    public const int SwHide = 0;
    private const int GwlpHwndParent = -8;

    /// <summary>None of this thread's windows is owned by another window any more.</summary>
    public static void DetachOwnWindows() =>
        EnumThreadWindows(GetCurrentThreadId(), (hwnd, _) =>
        {
            if (GetWindow(hwnd, 4) != IntPtr.Zero) // GW_OWNER
                SetOwner(hwnd, IntPtr.Zero);
            return true;
        }, IntPtr.Zero);

    private delegate bool EnumProc(IntPtr hwnd, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool EnumThreadWindows(uint thread, EnumProc proc, IntPtr param);

    /// <summary>Sets (or, with zero, clears) a top-level window's owner. Any thread of this process.</summary>
    public static void SetOwner(IntPtr hwnd, IntPtr owner)
    {
        if (IntPtr.Size == 8)
            SetWindowLongPtr64(hwnd, GwlpHwndParent, owner);
        else
            SetWindowLong32(hwnd, GwlpHwndParent, owner.ToInt32());
    }

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    public static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string? lpszClass, string? lpszWindow);

    [DllImport("user32.dll")]
    public static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    /// <summary>The window with the keyboard focus on <paramref name="thread" />. Any thread.</summary>
    public static IntPtr FocusOf(uint thread)
    {
        var info = new GuiThreadInfo { Size = Marshal.SizeOf(typeof(GuiThreadInfo)) };
        return GetGUIThreadInfo(thread, ref info) ? info.Focus : IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int Size;
        public int Flags;
        public IntPtr Active;
        public IntPtr Focus;
        public IntPtr Capture;
        public IntPtr MenuOwner;
        public IntPtr MoveSize;
        public IntPtr Caret;
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);

    /// <summary>The window with the keyboard focus on the calling thread.</summary>
    [DllImport("user32.dll")]
    public static extern IntPtr GetFocus();

    [DllImport("user32.dll")]
    public static extern short GetKeyState(int nVirtKey);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern short VkKeyScan(char ch);

    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentThreadId();

    /// <summary>
    ///     A window's title bar: dark or light, in these colours, or Windows' own when null. A Windows
    ///     that doesn't know them refuses, which does no harm.
    /// </summary>
    public static void PaintTitleBar(IntPtr hwnd, bool dark, Brush? back, Brush? text)
    {
        if (hwnd == IntPtr.Zero)
            return;
        Set(20, dark ? 1 : 0);
        Set(35, Ref(back));
        Set(36, Ref(text));

        void Set(int attribute, int value) => _ = DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int));
        static int Ref(Brush? brush) => brush is SolidColorBrush { Color: var c } ? c.R | (c.G << 8) | (c.B << 16) : -1;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll")]
    public static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
}
