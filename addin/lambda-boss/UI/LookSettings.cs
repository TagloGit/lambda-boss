using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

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
    private readonly TextBlock _purpose;
    private bool _showing;

    /// <summary>Tabs or one page has been chosen: a matter for the window alone, which the theme knows nothing of.</summary>
    public event Action? PagesChanged;

    public LookSettings()
    {
        Margin = new Thickness(0, 0, 0, 14);
        Grid.SetIsSharedSizeScope(this, true);
        Children.Add(Heading("Look"));
        // Names only, with what the chosen one is for below them, so the first choices fit without scrolling.
        var names = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        var down = (Looks.All.Count + 1) / 2;
        for (var i = 0; i < 2; i++)
            names.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < down; i++)
            names.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Children.Add(names);
        _purpose = Text("", ThemeKeys.Muted, ThemeKeys.SizeNote);
        // Room for two lines whichever look it is, so the boxes below stay where they are.
        _purpose.MinHeight = 34;
        Children.Add(_purpose);
        foreach (var look in Looks.All)
        {
            var radio = new RadioButton
            {
                GroupName = "Look", Content = Text(look.Name, ThemeKeys.Text, ThemeKeys.SizeBody, bold: true),
                Margin = new Thickness(4, 3, 12, 3), ToolTip = look.Purpose
            };
            AutomationProperties.SetAutomationId(radio, "look-" + look.Id);
            AutomationProperties.SetName(radio, look.Name);
            AutomationProperties.SetHelpText(radio, look.Purpose);
            radio.Checked += (_, _) =>
            {
                _purpose.Text = look.Purpose;
                OneTabStop();
                Change(s => s.Look = look.Id);
            };
            radio.PreviewKeyDown += OnLookKey;
            Grid.SetRow(radio, _looks.Count % down);
            Grid.SetColumn(radio, _looks.Count / down);
            _looks.Add((radio, look));
            names.Children.Add(radio);
        }

        var grid = ChoiceGrid(new Thickness(0, 6, 0, 0));
        Children.Add(grid);
        Choice(grid, "Colours", "look-colours", LookOptions.Colours, s => s.LookColours, (s, v) => s.LookColours = v);
        Choice(grid, "Text size", "look-text-size", LookOptions.TextSizes.Select(t => (t.Id, t.Label)), s => s.TextSize, (s, v) => s.TextSize = v);
        Choice(grid, "Spacing", "look-density", LookOptions.Densities.Select(t => (t.Id, t.Label)), s => s.Density, (s, v) => s.Density = v);

        var more = new StackPanel();
        var toggle = new Button { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 4), Padding = new Thickness(10, 3, 10, 3) };
        AutomationProperties.SetAutomationId(toggle, "look-more");
        void ShowMore()
        {
            more.Visibility = Settings.Current.LookMore ? Visibility.Visible : Visibility.Collapsed;
            toggle.Content = Settings.Current.LookMore ? "Fewer choices" : "More choices";
        }

        toggle.Click += (_, _) =>
        {
            Settings.Current.LookMore = !Settings.Current.LookMore;
            Settings.Current.Save();
            ShowMore();
        };
        _show.Add(ShowMore);
        Children.Add(toggle);
        Children.Add(more);
        grid = ChoiceGrid(default);
        more.Children.Add(grid);
        var installed = new HashSet<string>(Fonts.SystemFontFamilies.Select(f => f.Source), StringComparer.OrdinalIgnoreCase);
        Choice(grid, "Code font", "look-code-font", CodeFonts.Where(installed.Contains).Select(f => (f, f)),
            s => s.CodeFont.Length == 0 ? LookOptions.DefaultCodeFont : s.CodeFont, (s, v) => s.CodeFont = v);
        Choice(grid, "Formula preview", "look-preview", LookOptions.Previews, s => s.FormulaPreview, (s, v) => s.FormulaPreview = v);
        Choice(grid, "Gather's inputs show", "look-inputs", LookOptions.InputRows, s => s.InputRows, (s, v) => s.InputRows = v);
        Choice(grid, "Windows open", "look-place", LookOptions.Places, s => s.WindowPlace, (s, v) => s.WindowPlace = v);

        Choice(grid, "Popup commands", "look-command-order", CommandOrder.Choices, s => s.CommandOrder, (s, v) => s.CommandOrder = v);
        Choice(grid, "Enter in State", "look-state-enter", LookOptions.StateEnters, s => s.StateEnter, (s, v) => s.StateEnter = v);
        Choice(grid, "Enter in Check Formula", "look-check-enter", LookOptions.CheckEnters, s => s.CheckEnter, (s, v) => s.CheckEnter = v);
        Choice(grid, "Prefix when loading", "look-load-prefix", LookOptions.LoadPrefixes, s => s.LoadPrefix, (s, v) => s.LoadPrefix = v);
        Choice(grid, "Settings", "look-settings", LookOptions.SettingsPages, s => s.SettingsShows, (s, v) =>
        {
            s.SettingsShows = v;
            PagesChanged?.Invoke();
        });

        var forget = new Button
        {
            Content = "Forget window sizes",
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 10, 0, 0),
            Padding = new Thickness(10, 3, 10, 3),
            ToolTip = "Lambda Boss remembers the size you drag each window to, in each look. This puts them all back."
        };
        forget.Click += (_, _) => LookFrame.Forget();
        more.Children.Add(forget);
        Show();
    }

    private static Grid ChoiceGrid(Thickness margin)
    {
        var grid = new Grid { Margin = margin };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = "Labels" });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        return grid;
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
            OneTabStop();
            foreach (var show in _show)
                show();
        }
        finally
        {
            _showing = false;
        }
    }

    /// <summary>Puts the keyboard on the look in use, where the arrow keys choose another.</summary>
    /// <remarks>After the change of look has settled: a window's new frame takes the keyboard with it.</remarks>
    public void FocusLook() => Dispatcher.BeginInvoke(DispatcherPriority.Input,
        new Action(() => _looks.Find(l => l.Radio.IsChecked == true).Radio?.Focus()));

    // As radio buttons work everywhere else in Windows: one Tab stop, and the arrows choose.
    private void OneTabStop()
    {
        foreach (var (radio, _) in _looks)
            radio.IsTabStop = radio.IsChecked == true;
    }

    private void OnLookKey(object sender, KeyEventArgs e)
    {
        var across = (_looks.Count + 1) / 2;
        var step = e.Key switch { Key.Down => 1, Key.Up => -1, Key.Right => across, Key.Left => -across, _ => 0 };
        if (step == 0 || Keyboard.Modifiers != ModifierKeys.None)
            return;
        var next = _looks[(_looks.FindIndex(l => l.Radio == sender) + step + _looks.Count) % _looks.Count].Radio;
        next.IsChecked = true;
        FocusLook();
        e.Handled = true;
    }

    // The window's new frame can take the keyboard off the box that was changed, and Esc then does nothing.
    private void KeepKeyboard(ComboBox box) => Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
    {
        if (Window.GetWindow(this) is { IsVisible: true, IsKeyboardFocusWithin: false })
            box.Focus();
    }));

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
            {
                var had = !_showing && box.IsKeyboardFocusWithin;
                Change(s => set(s, items[box.SelectedIndex].Id));
                if (had)
                    KeepKeyboard(box);
            }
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
