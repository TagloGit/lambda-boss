using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Rendering;

using LambdaBoss.FormulaBar.Editor;

namespace LambdaBoss.FormulaBar.Assist;

/// <summary>
///     Places the argument tip and the completion list by the caret's line: the tip straight under it,
///     the list under the tip, or both above the line when the screen ends first. So neither covers
///     the line being typed, nor the other. Both are popups that never take the keyboard. Window thread.
/// </summary>
internal sealed class PopupSurface
{
    private const double Gap = 2;

    private readonly TextArea _area;

    public PopupSurface(TextArea area) => _area = area;

    /// <summary>A popup over the text that can't be activated or focused.</summary>
    public Popup NewPopup(UIElement content) => new()
    {
        Child = content,
        StaysOpen = true,
        Focusable = false,
        AllowsTransparency = false,
        Placement = PlacementMode.Relative,
        PlacementTarget = _area.TextView
    };

    /// <summary>Moves the popups: the tip from the start of its call, the list from the start of its word.</summary>
    public void Place(Popup? tip, int tipOffset, Popup? list, int listOffset)
    {
        var view = _area.TextView;
        var caret = _area.Caret.Position;
        var top = view.GetVisualPosition(caret, VisualYPosition.LineTop).Y - view.ScrollOffset.Y;
        var bottom = view.GetVisualPosition(caret, VisualYPosition.LineBottom).Y - view.ScrollOffset.Y;
        // A line scrolled half out of view: stay at the view's edge.
        bottom = Math.Max(0, Math.Min(bottom, view.ActualHeight));
        var tipHeight = tip is null ? 0 : Height(tip) + Gap;
        var listHeight = list is null ? 0 : Height(list);

        var below = true;
        if (PresentationSource.FromVisual(view) is System.Windows.Interop.HwndSource source)
        {
            var wanted = view.PointToScreen(new Point(0, bottom + tipHeight + listHeight)).Y;
            var above = view.PointToScreen(new Point(0, top - tipHeight - listHeight)).Y;
            below = wanted <= FormulaBarNative.WorkAreaBottom(source.Handle) || above < 0;
        }

        if (tip is not null)
            Move(tip, X(tipOffset), below ? bottom + Gap : top - tipHeight);
        if (list is not null)
            Move(list, X(listOffset), below ? bottom + Gap + tipHeight : top - tipHeight - listHeight - Gap);
    }

    private static void Move(Popup popup, double x, double y)
    {
        if (Math.Abs(popup.HorizontalOffset - x) > 0.5)
            popup.HorizontalOffset = x;
        if (Math.Abs(popup.VerticalOffset - y) > 0.5)
            popup.VerticalOffset = y;
    }

    private static double Height(Popup popup)
    {
        var child = (FrameworkElement)popup.Child;
        if (!child.IsMeasureValid || child.DesiredSize.Height == 0)
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return child.DesiredSize.Height;
    }

    /// <summary>Where a character is, when it's on the caret's line and in view; else the nearest edge of the view.</summary>
    private double X(int offset)
    {
        var view = _area.TextView;
        var document = _area.Document;
        var location = document.GetLocation(Math.Max(0, Math.Min(offset, document.TextLength)));
        if (location.Line != _area.Caret.Line)
            return 0;
        var x = view.GetVisualPosition(new TextViewPosition(location), VisualYPosition.LineBottom).X - view.ScrollOffset.X;
        return Math.Max(0, Math.Min(x, Math.Max(0, view.ActualWidth - 40)));
    }

    /// <summary>The thin frame both popups have.</summary>
    public static Border Frame(UIElement content, Brush background) => new()
    {
        BorderBrush = FormulaBarTheme.ListBorder,
        BorderThickness = new Thickness(1),
        Background = background,
        Child = content,
        SnapsToDevicePixels = true
    };
}
