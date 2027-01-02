using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace LambdaBoss.UI.Theming;

/// <summary>A piece of a formula to show in colour in a text block.</summary>
/// <param name="Names">Names given elsewhere in the same formula.</param>
/// <param name="Marked">The one to mark, or null.</param>
public sealed record CodeLine(string Text, IReadOnlyCollection<string> Names, string? Marked = null)
{
    /// <summary>Set on a text block, it fills it.</summary>
    public static readonly DependencyProperty OfProperty = DependencyProperty.RegisterAttached(
        "Of", typeof(CodeLine), typeof(CodeLine), new PropertyMetadata(null, OnChanged));

    public static CodeLine? GetOf(DependencyObject o) => (CodeLine?)o.GetValue(OfProperty);
    public static void SetOf(DependencyObject o, CodeLine? value) => o.SetValue(OfProperty, value);

    private static void OnChanged(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        if (o is not TextBlock block)
            return;
        block.Inlines.Clear();
        if (e.NewValue is not CodeLine line)
            return;
        foreach (var run in FormulaView.Runs(line.Text, line.Names))
        {
            if (line.Marked != null && run is Run { Tag: InkKind.LetName } name
                && string.Equals(name.Text, line.Marked, StringComparison.OrdinalIgnoreCase))
                name.SetResourceReference(TextElement.BackgroundProperty, ThemeKeys.MarkRelated);
            block.Inlines.Add(run);
        }
    }
}
