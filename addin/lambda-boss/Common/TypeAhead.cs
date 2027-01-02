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
    private static Dispatcher? _listening;
    private static IntPtr _hwnd;
    private static IntPtr _excel;
    private static DateTime _until;
    private static volatile int _turn;

    // Read and written from both threads.
    private static volatile bool _holding;
    private static volatile bool _opening;
    private static volatile bool _arrived;

    private static bool OnExcelsThread => Environment.CurrentManagedThreadId == ExcelDnaUtil.MainManagedThreadId;

    /// <summary>The latest hold, for <see cref="Over" />.</summary>
    public static int Turn => _turn;

    /// <summary>From Excel's thread: the workbook window to go back to, where the popup was left open over another.</summary>
    public static void ReturnTo(IntPtr excelHwnd) => _excel = excelHwnd;

    /// <summary>On the window thread: gives it the keyboard, and stops it reading keys once this action is over.</summary>
    public static void Hold(IntPtr excelHwnd)
    {
        if (!Theme.Options.On || excelHwnd == IntPtr.Zero || _holding)
            return;
        var dispatcher = Dispatcher.CurrentDispatcher;
        if (_listening != dispatcher)
        {
            _listening = dispatcher;
            dispatcher.Hooks.OperationPosted += (_, _) =>
            {
                if (!_holding || !OnExcelsThread)
                    return;
                if (_opening)
                    _arrived = true;
                Posted.Set();
            };
        }

        // A new one each time, closed when it is done with: a dialog gives the keyboard back to the
        // window that had it when the dialog opened, and must not find this one to give it to.
        _catcher?.Close();
        var catcher = new Window
        {
            Title = "", WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, Width = 1, Height = 1
        };
        _catcher = catcher;
        _hwnd = new WindowInteropHelper(catcher).EnsureHandle();
        // The real window has come up, or something else was clicked.
        catcher.Deactivated += (_, _) => dispatcher.BeginInvoke(new Action(() =>
        {
            if (_catcher == catcher && GetForegroundWindow() != _hwnd)
                Drop();
        }));

        _turn++;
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
    /// <param name="turn">The hold it ends: a command typed ahead may have begun the next one already.</param>
    public static void Over(Dispatcher? dispatcher, int turn)
    {
        if (turn != _turn || _catcher == null || dispatcher == null || dispatcher.HasShutdownStarted)
            return;
        _opening = true;
        // After a window that was itself only posted.
        dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
        {
            if (turn == _turn)
                GiveBack();
        }));
    }

    /// <summary>From Excel's thread, before it shows a message of its own: Excel has the keyboard when this returns.</summary>
    public static void BeforeMessage(Dispatcher? dispatcher)
    {
        if (_catcher == null || dispatcher == null || dispatcher.HasShutdownStarted || !OnExcelsThread)
            return;
        _opening = true;
        dispatcher.Invoke(DispatcherPriority.Send, new Action(GiveBack));
    }

    /// <summary>The window thread is ending, and its windows with it.</summary>
    public static void Forget()
    {
        _holding = false;
        _catcher = null;
        _listening = null;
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
        if (_catcher == null)
            return;
        if (GetForegroundWindow() == _hwnd)
            SetForegroundWindow(_excel);
        Drop();
    }

    private static void Drop()
    {
        var catcher = _catcher;
        _catcher = null;
        _hwnd = IntPtr.Zero;
        catcher?.Close();
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
