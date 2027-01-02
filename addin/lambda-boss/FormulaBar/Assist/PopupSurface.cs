using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Rendering;

using LambdaBoss.FormulaBar.Editor;

namespace LambdaBoss.FormulaBar.Assist;

/// <summary>
///     Places the argument tip and the completion list by the caret's line: the tip straight under it,
///     the list under the tip, or both above the line when the screen ends first. So neither covers
///     the line being typed, nor the other, nor the message under the text. Neither takes the keyboard. Window thread.
/// </summary>
internal sealed class PopupSurface
{
    private const double Gap = 2;

    private readonly TextArea _area;

    public PopupSurface(TextArea area) => _area = area;

    /// <summary>
    ///     Shows them: the tip from the start of its call, the list from the start of its word. False, and
    ///     nothing shown, when they would cover <paramref name="message" /> (in screen pixels).
    /// </summary>
    public bool Place(FloatingPanel? tip, int tipOffset, FloatingPanel? list, int listOffset, PixelRect? message)
    {
        var view = _area.TextView;
        var caret = _area.Caret.Position;
        var top = view.GetVisualPosition(caret, VisualYPosition.LineTop).Y - view.ScrollOffset.Y;
        var bottom = view.GetVisualPosition(caret, VisualYPosition.LineBottom).Y - view.ScrollOffset.Y;
        // A line scrolled half out of view: stay at the view's edge.
        bottom = Math.Max(0, Math.Min(bottom, view.ActualHeight));
        if (PresentationSource.FromVisual(view) is not HwndSource source)
            return true;

        var scale = source.CompositionTarget.TransformToDevice.M22;
        int Height(FloatingPanel? panel) => panel is null ? 0 : (int)Math.Ceiling(panel.Measure().Height * scale);
        Point Screen(double x, double y) => view.PointToScreen(new Point(x, y));
        if (OverlayGeometry.ByLine((int)Math.Round(Screen(0, top).Y), (int)Math.Round(Screen(0, bottom).Y), Height(tip), Height(list),
                (int)Math.Round(Gap * scale), message, FormulaBarNative.WorkArea(source.Handle)) is not { } at)
            return false;
        tip?.ShowAt(new Point(Screen(X(tipOffset), 0).X, at.Tip), scale);
        list?.ShowAt(new Point(Screen(X(listOffset), 0).X, at.List), scale);
        return true;
    }

    /// <summary>Where a character is, when it's on the caret's line and in view; else the nearest edge of the view.</summary>
    private double X(int offset)
    {
        var view = _area.TextView;
        var document = _area.Document;
        var location = document.GetLocation(Math.Max(0, Math.Min(offset, document.TextLength)));
        if (location.Line != _area.Caret.Line)
            return 0;
        var at = view.GetVisualPosition(new TextViewPosition(location), VisualYPosition.LineTop);
        if (at.Y < view.GetVisualPosition(_area.Caret.Position, VisualYPosition.LineTop).Y - 1)
            return 0; // it began on an earlier row of a wrapped line
        var x = at.X - view.ScrollOffset.X;
        return Math.Max(0, Math.Min(x, Math.Max(0, view.ActualWidth - 40)));
    }

    /// <summary>The thin frame both popups have, filled with a colour of the theme, by name.</summary>
    public static Border Frame(UIElement content, string background, Action? changed = null) => FormulaBarTheme.Attach(new Border
    {
        BorderThickness = new Thickness(1),
        Child = content,
        SnapsToDevicePixels = true
    }.Paint(Border.BorderBrushProperty, nameof(FormulaBarTheme.ListBorder)).Paint(Border.BackgroundProperty, background), changed: changed);
}
