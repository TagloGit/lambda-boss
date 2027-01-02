using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

using LambdaBoss.Commands;
using LambdaBoss.Common;
using LambdaBoss.UI.Theming;

namespace LambdaBoss.UI;

/// <summary>
///     The small naming box (spec 0022): a borderless window at the active cell, on the popup's WPF
///     thread. A name box with its text selected, the line the model gives for it (the reference
///     and its kind, or a rename's preview), a warning, the live check, a note, a list (rename and
///     Ctrl+F3: type to filter, Up/Down, Enter picks) and a footer of keys. Enter and Ctrl+Enter ask
///     the model to commit; Tab and Shift+Tab cycle; Alt+key goes to the model (Alt+N: Name
///     Manager); Esc, or clicking away, cancels.
///     Built in code like <see cref="CheckFormulaWindow" />; one at a time.
/// </summary>
internal sealed class NameBoxWindow : Window
{
    private static Brush Bad => Of(ThemeKeys.Error);
    private static Brush Amber => Of(ThemeKeys.Warning);
    private static Brush Edge => Of(ThemeKeys.Edge);
    private static FontFamily Mono => Theme.CodeFont;

    private static Brush Of(string key) => Theme.Brush(key, ThemeSurface.Note);

    private static double Size(string key) => Theme.Size(key, ThemeSurface.Note);

    private static NameBoxWindow? _current;

    private readonly INameBoxModel _model;
    private readonly IntPtr _excelHwnd;
    private readonly TextBox _name;
    private readonly TextBlock _header;
    private readonly TextBlock _reference;
    private readonly TextBlock _warning;
    private readonly TextBlock _error;
    private readonly TextBlock _note;
    private readonly ListBox _list;
    private readonly TextBlock _footer;
    private bool _closing;
    private bool _shown;

    private NameBoxWindow(IntPtr excelHwnd, INameBoxModel model)
    {
        _excelHwnd = excelHwnd;
        _model = model;
        Theme.Attach(this, ThemeSurface.Note);
        LookFrame.Dress(this);
        Title = "Lambda Boss — " + model.Header;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Height;
        Width = 380;
        Topmost = true;
        ShowInTaskbar = false;
        Background = Of(ThemeKeys.Window);
        Foreground = Of(ThemeKeys.Text);
        BorderBrush = Edge;
        BorderThickness = new Thickness(1.5);

        var root = new StackPanel { Margin = new Thickness(8, 6, 8, 6) };
        _header = new TextBlock { Text = model.Header, Foreground = Of(ThemeKeys.Muted), FontSize = Size(ThemeKeys.SizeSmall) };
        root.Children.Add(_header);
        _name = new TextBox
        {
            Text = model.Seed,
            FontFamily = Mono,
            FontSize = Size(ThemeKeys.SizeInput) + 1,
            Padding = new Thickness(2),
            Margin = new Thickness(0, 2, 0, 4)
        };
        root.Children.Add(_name);
        _error = Line(Bad, Size(ThemeKeys.SizeNote));
        root.Children.Add(_error);
        _reference = Line(Of(ThemeKeys.Text), Size(ThemeKeys.SizeBody));
        _reference.FontFamily = Mono;
        root.Children.Add(_reference);
        _warning = Line(Amber, Size(ThemeKeys.SizeNote));
        root.Children.Add(_warning);
        _note = Line(Of(ThemeKeys.Muted), Size(ThemeKeys.SizeNote));
        root.Children.Add(_note);
        _list = new ListBox
        {
            Visibility = Visibility.Collapsed,
            MaxHeight = 220,
            FontFamily = Mono,
            Margin = new Thickness(0, 4, 0, 0),
            Focusable = false
        };
        _list.ItemContainerStyle = DimStyle();
        // With look and feel on, a click chooses and a double-click picks: picking on the first click
        // put the next window under the second, or the sheet.
        var twice = false;
        _list.PreviewMouseLeftButtonDown += (_, e) => twice = e.ClickCount == 2 && Theme.Options.On
            && e.OriginalSource is DependencyObject at && ItemsControl.ContainerFromElement(_list, at) is ListBoxItem;
        _list.PreviewMouseLeftButtonUp += (_, _) =>
        {
            if (Theme.Options.On && !twice)
            {
                if (_list.SelectedIndex >= 0 && _list.SelectedIndex != _lastIndex && _model.MoveList(_list.SelectedIndex - _lastIndex))
                    Refresh();
                _name.Focus();
                return;
            }

            twice = false;
            // A click picks the row, as Enter does.
            if (_list.SelectedIndex >= 0)
            {
                var steps = _list.SelectedIndex - _lastIndex;
                if (steps != 0)
                    _model.MoveList(steps);
                Enter(false);
            }
        };
        root.Children.Add(_list);
        _footer = Line(Of(ThemeKeys.Faint), Size(ThemeKeys.SizeSmall));
        _footer.Margin = new Thickness(0, 6, 0, 0);
        root.Children.Add(_footer);
        Content = root;

        _name.TextChanged += (_, _) => Refresh();
        model.Changed += OnModelChanged;
        PreviewKeyDown += OnKey;
        ContentRendered += (_, _) => TakeFocus();
        // Clicking back into Excel cancels: a box left open would go stale.
        Deactivated += (_, _) =>
        {
            if (!_closing)
                Close();
        };
        Closing += (_, _) => _closing = true;
        Closed += (_, _) =>
        {
            model.Changed -= OnModelChanged;
            if (ReferenceEquals(_current, this))
                _current = null;
            if (_excelHwnd != IntPtr.Zero)
                SetForegroundWindow(_excelHwnd);
        };
        Refresh();
    }

