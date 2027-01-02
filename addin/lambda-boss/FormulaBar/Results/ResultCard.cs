using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

using LambdaBoss.FormulaBar.Editor;
using LambdaBoss.FormulaBar.Evaluation;

namespace LambdaBoss.FormulaBar.Results;

/// <summary>
///     A result card under the overlay's text (spec 0023, #4–#6): a header with the expression, its
///     size and the time it took, a pin and a close button, and the value as a grid (12 × 8 visible,
///     scrollable), "function" for a LAMBDA, or a refusal in grey italics. Window thread.
/// </summary>
internal sealed class ResultCard : Border
{
    /// <summary>Rows and columns built into the grid; the header still gives the true size.</summary>
    private const int BuildRows = 60;

    private const int BuildCols = 15;
    private const int VisibleRows = 12;
    private const int VisibleCols = 8;
    private readonly TextBlock _title;
    private readonly TextBlock _meta;
    private readonly Button _pin;
    private readonly ContentControl _body;

    /// <summary>Draws the value again, in another look: a grid of cells has its colours from the start.</summary>
    private Action? _draw;

    private bool _old;

    public ResultCard()
    {
        this.Paint(BackgroundProperty, nameof(FormulaBarTheme.CardBackground)).Paint(BorderBrushProperty, nameof(FormulaBarTheme.CardBorder));
        FormulaBarTheme.Attach(this, changed: () =>
        {
            Grey(_old);
            _draw?.Invoke();
        });
        BorderThickness = new Thickness(1);
        Margin = new Thickness(2, 1, 2, 1);
        Padding = new Thickness(4, 1, 4, 2);

        _title = new TextBlock
        {
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        _title.Paint(TextBlock.FontFamilyProperty, nameof(FormulaBarTheme.Font))
            .Paint(TextBlock.FontSizeProperty, nameof(FormulaBarTheme.SmallFontSize))
            .Paint(TextBlock.ForegroundProperty, nameof(FormulaBarTheme.CardHeader));
        _meta = new TextBlock
        {
            Margin = new Thickness(8, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        _meta.Paint(TextBlock.FontSizeProperty, nameof(FormulaBarTheme.MetaFontSize)).Paint(TextBlock.ForegroundProperty, nameof(FormulaBarTheme.CardMuted));
        _pin = HeaderButton("📌", "Pin: keep this result and re-evaluate it as you edit", "Pin");
        _pin.Visibility = Visibility.Collapsed;
        _pin.Click += (_, _) => (IsPinned ? UnpinClicked : PinClicked)?.Invoke(this, EventArgs.Empty);
        var close = HeaderButton("✕", "Close", "Close");
        close.Click += (_, _) => CloseClicked?.Invoke(this, EventArgs.Empty);

        var header = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(close, Dock.Right);
        DockPanel.SetDock(_pin, Dock.Right);
        DockPanel.SetDock(_meta, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(_pin);
        header.Children.Add(_meta);
        header.Children.Add(_title);

        _body = new ContentControl { Focusable = false, Margin = new Thickness(0, 1, 0, 0) };
        _body.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && IsScrollBar(d))
                return;
            Copy();
        };
        var panel = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);
        panel.Children.Add(_body);
        Child = panel;
    }

    public event EventHandler? PinClicked;
    public event EventHandler? UnpinClicked;
    public event EventHandler? CloseClicked;

    /// <summary>The value was clicked: it was copied.</summary>
    public event EventHandler? Copied;

    /// <summary>The result shown, or null (lines, or nothing yet).</summary>
    public EvalResult? Shown { get; private set; }

    public bool IsPinned { get; private set; }

    /// <summary>The pin button shows.</summary>
    public bool CanPin
    {
        set => _pin.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>More muted words after the size.</summary>
    public void AddMeta(string text) => _meta.Text = _meta.Text.Length > 0 ? _meta.Text + " · " + text : text;

    /// <summary>Shows the card as pinned (green edge; the pin button unpins).</summary>
    public void MarkPinned()
    {
        IsPinned = true;
        this.Paint(BorderBrushProperty, nameof(FormulaBarTheme.CardPinned));
        _pin.Paint(Control.ForegroundProperty, nameof(FormulaBarTheme.CardPinned));
        _pin.ToolTip = "Unpin";
        AutomationProperties.SetName(_pin, "Unpin");
    }

    /// <summary>Back to an unpinned card.</summary>
    public void MarkUnpinned()
    {
        IsPinned = false;
        this.Paint(BorderBrushProperty, nameof(FormulaBarTheme.CardBorder));
        _pin.Paint(Control.ForegroundProperty, nameof(FormulaBarTheme.CardMuted));
        _pin.ToolTip = "Pin: keep this result and re-evaluate it as you edit";
        AutomationProperties.SetName(_pin, "Pin");
    }

    /// <summary>
    ///     Shows an evaluation: the grid, "function", or the refusal. <paramref name="dates" /> says
    ///     which columns are dates; <paramref name="step" /> where a fold was ("step 2 / 5 of SCAN");
    ///     <paramref name="brief" />: nobody asked for it just now, so a hint is short.
    /// </summary>
    public void ShowResult(string expression, EvalResult result, IReadOnlyList<DateKind>? dates = null, string? step = null,
        bool brief = false)
    {
        Grey(false);
        Shown = result;
        _title.Text = ResultTargets.Shorten(expression);
        _title.ToolTip = expression;
        _meta.Text = Meta(expression, result, step);
        _body.ToolTip = null;
        _draw = null;
        if (result.IsRefused)
            _body.Content = Note(result.Refusal!);
        else if (result.IsFunction)
            _body.Content = new TextBlock { Text = "function", FontStyle = FontStyles.Italic }
                .Paint(TextBlock.ForegroundProperty, nameof(FormulaBarTheme.CardBoolean));
        else
        {
            _draw = () => _body.Content = result.FromAddIn is null
                ? BuildGrid(result, dates)
                : WithHint(BuildGrid(result, dates), AddInHint(result.FromAddIn, brief));
            _draw();
            _body.ToolTip = "Click to copy";
        }
    }

    /// <summary>What to know about a value that another add-in's function gave.</summary>
    /// <param name="functions">Their names.</param>
    /// <param name="brief">For a value nobody asked for: shorter.</param>
    internal static string AddInHint(string functions, bool brief = false) => brief
        ? "from another add-in: " + functions
        : functions + (functions.Contains(", ") ? " come from another add-in; if they look" : " comes from another add-in; if it looks")
                    + " at where the formula is, this value can be wrong.";

    private static UIElement WithHint(UIElement grid, string hint)
    {
        var stack = new StackPanel();
        stack.Children.Add(grid);
        stack.Children.Add(Note(hint));
        return stack;
    }

    /// <summary>The muted words after the expression: step, size, time when slow, and what to watch for.</summary>
    internal static string Meta(string expression, EvalResult result, string? step)
    {
        var parts = new List<string>();
        if (step is not null)
            parts.Add(step);
        if (!result.IsRefused && !result.IsFunction)
        {
            if (result.Rows != 1 || result.Cols != 1)
                parts.Add($"{result.Rows.ToString(CultureInfo.InvariantCulture)} × {result.Cols.ToString(CultureInfo.InvariantCulture)}");
            if (ValueText.HoldsNumberText(result))
                parts.Add(result.Rows == 1 && result.Cols == 1 ? "text" : "some numbers are text");
            if (result.ElapsedMs > SlowToShowMs)
                parts.Add((result.ElapsedMs / 1000).ToString("0.0#", CultureInfo.InvariantCulture) + " s");
            if (DrawsAgain.IsMatch(expression))
                parts.Add("a new random draw");
        }

        return string.Join(" · ", parts);
    }

    private const double SlowToShowMs = 200;

    private static readonly System.Text.RegularExpressions.Regex DrawsAgain =
        new(@"\b(RAND|RANDBETWEEN|RANDARRAY)\s*\(", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>Copies the value (tab-separated) and says so.</summary>
    public void Copy()
    {
        if (Shown is not { IsRefused: false, IsFunction: false } result || !CopyText(ValueText.Tabbed(result)))
            return;
        _meta.Text = result.IsTruncated
            ? $"copied the first {ValueText.Size(result with { Rows = result.Values.GetLength(0), Cols = result.Values.GetLength(1) })}"
            : "copied";
        Copied?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Puts text on the clipboard; false when another program holds it.</summary>
    internal static bool CopyText(string text)
    {
        try
        {
            Clipboard.SetDataObject(text, true);
            return true;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return false;
        }
    }

    private static bool IsScrollBar(DependencyObject d)
    {
        for (DependencyObject? p = d; p is not null; p = p is Visual ? VisualTreeHelper.GetParent(p) : null)
            if (p is System.Windows.Controls.Primitives.ScrollBar)
                return true;
        return false;
    }

    /// <summary>
    ///     The value is from before the last change and wasn't read again: greyed, with
    ///     <paramref name="why" /> in place of the size.
    /// </summary>
    public void MarkOld(string why)
    {
        Grey(true);
        _meta.Text = why;
    }

    private void Grey(bool old)
    {
        _old = old;
        var opacity = FormulaBarTheme.Look.OldCardOpacity;
        Opacity = old ? opacity : 1;
        TextElement.SetFontStyle(this, old && opacity == 1 ? FontStyles.Italic : FontStyles.Normal);
    }

    /// <summary>Greys the card with a message (a pinned expression that's gone from the formula).</summary>
    public void ShowStale(string message)
    {
        Grey(true);
        Shown = null;
        _meta.Text = "";
        _draw = null;
        _body.Content = Note(message);
    }

    /// <summary>A card of lines (error origins): a title and the lines under it.</summary>
    public void ShowLines(string title, string meta, IEnumerable<(string Text, bool Muted)> lines)
    {
        Grey(false);
        Shown = null;
        _title.Text = title;
        _title.ToolTip = null;
        _meta.Text = meta;
        _draw = null;
        var stack = new StackPanel();
        foreach (var (text, muted) in lines)
            stack.Children.Add(muted
                ? Note(text)
                : new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }
                    .Paint(TextBlock.FontFamilyProperty, nameof(FormulaBarTheme.Font))
                    .Paint(TextBlock.FontSizeProperty, nameof(FormulaBarTheme.SmallFontSize)));
        _body.Content = stack;
    }

    /// <summary>A clickable "⚠ find error" style link.</summary>
    public static TextBlock Link(string text, string tip, string automationName, Action onClick)
    {
        var block = new TextBlock(LinkText(text, tip, automationName, onClick)) { Margin = new Thickness(6, 1, 6, 1) }
            .Paint(TextBlock.FontSizeProperty, nameof(FormulaBarTheme.SmallFontSize));
        AutomationProperties.SetName(block, automationName);
        return block;
    }

    /// <summary>The link alone, to go in a line of text. It never takes the keyboard.</summary>
    public static Hyperlink LinkText(string text, string? tip, string automationName, Action onClick)
    {
        var link = new Hyperlink(new Run(text)) { ToolTip = tip, Focusable = false }
            .Paint(TextElement.ForegroundProperty, nameof(FormulaBarTheme.CardLink));
        AutomationProperties.SetName(link, automationName);
        link.Click += (_, _) => onClick();
        return link;
    }

    /// <summary>The link that says yes to the undo question outside an edit, where F9 is Excel's.</summary>
    public static Hyperlink GoAheadLink(Action goAhead) => LinkText("Click to go ahead.", null, "Go ahead", goAhead);

    /// <summary>Shows the undo question with that link, in place of the value.</summary>
    public void ShowQuestion(Action goAhead)
    {
        var note = Note(FormulaEvaluator.AskQuestion);
        note.Inlines.Add(GoAheadLink(goAhead));
        _draw = null;
        _body.Content = note;
    }

    private static TextBlock Note(string text) => new TextBlock
        {
            Text = text,
            FontStyle = FontStyles.Italic,
            TextWrapping = TextWrapping.Wrap
        }.Paint(TextBlock.ForegroundProperty, nameof(FormulaBarTheme.CardMuted))
        .Paint(TextBlock.FontSizeProperty, nameof(FormulaBarTheme.SmallFontSize));

    private static FrameworkElement BuildGrid(EvalResult result, IReadOnlyList<DateKind>? dates)
    {
        var rows = Math.Min(result.Values.GetLength(0), BuildRows);
        var cols = Math.Min(result.Values.GetLength(1), BuildCols);
        var grid = new Grid { SnapsToDevicePixels = true };
        for (var c = 0; c < cols; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (var r = 0; r < rows; r++)
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(FormulaBarTheme.CardRowHeight) });

        for (var r = 0; r < rows; r++)
            for (var c = 0; c < cols; c++)
            {
                var cell = Cell(result.Values[r, c], ValueText.KindAt(dates, c));
                Grid.SetRow(cell, r);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }

        var scroll = new ScrollViewer
        {
            Content = grid,
            Focusable = false,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = VisibleRows * FormulaBarTheme.CardRowHeight + 18,
            MaxWidth = VisibleCols * FormulaBarTheme.CardCellMaxWidth + 18,
            HorizontalAlignment = HorizontalAlignment.Left
        };

        if (rows >= result.Rows && cols >= result.Cols)
            return scroll;

        var panel = new StackPanel();
        panel.Children.Add(scroll);
        panel.Children.Add(Note(
            "The first " + string.Join(" and ", new[]
            {
                rows < result.Rows ? $"{rows:N0} of {result.Rows:N0} rows" : null,
                cols < result.Cols ? $"{cols:N0} of {result.Cols:N0} columns" : null
            }.Where(p => p is not null)) + "."));
        return panel;
    }

    private static FrameworkElement Cell(object? value, DateKind kind)
    {
        var text = new TextBlock
        {
            Text = value is "" ? "\"\"" : OneLine(ValueText.Show(value, kind)),
            FontFamily = FormulaBarTheme.Font,
            FontSize = FormulaBarTheme.SmallFontSize,
            MaxWidth = FormulaBarTheme.CardCellMaxWidth,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = value is double or null ? HorizontalAlignment.Right : HorizontalAlignment.Left
        };
        switch (value)
        {
            case EvalError:
                text.Foreground = FormulaBarTheme.CardError;
                break;
            case bool:
                text.Foreground = FormulaBarTheme.CardBoolean;
                text.HorizontalAlignment = HorizontalAlignment.Center;
                break;
            case string s:
                if (s.Length == 0)
                    text.Foreground = FormulaBarTheme.CardMuted;
                text.ToolTip = s.Length > 20 ? s : null;
                break;
            case double d:
                // What the cell holds, when it shows less of it.
                text.ToolTip = ValueText.Full(d) is var full && full != text.Text ? full : null;
                break;
        }

        return new Border
        {
            BorderBrush = FormulaBarTheme.CardGridLine,
            BorderThickness = new Thickness(0, 0, 1, 1),
            Padding = new Thickness(4, 0, 4, 0),
            MinWidth = 28,
            Child = text
        };
    }

    private static string OneLine(string s) => s.Replace("\r", "").Replace('\n', '↵');

    private static Button HeaderButton(string content, string tip, string automationName)
    {
        var button = NewHeaderButton(content, tip);
        AutomationProperties.SetName(button, automationName);
        return button;
    }

    private static Button NewHeaderButton(string content, string tip) => new Button
    {
        Content = content,
        FontFamily = new FontFamily("Segoe UI Symbol"),
        Width = 18,
        Height = 16,
        Padding = new Thickness(0),
        Focusable = false,
        BorderThickness = new Thickness(0),
        Background = Brushes.Transparent,
        ToolTip = tip,
        VerticalAlignment = VerticalAlignment.Center
    }.Paint(Control.FontSizeProperty, nameof(FormulaBarTheme.TinyFontSize)).Paint(Control.ForegroundProperty, nameof(FormulaBarTheme.CardMuted));
}
