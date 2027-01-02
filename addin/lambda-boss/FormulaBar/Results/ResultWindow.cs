using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

using LambdaBoss.Common;
using LambdaBoss.FormulaBar.Editor;

namespace LambdaBoss.FormulaBar.Results;

/// <summary>
///     The window results sit in when they aren't under the text (option <c>results-place</c>): a
///     small one by the caret's line (<c>near</c>) or a column at the right of Excel's window
///     (<c>side</c>). It never takes the keyboard: a click in it leaves the focus where it was. Owned
///     by the overlay, so it stays above it and goes behind other programs with Excel. Window thread.
/// </summary>
internal sealed class ResultWindow : Window
{
    private const int WmMouseActivate = 0x21;
    private const int MaNoActivate = 3;
    private const int GapPixels = 3;

    private readonly Border _frame;

    public ResultWindow(UIElement content)
    {
        Title = "Formula results";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        UseLayoutRounding = true;
        _frame = new Border
        {
            BorderThickness = new Thickness(1),
            Child = content
        }.Paint(Border.BorderBrushProperty, nameof(FormulaBarTheme.CardBorder));
        this.Paint(BackgroundProperty, nameof(FormulaBarTheme.Background)).Paint(ForegroundProperty, nameof(FormulaBarTheme.WindowText));
        FormulaBarTheme.Attach(this);
        Content = _frame;
        AutomationProperties.SetAutomationId(this, "LambdaBossResults");
    }

    /// <summary>Takes the content back out, for another place.</summary>
    public void Release() => _frame.Child = null;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.SetWindowLong(hwnd, NativeMethods.GwlExStyle,
            NativeMethods.GetWindowLong(hwnd, NativeMethods.GwlExStyle) | NativeMethods.WsExNoActivate | NativeMethods.WsExToolWindow);
        HwndSource.FromHwnd(hwnd)?.AddHook(Hook);
    }

    private static IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmMouseActivate)
            return IntPtr.Zero;
        handled = true;
        return new IntPtr(MaNoActivate);
    }

    /// <summary>
    ///     Shows it under the line at <paramref name="line" /> (screen pixels), or above the line when
    ///     there is no room below; never over it. Kept inside <paramref name="area" />.
    /// </summary>
    public void ShowNear(PixelRect line, PixelRect area)
    {
        Width = double.NaN;
        MaxWidth = FormulaBarTheme.NearMaxWidth;
        SizeToContent = SizeToContent.WidthAndHeight;
        Place(size => OverlayGeometry.Near(line, size.Width, size.Height, area, GapPixels));
    }

    /// <summary>Shows it at the right edge of <paramref name="area" />, from its top down as far as it needs.</summary>
    public void ShowSide(PixelRect area)
    {
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleY;
        MaxWidth = double.PositiveInfinity;
        SizeToContent = SizeToContent.Height;
        Width = Math.Min(FormulaBarTheme.SideWidth, OverlayGeometry.ToDips(area.Width, scale) / 2);
        MaxHeight = Math.Max(60, OverlayGeometry.ToDips(area.Height, scale));
        Place(size => new PixelRect(area.Right - size.Width, area.Top, size.Width, size.Height));
    }

    private void Place(Func<PixelRect, PixelRect> where)
    {
        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        UpdateLayout();
        var target = where(Measured());
        Move(hwnd, target);
        if (IsVisible)
            return;
        Show();
        // The first layout with a real size: place it again if it came out different.
        UpdateLayout();
        Move(hwnd, where(Measured()));
    }

    private PixelRect Measured()
    {
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleY;
        if (Width is var w && double.IsNaN(w))
            w = MaxWidth;
        _frame.Measure(new Size(w, double.IsInfinity(MaxHeight) ? double.PositiveInfinity : MaxHeight));
        return new PixelRect(0, 0, OverlayGeometry.ToPixels(double.IsNaN(Width) ? _frame.DesiredSize.Width : Width, scale),
            OverlayGeometry.ToPixels(_frame.DesiredSize.Height, scale));
    }

    private static void Move(IntPtr hwnd, PixelRect to) =>
        NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, to.Left, to.Top, 0, 0,
            NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate | NativeMethods.SwpNoSize);
}
