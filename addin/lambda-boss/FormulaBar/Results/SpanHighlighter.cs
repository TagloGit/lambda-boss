using System.Windows;
using System.Windows.Media;

using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace LambdaBoss.FormulaBar.Results;

/// <summary>
///     Marks spans of the overlay's text (spec 0023): the expression the current result card shows
///     (a blue background) and error origins (#17: a red background and a squiggle). The spans are
///     document segments, so they move with edits around them. Window thread.
/// </summary>
internal sealed class SpanHighlighter : IBackgroundRenderer
{
    private static readonly Brush EvaluatedBrush = Frozen(Color.FromArgb(0x55, 0x9C, 0xC3, 0xE6));
    private static readonly Brush ErrorBrush = Frozen(Color.FromArgb(0x40, 0xE8, 0x3B, 0x3B));
    private static readonly Pen Squiggle = FrozenPen(Color.FromRgb(0xD0, 0x00, 0x00));

    private readonly TextView _view;
    private readonly TextDocument _document;
    private readonly TextSegmentCollection<TextSegment> _evaluated;
    private readonly TextSegmentCollection<TextSegment> _errors;

    public SpanHighlighter(TextView view, TextDocument document)
    {
        _view = view;
        _document = document;
        _evaluated = new TextSegmentCollection<TextSegment>(document);
        _errors = new TextSegmentCollection<TextSegment>(document);
    }

    public KnownLayer Layer => KnownLayer.Selection;

    /// <summary>Marks the evaluated span <c>[start, end)</c>, or none.</summary>
    public void SetEvaluated(int start, int end)
    {
        _evaluated.Clear();
        Add(_evaluated, start, end);
        _view.InvalidateLayer(Layer);
    }

    public void ClearEvaluated()
    {
        if (_evaluated.Count == 0)
            return;
        _evaluated.Clear();
        _view.InvalidateLayer(Layer);
    }

    /// <summary>Marks error origins.</summary>
    public void SetErrors(IEnumerable<(int Start, int End)> spans)
    {
        _errors.Clear();
        foreach (var (s, e) in spans)
            Add(_errors, s, e);
        _view.InvalidateLayer(Layer);
    }

    public void ClearErrors()
    {
        if (_errors.Count == 0)
            return;
        _errors.Clear();
        _view.InvalidateLayer(Layer);
    }

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (textView.Document is null)
            return;
        Fill(textView, drawingContext, _evaluated, EvaluatedBrush, squiggle: false);
        Fill(textView, drawingContext, _errors, ErrorBrush, squiggle: true);
    }

    private static void Fill(TextView view, DrawingContext dc, TextSegmentCollection<TextSegment> segments, Brush brush,
        bool squiggle)
    {
        var length = view.Document.TextLength;
        foreach (var segment in segments)
        {
            if (segment.Length <= 0 || segment.EndOffset > length)
                continue;
            var builder = new BackgroundGeometryBuilder { CornerRadius = 1, AlignToWholePixels = true };
            builder.AddSegment(view, segment);
            if (builder.CreateGeometry() is { } geometry)
                dc.DrawGeometry(brush, null, geometry);
            if (!squiggle)
                continue;
            foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(view, segment))
                DrawSquiggle(dc, rect);
        }
    }

    private static void DrawSquiggle(DrawingContext dc, Rect rect)
    {
        const double step = 2;
        var y = rect.Bottom - 1;
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(rect.Left, y), false, false);
            var up = true;
            for (var x = rect.Left + step; x <= rect.Right; x += step)
            {
                ctx.LineTo(new Point(x, up ? y - step : y), true, false);
                up = !up;
            }
        }

        geometry.Freeze();
        dc.DrawGeometry(null, Squiggle, geometry);
    }

    private void Add(TextSegmentCollection<TextSegment> segments, int start, int end)
    {
        if (start < 0 || end <= start || end > _document.TextLength)
            return;
        segments.Add(new TextSegment { StartOffset = start, Length = end - start });
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Pen FrozenPen(Color color)
    {
        var pen = new Pen(new SolidColorBrush(color), 1);
        pen.Freeze();
        return pen;
    }
}