    /// <summary>
    ///     Brings the box to the front and puts the caret in the name, its text selected while it's
    ///     still the seed. On the first open of a session the window thread is cold and Excel can
    ///     keep the foreground (seen in the VM), so <see cref="Show(IntPtr, NativeMethods.Rect?, INameBoxModel)" />
    ///     also retries a few times until the box is active.
    /// </summary>
    private void TakeFocus()
    {
        // Activate before Show has returned throws ("Cannot call DragMove or Activate before a
        // Window is shown"), as Loaded did on every open.
        if (_closing || !_shown || !IsVisible)
            return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (!IsActive && hwnd != IntPtr.Zero)
            SetForegroundWindow(hwnd);
        Activate();
        _name.Focus();
        Keyboard.Focus(_name);
        if (_name.Text == _model.Seed)
            _name.SelectAll();
    }

    /// <summary>Retries <see cref="TakeFocus" /> every 150 ms, up to five times, until the box is active.</summary>
    private void EnsureFocus()
    {
        var tries = 0;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        timer.Tick += (_, _) =>
        {
            tries++;
            if (_closing || (IsActive && _name.IsKeyboardFocused) || tries > 5)
            {
                timer.Stop();
                if (tries > 5 && !IsActive)
                    Logger.Info("Names: the naming box didn't get the foreground");
                return;
            }

            TakeFocus();
        };
        timer.Start();
    }

    private static TextBlock Line(Brush brush, double size) => new()
    {
        Foreground = brush,
        FontSize = size,
        TextWrapping = TextWrapping.Wrap,
        Visibility = Visibility.Collapsed
    };

