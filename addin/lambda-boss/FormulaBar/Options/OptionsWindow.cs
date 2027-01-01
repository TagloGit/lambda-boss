using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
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
    private bool _refreshing;

    public OptionsWindow(FormulaBarOverlay overlay)
    {
        _overlay = overlay;
        Title = "Formula bar options";
        Width = 560;
        Height = 620;
        MinWidth = 420;
        MinHeight = 300;
        WindowStyle = WindowStyle.ToolWindow;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = FormulaBarTheme.Background;
        Foreground = FormulaBarTheme.Foreground;
        AutomationProperties.SetAutomationId(this, "FormulaBarOptions");
        new WindowInteropHelper(this).Owner = overlay.ExcelWindow;

        _off = new Button { Content = "Turn the formula bar off", Padding = new Thickness(10, 3, 10, 3) };
        ToolTipService.SetShowOnDisabled(_off, true);
        _off.Click += (_, _) => TurnOff();
        AutomationProperties.SetAutomationId(_off, "TurnOff");
        var close = new Button { Content = "Close", IsCancel = true, MinWidth = 80, Padding = new Thickness(10, 3, 10, 3) };
        close.Click += (_, _) => Close();
        var bottom = new DockPanel { Margin = new Thickness(14, 8, 14, 12), LastChildFill = false };
        DockPanel.SetDock(close, Dock.Right);
        bottom.Children.Add(_off);
        bottom.Children.Add(close);

        var list = new StackPanel { Margin = new Thickness(14, 0, 14, 8) };
        string? group = null;
        foreach (var option in FormulaBarOptions.All)
        {
            if (option.Group != group)
                list.Children.Add(new TextBlock
                {
                    Text = group = option.Group,
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 14,
                    Margin = new Thickness(0, 12, 0, 2)
                });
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
            if (e.Key != Key.Escape || e.OriginalSource is ComboBoxItem || e.OriginalSource is ComboBox { IsDropDownOpen: true })
                return;
            e.Handled = true;
            Close();
        };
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
    }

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
            _off.ToolTip = _overlay.IsEditing
                ? "Finish or cancel the edit first."
                : "Excel's own formula bar comes back. Turn it on again in Lambda Boss settings, under Labs.";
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
                Style = (Style?)TryFindResource(ToolBar.RadioButtonStyleKey),
                Padding = new Thickness(14, 4, 14, 4),
                Margin = new Thickness(0, 0, 6, 0)
            };
            AutomationProperties.SetAutomationId(button, "preset-" + preset.Id);
            // Click, not Checked: the chosen one again puts its options back.
            button.Click += (_, _) => FormulaBarOptions.UsePreset(preset.Id);
            _refresh.Add(() => button.IsChecked = FormulaBarOptions.Preset == preset.Id);
            row.Children.Add(button);
        }

        var note = new TextBlock { Foreground = FormulaBarTheme.HelpForeground, Margin = new Thickness(0, 4, 0, 0) };
        _refresh.Add(() =>
        {
            var changed = FormulaBarOptions.All.Count(FormulaBarOptions.IsChanged);
            note.Text = changed == 0 ? "As the preset sets them." : $"{changed} changed (in bold). Click the preset to put them back.";
        });
        var panel = new StackPanel { Margin = new Thickness(14, 12, 14, 4) };
        panel.Children.Add(row);
        panel.Children.Add(note);
        return panel;
    }

    private UIElement Row(BarOption option)
    {
        var title = new TextBlock { Text = option.Title, TextWrapping = TextWrapping.Wrap };
        var text = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        text.Children.Add(title);
        if (option.Help.Length > 0)
            text.Children.Add(new TextBlock
            {
                Text = option.Help,
                TextWrapping = TextWrapping.Wrap,
                Foreground = FormulaBarTheme.HelpForeground,
                FontSize = 11
            });
        _refresh.Add(() => title.FontWeight = FormulaBarOptions.IsChanged(option) ? FontWeights.Bold : FontWeights.Normal);

        var control = option.Choices.Length == 2 && option.Accepts("on") && option.Accepts("off") ? Toggle(option) : Pick(option);
        control.VerticalAlignment = VerticalAlignment.Top;
        AutomationProperties.SetName(control, option.Title);
        AutomationProperties.SetAutomationId(control, option.Id);

        var row = new Grid { Margin = new Thickness(0, 5, 0, 5) };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
        Grid.SetColumn(control, 1);
        row.Children.Add(text);
        row.Children.Add(control);
        return row;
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

    private void TurnOff()
    {
        if (_overlay.IsEditing)
            return;
        Settings.Current.LabsSwitchesOn = new HashSet<string>(
            Settings.Current.LabsSwitchesOn.Where(id => id != Labs.FormulaBar.Id), StringComparer.OrdinalIgnoreCase);
        Settings.Current.Save();
        Logger.Info("FormulaBar: turned off from its options");
        FormulaBarCommand.ApplySwitch();
        Close();
    }
}
