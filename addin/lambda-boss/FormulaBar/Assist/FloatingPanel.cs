using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace LambdaBoss.FormulaBar.Assist;

/// <summary>
///     A small window by the text that never takes the keyboard. It's made once, with the overlay,
///     and waits off the screen; showing it only moves it. A WPF <c>Popup</c> makes and destroys a
///     window each time it opens, and in the VM a key typed at that moment was lost (2 formulas in
///     10 at 15 ms a key). Window thread.
/// </summary>
internal sealed class FloatingPanel
{
    private const int Away = -32000;
    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsExNoActivate = 0x08000000;
    private const int WsExToolWindow = 0x80;
    private const int WmMouseActivate = 0x21;
    private const int MaNoActivate = 3;
    private const uint SwpNoActivate = 0x10;
    private const uint SwpNoZOrder = 0x4;
    private const uint SwpShowWindow = 0x40;

    private HwndSource? _source;
    private (int X, int Y, int Width, int Height) _at = (Away, Away, 0, 0);

    public FloatingPanel(FrameworkElement child) => Child = child;

    public FrameworkElement Child { get; }

    public bool IsOpen { get; private set; }

    /// <summary>Makes the window, owned by <paramref name="owner" />, off the screen.</summary>
    public void Create(IntPtr owner)
    {
        if (_source is not null)
            return;
        _at = (Away, Away, 0, 0);
        _source = new HwndSource(new HwndSourceParameters("LambdaBossHint", 10, 10)
        {
            ParentWindow = owner, // with WS_POPUP: its owner, so it stays above it and goes with it
            WindowStyle = WsPopup,
            ExtendedWindowStyle = WsExNoActivate | WsExToolWindow,
            PositionX = Away,
            PositionY = Away
        })
        {
            SizeToContent = SizeToContent.Manual,
            RootVisual = Child
        };
        _source.AddHook((IntPtr _, int message, IntPtr _, IntPtr _, ref bool handled) =>
        {
            if (message != WmMouseActivate)
                return IntPtr.Zero;
            handled = true;
            return new IntPtr(MaNoActivate);
        });
        SetWindowPos(_source.Handle, IntPtr.Zero, Away, Away, 10, 10, SwpNoActivate | SwpNoZOrder | SwpShowWindow);
    }

    /// <summary>The content's size in the editor's units.</summary>
    public Size Measure()
    {
        // A change deeper in doesn't reach the top until the next layout: ask again.
        Child.InvalidateMeasure();
        Child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return Child.DesiredSize;
    }

    /// <summary>Shows it with its top left at <paramref name="corner" />, in screen pixels, once its content is drawn.</summary>
    public void ShowAt(Point corner, double scale)
    {
        if (_source is null)
            return;
        var size = Child.DesiredSize;
        var at = ((int)Math.Round(corner.X), (int)Math.Round(corner.Y), (int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale));
        if (IsOpen)
        {
            Move(at);
            return;
        }

        IsOpen = true;
        // Drawn at its new size first, so an older content never flashes up.
        Move((Away, Away, at.Item3, at.Item4));
        _source.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (IsOpen && _at.X == Away)
                Move(at);
        }), DispatcherPriority.Loaded);
    }

    public void Close()
    {
        if (!IsOpen)
            return;
        IsOpen = false;
        Move((Away, Away, _at.Width, _at.Height));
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