    private void OnKey(object sender, KeyEventArgs e)
    {
        try
        {
            switch (e.Key)
            {
                case Key.Escape:
                    e.Handled = true;
                    Close();
                    break;
                case Key.Enter:
                    e.Handled = true;
                    Enter((Keyboard.Modifiers & ModifierKeys.Control) != 0);
                    break;
                case Key.Up or Key.Down:
                    if (_model.MoveList(e.Key == Key.Up ? -1 : 1))
                    {
                        e.Handled = true;
                        Refresh();
                    }

                    break;
                case Key.System when (Keyboard.Modifiers & ModifierKeys.Alt) != 0
                                     && e.SystemKey is >= Key.A and <= Key.Z:
                    if (_model.Alt(e.SystemKey.ToString()))
                    {
                        e.Handled = true;
                        Close();
                    }

                    break;
                case Key.Tab:
                    e.Handled = true;
                    if (_model.Cycle((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1))
                        Refresh();
                    break;
            }
        }
        catch (Exception ex)
        {
            Logger.Error("NameBoxWindow/key", ex);
        }
    }

    private int _lastIndex = -1;

    private void Enter(bool alternate)
    {
        var text = _name.Text;
        switch (_model.Commit(text, alternate))
        {
            case NameBoxOutcome.Close:
                Close();
                break;
            case NameBoxOutcome.Reseed:
                _name.Text = _model.Seed;
                Refresh();
                _name.Focus();
                _name.SelectAll();
                break;
            default:
                Refresh();
                break;
        }
    }

    private void OnModelChanged()
    {
        if (Dispatcher.CheckAccess())
            Refresh();
        else
            Dispatcher.BeginInvoke(new Action(Refresh));
    }

    private static Style DimStyle()
    {
        var style = Theme.Options.Look.IsClassic
            ? new Style(typeof(ListBoxItem))
            : new Style(typeof(ListBoxItem), LookFrame.RowStyle);
        if (!Theme.Options.Look.IsClassic)
            style.Setters.Add(new Setter(PaddingProperty, new Thickness(8, 2, 4, 2)));
        var dim = new DataTrigger { Binding = new System.Windows.Data.Binding(nameof(NameBoxListItem.Dim)), Value = true };
        dim.Setters.Add(new Setter(ForegroundProperty, Of(ThemeKeys.Faint)));
        style.Triggers.Add(dim);
        return style;
    }

    private void Refresh()
    {
        if (_closing)
            return;
        var view = _model.View(_name.Text);
        _header.Text = _model.Header;
        Title = "Lambda Boss — " + _model.Header;
        Set(_reference, view.Reference);
        Set(_warning, view.Warning);
        Set(_error, view.Error);
        // Nothing typed yet is no mistake.
        _error.Foreground = Theme.Options.On && _name.Text.Trim().Length == 0 ? Of(ThemeKeys.Muted) : Bad;
        _note.Foreground = Theme.Options.On && view.Replaces ? Amber : Of(ThemeKeys.Muted);
        Set(_note, view.Note);
        _footer.Text = view.Footer;
        _footer.Visibility = Visibility.Visible;
        if (view.ListItems is { } items)
        {
            _list.ItemsSource = items;
            _list.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _list.SelectedIndex = view.ListIndex;
            _lastIndex = view.ListIndex;
            if (view.ListIndex >= 0)
                _list.ScrollIntoView(_list.SelectedItem);
        }
        else
            _list.Visibility = Visibility.Collapsed;
    }

    private static void Set(TextBlock block, string? text)
    {
        block.Text = text ?? "";
        block.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    ///     From Excel's thread: shows the box on the window thread at <paramref name="cell" />
    ///     (screen pixels; centred on Excel when null).
    /// </summary>
    public static void Show(IntPtr excelHwnd, NativeMethods.Rect? cell, INameBoxModel model) =>
        ShowLambdaPopupCommand.InvokeOnWindowThread(d =>
            d.BeginInvoke(new Action(() =>
            {
                try
                {
                    _current?.Close();
                    var w = new NameBoxWindow(excelHwnd, model);
                    _current = w;
                    var hwnd = new WindowInteropHelper(w).EnsureHandle();
                    Place(hwnd, excelHwnd, cell);
                    // Placed again once it has its height (WPF sizes to content on first render).
                    w.ContentRendered += (_, _) => Place(hwnd, excelHwnd, cell);
                    // The list comes and goes: keep the box on screen as its height changes.
                    w.SizeChanged += (_, _) => Place(hwnd, excelHwnd, cell);
                    // Being moved and sized while it first draws can leave it black but for the text box
                    // until the next key, so it is drawn once more when all that is over.
                    w.ContentRendered += (_, _) => w.Dispatcher.BeginInvoke(
                        System.Windows.Threading.DispatcherPriority.ContextIdle,
                        new Action(() => RedrawWindow(hwnd, IntPtr.Zero, IntPtr.Zero, RdwInvalidate | RdwAllChildren)));
                    w.Show();
                    w._shown = true;
                    w.TakeFocus();
                    w.EnsureFocus();
                }
                catch (Exception ex)
                {
                    Logger.Error("NameBoxWindow", ex);
                }
            })));

    private static void Place(IntPtr hwnd, IntPtr excelHwnd, NativeMethods.Rect? cell)
    {
        if (excelHwnd == IntPtr.Zero)
            return;
        if (cell is { } c)
            WindowPositioner.PlaceAtCell(excelHwnd, hwnd, c);
        else
            WindowPositioner.CenterOnExcel(excelHwnd, hwnd);
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private const uint RdwInvalidate = 0x1, RdwAllChildren = 0x80;

    [DllImport("user32.dll")]
    private static extern bool RedrawWindow(IntPtr hWnd, IntPtr rect, IntPtr region, uint flags);
}
