using LambdaBoss.Commands;

using Ookii.Dialogs.Wpf;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

using LambdaBoss.UI.Theming;

namespace LambdaBoss.UI;

public partial class SettingsWindow
{
    public SettingsWindow()
    {
        Theme.Attach(this, onChanged: () => _look?.Show());
        InitializeComponent();
        _classicRows = Root.RowDefinitions.ToList();
        _footer = StatusText.Text;
        _sections = Root.Children.Cast<FrameworkElement>().ToList();
        _rowStyles = RepoList.ItemContainerStyle;
        Ui.SetPlaceholder(RepoUrlBox, "https://github.com/owner/repo");
        Ui.SetPlaceholder(LocalPathBox, "A folder of libraries");
        LookFrame.Attach(this, "settings", l => l == LookLayout.Classic ? new Size(Width, Height) : new Size(640, 760), Arrange, stays: true);
        RefreshRepoList();
        RefreshLocalSourceList();
        RefreshChannelAndLabs();
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
                CatchUp();
        };
        Activated += (_, _) => CatchUp();
        PreviewKeyDown += OnPreviewKeyDown;
    }

    private readonly List<RowDefinition> _classicRows;
    private readonly List<FrameworkElement> _sections;
    private readonly Style _rowStyles;
    private LookSettings? _look;
    private StackPanel? _page;
    private readonly string _footer;
    private readonly List<(string Name, RadioButton Tab, FrameworkElement[] Parts)> _tabs = new();
    private readonly WrapPanel _tabRow = new();

    /// <summary>
    ///     With look and feel on, Settings is one scrolling page that starts with the look: in the
    ///     fixed rows the lists would be squeezed to nothing. Off, it is as it always was (#584).
    /// </summary>
    private void Arrange(LookLayout layout)
    {
        var on = Theme.Options.On;
        var offset = (Root.Children.Count > 0 ? Root.Children[0] as ScrollViewer : null)?.VerticalOffset ?? 0;
        if (on != (_page != null))
        {
            Root.Children.Clear();
            _page?.Children.Clear();
            Root.RowDefinitions.Clear();
            if (on)
            {
                if (_look == null)
                {
                    _look = new LookSettings();
                    _look.PagesChanged += ShowTab;
                }

                _page = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
                MakeTabs();
                // The sources last: once set, they are seldom touched.
                foreach (var part in _tabs.SelectMany(t => t.Parts))
                    _page.Children.Add(part);
                Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var scroll = new ScrollViewer { Content = _page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
                Grid.SetRow(scroll, 1);
                Root.Children.Add(scroll);
                Root.Children.Add(_tabRow);
                if (StatusText.Text == _footer)
                    StatusText.Text = "";
                Grid.SetRow(StatusText, 2);
                Root.Children.Add(StatusText);
                RepoList.MaxHeight = 170;
            }
            else
            {
                _page = null;
                foreach (var section in _sections)
                    section.ClearValue(VisibilityProperty);
                if (StatusText.Text.Length == 0)
                    StatusText.Text = _footer;
                foreach (var row in _classicRows)
                    Root.RowDefinitions.Add(row);
                for (var i = 0; i < _sections.Count; i++)
                {
                    Grid.SetRow(_sections[i], i);
                    Root.Children.Add(_sections[i]);
                }

                RepoList.ClearValue(MaxHeightProperty);
            }
        }

        var plain = layout == LookLayout.Classic;
        RepoList.ItemContainerStyle = plain ? _rowStyles : null;
        LocalSourceList.ItemContainerStyle = plain ? _rowStyles : null;
        _look?.Show();
        ShowTab();
        if (Root.Children[0] is ScrollViewer page)
            page.ScrollToVerticalOffset(offset);
    }

    private void MakeTabs()
    {
        if (_tabs.Count > 0)
            return;
        var sources = _sections.Where(s => s != StatusText && s != ChannelPanel && s != LabsPanel).ToArray();
        foreach (var (name, parts) in new (string, FrameworkElement[])[]
                 {
                     ("Look", new FrameworkElement[] { _look! }), ("General", new FrameworkElement[] { ChannelPanel }),
                     ("Labs", new FrameworkElement[] { LabsPanel }), ("Sources", sources)
                 })
        {
            var tab = new RadioButton { Content = name, GroupName = "SettingsTab", Style = (Style)FindResource("SettingsTab"), IsChecked = _tabs.Count == 0 };
            System.Windows.Automation.AutomationProperties.SetAutomationId(tab, "tab-" + name.Split(' ')[0].ToLowerInvariant());
            tab.Checked += (_, _) =>
            {
                ShowTab();
                if (Root.Children[0] is ScrollViewer page)
                    page.ScrollToTop();
            };
            tab.PreviewKeyDown += (_, e) =>
            {
                var step = e.Key switch { Key.Right or Key.Down => 1, Key.Left or Key.Up => -1, _ => 0 };
                if (step == 0 || Keyboard.Modifiers != ModifierKeys.None)
                    return;
                NextTab(step);
                e.Handled = true;
            };
            _tabs.Add((name, tab, parts));
            _tabRow.Children.Add(tab);
        }
    }

    private void NextTab(int step)
    {
        var next = _tabs[(_tabs.FindIndex(t => t.Tab.IsChecked == true) + step + _tabs.Count) % _tabs.Count].Tab;
        next.IsChecked = true;
        next.Focus();
    }

    /// <summary>Shows the chosen tab's settings, or all of them on one page (a choice in Settings).</summary>
    private void ShowTab()
    {
        if (_page == null)
            return;
        var tabs = Settings.Current.SettingsShows != "page";
        _tabRow.Visibility = tabs ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (_, tab, parts) in _tabs)
        {
            // One Tab stop for the row, as the arrows go along it.
            tab.IsTabStop = tab.IsChecked == true;
            foreach (var part in parts)
                part.Visibility = !tabs || tab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>
    ///     Fired when the user changes settings (add/remove/toggle repos).
    /// </summary>
    public event EventHandler? SettingsChanged;

    protected override void OnClosing(CancelEventArgs e)
    {
        e.Cancel = true;
        Hide();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_page != null && _tabRow.IsVisible && e.Key == Key.Tab && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            NextTab((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _page != null && ListOf(e.OriginalSource) is { IsDropDownOpen: true } list)
        {
            // The first Esc is for the open list.
            list.IsDropDownOpen = false;
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            Hide();
            e.Handled = true;
        }
    }

    private static ComboBox? ListOf(object at) => at as ComboBox
                                                  ?? (at is ComboBoxItem item ? ItemsControl.ItemsControlFromItemContainer(item) as ComboBox : null);

    private void RefreshRepoList()
    {
        var settings = Settings.Current;
        RepoList.ItemsSource = settings.Repos
            .Select(r => new RepoDisplayItem
            {
                Url = r.Url,
                Enabled = r.Enabled,
                DisplayLabel = FormatRepoLabel(r),
                LastFetchedLabel = r.LastFetched.HasValue
                    ? $"Last fetched: {r.LastFetched.Value:yyyy-MM-dd HH:mm}"
                    : "Never fetched"
            })
            .ToList();
    }

    private static string FormatRepoLabel(RepoConfig config)
    {
        try
        {
            var (owner, repo) = config.ParseOwnerRepo();
            return $"{owner}/{repo}";
        }
        catch
        {
            return config.Url;
        }
    }

    private void AddRepo()
    {
        var url = RepoUrlBox.Text.Trim();
        if (string.IsNullOrEmpty(url))
            return;

        if (!url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
        {
            StatusText.Text = "URL must start with https://github.com/";
            return;
        }

        var settings = Settings.Current;
        if (!settings.AddRepo(url))
        {
            StatusText.Text = "Repository already exists";
            return;
        }

        settings.Save();
        RepoUrlBox.Text = "";
        RefreshRepoList();
        SettingsChanged?.Invoke(this, EventArgs.Empty);
        StatusText.Text = $"Added {url}";
    }

    private void AddRepoButton_Click(object sender, RoutedEventArgs e)
    {
        AddRepo();
    }

    private void RepoUrlBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            AddRepo();
            e.Handled = true;
        }
    }

    private void RemoveRepoButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string url })
            return;

        var settings = Settings.Current;
        if (settings.Repos.Count <= 1)
        {
            StatusText.Text = "Cannot remove the last repository";
            return;
        }

        if (settings.RemoveRepo(url))
        {
            settings.Save();
            RefreshRepoList();
            SettingsChanged?.Invoke(this, EventArgs.Empty);
            StatusText.Text = $"Removed {url}";
        }
    }

    private void RepoEnabledCheckbox_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: RepoDisplayItem item })
            return;

        var settings = Settings.Current;
        var repo = settings.Repos.FirstOrDefault(r =>
            string.Equals(r.Url.TrimEnd('/'), item.Url.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));

        if (repo != null)
        {
            repo.Enabled = item.Enabled;
            settings.Save();
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // --- Library channel and Labs switches ---

    /// <summary>
    ///     The window is made once and kept, and a switch can be turned off elsewhere (the formula
    ///     bar's own button), so it reads the settings again when it is shown or comes to the front.
    ///     Only if something differs: new rows under the pointer would swallow the click that
    ///     brought the window to the front.
    /// </summary>
    private void CatchUp()
    {
        var shown = LabsSwitchList.ItemsSource as IEnumerable<LabsSwitchDisplayItem>;
        var stale = shown == null || shown.Any(i => i.IsOn != Settings.Current.LabsSwitchesOn.Contains(i.Id))
                    || (ChannelLabsRadio.IsChecked == true) != (Settings.Current.LibraryChannel == LibraryChannel.Labs);
        if (stale)
            RefreshChannelAndLabs();
    }

    private void RefreshChannelAndLabs()
    {
        var settings = Settings.Current;
        ChannelStableRadio.IsChecked = settings.LibraryChannel == LibraryChannel.Stable;
        ChannelLabsRadio.IsChecked = settings.LibraryChannel == LibraryChannel.Labs;
        ArgumentHintsCheckbox.IsChecked = settings.ArgumentHints;
        LambdaSkeletonCheckbox.IsChecked = settings.LambdaSkeleton;
        OpensOnCommandsRadio.IsChecked = settings.PopupOpensOn == PopupOpensOn.Commands;
        OpensOnLibrariesRadio.IsChecked = settings.PopupOpensOn == PopupOpensOn.Libraries;
        var mode = ExampleCheckModes.Normalize(settings.ExampleCheckMode);
        ExampleStatusRadio.IsChecked = mode == ExampleCheckModes.Status;
        ExampleToastRadio.IsChecked = mode == ExampleCheckModes.Toast;
        ExamplePromptRadio.IsChecked = mode == ExampleCheckModes.Prompt;

        LabsSwitchList.ItemsSource = Labs.All
            .Select(s => new LabsSwitchDisplayItem
            {
                Id = s.Id,
                Title = s.Title,
                Description = s.Description,
                IsOn = Labs.IsOn(s)
            })
            .ToList();
    }

    private void ChannelRadio_Click(object sender, RoutedEventArgs e)
    {
        var channel = ChannelLabsRadio.IsChecked == true ? LibraryChannel.Labs : LibraryChannel.Stable;
        var settings = Settings.Current;
        if (settings.LibraryChannel == channel)
            return;

        settings.LibraryChannel = channel;
        settings.Save();
        SettingsChanged?.Invoke(this, EventArgs.Empty);
        StatusText.Text = $"Library channel: {Labs.ChannelLabel(channel)}";
    }

    private void OpensOnRadio_Click(object sender, RoutedEventArgs e)
    {
        var opensOn = OpensOnLibrariesRadio.IsChecked == true ? PopupOpensOn.Libraries : PopupOpensOn.Commands;
        var settings = Settings.Current;
        if (settings.PopupOpensOn == opensOn)
            return;

        // Read each time the popup opens, so it needs no reload.
        settings.PopupOpensOn = opensOn;
        settings.Save();
        StatusText.Text = $"Popup opens on: {opensOn}";
    }

    private void ExampleMode_Click(object sender, RoutedEventArgs e)
    {
        var mode = ExampleStatusRadio.IsChecked == true ? ExampleCheckModes.Status
            : ExamplePromptRadio.IsChecked == true ? ExampleCheckModes.Prompt
            : ExampleCheckModes.Toast;
        var settings = Settings.Current;
        if (ExampleCheckModes.Normalize(settings.ExampleCheckMode) == mode)
            return;

        // Read at each finding, so it needs no restart.
        settings.ExampleCheckMode = mode;
        settings.Save();
        StatusText.Text = $"Example check shows: {mode}";
    }

    private void ArgumentHints_Click(object sender, RoutedEventArgs e)
    {
        var on = ArgumentHintsCheckbox.IsChecked == true;
        var settings = Settings.Current;
        if (settings.ArgumentHints == on)
            return;

        settings.ArgumentHints = on;
        settings.Save();
        SettingsChanged?.Invoke(this, EventArgs.Empty);
        StatusText.Text = $"Argument hints: {(on ? "on" : "off")}";
    }

    private void LambdaSkeleton_Click(object sender, RoutedEventArgs e)
    {
        var on = LambdaSkeletonCheckbox.IsChecked == true;
        var settings = Settings.Current;
        if (settings.LambdaSkeleton == on)
            return;

        // Read at each press, so it needs no restart.
        settings.LambdaSkeleton = on;
        settings.Save();
        StatusText.Text = $"LAMBDA skeleton: {(on ? "on" : "off")}";
    }

    private void LabsSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: LabsSwitchDisplayItem item })
            return;

        var settings = Settings.Current;
        if (item.IsOn)
            settings.LabsSwitchesOn.Add(item.Id);
        else
            settings.LabsSwitchesOn.Remove(item.Id);

        settings.Save();
        SettingsChanged?.Invoke(this, EventArgs.Empty);
        Theme.Refresh();
        StatusText.Text = $"{item.Title}: {(item.IsOn ? "on" : "off")}";
        // The look section arrives at the top of the page, and this switch is at the bottom.
        if (item.Id == Labs.LookAndFeel.Id && item.IsOn && Root.Children[0] is ScrollViewer page)
        {
            if (_tabs.Count > 0)
                _tabs[0].Tab.IsChecked = true;
            page.ScrollToTop();
            _look?.FocusLook();
        }
    }

    // --- Local directory sources ---

    private void RefreshLocalSourceList()
    {
        var settings = Settings.Current;
        LocalSourceList.ItemsSource = settings.LocalSources
            .Select(s => new LocalSourceDisplayItem
            {
                Path = s.Path,
                Enabled = s.Enabled,
                DisplayLabel = s.DisplayName,
                PathLabel = s.Path
            })
            .ToList();
    }

    private void AddLocalSource()
    {
        var path = LocalPathBox.Text.Trim();
        if (string.IsNullOrEmpty(path))
            return;

        if (!Directory.Exists(path))
        {
            StatusText.Text = "Directory does not exist";
            return;
        }

        var settings = Settings.Current;
        if (!settings.AddLocalSource(path))
        {
            StatusText.Text = "Local source already exists";
            return;
        }

        settings.Save();
        LocalPathBox.Text = "";
        RefreshLocalSourceList();
        SettingsChanged?.Invoke(this, EventArgs.Empty);
        StatusText.Text = $"Added local source: {path}";
    }

    private void AddLocalButton_Click(object sender, RoutedEventArgs e)
    {
        AddLocalSource();
    }

    private void BrowseLocalButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new VistaFolderBrowserDialog
        {
            Description = "Select the folder containing library sub-folders (e.g. repo\\lambdas)",
            UseDescriptionForTitle = true
        };

        if (dialog.ShowDialog() == true) LocalPathBox.Text = dialog.SelectedPath;
    }

    private void LocalPathBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            AddLocalSource();
            e.Handled = true;
        }
    }

    private void RemoveLocalButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string path })
            return;

        var settings = Settings.Current;
        if (settings.RemoveLocalSource(path))
        {
            settings.Save();
            RefreshLocalSourceList();
            SettingsChanged?.Invoke(this, EventArgs.Empty);
            StatusText.Text = $"Removed local source: {path}";
        }
    }

    private void LocalEnabledCheckbox_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: LocalSourceDisplayItem item })
            return;

        var settings = Settings.Current;
        var source = settings.LocalSources.FirstOrDefault(s =>
            string.Equals(s.Path.TrimEnd('\\', '/'), item.Path.TrimEnd('\\', '/'),
                StringComparison.OrdinalIgnoreCase));

        if (source != null)
        {
            source.Enabled = item.Enabled;
            settings.Save();
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}

internal class LabsSwitchDisplayItem
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public bool IsOn { get; set; }
}

internal class RepoDisplayItem
{
    public string Url { get; init; } = "";
    public bool Enabled { get; set; }
    public string DisplayLabel { get; init; } = "";
    public string LastFetchedLabel { get; init; } = "";
}

internal class LocalSourceDisplayItem
{
    public string Path { get; init; } = "";
    public bool Enabled { get; set; }
    public string DisplayLabel { get; init; } = "";
    public string PathLabel { get; init; } = "";
}