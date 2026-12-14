using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

using ICSharpCode.AvalonEdit;

namespace LambdaBoss.FormulaBar.Commands;

/// <summary>
///     The minimap (#18): a narrow strip at the right of the editor showing every line of the
///     formula as small blocks (one per run of non-blank characters), with the visible part framed.
///     Click or drag to scroll. Drawn from the text rather than a <c>VisualBrush</c> of the text view,
///     because AvalonEdit only renders the lines in view: a brush would show just those. Shown only
///     when the text has more than <see cref="MinLines" /> lines. Window thread.
/// </summary>
internal sealed class FormulaMinimap : FrameworkElement
{
    public const int MinLines = 8;
    private const double StripWidth = 44;
    private const double MaxLineHeight = 3;
    private const double MaxCharWidth = 1.2;

    private static readonly Brush Back = Frozen(Color.FromArgb(0x14, 0x80, 0x80, 0x80));
    private static readonly Brush Ink = Frozen(Color.FromArgb(0x90, 0x60, 0x60, 0x70));
    private static readonly Brush ViewFill = Frozen(Color.FromArgb(0x28, 0x30, 0x70, 0xD0));
    private static readonly Pen ViewPen = FrozenPen(Color.FromArgb(0x90, 0x30, 0x70, 0xD0));

    private readonly TextEditor _editor;

    public FormulaMinimap(TextEditor editor)
    {
        _editor = editor;
        Width = StripWidth;
        Cursor = Cursors.Arrow;
        ToolTip = "Minimap: click or drag to scroll";
        System.Windows.Automation.AutomationProperties.SetName(this, "Minimap");
        Visibility = Visibility.Collapsed;
        editor.TextChanged += (_, _) => InvalidateVisual();
        editor.TextArea.TextView.ScrollOffsetChanged += (_, _) => InvalidateVisual();
        editor.TextArea.TextView.VisualLinesChanged += (_, _) => InvalidateVisual();
    }

    /// <summary>Shows the strip when <paramref name="wanted" /> and the text is long enough.</summary>
    public void Update(bool wanted)
    {
        var show = wanted && _editor.Document.LineCount > MinLines;
        var v = show ? Visibility.Visible : Visibility.Collapsed;
        if (Visibility != v)
            Visibility = v;
        InvalidateVisual();
    }

    private double LineHeight(int lines) => lines == 0 ? MaxLineHeight : Math.Min(MaxLineHeight, ActualHeight / lines);

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Back, null, new Rect(0, 0, ActualWidth, ActualHeight));
        var doc = _editor.Document;
        var lines = doc.LineCount;
        var lh = LineHeight(lines);
        var longest = doc.Lines.Max(l => l.Length);
        var cw = Math.Min(MaxCharWidth, (ActualWidth - 4) / Math.Max(1, longest));
        foreach (var line in doc.Lines)
        {
            var text = doc.GetText(line);
            var y = (line.LineNumber - 1) * lh;
            var i = 0;
            while (i < text.Length)
            {
                while (i < text.Length && char.IsWhiteSpace(text[i]))
                    i++;
                var start = i;
                while (i < text.Length && !char.IsWhiteSpace(text[i]))
                    i++;
                if (i > start)
                    dc.DrawRectangle(Ink, null, new Rect(2 + start * cw, y, (i - start) * cw, Math.Max(1, lh - 1)));
            }
        }

        // The part in view.
        var view = _editor.TextArea.TextView;
        var docHeight = view.DocumentHeight;
        if (docHeight > 0)
        {
            var total = lines * lh;
            var top = view.VerticalOffset / docHeight * total;
            var height = Math.Min(total, view.ActualHeight / docHeight * total);
            dc.DrawRectangle(ViewFill, ViewPen, new Rect(0.5, top + 0.5, Math.Max(0, ActualWidth - 1), Math.Max(2, height)));
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        e.Handled = true;
        CaptureMouse();
        ScrollTo(e.GetPosition(this).Y);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (IsMouseCaptured)
            ScrollTo(e.GetPosition(this).Y);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (IsMouseCaptured)
            ReleaseMouseCapture();
        e.Handled = true;
    }

    /// <summary>Centres the view on the line at <paramref name="y" />.</summary>
    private void ScrollTo(double y)
    {
        var lines = _editor.Document.LineCount;
        var lh = LineHeight(lines);
        if (lh <= 0)
            return;
        var line = Math.Max(1, Math.Min(lines, (int)(y / lh) + 1));
        var view = _editor.TextArea.TextView;
        var top = view.GetVisualTopByDocumentLine(line);
        _editor.ScrollToVerticalOffset(Math.Max(0, top - view.ActualHeight / 2));
    }

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static Pen FrozenPen(Color c)
    {
        var p = new Pen(Frozen(c), 1);
        p.Freeze();
        return p;
    }
}
