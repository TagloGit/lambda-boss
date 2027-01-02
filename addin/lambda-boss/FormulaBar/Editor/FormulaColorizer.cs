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
    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled != value)
                Forget();
            _enabled = value;
        }
    }

    private bool _enabled = true;

    private IReadOnlyList<FormulaSpan> _syntax = Array.Empty<FormulaSpan>();
    private IReadOnlyList<FormulaSpan>? _spans;

    /// <summary>Draws the long lines instead, when set.</summary>
    public LongLineText? LongLines { get; set; }

    /// <summary>The references coloured as their ranges on the sheet, or null when they aren't.</summary>
    public Func<IReadOnlyList<OnSheet.ColouredReference>?>? Ranges { get; set; }

    /// <summary>The syntax of <paramref name="document" />'s text as it is now, worked out once per version.</summary>
    public IReadOnlyList<FormulaSpan> SyntaxOf(TextDocument document)
    {
        var version = document.Version;
        if (!ReferenceEquals(document, _document) || version is null || !ReferenceEquals(version, _version))
        {
            _document = document;
            _version = version;
            _spans = null;
            _syntax = FormulaColoring.Classify(document.Text);
        }

        return _syntax;
    }

    /// <summary>The colours of the same text.</summary>
    public IReadOnlyList<FormulaSpan> SpansOf(TextDocument document)
    {
        var syntax = SyntaxOf(document);
        var colours = Enabled && Options.FormulaBarOptions.IsOn(Options.FormulaBarOptions.SyntaxColours);
        if (_spans is null || colours != _colours)
        {
            _colours = colours;
            _spans = colours ? syntax : Array.Empty<FormulaSpan>();
            if (Enabled && Ranges?.Invoke() is { } ranges)
                _spans = OnSheet.RangeColours.Over(_spans, ranges);
        }

        return _spans;
    }

    /// <summary>The ranges have other colours now.</summary>
    public void Forget() => _spans = null;

    public void Transform(ITextRunConstructionContext context, IList<VisualLineElement> elements)
    {
        if (LongLines?.Takes(context.VisualLine) == true)
        {
            LongLineText.Clear(elements);
            return;
        }

        var spans = SpansOf(context.Document);
        var lineStart = context.VisualLine.FirstDocumentLine.Offset;
        var e = 0;
        for (var s = FirstEndingAfter(spans, lineStart); s < spans.Count && e < elements.Count; s++)
        {
            var span = spans[s];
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

    /// <summary>The first span that reaches past <paramref name="offset" />; the count when none does.</summary>
    internal static int FirstEndingAfter(IReadOnlyList<FormulaSpan> spans, int offset)
    {
        var (low, high) = (0, spans.Count);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (spans[middle].End <= offset)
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
