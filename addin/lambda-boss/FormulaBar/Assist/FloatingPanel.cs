using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

using LambdaBoss.FormulaBar.Editor;

namespace LambdaBoss.FormulaBar.Assist;

/// <summary>
///     A small window by the text that never takes the keyboard. It's made once, with the overlay,
///     and waits off the screen; showing it only moves it. A WPF <c>Popup</c> makes and destroys a
///     window each time it opens, and in the VM a key typed at that moment was lost (2 formulas in
///     10 at 15 ms a key). Window thread.
/// </summary>
internal sealed class FloatingPanel
{
    // The most room a panel takes: the list, its tip and the largest scaling.
    private const int MostWidth = 1600;
    private const int MostHeight = 1200;
    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsExNoActivate = 0x08000000;
    private const int WsExToolWindow = 0x80;
    private const int WmMouseActivate = 0x21;
    private const int MaNoActivate = 3;
    private const int WmDisplayChange = 0x7E;
    private const uint SwpNoActivate = 0x10;
    private const uint SwpNoZOrder = 0x4;
    private const uint SwpShowWindow = 0x40;

    private HwndSource? _source;
    private IntPtr _owner;
    private (int X, int Y) _away;
    private (int X, int Y, int Width, int Height) _at;

    public FloatingPanel(FrameworkElement child) => Child = child;

    public FrameworkElement Child { get; }

    public bool IsOpen { get; private set; }

    /// <summary>A screen came, went or moved: where the window waits may now be in sight.</summary>
    public event Action? ScreensChanged;

    /// <summary>Makes the window, owned by <paramref name="owner" />, off the screen but by the owner's, so it has that screen's scaling.</summary>
    public void Create(IntPtr owner)
    {
        if (_source is not null)
            return;
        _owner = owner;
        var (screen, all) = FormulaBarNative.Screens(owner);
        _away = OverlayGeometry.Waiting(screen, all, MostWidth, MostHeight) ?? (-32000, -32000);
        _at = (_away.X, _away.Y, 0, 0);
        _source = new HwndSource(new HwndSourceParameters("LambdaBossHint", 10, 10)
        {
            ParentWindow = owner, // with WS_POPUP: its owner, so it stays above it and goes with it
            WindowStyle = WsPopup,
            ExtendedWindowStyle = WsExNoActivate | WsExToolWindow,
            PositionX = _away.X,
            PositionY = _away.Y
        })
        {
            SizeToContent = SizeToContent.Manual,
            RootVisual = Child
        };
        _source.AddHook((IntPtr _, int message, IntPtr _, IntPtr _, ref bool handled) =>
        {
            if (message == WmDisplayChange)
                ScreensChanged?.Invoke();
            if (message != WmMouseActivate)
                return IntPtr.Zero;
            handled = true;
            return new IntPtr(MaNoActivate);
        });
        SetWindowPos(_source.Handle, IntPtr.Zero, _away.X, _away.Y, 10, 10, SwpNoActivate | SwpNoZOrder | SwpShowWindow);
    }

    /// <summary>The content's size in the editor's units.</summary>
    public Size Measure()
    {
        // A change deeper in doesn't reach the top until the next layout: ask again.
        Child.InvalidateMeasure();
        Child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return Child.DesiredSize;
    }

    /// <summary>
    ///     Shows it with its top left at <paramref name="corner" />, in screen pixels, once its content is
    ///     drawn; moved as far as it takes to lie wholly on its owner's screen.
    /// </summary>
    public void ShowAt(Point corner, double scale)
    {
        if (_source is null)
            return;
        var size = Child.DesiredSize;
        var place = OverlayGeometry.Inside(
            new PixelRect((int)Math.Round(corner.X), (int)Math.Round(corner.Y), (int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale)),
            FormulaBarNative.WorkArea(_owner));
        var at = (place.Left, place.Top, place.Width, place.Height);
        if (IsOpen)
        {
            Move(at);
            return;
        }

        IsOpen = true;
        // Drawn at its new size first, so an older content never flashes up.
        Move((_away.X, _away.Y, at.Item3, at.Item4));
        _source.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (IsOpen && (_at.X, _at.Y) == _away)
                Move(at);
        }), DispatcherPriority.Loaded);
    }

    public void Close()
    {
        if (!IsOpen)
            return;
        IsOpen = false;
        Move((_away.X, _away.Y, _at.Width, _at.Height));
    }

    public void Destroy()
    {
        IsOpen = false;
        _source?.Dispose();
        _source = null;
    }

    private void Move((int X, int Y, int Width, int Height) at)
    {
        if (at == _at || _source is null)
            return;
        _at = at;
        SetWindowPos(_source.Handle, IntPtr.Zero, at.X, at.Y, at.Width, at.Height, SwpNoActivate | SwpNoZOrder);
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int width, int height, uint flags);
}
