using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;

namespace LambdaBoss.FormulaBar.Assist;

/// <summary>A <see cref="CompletionItem"/> in AvalonEdit's completion list: the name, its arguments right-aligned.</summary>
internal sealed class AssistCompletionData : ICompletionData
{
    internal const double RowWidth = 400;

    private static readonly Brush ArgumentBrush = Frozen(0x80, 0x80, 0x80);
    private static readonly Brush ScopeBrush = Frozen(0x7A, 0x3E, 0x9D);

    private readonly CompletionItem _item;
    private object? _content;

    public AssistCompletionData(CompletionItem item, double priority)
    {
        _item = item;
        Priority = priority;
    }

    public ImageSource? Image => null;

    public string Text => _item.Text;

    public object Content => _content ??= BuildContent();

    public object Description => _item.Description;

    public double Priority { get; }

    public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs)
    {
        var document = textArea.Document;
        var end = completionSegment.EndOffset;
        var parenFollows = end < document.TextLength && document.GetCharAt(end) == '(';
        var (insert, caretAfter) = CompletionSource.Insertion(_item, parenFollows);
        var start = completionSegment.Offset;
        document.Replace(completionSegment, insert);
        textArea.Caret.Offset = Math.Min(document.TextLength, start + caretAfter);
    }

    private DockPanel BuildContent()
    {
        var name = new TextBlock { Text = _item.Text, FontWeight = FontWeights.SemiBold };
        if (_item.Kind is CompletionKind.LetName or CompletionKind.LambdaParameter)
            name.Foreground = ScopeBrush;
        var args = new TextBlock
        {
            Text = _item.Arguments,
            Foreground = ArgumentBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextAlignment = TextAlignment.Right,
            Margin = new Thickness(12, 0, 0, 0)
        };
        var dock = new DockPanel { Width = RowWidth, LastChildFill = true };
        DockPanel.SetDock(name, Dock.Left);
        dock.Children.Add(name);
        dock.Children.Add(args);
        return dock;
    }

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
