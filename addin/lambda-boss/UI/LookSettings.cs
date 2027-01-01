using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

using LambdaBoss.UI.Theming;

namespace LambdaBoss.UI;

/// <summary>
///     The Look section of Settings (Labs, #584): which look, and light or dark, text size, spacing,
///     code font and where windows open, each on its own. Every change shows at once in every open
///     window and is saved.
/// </summary>
internal sealed class LookSettings : StackPanel
{
    private static readonly string[] CodeFonts =
        { "Consolas", "Cascadia Mono", "Cascadia Code", "JetBrains Mono", "Fira Code", "Source Code Pro", "Lucida Console", "Courier New" };

    private readonly List<(RadioButton Radio, Look Look)> _looks = new();
    private readonly List<Action> _show = new();
    private bool _showing;

    public LookSettings()
    {
        Margin = new Thickness(0, 0, 0, 14);
        Children.Add(Heading("Look"));
        foreach (var look in Looks.All)
        {
            var words = new StackPanel();
            words.Children.Add(Text(look.Name, ThemeKeys.Text, ThemeKeys.SizeBody, bold: true));
            words.Children.Add(Text(look.Purpose, ThemeKeys.Muted, ThemeKeys.SizeNote));
            var radio = new RadioButton { GroupName = "Look", Content = words, Margin = new Thickness(0, 3, 0, 3) };
            AutomationProperties.SetAutomationId(radio, "look-" + look.Id);
            AutomationProperties.SetName(radio, look.Name);
            radio.Checked += (_, _) => Change(s => s.Look = look.Id);
            _looks.Add((radio, look));
            Children.Add(radio);
        }

        var grid = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Children.Add(grid);
        Choice(grid, "Colours", "look-colours", LookOptions.Colours, s => s.LookColours, (s, v) => s.LookColours = v);
        Choice(grid, "Text size", "look-text-size", LookOptions.TextSizes.Select(t => (t.Id, t.Label)), s => s.TextSize, (s, v) => s.TextSize = v);
        Choice(grid, "Spacing", "look-density", LookOptions.Densities.Select(t => (t.Id, t.Label)), s => s.Density, (s, v) => s.Density = v);
        var installed = new HashSet<string>(Fonts.SystemFontFamilies.Select(f => f.Source), StringComparer.OrdinalIgnoreCase);
        Choice(grid, "Code font", "look-code-font", CodeFonts.Where(installed.Contains).Select(f => (f, f)),
            s => s.CodeFont.Length == 0 ? LookOptions.DefaultCodeFont : s.CodeFont, (s, v) => s.CodeFont = v);
        Choice(grid, "Windows open", "look-place", LookOptions.Places, s => s.WindowPlace, (s, v) => s.WindowPlace = v);

        var forget = new Button
        {
            Content = "Forget window sizes",
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 10, 0, 0),
            Padding = new Thickness(10, 3, 10, 3),
            ToolTip = "Lambda Boss remembers the size you drag each window to, in each look. This puts them all back."
        };
        forget.Click += (_, _) => LookFrame.Forget();
        Children.Add(forget);
        Show();
    }

    /// <summary>Ticks what the settings say.</summary>
    public void Show()
    {
        _showing = true;
        try
        {
            var current = Looks.Find(Settings.Current.Look);
            foreach (var (radio, look) in _looks)
                radio.IsChecked = ReferenceEquals(look, current);
            foreach (var show in _show)
                show();
        }
        finally
        {
            _showing = false;
        }
    }

    private void Change(Action<Settings> change)
    {
        if (_showing)
            return;
        change(Settings.Current);
        Settings.Current.Save();
        Theme.Refresh();
    }

    private void Choice(Grid grid, string label, string id, IEnumerable<(string Id, string Label)> options,
        Func<Settings, string> get, Action<Settings, string> set)
    {
        var items = options.ToList();
        var row = grid.RowDefinitions.Count;
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var text = Text(label, ThemeKeys.Text, ThemeKeys.SizeBody);
        text.VerticalAlignment = VerticalAlignment.Center;
        text.Margin = new Thickness(0, 0, 16, 0);
        Grid.SetRow(text, row);
        grid.Children.Add(text);
        var box = new ComboBox
        {
            ItemsSource = items.Select(i => i.Label).ToList(),
            MinWidth = 220,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 3, 0, 3)
        };
        AutomationProperties.SetAutomationId(box, id);
        AutomationProperties.SetName(box, label);
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex >= 0)
                Change(s => set(s, items[box.SelectedIndex].Id));
        };
        Grid.SetRow(box, row);
        Grid.SetColumn(box, 1);
        grid.Children.Add(box);
        _show.Add(() => box.SelectedIndex =
            Math.Max(0, items.FindIndex(i => string.Equals(i.Id, get(Settings.Current), StringComparison.OrdinalIgnoreCase))));
    }

    private static TextBlock Heading(string words)
    {
        var text = Text(words, ThemeKeys.Heading, ThemeKeys.SizeHeading);
        text.SetResourceReference(TextBlock.FontWeightProperty, ThemeKeys.WeightHeading);
        text.Margin = new Thickness(0, 0, 0, 6);
        return text;
    }

    private static TextBlock Text(string words, string colour, string size, bool bold = false)
    {
        var text = new TextBlock { Text = words, TextWrapping = TextWrapping.Wrap };
        text.SetResourceReference(TextBlock.ForegroundProperty, colour);
        text.SetResourceReference(TextBlock.FontSizeProperty, size);
        if (bold)
            text.SetResourceReference(TextBlock.FontWeightProperty, ThemeKeys.WeightName);
        return text;
    }
}
