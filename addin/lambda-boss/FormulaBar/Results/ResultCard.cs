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
    private const int BuildRows = 200;

    private const int BuildCols = 40;
    private const int VisibleRows = 12;
    private const int VisibleCols = 8;
    private const double CellMaxWidth = 140;
    private const double RowHeight = 17;

    private static readonly Brush CardBackground = Frozen(0xFA, 0xFA, 0xFA);
    private static readonly Brush CardBorder = Frozen(0xDD, 0xDD, 0xDD);
    private static readonly Brush PinnedBorder = Frozen(0x21, 0x73, 0x46);
    private static readonly Brush HeaderForeground = Frozen(0x40, 0x40, 0x40);
    private static readonly Brush Muted = Frozen(0x80, 0x80, 0x80);
    private static readonly Brush ErrorForeground = Frozen(0xD0, 0x00, 0x00);
    private static readonly Brush BooleanForeground = Frozen(0x00, 0x33, 0xB3);
    private static readonly Brush GridLine = Frozen(0xE6, 0xE6, 0xE6);
    private static readonly Brush LinkForeground = Frozen(0x0B, 0x5C, 0xAD);

    private readonly TextBlock _title;
    private readonly TextBlock _meta;
    private readonly Button _pin;
    private readonly ContentControl _body;

    public ResultCard(bool pinnable)
    {
        Background = CardBackground;
        BorderBrush = CardBorder;
        BorderThickness = new Thickness(1);
        Margin = new Thickness(2, 1, 2, 1);
        Padding = new Thickness(4, 1, 4, 2);

        _title = new TextBlock
        {
            FontFamily = FormulaBarTheme.Font,
            FontSize = 11,
            Foreground = HeaderForeground,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        _meta = new TextBlock
        {
            FontSize = 10.5,
            Foreground = Muted,
            Margin = new Thickness(8, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        _pin = HeaderButton("📌", "Pin: keep this result and re-evaluate it as you edit", "Pin");
        _pin.Visibility = pinnable ? Visibility.Visible : Visibility.Collapsed;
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
        var panel = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);
        panel.Children.Add(_body);
        Child = panel;
    }

    public event EventHandler? PinClicked;
    public event EventHandler? UnpinClicked;
    public event EventHandler? CloseClicked;

    public bool IsPinned { get; private set; }

    /// <summary>Shows the card as pinned (green edge; the pin button unpins).</summary>
    public void MarkPinned()
    {
        IsPinned = true;
        BorderBrush = PinnedBorder;
        _pin.Foreground = PinnedBorder;
        _pin.ToolTip = "Unpin";
        AutomationProperties.SetName(_pin, "Unpin");
    }

    /// <summary>Back to an unpinned card.</summary>
    public void MarkUnpinned()
    {
        IsPinned = false;
        BorderBrush = CardBorder;
        _pin.Foreground = Muted;
        _pin.ToolTip = "Pin: keep this result and re-evaluate it as you edit";
        AutomationProperties.SetName(_pin, "Pin");
    }

    /// <summary>"Evaluating…" while a result is on its way.</summary>
    public void ShowPending(string expression)
    {
        _title.Text = ResultTargets.Shorten(expression);
        _title.ToolTip = expression;
        _meta.Text = "…";
        Opacity = 1;
    }

    /// <summary>Shows an evaluation: the grid, "function", or the refusal.</summary>
    public void ShowResult(string expression, EvalResult result)
    {
        Opacity = 1;
        _title.Text = ResultTargets.Shorten(expression);
        _title.ToolTip = expression;
        var ms = result.ElapsedMs.ToString("0", CultureInfo.InvariantCulture) + " ms";
        if (result.IsRefused)
        {
            _meta.Text = "";
            _body.Content = Note(result.Refusal!);
            return;
        }

        if (result.IsFunction)
        {
            _meta.Text = "";
            _body.Content = new TextBlock { Text = "function", FontStyle = FontStyles.Italic, Foreground = BooleanForeground };
            return;
        }

        _meta.Text = $"{result.Rows.ToString(CultureInfo.InvariantCulture)} × {result.Cols.ToString(CultureInfo.InvariantCulture)} · {ms}";
        _body.Content = BuildGrid(result);
    }

    /// <summary>Greys the card with a message (a pinned expression that's gone from the formula).</summary>
    public void ShowStale(string message)
    {
        Opacity = 0.55;
        _meta.Text = "";
        _body.Content = Note(message);
    }

    /// <summary>A card of lines (error origins): a title and the lines under it.</summary>
    public void ShowLines(string title, string meta, IEnumerable<(string Text, bool Muted)> lines)
    {
        Opacity = 1;
        _title.Text = title;
        _title.ToolTip = null;
        _meta.Text = meta;
        var stack = new StackPanel();
        foreach (var (text, muted) in lines)
            stack.Children.Add(muted
                ? Note(text)
                : new TextBlock { Text = text, FontFamily = FormulaBarTheme.Font, FontSize = 11, TextWrapping = TextWrapping.Wrap });
        _body.Content = stack;
    }

    /// <summary>A clickable "⚠ find error" style link.</summary>
    public static TextBlock Link(string text, string tip, string automationName, Action onClick)
    {
        var link = new Hyperlink(new Run(text)) { Foreground = LinkForeground, ToolTip = tip };
        AutomationProperties.SetName(link, automationName);
        link.Click += (_, _) => onClick();
        var block = new TextBlock(link) { FontSize = 11, Margin = new Thickness(6, 1, 6, 1) };
        AutomationProperties.SetName(block, automationName);
        return block;
    }

    private static TextBlock Note(string text) => new()
    {
        Text = text,
        FontStyle = FontStyles.Italic,
        Foreground = Muted,
        FontSize = 11,
        TextWrapping = TextWrapping.Wrap
    };

    private static FrameworkElement BuildGrid(EvalResult result)
    {
        var rows = Math.Min(result.Values.GetLength(0), BuildRows);
        var cols = Math.Min(result.Values.GetLength(1), BuildCols);
        var grid = new Grid { SnapsToDevicePixels = true };
        for (var c = 0; c < cols; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (var r = 0; r < rows; r++)
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(RowHeight) });

        for (var r = 0; r < rows; r++)
            for (var c = 0; c < cols; c++)
            {
                var cell = Cell(result.Values[r, c]);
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
            MaxHeight = VisibleRows * RowHeight + 18,
            MaxWidth = VisibleCols * CellMaxWidth + 18,
            HorizontalAlignment = HorizontalAlignment.Left
        };

        if (rows >= result.Rows && cols >= result.Cols)
            return scroll;

        var panel = new StackPanel();
        panel.Children.Add(scroll);
        panel.Children.Add(Note(
            $"Showing {rows.ToString(CultureInfo.InvariantCulture)} × {cols.ToString(CultureInfo.InvariantCulture)} of {result.Rows.ToString(CultureInfo.InvariantCulture)} × {result.Cols.ToString(CultureInfo.InvariantCulture)}."));
        return panel;
    }

    private static FrameworkElement Cell(object? value)
    {
        var text = new TextBlock
        {
            Text = EvalResult.Display(value),
            FontFamily = FormulaBarTheme.Font,
            FontSize = 11,
            MaxWidth = CellMaxWidth,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = value is double ? HorizontalAlignment.Right : HorizontalAlignment.Left
        };
        switch (value)
        {
            case EvalError:
                text.Foreground = ErrorForeground;
                break;
            case bool:
                text.Foreground = BooleanForeground;
                text.HorizontalAlignment = HorizontalAlignment.Center;
                break;
            case string s:
                text.ToolTip = s.Length > 20 ? s : null;
                break;
        }

        return new Border
        {
            BorderBrush = GridLine,
            BorderThickness = new Thickness(0, 0, 1, 1),
            Padding = new Thickness(4, 0, 4, 0),
            MinWidth = 28,
            Child = text
        };
    }

    private static Button HeaderButton(string content, string tip, string automationName)
    {
        var button = NewHeaderButton(content, tip);
        AutomationProperties.SetName(button, automationName);
        return button;
    }

    private static Button NewHeaderButton(string content, string tip) => new()
    {
        Content = content,
        FontFamily = new FontFamily("Segoe UI Symbol"),
        FontSize = 10,
        Width = 18,
        Height = 16,
        Padding = new Thickness(0),
        Focusable = false,
        BorderThickness = new Thickness(0),
        Background = Brushes.Transparent,
        Foreground = Muted,
        ToolTip = tip,
        VerticalAlignment = VerticalAlignment.Center
    };

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
