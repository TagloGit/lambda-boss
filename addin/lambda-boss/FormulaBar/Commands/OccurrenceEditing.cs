using System.Windows.Input;
using System.Windows.Media;

using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace LambdaBoss.FormulaBar.Commands;

/// <summary>
///     Ctrl+D (#14), in place of multi-cursor (AvalonEdit has one caret): the first press selects
///     the token at the caret, each further press adds the token's next whole-token occurrence
///     (highlighted; the selection moves to it). Then typing, Backspace and Delete act on every
///     occurrence at once, at the same place in each, as one undo step, until the caret leaves the
///     occurrences or Esc. Pointing at a cell meanwhile replaces every occurrence with the reference
///     (the competitor's demo: <c>B3</c> ×3 → <c>B7</c>). Window thread.
/// </summary>
internal sealed class OccurrenceEditing : IBackgroundRenderer
{
    private static readonly Brush Fill = Frozen(Color.FromArgb(0x40, 0xF0, 0xB0, 0x20));
    private static readonly Pen Edge = FrozenPen(Color.FromArgb(0xC0, 0xD0, 0x90, 0x10));

    private readonly TextEditor _editor;
    private readonly Action<string?> _status;
    private List<TextSpan> _spans = new();
    private bool _applying;

    public OccurrenceEditing(TextEditor editor, Action<string?> status)
    {
        _editor = editor;
        _status = status;
        editor.TextArea.TextView.BackgroundRenderers.Add(this);
        editor.TextArea.TextEntering += OnTextEntering;
        editor.Document.Changed += (_, _) =>
        {
            if (!_applying && IsActive)
                End(); // undo, paste, a replace from elsewhere: the occurrences are no longer known
        };
        editor.TextArea.Caret.PositionChanged += (_, _) => OnCaretMoved();
        editor.DocumentChanged += (_, _) => End();
    }

    public bool IsActive => _spans.Count > 0;

    public KnownLayer Layer => KnownLayer.Selection;

    /// <summary>Ctrl+D: start with the token at the caret, or add the next occurrence.</summary>
    public void SelectNext()
    {
        var text = _editor.Text;
        if (!IsActive)
        {
            var at = _editor.SelectionLength > 0 ? _editor.SelectionStart : _editor.CaretOffset;
            if (TokenOccurrences.TokenAt(text, at) is not { } first)
            {
                _status("Ctrl+D: put the caret on a name, reference or number.");
                return;
            }

            _spans = new List<TextSpan> { first };
            SelectSpan(first);
            Redraw();
            return;
        }

        var primary = Primary() ?? _spans[_spans.Count - 1];
        var word = text.Substring(primary.Start, primary.Length);
        var last = _spans[_spans.Count - 1];
        if (TokenOccurrences.Next(text, word, last.End, _spans) is not { } next)
        {
            _status($"Ctrl+D: no more occurrences of {word} ({_spans.Count} selected).");
            return;
        }

        _spans.Add(next);
        SelectSpan(next);
        _status($"{_spans.Count} occurrences of {word}: type to change them all, or point at a cell. Esc to stop.");
        Redraw();
    }

    /// <summary>Esc while active: stop editing the occurrences together (the edit goes on).</summary>
    public void End()
    {
        if (!IsActive)
            return;
        _spans = new List<TextSpan>();
        _status(null);
        Redraw();
    }

    /// <summary>Backspace or Delete while active: true when handled for every occurrence.</summary>
    public bool OnDeleteKey(bool backspace)
    {
        if (Primary() is not { } p)
        {
            End();
            return false;
        }

        int offset, remove;
        if (_editor.SelectionLength > 0)
        {
            offset = _editor.SelectionStart - p.Start;
            remove = _editor.SelectionLength;
        }
        else if (backspace)
        {
            offset = _editor.CaretOffset - p.Start - 1;
            remove = 1;
        }
        else
        {
            offset = _editor.CaretOffset - p.Start;
            remove = 1;
        }

        if (offset < 0 || offset + remove > p.Length)
        {
            End();
            return false;
        }

        return ApplyAll(offset, remove, "");
    }

    /// <summary>Pointing while active: every occurrence becomes <paramref name="reference" />. False when not active.</summary>
    public bool ReplaceAll(string reference)
    {
        if (!IsActive)
            return false;
        var length = _spans[0].Length;
        if (_spans.Any(s => s.Length != length))
            return false;
        var primaryIndex = PrimaryIndex() ?? 0;
        var ok = ApplyAll(0, length, reference, primaryIndex);
        if (ok)
            _status($"{_spans.Count} occurrences → {reference}");
        return ok;
    }

