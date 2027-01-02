using System.Windows;
using System.Windows.Controls;

namespace LambdaBoss.UI.Theming;

/// <summary>
///     A line of formula: a note at the right, the name, and its formula. The formula stands after the
///     name when it fits there on one line, and otherwise under it with the whole width to itself.
///     Children in that order, which is also the order Tab takes.
/// </summary>
public sealed class CodeRow : Panel
{
    private const double Hang = 24;
    private bool _below;

    protected override Size MeasureOverride(Size available)
    {
        if (InternalChildren.Count != 3)
            return default;
        UIElement note = InternalChildren[0], name = InternalChildren[1], code = InternalChildren[2];
        var open = double.IsInfinity(available.Width);
        note.Measure(available);
        name.Measure(new Size(open ? available.Width : Math.Max(0, available.Width - note.DesiredSize.Width), double.PositiveInfinity));
        code.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var top = Math.Max(note.DesiredSize.Height, name.DesiredSize.Height);
        var used = note.DesiredSize.Width + name.DesiredSize.Width;
        _below = !open && used + code.DesiredSize.Width > available.Width;
        if (!_below)
            return new Size(open ? used + code.DesiredSize.Width : available.Width, Math.Max(top, code.DesiredSize.Height));
        code.Measure(new Size(Math.Max(0, available.Width - IndentOf(name)), double.PositiveInfinity));
        return new Size(available.Width, top + code.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        if (InternalChildren.Count != 3)
            return final;
        UIElement note = InternalChildren[0], name = InternalChildren[1], code = InternalChildren[2];
        var top = Math.Max(note.DesiredSize.Height, name.DesiredSize.Height);
        var gutter = Math.Max(0, final.Width - note.DesiredSize.Width);
        note.Arrange(new Rect(gutter, 0, note.DesiredSize.Width, top));
        name.Arrange(new Rect(0, 0, Math.Min(name.DesiredSize.Width, gutter), top));
        code.Arrange(_below
            ? new Rect(IndentOf(name), top, Math.Max(0, final.Width - IndentOf(name)), code.DesiredSize.Height)
            : new Rect(name.DesiredSize.Width, 0, Math.Max(0, gutter - name.DesiredSize.Width), Math.Max(top, code.DesiredSize.Height)));
        return final;
    }

    private static double IndentOf(UIElement name) => ((name as FrameworkElement)?.Margin.Left ?? 0) + Hang;
}
