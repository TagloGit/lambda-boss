using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace LambdaBoss.Gallery;

/// <summary>Reads a window's visual tree: what is clipped, and what is too faint to read.</summary>
internal static class Walk
{
    public static IEnumerable<T> Down<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T hit)
                yield return hit;
            foreach (var deeper in Down<T>(child))
                yield return deeper;
        }
    }

    /// <summary>One line per text that is cut off, runs outside the window, or has contrast under 4.5.</summary>
    public static IEnumerable<string> Faults(Window window)
    {
        foreach (var text in Down<TextBlock>(window))
        {
            if (!text.IsVisible || text.ActualWidth < 0.5 || Words(text).Trim().Length == 0)
                continue;
            if (text.Parent == null && Words(text).StartsWith("_", StringComparison.Ordinal))
                continue; // an access key's underscore, measured but not drawn
            var words = Words(text).Replace("\r", "").Replace('\n', ' ');
            if (words.Length > 50)
                words = words.Substring(0, 50) + "…";

            // The width it wants against the width it has. Trimmed text is reported apart: an
            // ellipsis is a choice, text that just stops is a fault.
            if (text.TextWrapping == TextWrapping.NoWrap)
            {
                var probe = new FormattedText(Words(text), System.Globalization.CultureInfo.CurrentCulture, text.FlowDirection,
                    new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch), text.FontSize,
                    Brushes.Black, VisualTreeHelper.GetDpi(text).PixelsPerDip);
                if (probe.WidthIncludingTrailingWhitespace > text.ActualWidth + 2 && text.Inlines.Count <= 1)
                    yield return (text.TextTrimming == TextTrimming.None ? "CUT  " : "trim ") + words;
            }

            var inScroll = false;
            for (DependencyObject? p = text; p != null; p = VisualTreeHelper.GetParent(p))
                inScroll |= p is ScrollContentPresenter;
            if (!inScroll && window.Content is FrameworkElement content)
            {
                var box = text.TransformToAncestor(window).TransformBounds(new Rect(text.RenderSize));
                if (box.Right > window.ActualWidth + 1 || box.Bottom > window.ActualHeight + 1 || box.Left < -1)
                    yield return "OUT  " + words;
                var cell = LayoutInformationClip(text);
                if (cell is { } clip && (clip.Width < text.ActualWidth - 2 || clip.Height < text.ActualHeight - 2))
                    yield return $"CLIP {words} ({clip.Width:0}x{clip.Height:0} of {text.ActualWidth:0}x{text.ActualHeight:0})";
                _ = content;
            }

            if (!OffButton(text) && Ratio(text) is { } ratio && ratio < 4.5)
                yield return $"FAINT {ratio:0.0} {words}";
        }
    }

    private static string Words(TextBlock t) =>
        t.Inlines.Count > 0 ? string.Concat(t.Inlines.OfType<Run>().Select(r => r.Text)) : t.Text;

    private static Rect? LayoutInformationClip(FrameworkElement e)
    {
        var clip = System.Windows.Controls.Primitives.LayoutInformation.GetLayoutClip(e);
        return clip?.Bounds;
    }

    /// <summary>A button that is off draws another face, which its Background doesn't tell.</summary>
    private static bool OffButton(DependencyObject element)
    {
        for (var p = element; p != null; p = VisualTreeHelper.GetParent(p))
            if (p is System.Windows.Controls.Primitives.ButtonBase { IsEnabled: false } and not System.Windows.Controls.Primitives.ToggleButton)
                return true;
        return false;
    }

    private static double? Ratio(TextBlock text)
    {
        if (text.Foreground is not SolidColorBrush front)
            return null;
        var opacity = 1.0;
        for (DependencyObject? p = text; p != null; p = VisualTreeHelper.GetParent(p))
        {
            if (p is UIElement u)
                opacity *= u.Opacity;
            var back = p switch
            {
                TextBlock b => b.Background,
                Border b => b.Background,
                Panel b => b.Background,
                // A tick box's background is the box, not what its label stands on.
                System.Windows.Controls.Primitives.ToggleButton => null,
                ComboBox => null,
                Control b => b.Background,
                _ => null
            };
            if (back is SolidColorBrush s && s.Color.A == 255)
            {
                double Mix(byte f, byte b) => f * opacity * front.Color.A / 255.0 + b * (1 - opacity * front.Color.A / 255.0);
                var l1 = Light(Mix(front.Color.R, s.Color.R), Mix(front.Color.G, s.Color.G), Mix(front.Color.B, s.Color.B));
                var l2 = Light(s.Color.R, s.Color.G, s.Color.B);
                return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
            }
        }

        return null;
    }

    private static double Light(double r, double g, double b)
    {
        static double C(double v)
        {
            v /= 255;
            return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * C(r) + 0.7152 * C(g) + 0.0722 * C(b);
    }
}
