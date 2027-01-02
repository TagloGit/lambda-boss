using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

using LambdaBoss.Common;

namespace LambdaBoss.UI.Theming;

/// <summary>
///     Shows a read-only formula box's text in colour, in the looks that do (#584), and marks the name
///     of the row you are on. The box stays what the dialog writes to, and is what the classic look shows.
/// </summary>
internal sealed class FormulaView
{
    private readonly TextBox _box;
    private readonly RichTextBox _view;
    private readonly string _sizeKey;
    private readonly DebouncedAction _soon;
    private readonly List<Run> _names = new();
    private Func<string?>? _current;
    private string? _marked;

    // A longer formula takes long enough to colour that it waits for a pause in the typing.
    private const int QuickToColour = 400;

    // A second formula, or a note and one, after a blank line: "Written to D5: =FARE(B5)", "STEP =\nLAMBDA(…)".
    private static readonly Regex NextFormula = new(@"\n\n(?=\S+ =\n|[^\n=""(]+: =)", RegexOptions.CultureInvariant);

    private FormulaView(TextBox box, string sizeKey)
    {
        _box = box;
        _sizeKey = sizeKey;
        _soon = new DebouncedAction(TimeSpan.FromMilliseconds(150), Write);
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
        DataObject.AddCopyingHandler(_view, OnCopying);
    }

    // As from the plain box: no colours, and no line break after the end.
    private void OnCopying(object sender, DataObjectCopyingEventArgs e)
    {
        if (e.IsDragDrop)
            return;
        e.CancelCommand();
        try
        {
            var text = _view.Selection.Text;
            Clipboard.SetText(text.EndsWith("\r\n", StringComparison.Ordinal) ? text.Substring(0, text.Length - 2) : text);
        }
        catch (Exception ex)
        {
            Logger.Info($"FormulaView: not copied ({ex.Message})");
        }
    }

    /// <summary>
    ///     Puts a coloured view over <paramref name="box" /> and returns what now stands in its place.
    ///     With look and feel off that is the box itself, untouched.
    /// </summary>
    public static (FrameworkElement Place, FormulaView? View) Over(
        TextBox box, string sizeKey = ThemeKeys.SizeNote, string? marginKey = null)
    {
        if (!Theme.Options.On || box.Parent is not Grid parent)
            return (box, null);

        var view = new FormulaView(box, sizeKey);
        var place = new Grid { Margin = box.Margin, MaxHeight = box.MaxHeight };
        if (marginKey != null)
            place.SetResourceReference(FrameworkElement.MarginProperty, marginKey);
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
        // Out of sight, where the formula itself is the form, it isn't kept up to date.
        var window = Window.GetWindow(parent);
        var missed = false;
        view._view.Loaded += (_, _) =>
        {
            if (missed)
                view.Write();
            missed = false;
        };
        box.TextChanged += (_, _) =>
        {
            if (window is { IsLoaded: true } && !view._view.IsLoaded)
            {
                missed = true;
                return;
            }

            // The first is never put off: the window takes its size from it.
            if (!view._view.IsLoaded || box.Text.Length <= QuickToColour)
                view.Write();
            else
                view._soon.Trigger();
        };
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
        _view.FontSize = Theme.Size(_sizeKey);
        _view.Padding = Theme.Space(ThemeKeys.PadField);
        Write();
    }

    private void Write()
    {
        _soon.Cancel();
        if (!Coloured)
            return;
        double down = _view.VerticalOffset, along = _view.HorizontalOffset;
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
            document.PageWidth = Math.Ceiling(WidthOf(text)) + 16;
        _view.Document = document;
        _view.ScrollToVerticalOffset(down);
        _view.ScrollToHorizontalOffset(along);
        Mark(show: false);
    }

    /// <summary>Coloured pieces of <paramref name="text" />; a note before one is quiet.</summary>
    internal static IEnumerable<Inline> Runs(string text, IEnumerable<string>? names = null)
    {
        foreach (var (words, kind) in Pieces(text, names))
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

    internal static IReadOnlyList<(string Text, InkKind Kind)> Pieces(string text, IEnumerable<string>? names = null)
    {
        var pieces = new List<(string Text, InkKind Kind)>();
        foreach (var (part, i) in NextFormula.Split(text).Select((p, i) => (p, i)))
        {
            if (i > 0)
                pieces.Add(("\n\n", InkKind.Plain));
            var note = i > 0 ? part.IndexOf(": =", StringComparison.Ordinal) + 2 : 0;
            if (i > 0 && note > 1 && part.IndexOf('\n') is var line && (line < 0 || line > note))
                pieces.Add((part.Substring(0, note), InkKind.Plain));
            else
                note = 0;
            // On its own, what doesn't start as a formula is a message.
            if (i == 0 && names == null && !part.StartsWith("=", StringComparison.Ordinal))
                pieces.Add((part, InkKind.Plain));
            else
                pieces.AddRange(FormulaInk.Split(part.Substring(note), names));
        }

        return pieces;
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
            _view.FontSize, Brushes.Black, null, TextOptions.GetTextFormattingMode(_view), 1).WidthIncludingTrailingWhitespace;
    }
}
