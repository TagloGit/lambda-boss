using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;

using LambdaBoss.Common;

namespace LambdaBoss.FormulaBar.Editor;

/// <summary>
///     How long a message the user has to act on stays ("The formula is in now. Save again."), whatever cell
///     is selected meanwhile: until the next key or click in Excel, but not one made before it could be read. Pure.
/// </summary>
internal static class Notice
{
    public const int ReadMs = 1000;
    public const int LongestMs = 10000;

    /// <summary>The time counts from when Excel is in front: nobody reads it from another program.</summary>
    public static int? CountsFrom(int? shownAt, bool isExcelInFront, int now) => shownAt is null || isExcelInFront ? shownAt : now;

    public static bool IsDue(int shownAt, int actedAt, int now) =>
        unchecked(now - shownAt) < LongestMs && unchecked(actedAt - shownAt) < ReadMs;
}

/// <summary>
///     Such a message while the bar is hidden, on a cell without a formula: right under Excel's own bar, so
///     that stays free. Clicks go through it, and it never has the keyboard. Window thread.
/// </summary>
internal sealed class NoticeStrip : Window
{
    private const int WsExTransparent = 0x20;

    private readonly TextBlock _text;
    private readonly Border _frame;

    /// <param name="overlay">Its owner: above it, and behind other programs with Excel.</param>
    public NoticeStrip(IntPtr overlay)
    {
        Title = "Formula bar message";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true; // without it clicks wouldn't go through to Excel's thread
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        UseLayoutRounding = true;
        _text = new TextBlock { Padding = new Thickness(6, 2, 6, 2), TextWrapping = TextWrapping.Wrap };
        _text.Paint(TextBlock.BackgroundProperty, nameof(FormulaBarTheme.StatusBackground))
            .Paint(TextBlock.ForegroundProperty, nameof(FormulaBarTheme.StatusForeground))
            .Paint(TextBlock.FontSizeProperty, nameof(FormulaBarTheme.SmallFontSize));
        _frame = new Border { BorderThickness = new Thickness(1), Child = _text }
            .Paint(Border.BorderBrushProperty, nameof(FormulaBarTheme.ReadOnlyBorder));
        FormulaBarTheme.Attach(this);
        Content = _frame;
        AutomationProperties.SetAutomationId(this, "LambdaBossNotice");
        new WindowInteropHelper(this).Owner = overlay;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.SetWindowLong(hwnd, NativeMethods.GwlExStyle, NativeMethods.GetWindowLong(hwnd, NativeMethods.GwlExStyle)
                                                                    | NativeMethods.WsExNoActivate | NativeMethods.WsExToolWindow | WsExTransparent);
    }

    /// <param name="bar">Excel's own bar, in screen pixels.</param>
    public void ShowUnder(PixelRect bar, string message, double scale)
    {
        _text.Text = message;
        _frame.Measure(new Size(OverlayGeometry.ToDips(bar.Width, scale), double.PositiveInfinity));
        var size = _frame.DesiredSize;
        FormulaBarNative.MoveTo(new WindowInteropHelper(this).EnsureHandle(), new PixelRect(bar.Left, bar.Bottom,
            OverlayGeometry.ToPixels(Math.Ceiling(size.Width), scale), OverlayGeometry.ToPixels(Math.Ceiling(size.Height), scale)));
        if (!IsVisible)
            Show();
    }
}
