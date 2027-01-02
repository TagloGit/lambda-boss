using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;

using LambdaBoss.Commands;
using LambdaBoss.Common;
using LambdaBoss.FormulaBar.Editor;

namespace LambdaBoss.FormulaBar.Options;

/// <summary>
///     The formula bar's options, built from <see cref="FormulaBarOptions.All" />: a preset at the
///     top, then every option by group. A change applies and is saved at once. Opening it leaves an
///     edit in the overlay as it is. Overlay thread.
/// </summary>
internal sealed class OptionsWindow : Window
{
    private readonly FormulaBarOverlay _overlay;
    private readonly List<Action> _refresh = new();
    private readonly Button _off;
    private readonly TextBlock _offNote;
    private bool _refreshing;

    // Held down, the key's repeats would open and close the window in turn: it closes when the key comes
    // up, and the press that opened it doesn't count. IsRepeat can't tell: the first repeat here isn't one.
    private bool _openedByHeldKey = IsCommaDown();
    private bool _closeOnUp;
    private readonly List<RadioButton> _presets = new();
    private readonly List<ColumnDefinition> _choices = new();
    private double _fits = FormulaBarTheme.OptionsWidth;

    public OptionsWindow(FormulaBarOverlay overlay)
    {
        _overlay = overlay;
        Title = "Formula bar options";
        Width = _fits;
        Height = FormulaBarTheme.OptionsHeight;
        MinWidth = 420;
        MinHeight = 300;
        WindowStyle = WindowStyle.ToolWindow;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        this.Paint(FontFamilyProperty, nameof(FormulaBarTheme.ListFont)).Paint(FontSizeProperty, nameof(FormulaBarTheme.ListFontSize))
            .Paint(BackgroundProperty, nameof(FormulaBarTheme.Background))
            .Paint(ForegroundProperty, nameof(FormulaBarTheme.PopupText));
        FormulaBarTheme.Attach(this, controls: true, changed: Dress);
        AutomationProperties.SetAutomationId(this, "FormulaBarOptions");
        // The overlay's, not Excel's: Excel destroys its window without asking this thread.
        new WindowInteropHelper(this).Owner = new WindowInteropHelper(overlay).EnsureHandle();

        _off = new Button { Content = "Turn the formula bar off", Padding = new Thickness(10, 3, 10, 3) };
        _off.Click += (_, _) => TurnOff();
        AutomationProperties.SetAutomationId(_off, "TurnOff");
        var close = new Button { Content = "Close", IsCancel = true, MinWidth = 80, Padding = new Thickness(10, 3, 10, 3) };
        close.Click += (_, _) => Close();
        AutomationProperties.SetAutomationId(close, "CloseOptions");
        var bottom = new DockPanel { Margin = new Thickness(14, 8, 14, 12) };
        DockPanel.SetDock(close, Dock.Right);
        _offNote = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 10, 0)
        };
        Small(_offNote);
        bottom.Children.Add(_off);
        bottom.Children.Add(close);
        bottom.Children.Add(_offNote);

        var list = new StackPanel { Margin = new Thickness(14, 0, 14, 8) };
        string? group = null;
        foreach (var option in FormulaBarOptions.All)
        {
            if (option.Group != group)
                list.Children.Add(new TextBlock
                {
                    Text = group = option.Group,
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, 12, 0, 2)
                }.Paint(TextBlock.FontSizeProperty, nameof(FormulaBarTheme.OptionsGroupFontSize)));
            list.Children.Add(Row(option));
        }

        var presets = Presets();
        var root = new DockPanel();
        DockPanel.SetDock(presets, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(presets);
        root.Children.Add(bottom);
        root.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;

        PreviewKeyDown += (_, e) =>
        {
            if (!FormulaBarKeys.IsOptionsKey(e.Key, Keyboard.Modifiers))
                return;
            e.Handled = true;
            _closeOnUp = !_openedByHeldKey;
        };
        PreviewKeyUp += (_, e) =>
        {
            if (e.Key != Key.OemComma)
                return;
            _openedByHeldKey = false;
            if (_closeOnUp)
                Close();
        };
        Activated += (_, _) => _openedByHeldKey &= IsCommaDown();
        FormulaBarOptions.Changed += OnChanged;
        overlay.EditStarted += OnEditChanged;
        overlay.EditEnded += OnEditChanged;
        Closed += (_, _) =>
        {
            FormulaBarOptions.Changed -= OnChanged;
            overlay.EditStarted -= OnEditChanged;
            overlay.EditEnded -= OnEditChanged;
        };
        Refresh();
        Dress();
        SourceInitialized += (_, _) => Dress();
    }

    /// <summary>What the theme's values don't reach: the presets' buttons, the widths and the title bar.</summary>
    private void Dress()
    {
        var style = FormulaBarTheme.Styles?["Bar.Preset"] as Style ?? (Style?)TryFindResource(ToolBar.RadioButtonStyleKey);
        foreach (var button in _presets)
            button.Style = style;
        foreach (var column in _choices)
            column.Width = new GridLength(FormulaBarTheme.OptionsChoiceWidth);
        if (_fits != FormulaBarTheme.OptionsWidth)
        {
            // Wider or narrower with the text, from its right edge: that is at the screen's when it opens.
            var width = Width * FormulaBarTheme.OptionsWidth / _fits;
            _fits = FormulaBarTheme.OptionsWidth;
            Left -= width - Width;
            Width = width;
        }

        var look = FormulaBarTheme.Look;
        FormulaBarNative.PaintTitleBar(new WindowInteropHelper(this).Handle, look.IsDark,
            look.Controls is null ? null : FormulaBarTheme.Background, look.Controls is null ? null : FormulaBarTheme.WindowText);
    }

    private static TextBlock Small(TextBlock text) => text
        .Paint(TextBlock.ForegroundProperty, nameof(FormulaBarTheme.HelpForeground))
        .Paint(TextBlock.FontSizeProperty, nameof(FormulaBarTheme.SmallFontSize));

    private void OnChanged() => Dispatcher.BeginInvoke(new Action(Refresh));

    private void OnEditChanged(object? sender, EventArgs e) => Refresh();

    private void Refresh()
    {
        _refreshing = true;
        try
        {
            foreach (var refresh in _refresh)
                refresh();
            // Turning it off closes the overlay, and a formula being typed would go with it.
            _off.IsEnabled = !_overlay.IsEditing;
            _offNote.Text = _overlay.IsEditing
                ? "Finish or cancel the edit first."
                : "Excel's own bar comes back. On again: Lambda Boss settings, Labs switches.";
        }
        finally
        {
            _refreshing = false;
        }
    }

    private UIElement Presets()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var preset in BarPresets.All)
        {
            var button = new RadioButton
            {
                Content = preset.Label,
                GroupName = "preset",
                Padding = new Thickness(14, 4, 14, 4),
                Margin = new Thickness(0, 0, 6, 0)
            };
            AutomationProperties.SetAutomationId(button, "preset-" + preset.Id);
            button.Click += (_, _) => FormulaBarOptions.UsePreset(preset.Id);
            _presets.Add(button);
            _refresh.Add(() => button.IsChecked = FormulaBarOptions.Preset == preset.Id);
            row.Children.Add(button);
        }

        var note = new TextBlock().Paint(TextBlock.ForegroundProperty, nameof(FormulaBarTheme.HelpForeground));
        var reset = Link("Reset all", "ResetAll", () => FormulaBarOptions.UsePreset(FormulaBarOptions.Preset));
        reset.Margin = new Thickness(8, 0, 0, 0);
        _refresh.Add(() =>
        {
            var changed = FormulaBarOptions.All.Count(FormulaBarOptions.IsChanged);
            var preset = BarPresets.All.First(p => p.Id == FormulaBarOptions.Preset).Label;
            note.Text = changed == 0
                ? "All as the preset sets them."
                : $"{changed} changed from {preset}, in bold. Choosing a preset drops them.";
            reset.Visibility = changed == 0 ? Visibility.Collapsed : Visibility.Visible;
        });
        var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        line.Children.Add(note);
        line.Children.Add(reset);
        var panel = new StackPanel { Margin = new Thickness(14, 12, 14, 4) };
        panel.Children.Add(row);
        panel.Children.Add(line);
        var unsaved = new TextBlock
        {
            Text = "The settings file couldn't be written. This counts for now, and is saved with the next change that can be.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0)
        }.Paint(TextBlock.ForegroundProperty, nameof(FormulaBarTheme.StatusForeground));
        AutomationProperties.SetAutomationId(unsaved, "NotSaved");
        _refresh.Add(() => unsaved.Visibility = FormulaBarOptions.SessionOnly ? Visibility.Visible : Visibility.Collapsed);
        panel.Children.Add(unsaved);
        return panel;
    }

    private UIElement Row(BarOption option)
    {
        var title = new TextBlock { Text = option.Title, TextWrapping = TextWrapping.Wrap };
        var help = Small(new TextBlock { TextWrapping = TextWrapping.Wrap });
        var text = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        text.Children.Add(title);
        text.Children.Add(help);

        var control = option.IsSwitch ? Toggle(option) : Pick(option);
        control.IsEnabled = !option.NotYet;
        AutomationProperties.SetName(control, option.Title);
        AutomationProperties.SetAutomationId(control, option.Id);
        var reset = Link("Reset", "reset-" + option.Id, () => FormulaBarOptions.Set(option, option.DefaultIn(FormulaBarOptions.Preset)));
        var choice = new StackPanel();
        choice.Children.Add(control);
        choice.Children.Add(reset);

        _refresh.Add(() =>
        {
            var changed = FormulaBarOptions.IsChanged(option);
            title.FontWeight = changed ? FontWeights.Bold : FontWeights.Normal;
            help.Text = option.Note(_overlay.IsEditing);
            help.Visibility = help.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            reset.Visibility = changed ? Visibility.Visible : Visibility.Collapsed;
            reset.ToolTip = "Back to: " + option.LabelOf(option.DefaultIn(FormulaBarOptions.Preset));
        });

        var row = new Grid { Margin = new Thickness(0, 5, 0, 5) };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        var choices = new ColumnDefinition();
        _choices.Add(choices);
        row.ColumnDefinitions.Add(choices);
        Grid.SetColumn(choice, 1);
        row.Children.Add(text);
        row.Children.Add(choice);
        return row;
    }

    private static TextBlock Link(string text, string id, Action act)
    {
        var link = new Hyperlink(new Run(text)).Paint(TextElement.ForegroundProperty, nameof(FormulaBarTheme.CardLink));
        link.Click += (_, _) => act();
        AutomationProperties.SetAutomationId(link, id);
        return new TextBlock(link) { HorizontalAlignment = HorizontalAlignment.Left };
    }

    private Control Toggle(BarOption option)
    {
        var box = new CheckBox();
        void Store()
        {
            if (!_refreshing)
                FormulaBarOptions.Set(option, box.IsChecked == true ? "on" : "off");
        }

        box.Checked += (_, _) => Store();
        box.Unchecked += (_, _) => Store();
        _refresh.Add(() => box.IsChecked = FormulaBarOptions.IsOn(option));
        return box;
    }

    private Control Pick(BarOption option)
    {
        var box = new ComboBox { ItemsSource = option.Choices, DisplayMemberPath = nameof(BarChoice.Label) };
        box.SelectionChanged += (_, _) =>
        {
            if (!_refreshing && box.SelectedItem is BarChoice choice)
                FormulaBarOptions.Set(option, choice.Id);
        };
        // The wheel scrolls the list of options, not the value under the pointer.
        box.PreviewMouseWheel += (_, e) =>
        {
            if (box.IsDropDownOpen)
                return;
            e.Handled = true;
            (box.Parent as UIElement)?.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
            {
                RoutedEvent = MouseWheelEvent
            });
        };
        _refresh.Add(() => box.SelectedItem = option.Choices.First(c => c.Id == FormulaBarOptions.Get(option)));
        return box;
    }

    private static bool IsCommaDown() => (GetAsyncKeyState(OverlayKeys.VkComma) & 0x8000) != 0;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private void TurnOff()
    {
        if (_overlay.IsEditing)
            return;
        var saved = FormulaBarOptions.TurnOff();
        Logger.Info("FormulaBar: turned off from its options" + (saved ? "" : " (not saved)"));
        Close();
        FormulaBarCommand.ApplySwitch();
        if (!saved)
            MessageBox.Show("The settings file couldn't be written. The formula bar is off for now, and is saved as off with the next change that can be.",
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
