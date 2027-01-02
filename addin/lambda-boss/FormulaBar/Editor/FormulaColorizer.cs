using System.Windows;
using System.Windows.Media;

using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace LambdaBoss.FormulaBar.Editor;

/// <summary>
///     The editor's syntax colouring: <see cref="FormulaColoring"/>'s spans painted onto AvalonEdit's
///     lines, brackets by depth. The spans are worked out once per document version, and each line is
///     walked once: AvalonEdit's own colouring base walks it again for every span, which on a one-line
///     formula of thousands of characters costs more than drawing it.
/// </summary>
internal sealed class FormulaColorizer : IVisualLineTransformer
{
    private object? _version;
    private TextDocument? _document;
    private bool _colours;

    /// <summary>Off: everything in the editor's own colour.</summary>
    public bool Enabled { get; set; } = true;

    private IReadOnlyList<FormulaSpan> _spans = Array.Empty<FormulaSpan>();

    // A line longer than this is coloured only near what's in view: each coloured piece is laid out on
    // its own, on every key, and a one-line formula of 5,000 characters has thousands.
    private const int LongLine = 1000;
    private const int Margin = 150;
    private TextView? _view;
    private (int From, int To) _coloured = (0, int.MaxValue);

    /// <summary>The characters in view sideways (the font is monospaced), <paramref name="margin" /> more each side.</summary>
    private static (int From, int To) InView(TextView view, int margin)
    {
        var width = Math.Max(1, view.WideSpaceWidth);
        return ((int)(view.HorizontalOffset / width) - margin, (int)((view.HorizontalOffset + view.ActualWidth) / width) + margin);
    }

    /// <summary>Scrolled sideways past what's coloured: colour what's there now.</summary>
    private void OnScrolled(object? sender, EventArgs e)
    {
        if (_view is null || _coloured.To == int.MaxValue)
            return;
        var (from, to) = InView(_view, 10);
        if (from >= _coloured.From && to <= _coloured.To || (from < 0 && _coloured.From <= 0 && to <= _coloured.To))
            return;
        _coloured = (0, int.MaxValue);
        _view.Redraw();
    }

    public void Transform(ITextRunConstructionContext context, IList<VisualLineElement> elements)
    {
        var document = context.Document;
        var version = document.Version;
        var colours = Enabled && Options.FormulaBarOptions.IsOn(Options.FormulaBarOptions.SyntaxColours);
        if (!ReferenceEquals(document, _document) || version is null || !ReferenceEquals(version, _version) || colours != _colours)
        {
            _document = document;
            _version = version;
            _colours = colours;
            _spans = colours ? FormulaColoring.Classify(document.Text) : Array.Empty<FormulaSpan>();
        }

        var lineStart = context.VisualLine.FirstDocumentLine.Offset;
        var (first, last) = (lineStart, int.MaxValue);
        if (context.VisualLine.FirstDocumentLine.Length > LongLine)
        {
            if (!ReferenceEquals(_view, context.TextView))
            {
                _view = context.TextView;
                _view.ScrollOffsetChanged += OnScrolled;
            }

            _coloured = InView(_view, Margin);
            first = lineStart + Math.Max(0, _coloured.From);
            last = lineStart + _coloured.To;
        }

        var e = 0;
        for (var s = FirstEndingAfter(first); s < _spans.Count && e < elements.Count && _spans[s].Start < last; s++)
        {
            var span = _spans[s];
            if (FormulaBarTheme.BrushFor(span) is not { } brush)
                continue;
            var start = span.Start - lineStart;
            var end = span.End - lineStart;
            while (e < elements.Count && elements[e].RelativeTextOffset + elements[e].DocumentLength <= start)
                e++;
            while (e < elements.Count && elements[e].RelativeTextOffset < end)
            {
                var element = elements[e];
                if (element.DocumentLength == 0 || !element.CanSplit)
                {
                    e++; // a hint, or a folded part
                    continue;
                }

                if (element.RelativeTextOffset < start)
                {
                    element.Split(element.VisualColumn + start - element.RelativeTextOffset, elements, e);
                    e++;
                    continue;
                }

                if (element.RelativeTextOffset + element.DocumentLength > end)
                    element.Split(element.VisualColumn + end - element.RelativeTextOffset, elements, e);
                element = elements[e];
                element.TextRunProperties.SetForegroundBrush(brush);
                if (span.Kind == FormulaSpanKind.Error)
                {
                    var tf = element.TextRunProperties.Typeface;
                    element.TextRunProperties.SetTypeface(new Typeface(tf.FontFamily, tf.Style, FontWeights.Bold, tf.Stretch));
                }

                e++;
            }
        }
    }

    private int FirstEndingAfter(int offset)
    {
        var (low, high) = (0, _spans.Count);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (_spans[middle].End <= offset)
                low = middle + 1;
            else
                high = middle;
        }

        return low;
    }
}

/// <summary>
///     Highlights the bracket pair at the caret (#11): both brackets on a soft blue, or a lone
///     bracket on red.
/// </summary>
internal sealed class BracketHighlightRenderer : IBackgroundRenderer
{
    private BracketMatch? _match;

    public KnownLayer Layer => KnownLayer.Selection;

    /// <summary>Sets the pair to draw; the caller invalidates the layer.</summary>
    public void SetMatch(BracketMatch? match) => _match = match;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (_match is not { } m || textView.Document is null)
            return;

        var brush = m.IsMatched ? FormulaBarTheme.BracketMatch : FormulaBarTheme.BracketLone;
        var builder = new BackgroundGeometryBuilder { CornerRadius = 1, AlignToWholePixels = true };
        foreach (var pos in new[] { m.Open, m.Close })
        {
            if (pos < 0 || pos >= textView.Document.TextLength)
                continue;
            builder.AddSegment(textView, new TextSegment { StartOffset = pos, Length = 1 });
        }

        var geometry = builder.CreateGeometry();
        if (geometry is not null)
            drawingContext.DrawGeometry(brush, null, geometry);
    }
}
