using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace LambdaBoss.UI.Theming;

/// <summary>
///     Shows a read-only formula box's text in colour, in the looks that do (#584), and marks the name
///     of the row you are on. The box stays what the dialog writes to, and is what the classic look shows.
/// </summary>
internal sealed class FormulaView
{
    private readonly TextBox _box;
    private readonly RichTextBox _view;
    private readonly List<Run> _names = new();
    private Func<string?>? _current;
    private string? _marked;

    private FormulaView(TextBox box)
    {
        _box = box;
        _view = new RichTextBox
        {
            IsReadOnly = true,
            IsTabStop = box.IsTabStop,
            IsUndoEnabled = false,
            Padding = box.Padding,
            VerticalScrollBarVisibility = box.VerticalScrollBarVisibility,
            HorizontalScrollBarVisibility = box.HorizontalScrollBarVisibility
        };
        AutomationProperties.SetAutomationId(_view, box.Name);
        _view.SetResourceReference(Control.FontFamilyProperty, ThemeKeys.CodeFont);
        _view.SetResourceReference(Control.BackgroundProperty, ThemeKeys.Surface);
    }

    /// <summary>
    ///     Puts a coloured view over <paramref name="box" /> and returns what now stands in its place.
    ///     With look and feel off that is the box itself, untouched.
    /// </summary>
    public static (FrameworkElement Place, FormulaView? View) Over(TextBox box)
    {
        if (!Theme.Options.On || box.Parent is not Grid parent)
            return (box, null);

        var view = new FormulaView(box);
        var place = new Grid { Margin = box.Margin, MaxHeight = box.MaxHeight };
        Grid.SetRow(place, Grid.GetRow(box));
        var at = parent.Children.IndexOf(box);
        parent.Children.RemoveAt(at);
        box.Margin = default;
        box.MaxHeight = double.PositiveInfinity;
        Grid.SetRow(box, 0);
        place.Children.Add(box);
        place.Children.Add(view._view);
        parent.Children.Insert(at, place);

        Theme.Attach(view._view, onChanged: view.Restyle);
        box.TextChanged += (_, _) => view.Write();
        view.Restyle();
        return (place, view);
    }

    /// <summary>Marks, wherever it appears, the name of the row in <paramref name="list" /> that has the keyboard.</summary>
    public void Follow(ItemsControl list, Func<object, string?> nameOf)
    {
        object? row = null;
        var before = _current;
        _current = () => row == null ? before?.Invoke() : nameOf(row);
        list.AddHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, e) =>
        {
            row = (e.NewFocus as FrameworkElement)?.DataContext;
            Mark(show: true);
        }));
    }

    private static bool Coloured => Theme.Options.On && !Theme.Options.Look.IsClassic;

    private void Restyle()
    {
        _box.Visibility = Coloured ? Visibility.Collapsed : Visibility.Visible;
        _view.Visibility = Coloured ? Visibility.Visible : Visibility.Collapsed;
        _view.FontSize = Theme.Size(ThemeKeys.SizeNote);
        _view.Padding = Theme.Space(ThemeKeys.PadField);
        Write();
    }

    private void Write()
    {
        if (!Coloured)
            return;
        _names.Clear();
        _marked = null;
        var text = _box.Text.Replace("\r\n", "\n");
        var lines = new Paragraph { Margin = default };
        foreach (var run in Runs(text))
        {
            lines.Inlines.Add(run);
            if (run is Run { Tag: InkKind.LetName } name)
                _names.Add(name);
        }

        var document = new FlowDocument(lines) { PagePadding = default, TextAlignment = TextAlignment.Left };
        document.SetResourceReference(FlowDocument.FontFamilyProperty, ThemeKeys.CodeFont);
        document.FontSize = _view.FontSize;
        // A rich text box always wraps at its page, so text that shouldn't gets a page as wide as it is.
        if (_box.TextWrapping == TextWrapping.NoWrap)
            document.PageWidth = Math.Ceiling(WidthOf(text)) + 8;
        _view.Document = document;
        Mark(show: false);
    }

    /// <summary>Coloured pieces of <paramref name="text" />; a line that isn't a formula is a quiet note.</summary>
    internal static IEnumerable<Inline> Runs(string text, IEnumerable<string>? names = null)
    {
        var pieces = new List<(string Text, InkKind Kind)>();
        // A note and a second formula can follow the first after a blank line: "Writes to D5: =FARE(B5)".
        foreach (var (part, i) in text.Split(new[] { "\n\n" }, StringSplitOptions.None).Select((p, i) => (p, i)))
        {
            if (i > 0)
                pieces.Add(("\n\n", InkKind.Plain));
            var formula = i == 0 || part.StartsWith("=", StringComparison.Ordinal) ? 0 : part.IndexOf(": =", StringComparison.Ordinal) + 2;
            if (i > 0 && formula == 1)
            {
                pieces.Add((part, InkKind.Plain));
                continue;
            }

            if (formula > 0)
                pieces.Add((part.Substring(0, formula), InkKind.Plain));
            pieces.AddRange(FormulaInk.Split(part.Substring(formula), names));
        }

        foreach (var (words, kind) in pieces)
        {
            var first = true;
            foreach (var line in words.Split('\n'))
            {
                if (!first)
                    yield return new LineBreak();
                first = false;
                if (line.Length == 0)
                    continue;
                var run = new Run(line) { Tag = kind };
                run.SetResourceReference(TextElement.ForegroundProperty, ColourOf(kind));
                yield return run;
            }
        }
    }

    private static string ColourOf(InkKind kind) => kind switch
    {
        InkKind.Function => ThemeKeys.SyntaxFunction,
        InkKind.Reference => ThemeKeys.SyntaxReference,
        InkKind.DefinedName => ThemeKeys.SyntaxDefinedName,
        InkKind.LetName => ThemeKeys.SyntaxLetName,
        InkKind.Text => ThemeKeys.SyntaxString,
        InkKind.Number => ThemeKeys.SyntaxNumber,
        InkKind.Error => ThemeKeys.SyntaxError,
        InkKind.Punctuation => ThemeKeys.SyntaxPunctuation,
        _ => ThemeKeys.Muted
    };

    private void Mark(bool show)
    {
        var name = _current?.Invoke();
        if (!Coloured || (name == _marked && !show))
            return;
        _marked = name;
        Run? first = null;
        foreach (var run in _names)
        {
            if (name != null && string.Equals(run.Text.Trim('[', ']'), name, StringComparison.OrdinalIgnoreCase))
            {
                run.SetResourceReference(TextElement.BackgroundProperty, ThemeKeys.MarkRelated);
                first ??= run;
            }
            else
                run.ClearValue(TextElement.BackgroundProperty);
        }

        // Its line comes into view as you go down the rows, without moving sideways.
        if (show && first != null && _view.IsLoaded)
        {
            var at = first.ContentStart.GetCharacterRect(LogicalDirection.Forward);
            if (!at.IsEmpty && (at.Top < 0 || at.Bottom > _view.ViewportHeight))
                _view.ScrollToVerticalOffset(_view.VerticalOffset + at.Top - _view.ViewportHeight / 2);
        }
    }

    private double WidthOf(string text)
    {
        var longest = text.Split('\n').OrderByDescending(l => l.Length).First();
        return new FormattedText(longest, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(Theme.CodeFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            _view.FontSize, Brushes.Black, 1).WidthIncludingTrailingWhitespace;
    }
}
