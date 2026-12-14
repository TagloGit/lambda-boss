using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.TextFormatting;

using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

using LambdaBoss.FormulaBar.Folds;

namespace LambdaBoss.FormulaBar.Debugger;

/// <summary>A stepper to draw: where, for which fold, its label, whether it steps, and its tooltip.</summary>
internal sealed record StepperMark(int Offset, Fold Fold, string Label, bool Enabled, string ToolTip);

/// <summary>What a click on a stepper's arrow does.</summary>
internal sealed record StepperClick(Fold Fold, StepMove Move);

/// <summary>
///     A UI element drawn between two characters of the document (a fold's <c>‹ k / n ›</c>): zero
///     document length, so it is never part of the text, and no caret stops of its own (as the
///     assist PR's ghost arguments).
/// </summary>
internal sealed class StepperElement : VisualLineElement
{
    private readonly UIElement _element;

    public StepperElement(UIElement element) : base(1, 0) => _element = element;

    public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context) =>
        new InlineObjectRun(1, TextRunProperties, _element);

    /// <summary>The document offset here is drawn before the stepper.</summary>
    public override int GetVisualColumn(int relativeTextOffset) => VisualColumn;

    public override int GetNextCaretPosition(int visualColumn, LogicalDirection direction, CaretPositioningMode mode) => -1;

    public override bool IsWhitespace(int visualColumn) => false;
}

/// <summary>Puts a <see cref="StepperElement" /> into the editor's lines at each fold's stepper offset.</summary>
internal sealed class StepperGenerator : VisualLineElementGenerator
{
    private static readonly Brush Back = Frozen(0xE8, 0xF1, 0xEC);
    private static readonly Brush Edge = Frozen(0x9C, 0xC3, 0xAD);
    private static readonly Brush Fore = Frozen(0x21, 0x73, 0x46);
    private static readonly Brush Off = Frozen(0x99, 0x99, 0x99);

    // Tags a stepper's outer border, so a click anywhere on it is told apart from a click on the text.
    private static readonly object Marker = new();

    private IReadOnlyList<StepperMark> _marks = Array.Empty<StepperMark>();

    /// <summary>Replaces the steppers (sorted by offset); true when they changed.</summary>
    public bool SetMarks(IReadOnlyList<StepperMark> marks)
    {
        if (marks.Count == _marks.Count && marks.Zip(_marks, Same).All(x => x))
            return false;
        _marks = marks;
        return true;
    }

    private static bool Same(StepperMark a, StepperMark b) =>
        a.Offset == b.Offset && a.Label == b.Label && a.Enabled == b.Enabled && a.ToolTip == b.ToolTip
        && ReferenceEquals(a.Fold, b.Fold);

    public override int GetFirstInterestedOffset(int startOffset)
    {
        var lineEnd = CurrentContext.VisualLine.LastDocumentLine.EndOffset;
        foreach (var m in _marks)
            if (m.Offset >= startOffset)
                return m.Offset <= lineEnd ? m.Offset : -1;
        return -1;
    }

    public override VisualLineElement? ConstructElement(int offset)
    {
        foreach (var m in _marks)
            if (m.Offset == offset)
                return new StepperElement(Build(m));
        return null;
    }

    /// <summary>
    ///     <c>‹ k / n ›</c>: the arrows carry a <see cref="StepperClick" /> in their <c>Tag</c>; the
    ///     controller handles the click on the overlay window, before the editor would start an edit.
    /// </summary>
    private static UIElement Build(StepperMark m)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(Arrow("‹", m.Enabled ? new StepperClick(m.Fold, StepMove.Previous) : null,
            "Previous step (Alt+Left; Alt+Home first)"));
        panel.Children.Add(new TextBlock
        {
            Text = m.Label,
            FontSize = 10,
            Foreground = m.Enabled ? Fore : Off,
            Margin = new Thickness(2, 0, 2, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        panel.Children.Add(Arrow("›", m.Enabled ? new StepperClick(m.Fold, StepMove.Next) : null,
            "Next step (Alt+Right; Alt+End last)"));

        return new Border
        {
            Child = panel,
            Background = Back,
            BorderBrush = Edge,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Margin = new Thickness(3, 0, 3, 0),
            Padding = new Thickness(1, 0, 1, 0),
            Cursor = Cursors.Arrow,
            ToolTip = m.ToolTip,
            Tag = Marker,
            VerticalAlignment = VerticalAlignment.Center
        };

        TextBlock Arrow(string glyph, StepperClick? click, string tip) => new()
        {
            Text = glyph,
            FontSize = 11,
            FontWeight = FontWeights.Bold,
            Foreground = click is null ? Off : Fore,
            Padding = new Thickness(3, 0, 3, 0),
            Cursor = click is null ? Cursors.Arrow : Cursors.Hand,
            ToolTip = tip,
            Tag = click,
            Background = Brushes.Transparent, // hit-testable across the padding
            VerticalAlignment = VerticalAlignment.Center
        };
    }

    /// <summary>The click a stepper arrow under <paramref name="source" /> stands for, or null.</summary>
    public static StepperClick? ClickAt(object? source)
    {
        for (var d = source as DependencyObject; d is not null; d = Parent(d))
            if (d is FrameworkElement { Tag: StepperClick click })
                return click;
        return null;
    }

    /// <summary>True when <paramref name="source" /> is inside a stepper (an arrow or its label).</summary>
    public static bool IsInStepper(object? source)
    {
        for (var d = source as DependencyObject; d is not null; d = Parent(d))
            if (d is FrameworkElement fe && ReferenceEquals(fe.Tag, Marker))
                return true;
        return false;
    }

    private static DependencyObject? Parent(DependencyObject d) =>
        d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
