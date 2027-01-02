using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

using ExcelDna.Integration;

using LambdaBoss.UI.Theming;

namespace LambdaBoss.Common;

/// <summary>
///     Keeps what is typed between a shortcut and its window for that window (look and feel, #584).
///     Opening one takes Excel a moment, and Excel had the keyboard meanwhile: keys typed ahead went
///     into the cell once the window had closed. Here a tiny window of the window thread takes the
///     keyboard first, and the thread reads no keys until the real window is up. Windows then keeps
///     them, in order, and the real window gets them. No key is read or stored here.
/// </summary>
internal static class TypeAhead
{
    private const int LongestWaitMs = 6000;

    private static readonly AutoResetEvent Posted = new(false);
    private static Window? _catcher;
    private static IntPtr _hwnd;
    private static IntPtr _excel;
    private static DateTime _until;

    // Read and written from both threads.
    private static volatile bool _holding;
    private static volatile bool _opening;
    private static volatile bool _arrived;

    private static bool OnExcelsThread => Environment.CurrentManagedThreadId == ExcelDnaUtil.MainManagedThreadId;

    /// <summary>On the window thread: gives it the keyboard, and stops it reading keys once this action is over.</summary>
    public static void Hold(IntPtr excelHwnd)
    {
        if (!Theme.Options.On || excelHwnd == IntPtr.Zero || _holding)
            return;
        var dispatcher = Dispatcher.CurrentDispatcher;
        if (_catcher == null)
        {
            _catcher = new Window
            {
                Title = "", WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, Width = 1, Height = 1
            };
            _hwnd = new WindowInteropHelper(_catcher).EnsureHandle();
            // The real window has come up, or something else was clicked.
            _catcher.Deactivated += (_, _) => dispatcher.BeginInvoke(new Action(() =>
            {
                if (GetForegroundWindow() != _hwnd)
                    _catcher?.Hide();
            }));
            dispatcher.Hooks.OperationPosted += (_, _) =>
            {
                if (!_holding || !OnExcelsThread)
                    return;
                if (_opening)
                    _arrived = true;
                Posted.Set();
            };
        }

        _excel = excelHwnd;
        _until = DateTime.UtcNow.AddMilliseconds(LongestWaitMs);
        _opening = false;
        _arrived = false;
        _holding = true;
        Posted.Reset();
        _catcher.Show();
        SetForegroundWindow(_hwnd);
        dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(Wait));
    }

    /// <summary>From Excel's thread: what it hands the window thread next is the window.</summary>
    public static void Opening()
    {
        if (OnExcelsThread)
            _opening = true;
    }

    /// <summary>From Excel's thread, when the command is over: Excel gets the keyboard back if no window took it.</summary>
    public static void Over(Dispatcher? dispatcher)
    {
        if (_catcher == null || dispatcher == null || dispatcher.HasShutdownStarted)
            return;
        _opening = true;
        // After a window that was itself only posted.
        dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(GiveBack));
    }

    /// <summary>The window thread is ending, and its windows with it.</summary>
    public static void Forget()
    {
        _holding = false;
        _catcher = null;
        _hwnd = IntPtr.Zero;
    }

    // Blocks the window thread while Excel's works. Whatever Excel's thread posts is done at once, ahead
    // of any key, and the wait goes on until that was the window. Sent messages still get through.
    private static void Wait()
    {
        if (!_holding)
            return;
        var left = _until - DateTime.UtcNow;
        if (left <= TimeSpan.Zero || !Posted.WaitOne(left))
        {
            Logger.Info("TypeAhead: no window came, so Excel has the keyboard again");
            GiveBack();
            return;
        }

        if (_arrived)
            _holding = false;
        else
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Send, new Action(Wait));
    }

    private static void GiveBack()
    {
        _holding = false;
        if (_catcher is not { IsVisible: true })
            return;
        if (GetForegroundWindow() == _hwnd)
            SetForegroundWindow(_excel);
        _catcher.Hide();
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