    /// <summary>
    ///     An item accepted from the list while active: in every occurrence, as one undo step.
    ///     <paramref name="at" /> gives the edit for the word so many characters after the caret's. False
    ///     when not active.
    /// </summary>
    public bool Accept(Func<int, Assist.CompletionEdit> at)
    {
        if (!IsActive || PrimaryIndex() is not { } primary)
            return false;
        var edits = _spans.Select(s => at(s.Start - _spans[primary].Start)).ToList();
        if (LinkedEdit.Each(_spans, edits, primary) is not { } result)
            return false;
        var doc = _editor.Document;
        _applying = true;
        try
        {
            using (doc.RunUpdate())
                foreach (var e in edits.OrderByDescending(e => e.Start))
                    doc.Replace(e.Start, e.Length, e.Insert);
            _spans = result.Spans.ToList();
            _editor.Select(result.Caret, 0);
            _editor.CaretOffset = result.Caret;
        }
        finally
        {
            _applying = false;
        }

        if (PrimaryIndex() is null)
            End(); // past a bracket that was there already: typing goes on in one place
        else
            Redraw();
        return true;
    }

    private void OnTextEntering(object sender, TextCompositionEventArgs e)
    {
        if (e.Handled || !IsActive || string.IsNullOrEmpty(e.Text))
            return;
        if (Primary() is not { } p)
        {
            End();
            return;
        }

        int offset = _editor.SelectionLength > 0 ? _editor.SelectionStart - p.Start : _editor.CaretOffset - p.Start;
        var remove = _editor.SelectionLength;
        if (offset < 0 || offset + remove > p.Length)
        {
            End();
            return;
        }

        if (ApplyAll(offset, remove, e.Text))
            e.Handled = true;
    }

    private bool ApplyAll(int offset, int remove, string insert, int? primaryIndex = null)
    {
        var index = primaryIndex ?? PrimaryIndex();
        if (index is null)
            return false;
        var result = LinkedEdit.Apply(_editor.Text, _spans, offset, remove, insert);
        if (result is not { } r)
        {
            End();
            return false;
        }

        _applying = true;
        var doc = _editor.Document;
        try
        {
            doc.BeginUpdate();
            foreach (var s in _spans.OrderByDescending(s => s.Start))
                doc.Replace(s.Start + offset, remove, insert);
        }
        finally
        {
            doc.EndUpdate();
            _spans = r.Spans.ToList();
            var caret = _spans[index.Value].Start + offset + insert.Length;
            _editor.Select(caret, 0);
            _editor.CaretOffset = caret;
            _applying = false;
        }

        Redraw();
        return true;
    }

    private void OnCaretMoved()
    {
        if (_applying || !IsActive)
            return;
        if (PrimaryIndex() is null)
            End();
        else
            Redraw();
    }

    /// <summary>The occurrence holding the selection, or the caret.</summary>
    private int? PrimaryIndex()
    {
        var start = _editor.SelectionLength > 0 ? _editor.SelectionStart : _editor.CaretOffset;
        var end = _editor.SelectionLength > 0 ? _editor.SelectionStart + _editor.SelectionLength : start;
        for (var i = 0; i < _spans.Count; i++)
            if (_spans[i].Start <= start && end <= _spans[i].End)
                return i;
        return null;
    }

    private TextSpan? Primary() => PrimaryIndex() is { } i ? _spans[i] : null;

    private void SelectSpan(TextSpan span)
    {
        _applying = true;
        try
        {
            _editor.Select(span.Start, span.Length);
            _editor.TextArea.Caret.BringCaretToView();
        }
        finally
        {
            _applying = false;
        }
    }

    private void Redraw() => _editor.TextArea.TextView.InvalidateLayer(Layer);

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (!IsActive || !textView.VisualLinesValid)
            return;
        var length = _editor.Document.TextLength;
        foreach (var s in _spans)
        {
            if (s.End > length)
                continue;
            var builder = new BackgroundGeometryBuilder { CornerRadius = 2, AlignToWholePixels = true };
            builder.AddSegment(textView, new TextSegment { StartOffset = s.Start, Length = Math.Max(1, s.Length) });
            if (builder.CreateGeometry() is { } g)
                drawingContext.DrawGeometry(Fill, Edge, g);
        }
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
