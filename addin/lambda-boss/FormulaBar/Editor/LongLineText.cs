using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.TextFormatting;

using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace LambdaBoss.FormulaBar.Editor;

/// <summary>
///     Draws the text of long lines itself. AvalonEdit lays a line out again on every key, and each
///     coloured piece is laid out on its own: a formula of 5,000 characters on one line has thousands.
///     So the editor lays such a line out as plain, see-through text (the caret, selection and wrapping
///     come from that), and this layer draws the rows in view over it, one run of letters for each
///     colour. A line with a character the font lacks is left to the editor. Window thread.
/// </summary>
internal sealed class LongLineText : FrameworkElement
{
    /// <summary>Lines longer than this.</summary>
    internal const int LongLine = 400;

    private readonly TextEditor _editor;
    private readonly TextView _view;
    private readonly FormulaColorizer _colorizer;
    private GlyphTypeface? _glyphs;
    private FontFamily? _glyphsOf;
    private (ITextSourceVersion? Version, int Start, int End, bool Takes) _asked = (null, -1, -1, false);

    private LongLineText(TextEditor editor, FormulaColorizer colorizer)
    {
        _editor = editor;
        _view = editor.TextArea.TextView;
        _colorizer = colorizer;
        IsHitTestVisible = false;
        ClipToBounds = true;
        _view.VisualLinesChanged += (_, _) => InvalidateVisual();
        _view.ScrollOffsetChanged += (_, _) => InvalidateVisual();
    }

    public static void Attach(TextEditor editor, FormulaColorizer colorizer)
    {
        var layer = new LongLineText(editor, colorizer);
        editor.TextArea.TextView.InsertLayer(layer, KnownLayer.Text, LayerInsertionPosition.Above);
        colorizer.LongLines = layer;
    }

    /// <summary>This layer draws the line.</summary>
    public bool Takes(VisualLine line)
    {
        // As shown: a fold can join several lines of the text, or make a long one short.
        if (line.VisualLength <= LongLine || _view.Document is not { } document)
            return false;
        var (start, end) = (line.FirstDocumentLine.Offset, line.LastDocumentLine.EndOffset);
        if (_asked.Version is not null && Equals(_glyphsOf, _editor.FontFamily) && ReferenceEquals(_asked.Version, document.Version) && _asked.Start == start && _asked.End == end)
            return _asked.Takes;
        var takes = Glyphs() is { } glyphs && HasAll(glyphs.CharacterToGlyphMap, document.GetText(start, end - start));
        _asked = (document.Version, start, end, takes);
        return takes;
    }

    /// <summary>Makes the editor's own drawing of the text see-through.</summary>
    public static void Clear(IList<VisualLineElement> elements)
    {
        foreach (var element in elements)
            if (element is VisualLineText)
                element.TextRunProperties.SetForegroundBrush(Brushes.Transparent);
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (!_view.VisualLinesValid || _view.Document is not { } document || Glyphs() is not { } glyphs)
            return;
        var dpi = (float)VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (var line in _view.VisualLines)
        {
            if (!Takes(line))
                continue;
            var spans = _colorizer.SpansOf(document);
            var start = line.FirstDocumentLine.Offset;
            var text = document.GetText(start, line.LastDocumentLine.EndOffset - start);
            var y = line.VisualTop - _view.VerticalOffset;
            var column = 0;
            foreach (var row in line.TextLines)
            {
                if (y + row.Height > 0 && y < ActualHeight)
                    DrawRow(dc, line, row, column, y + row.Baseline, text, start, spans, glyphs, dpi);
                y += row.Height;
                column += row.Length;
            }
        }
    }

    private void DrawRow(DrawingContext dc, VisualLine line, TextLine row, int column, double baseline, string text, int start,
        IReadOnlyList<FormulaSpan> spans, GlyphTypeface glyphs, float dpi)
    {
        var runs = new Dictionary<Brush, RowRun>();
        var size = _editor.FontSize;
        foreach (var element in line.Elements)
        {
            if (element is not VisualLineText || element.VisualColumn + element.VisualLength <= column)
                continue;
            if (element.VisualColumn >= column + row.Length)
                break;
            var from = Math.Max(element.VisualColumn, column);
            var to = Math.Min(element.VisualColumn + element.VisualLength, column + row.Length);
            var x = row.GetDistanceFromCharacterHit(new CharacterHit(from, 0)) - _view.HorizontalOffset;
            var at = element.RelativeTextOffset + from - element.VisualColumn;
            var s = FormulaColorizer.FirstEndingAfter(spans, start + at);
            for (var end = at + to - from; at < end; at++)
            {
                while (s < spans.Count && spans[s].End <= start + at)
                    s++;
                var brush = s < spans.Count && spans[s].Start <= start + at ? FormulaBarTheme.BrushFor(spans[s]) : null;
                var glyph = glyphs.CharacterToGlyphMap[text[at]];
                var width = glyphs.AdvanceWidths[glyph] * size;
                if (x + width > 0 && x < ActualWidth && text[at] != ' ')
                {
                    brush ??= _editor.Foreground;
                    if (!runs.TryGetValue(brush, out var run))
                        runs.Add(brush, run = new RowRun());
                    run.Add(glyph, x, width);
                }

                x += width;
            }
        }

        // On a whole pixel, as the editor's own rows are: else the letters blur.
        var snap = new GuidelineSet(null, new[] { baseline });
        snap.Freeze();
        dc.PushGuidelineSet(snap);
        foreach (var run in runs)
            dc.DrawGlyphRun(run.Key, run.Value.Build(glyphs, size, dpi, baseline));
        dc.Pop();
    }

    private GlyphTypeface? Glyphs()
    {
        if (!Equals(_glyphsOf, _editor.FontFamily))
        {
            _glyphsOf = _editor.FontFamily;
            _glyphs = new Typeface(_glyphsOf, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal)
                .TryGetGlyphTypeface(out var found) ? found : null;
        }

        return _glyphs;
    }

    private static bool HasAll(IDictionary<int, ushort> map, string text)
    {
        foreach (var c in text)
            if (c is not ('\r' or '\n') && (c < ' ' || !map.ContainsKey(c))) // line ends are inside a fold
                return false;
        return true;
    }

    /// <summary>One colour's letters in a row: where each starts, turned into the step from one to the next.</summary>
    private sealed class RowRun
    {
        private readonly List<ushort> _glyphs = new();
        private readonly List<double> _steps = new();
        private double _first;
        private double _last;

        public void Add(ushort glyph, double x, double width)
        {
            if (_glyphs.Count == 0)
                _first = x;
            else
                _steps[_steps.Count - 1] = x - _last;
            _glyphs.Add(glyph);
            _steps.Add(width);
            _last = x;
        }

        public GlyphRun Build(GlyphTypeface typeface, double size, float dpi, double baseline) =>
            new(typeface, 0, false, size, dpi, _glyphs, new Point(_first, baseline), _steps, null, null, null, null, null, null);
    }
}
