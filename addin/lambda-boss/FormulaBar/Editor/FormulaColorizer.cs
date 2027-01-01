using System.Windows;
using System.Windows.Media;

using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace LambdaBoss.FormulaBar.Editor;

/// <summary>
///     The editor's syntax colouring: <see cref="FormulaColoring"/>'s spans painted onto AvalonEdit's
///     lines. The spans are worked out once per document version, not once per line.
/// </summary>
internal sealed class FormulaColorizer : DocumentColorizingTransformer
{
    private object? _version;
    private TextDocument? _document;
    private IReadOnlyList<FormulaSpan> _spans = Array.Empty<FormulaSpan>();

    /// <summary>Off: everything in the editor's own colour.</summary>
    public bool Enabled { get; set; } = true;

    protected override void ColorizeLine(DocumentLine line)
    {
        if (!Enabled)
            return;
        var document = CurrentContext.Document;
        var version = document.Version;
        if (!ReferenceEquals(document, _document) || version is null || !ReferenceEquals(version, _version))
        {
            _document = document;
            _version = version;
            _spans = FormulaColoring.Classify(document.Text);
        }

        foreach (var span in _spans)
        {
            if (span.End <= line.Offset)
                continue;
            if (span.Start >= line.EndOffset)
                break;
            var start = Math.Max(span.Start, line.Offset);
            var end = Math.Min(span.End, line.EndOffset);
            if (end <= start)
                continue;

            var brush = FormulaBarTheme.BrushFor(span.Kind);
            var bold = span.Kind is FormulaSpanKind.Error;
            if (brush is null && !bold)
                continue;
            ChangeLinePart(start, end, element =>
            {
                if (brush is not null)
                    element.TextRunProperties.SetForegroundBrush(brush);
                if (bold)
                {
                    var tf = element.TextRunProperties.Typeface;
                    element.TextRunProperties.SetTypeface(new Typeface(tf.FontFamily, tf.Style, FontWeights.Bold, tf.Stretch));
                }
            });
        }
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
