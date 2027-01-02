using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.TextFormatting;

using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

using LambdaBoss.FormulaBar.Editor;

namespace LambdaBoss.FormulaBar.Assist;

/// <summary>How a hint is drawn.</summary>
internal sealed class HintStyle
{
    public static readonly HintStyle Ghost = new(() => FormulaBarTheme.Ghost, null, italic: true);
    public static readonly HintStyle Problem = new(() => FormulaBarTheme.Problem, () => FormulaBarTheme.ProblemBackground, italic: false);

    private readonly Func<Brush> _foreground;
    private readonly Func<Brush>? _background;

    private HintStyle(Func<Brush> foreground, Func<Brush>? background, bool italic)
    {
        _foreground = foreground;
        _background = background;
        Italic = italic;
    }

    public Brush Foreground => _foreground();
    public Brush? Background => _background?.Invoke();
    public bool Italic { get; }
}

/// <summary>
///     Text drawn between two characters of the document that is not in it (ghost arguments,
///     argument markers): zero document length, so it never becomes part of the text, and no caret
///     stops of its own, so the caret sits before it.
/// </summary>
internal sealed class HintElement : VisualLineElement
{
    private readonly string _text;
    private readonly HintStyle _style;

    public HintElement(string text, HintStyle style) : base(text.Length, 0)
    {
        _text = text;
        _style = style;
    }

    public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context)
    {
        // Set here, not at construction: the syntax colouring may have changed the properties since.
        TextRunProperties.SetForegroundBrush(_style.Foreground);
        TextRunProperties.SetBackgroundBrush(_style.Background);
        var tf = TextRunProperties.Typeface;
        TextRunProperties.SetTypeface(new Typeface(tf.FontFamily, _style.Italic ? FontStyles.Italic : FontStyles.Normal,
            FontWeights.Normal, tf.Stretch));
        var relative = Math.Max(0, startVisualColumn - VisualColumn);
        return new TextCharacters(_text, relative, _text.Length - relative, TextRunProperties);
    }

    /// <summary>The document offset here is drawn before the hint.</summary>
    public override int GetVisualColumn(int relativeTextOffset) => VisualColumn;

    public override int GetNextCaretPosition(int visualColumn, LogicalDirection direction, CaretPositioningMode mode) => -1;

    public override bool IsWhitespace(int visualColumn) => false;
}

/// <summary>Puts <see cref="HintElement"/>s into the editor's lines at the hints' offsets.</summary>
internal sealed class HintGenerator : VisualLineElementGenerator
{
    private readonly HintStyle _style;
    private IReadOnlyList<InlineHint> _hints = Array.Empty<InlineHint>();

    public HintGenerator(HintStyle style) => _style = style;

    /// <summary>Replaces the hints (sorted by offset, one per offset); true when they changed.</summary>
    public bool SetHints(IReadOnlyList<InlineHint> hints)
    {
        if (hints.Count == _hints.Count && hints.Zip(_hints, (a, b) => a == b).All(x => x))
            return false;
        _hints = hints;
        return true;
    }

    public IEnumerable<int> Offsets => _hints.Select(h => h.Offset);

    public bool HasHintAt(int offset) => _hints.Any(h => h.Offset == offset);

    /// <summary>
    ///     Moves the hints with a document change (text typed at a hint's offset goes before it), so
    ///     until the next refresh they stay beside the text they were worked out for. True when any moved.
    /// </summary>
    public bool Shift(Func<int, int> newOffset)
    {
        var moved = Shifted(_hints, newOffset);
        if (ReferenceEquals(moved, _hints))
            return false;
        _hints = moved;
        return true;
    }

    /// <summary>The hints at their new offsets (one per offset, the first kept); the same list when none moved. Pure.</summary>
    internal static IReadOnlyList<InlineHint> Shifted(IReadOnlyList<InlineHint> hints, Func<int, int> newOffset)
    {
        if (hints.Count == 0 || hints.All(h => newOffset(h.Offset) == h.Offset))
            return hints;
        var seen = new HashSet<int>();
        var result = new List<InlineHint>(hints.Count);
        foreach (var h in hints)
        {
            var offset = newOffset(h.Offset);
            if (seen.Add(offset))
                result.Add(h with { Offset = offset });
        }

        return result.OrderBy(h => h.Offset).ToList();
    }

    public override int GetFirstInterestedOffset(int startOffset)
    {
        var lineEnd = CurrentContext.VisualLine.LastDocumentLine.EndOffset;
        foreach (var h in _hints)
            if (h.Offset >= startOffset)
                return h.Offset <= lineEnd ? h.Offset : -1;
        return -1;
    }

    public override VisualLineElement? ConstructElement(int offset)
    {
        foreach (var h in _hints)
            if (h.Offset == offset)
                return new HintElement(_style.Background is null ? h.Text : $" {h.Text} ", _style);
        return null;
    }
}
