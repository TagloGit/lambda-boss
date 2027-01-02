using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

using LambdaBoss.UI.Theming;

namespace LambdaBoss.UI;

/// <summary>
///     The <c>/State</c> dialog (spec 0015): the variables by name, the form (LET step or a fold)
///     and the step's name, with a live preview of the cell and of the named LAMBDA. Excel's thread
///     waits on this window, so everything it needs about the workbook is handed in.
/// </summary>
public partial class StateWindow
{
    private const string LetStepLabel = "LET step (unfolded)";

    private readonly StateEngine _engine;
    private readonly Func<string, string?> _refersTo;
    private readonly Func<StateFoldKind, string> _callName;
    private readonly List<RowBox> _rows = new();
    private readonly List<StateFoldKind> _folds = new();
    private readonly bool _loaded;

    // The ticks as the dialog opened: while they stand, the answer is left as the cell has it
    // (a key with no row to tick, Tim's own spacing).
    private readonly List<string> _openedAnswer;
    private readonly bool _openedAnswerLet;
    private readonly string? _cell;

    // Body lines already carried, and those a new row can carry by name (spec 0018 addendum).
    private readonly IReadOnlyList<string> _carried;
    private readonly IReadOnlyList<string> _candidates;

    public StateWindow(
        StateEngine engine,
        IReadOnlyList<StateFoldKind> libraryFolds,
        Func<string, string?> refersTo,
        Func<StateFoldKind, string> callName,
        string? note,
        string? cell = null)
    {
        Theme.Attach(this);
        InitializeComponent();
        Ui.SetKey(SaveButton, EnterGoesOn ? "Ctrl+Enter" : "Enter");
        Ui.ReadableWhenOff(SaveButton);
        Ui.SetKey(CancelButton, "Esc");
        Ui.SetPlaceholder(NameBox, "Blank keeps it in the cell");
        var (preview, _) = FormulaView.Over(PreviewBox, ThemeKeys.SizeBody, ThemeKeys.GapBlockSmall);
        _preview = preview;
        var layout = _layout = new DialogLayout(new DialogParts
        {
            Title = "State",
            Root = Root,
            Lead = new FrameworkElement[] { HeaderText },
            EditLabel = EditLabel,
            Edit = EditFrame,
            Extras = new FrameworkElement[] { OptionsPanel, MessageText },
            Result = preview,
            Footer = Footer,
            Grows = true,
            OneColumn = true
        });
        LookFrame.Attach(this, "state", l => LookFrame.DialogSize(l, hasResult: l != LookLayout.Panes), l =>
        {
            layout.Arrange(l);
            ArrangeOptions(l == LookLayout.Classic);
        });
        _cell = cell;

        _engine = engine;
        _refersTo = refersTo;
        _callName = callName;
        _carried = engine.CarriedKeys;
        _candidates = engine.CarryCandidates;

        HeaderText.Text = StateEngines.Describe(engine) + (note == null ? "" : " " + note);

        // The answer's variables come first, in its order (spec 0018); then the rest in state order.
        var answer = engine.Answer;
        var rows = engine.Rows.Select((r, i) => (Row: r, State: i,
                At: answer.ToList().FindIndex(k => string.Equals(k, r.Key, StringComparison.OrdinalIgnoreCase))))
            .OrderBy(r => r.At < 0 ? answer.Count + r.State : r.At)
            .ToList();
        foreach (var (row, state, at) in rows) AddRow(row, state, at >= 0);
        EnsureBlankRow();

        var folds = new List<StateFoldKind> { StateFoldKind.Reduce, StateFoldKind.Scan };
        folds.AddRange(libraryFolds);
        if (engine.Fold != null && !folds.Any(f => Same(f, engine.Fold))) folds.Add(engine.Fold);

        FormBox.Items.Add(new ComboBoxItem { Content = LetStepLabel, Tag = null });
        foreach (var fold in folds)
        {
            var label = fold.IsNative ? fold.Name : $"{fold.Name}  ({string.Join(", ", fold.StepParameters)})";
            FormBox.Items.Add(new ComboBoxItem { Content = label, Tag = fold });
        }

        _folds.AddRange(folds);

        var debugKeys = engine.DebugKeys;
        if (debugKeys.Count > 0)
        {
            DebugText.Text = "Debug outputs, not state variables: " + string.Join(", ", debugKeys) + ".";
            DebugText.Visibility = Visibility.Visible;
        }

        FormBox.SelectedIndex = engine.Fold == null
            ? 0
            : 1 + folds.FindIndex(f => Same(f, engine.Fold));
        NameBox.Text = engine.StepName ?? "";
        DebugBox.IsChecked = engine.IsDebug;
        GuardBox.IsChecked = engine.IsGuarded;
        AnswerLetBox.IsChecked = engine.AnswerAsLet;
        _openedAnswer = AnswerKeys();
        _openedAnswerLet = engine.AnswerAsLet;

        _loaded = true;
        Refresh();

        Loaded += (_, _) =>
        {
            var blank = _rows.First(r => r.OriginalKey == null && r.Name.Text.Length == 0).Name;
            blank.Focus();
        };
    }

    /// <summary>The change as saved. Null when the dialog was cancelled.</summary>
    public StateEngineChange? Change { get; private set; }

    private StateFoldKind? SelectedFold => (FormBox.SelectedItem as ComboBoxItem)?.Tag as StateFoldKind;

    // The rows go to the engine in state order (new ones last, as typed); the answer is the
    // ticked rows top to bottom, by the names they now have.
    private StateEngineChange CurrentChange() => new(
        _rows.OrderBy(r => r.State).Select(r => r.ToRow()).ToList(),
        SelectedFold,
        NameBox.Text.Trim().Length == 0 ? null : NameBox.Text.Trim(),
        DebugBox.IsChecked == true,
        AnswerChanged() ? AnswerKeys() : AnswerFormChanged() ? _engine.Answer : null,
        GuardBox.IsChecked == true,
        AnswerFormChanged() ? AnswerLetBox.IsChecked == true : null);

    private bool AnswerChanged() => !AnswerKeys().SequenceEqual(_openedAnswer, StringComparer.OrdinalIgnoreCase);

    private bool AnswerFormChanged() => (AnswerLetBox.IsChecked == true) != _openedAnswerLet;

    private readonly FrameworkElement _preview;
    private readonly DialogLayout _layout;

    /// <summary>Enter after a name goes to the next one (a choice in Settings); Ctrl+Enter still saves.</summary>
    private static bool EnterGoesOn => Theme.Options.On && Settings.Current.StateEnter == "next";

    // To the name above or below, or from a new name to the next.
    private bool GoToName(int by)
    {
        var to = _rows.FindIndex(r => r.Name.IsKeyboardFocusWithin) + by;
        if (to < 0 || to >= _rows.Count)
            return false;
        _rows[to].Name.Focus();
        _rows[to].Name.BringIntoView();
        return true;
    }

    private string? _classicKeys;
    private Style? _classicBoxes;

    /// <summary>
    ///     In the other looks the options take two lines: on one, the Name box is left about 40 wide
    ///     and shows four letters. The keys line says the keys and no more.
    /// </summary>
    private void ArrangeOptions(bool classic)
    {
        _classicKeys ??= KeysText.Text;
        _classicBoxes ??= (Style)Resources[typeof(TextBox)];
        Resources[typeof(TextBox)] = classic ? _classicBoxes : LookFrame.TextBoxStyle;
        KeysText.Text = classic
            ? _classicKeys
            : (EnterGoesOn ? "Enter next name · " : "") + "↑↓ names · with Alt: A answer, ↑↓ order, D debug, G guard, L LET names";
        OptionsPanel.RowDefinitions.Clear();
        OptionsPanel.ColumnDefinitions[1].Width = classic ? new GridLength(200) : new GridLength(1, GridUnitType.Star);
        var boxes = new[] { DebugBox, GuardBox, AnswerLetBox };
        if (classic)
        {
            for (var i = 0; i < boxes.Length; i++)
            {
                Grid.SetRow(boxes[i], 0);
                Grid.SetColumn(boxes[i], 4 + i);
                Grid.SetColumnSpan(boxes[i], 1);
                boxes[i].Margin = new Thickness(16, 0, 0, 0);
                boxes[i].HorizontalAlignment = HorizontalAlignment.Stretch;
            }

            return;
        }

        OptionsPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        OptionsPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var i = 0; i < boxes.Length; i++)
        {
            Grid.SetRow(boxes[i], 1);
            Grid.SetColumn(boxes[i], 1);
            Grid.SetColumnSpan(boxes[i], 3);
            boxes[i].Margin = new Thickness(new[] { 0, 90, 180 }[i] * Theme.Options.TextScale, 10, 0, 0);
            boxes[i].HorizontalAlignment = HorizontalAlignment.Left;
        }
    }

    private List<string> AnswerKeys() =>
        _rows.Where(r => r.Answer.IsChecked == true && r.Name.Text.Trim().Length > 0)
            .Select(r => r.Name.Text.Trim())
            .ToList();

    private static bool Same(StateFoldKind a, StateFoldKind b) =>
        string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);

    private int _nextNewRow = int.MaxValue / 2;

    private void AddRow(StateEditRow row, int? state = null, bool answer = false)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });

        // Ticked: part of the answer; its number is its place in the answer (spec 0018).
        var tick = new CheckBox
        {
            IsChecked = answer,
            IsTabStop = false,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "In the answer (Alt+A). Alt+Up/Down sets its place."
        };
        tick.SetResourceReference(ForegroundProperty, ThemeKeys.Heading);
        tick.Checked += Answer_Changed;
        tick.Unchecked += Answer_Changed;
        grid.Children.Add(tick);

        var name = new TextBox { Text = row.Key };
        ShowCarried(name, row.OriginalKey != null
            ? _carried.Contains(row.OriginalKey, StringComparer.OrdinalIgnoreCase)
            : IsCandidate(row.Key));
        name.TextChanged += Field_TextChanged;
        name.TextChanged += (_, _) => ShowCarried(name, row.OriginalKey != null
            ? _carried.Contains(row.OriginalKey, StringComparer.OrdinalIgnoreCase)
            : IsCandidate(name.Text));
        var cell = new Grid();
        cell.Children.Add(name);
        if (row.OriginalKey == null && _candidates.Count > 0) AddCarryHint(cell, name);
        Grid.SetColumn(cell, 1);
        grid.Children.Add(cell);

        if (row.OriginalKey != null)
        {
            var remove = new Button
            {
                Content = "✕",
                Margin = new Thickness(6, 0, 0, 0),
                Padding = new Thickness(1),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                IsTabStop = false,
                ToolTip = $"Remove {row.OriginalKey}"
            };
            remove.SetResourceReference(ForegroundProperty, ThemeKeys.Muted);
            remove.Click += (_, _) => name.Text = "";
            Grid.SetColumn(remove, 2);
            grid.Children.Add(remove);
        }

        RowsPanel.Children.Add(grid);
        _rows.Add(new RowBox(row.OriginalKey, name, tick, grid, state ?? _nextNewRow++));
    }

    // The carry hint sits in the new-variable row itself, so it is in view while Tim types (it
    // used to sit under the rows and scroll away). Grey, right-aligned, not clickable; it goes
    // once the typed text is no longer the start of a candidate's name.
    private void AddCarryHint(Grid cell, TextBox name)
    {
        var sentence = "Body lines you can carry (type the name in a new row): " + string.Join(", ", _candidates) + ".";

        var hint = new TextBlock
        {
            Text = "carry: " + string.Join(", ", _candidates),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsHitTestVisible = false
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.Muted);
        hint.SetResourceReference(TextBlock.FontSizeProperty, ThemeKeys.SizeSmall);
        cell.Children.Add(hint);

        void Update()
        {
            var typed = name.Text.Trim();
            if (!IsCandidate(typed)) name.ToolTip = sentence; // ShowCarried clears it on each keystroke
            var show = typed.Length == 0
                || (!IsCandidate(typed)
                    && _candidates.Any(c => c.StartsWith(typed, StringComparison.OrdinalIgnoreCase)));
            hint.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        name.TextChanged += (_, _) => Update();
        Update();
    }

    private bool IsCandidate(string text) =>
        _candidates.Contains(text.Trim(), StringComparer.OrdinalIgnoreCase);

    // A carried row reads in italic: worked out each step, only its last value kept.
    private static void ShowCarried(TextBox name, bool carried)
    {
        name.FontStyle = carried ? FontStyles.Italic : FontStyles.Normal;
        name.ToolTip = carried ? "Carried: worked out each step; its last value is kept in the state." : null;
    }

    private void Answer_Changed(object sender, RoutedEventArgs e) => Refresh();

    // A row Tim can tick or move: a variable, or a new one he has typed.
    private static bool IsReal(RowBox row) => row.OriginalKey != null || row.Name.Text.Length > 0;

    /// <summary>Alt+Up and Alt+Down move the focused row; the ticked rows' order is the answer's.</summary>
    private void MoveFocusedRow(int by)
    {
        var at = _rows.FindIndex(r => r.Name.IsKeyboardFocusWithin);
        var to = at + by;
        if (at < 0 || to < 0 || to >= _rows.Count || !IsReal(_rows[at]) || !IsReal(_rows[to])) return;

        var row = _rows[at];
        _rows.RemoveAt(at);
        _rows.Insert(to, row);
        RowsPanel.Children.Remove(row.Grid);
        RowsPanel.Children.Insert(to, row.Grid);
        row.Name.Focus();
        Refresh();
    }

    // Alt+Up/Down and Alt+A act on a variable row only: elsewhere (the Form box) they keep their own meaning.
    private bool RowHasFocus() => _rows.Any(r => r.Name.IsKeyboardFocusWithin);

    private void ToggleFocusedAnswer()
    {
        var row = _rows.FirstOrDefault(r => r.Name.IsKeyboardFocusWithin);
        if (row != null && IsReal(row)) row.Answer.IsChecked = row.Answer.IsChecked != true;
    }

    private void EnsureBlankRow()
    {
        var last = _rows.LastOrDefault();
        if (last == null || last.OriginalKey != null || last.Name.Text.Length > 0)
            AddRow(new StateEditRow(null, "", ""));
    }

    private void Refresh()
    {
        if (!_loaded) return;

        var place = 0;
        foreach (var row in _rows)
            row.Answer.Content = row.Answer.IsChecked == true && row.Name.Text.Trim().Length > 0 ? (++place).ToString(CultureInfo.InvariantCulture) : "";

        var result = StateEngines.Apply(_engine, CurrentChange(), _refersTo, _callName, StateAnswerMade.Shared.For(_cell)); // a preview: records nothing

        var preview = result.Formula ?? "";
        if (result.Definition != null)
            preview += $"\n\n{result.DefinitionName} =\n{result.Definition[1..]}";
        // Half-typed, the last formula that worked stays, faded, rather than blink away.
        var keep = Theme.Options.On && preview.Length == 0 && PreviewBox.Text.Length > 0;
        _preview.Opacity = keep ? 0.45 : 1;
        if (!keep)
            PreviewBox.Text = preview.Replace("\n", Environment.NewLine);
        SaveButton.IsEnabled = result.Formula != null;

        var lines = new List<string>();
        if (result.Error != null) lines.Add(result.Error);
        lines.AddRange(result.Blockers);
        lines.AddRange(result.Notes);
        if (Theme.Options.On && result.Error == null && AnswerLetBox.IsChecked == true && AnswerKeys().Count == 0)
            lines.Add("LET names writes out the answer, so tick the variables it should have (Alt+A).");

        var dropping = _engine.IsDebug && DebugBox.IsChecked != true && _engine.DebugKeys.Count > 0;
        DebugText.Text = "Debug outputs, not state variables: " + string.Join(", ", _engine.DebugKeys)
            + (dropping ? ". Save drops them." : ".");

        MessageText.Text = string.Join(Environment.NewLine, lines);
        MessageText.SetResourceReference(TextBlock.ForegroundProperty, result.Error == null ? ThemeKeys.Warning
            // Nothing typed yet is no mistake.
            : Theme.Options.On && _rows.All(r => r.Name.Text.Trim().Length == 0) ? ThemeKeys.Muted
            : ThemeKeys.Error);
        MessageText.Visibility = lines.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Field_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_loaded) return;
        var rows = _rows.Count;
        EnsureBlankRow();
        Refresh();
        if (_rows.Count != rows && Theme.Options.On)
        {
            _layout.Balance();
            // With room for every row again, the first ones come back into view.
            _rows.FirstOrDefault(r => r.Name.IsKeyboardFocusWithin)?.Name.BringIntoView();
        }
    }

    private void Form_SelectionChanged(object sender, SelectionChangedEventArgs e) => Refresh();

    // Turning debug on or off switches the form to its twin (REDUCE and SCAN, REDUCEUNTIL and
    // SCANUNTIL, ...) so one click does the whole job; the Form box can still be changed after.
    private void Debug_Changed(object sender, RoutedEventArgs e)
    {
        if (!_loaded) return;

        // On: the SCAN twin. Off: only when the dialog opened in debug form does the fold go back
        // to its REDUCE twin; otherwise back to the form it opened with (a plain SCAN stays a SCAN).
        var on = DebugBox.IsChecked == true;
        StateFoldKind? target = null;
        if (SelectedFold is { } current)
        {
            if (on || _engine.IsDebug)
                target = StateDebug.Twin(current, _folds, on);
            else if (_engine.Fold != null
                && StateDebug.Twin(_engine.Fold, _folds, toScan: true) is { } scan && Same(current, scan))
                target = _engine.Fold;
        }

        var at = target == null ? -1 : _folds.FindIndex(f => Same(f, target));
        if (at >= 0)
        {
            FormBox.SelectedIndex = 1 + at;
            return;
        }

        Refresh();
    }

    private void Guard_Changed(object sender, RoutedEventArgs e) => Refresh();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CancelButton_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (IsToggleDebugKey(e))
        {
            // Alt+D (spec 0017): flip Debug and save in one press. Debug_Changed has switched the
            // form and refreshed the preview by the time IsChecked returns.
            DebugBox.IsChecked = DebugBox.IsChecked != true;
            if (SaveButton.IsEnabled)
                SaveButton_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (IsToggleGuardKey(e.Key, e.SystemKey, Keyboard.Modifiers))
        {
            // Alt+G (spec 0015, "Guard toggle"): flip Guard and save in one press, as Alt+D does Debug.
            GuardBox.IsChecked = GuardBox.IsChecked != true;
            if (SaveButton.IsEnabled)
                SaveButton_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (IsAnswerLetKey(e.Key, e.SystemKey, Keyboard.Modifiers))
        {
            // Alt+L: LET names for the answer. Toggles only; the preview shows the result.
            AnswerLetBox.IsChecked = AnswerLetBox.IsChecked != true;
            e.Handled = true;
        }
        else if (MoveRowKey(e.Key, e.SystemKey, Keyboard.Modifiers) is { } by && RowHasFocus())
        {
            MoveFocusedRow(by);
            e.Handled = true;
        }
        else if (IsAnswerKey(e.Key, e.SystemKey, Keyboard.Modifiers) && RowHasFocus())
        {
            ToggleFocusedAnswer();
            e.Handled = true;
        }
        else if (Theme.Options.On && e.Key is (Key.Up or Key.Down) && Keyboard.Modifiers == ModifierKeys.None && RowHasFocus())
        {
            GoToName(e.Key == Key.Up ? -1 : 1);
            e.Handled = true;
        }
        else if (EnterGoesOn && e.Key == Key.Enter && RowKeys.IsHeld())
        {
            // Held a little long, it would save from the next, empty row.
            e.Handled = true;
        }
        else if (EnterGoesOn && e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None
                 && _rows.Any(r => r.Name.Text.Trim().Length > 0 && r.Name.IsKeyboardFocusWithin))
        {
            GoToName(1);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && SaveButton.IsEnabled && !CancelButton.IsKeyboardFocused && !FormBox.IsDropDownOpen)
        {
            SaveButton_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    /// <summary>Alt+D, the Debug box's access key: WPF reports Alt combinations as Key.System.</summary>
    internal static bool IsToggleDebugKey(Key key, Key systemKey, ModifierKeys modifiers) =>
        key == Key.System && systemKey == Key.D && modifiers == ModifierKeys.Alt;

    /// <summary>Alt+G, the Guard box's access key.</summary>
    internal static bool IsToggleGuardKey(Key key, Key systemKey, ModifierKeys modifiers) =>
        key == Key.System && systemKey == Key.G && modifiers == ModifierKeys.Alt;

    /// <summary>Alt+Up moves the focused row up (-1), Alt+Down down (+1): the move-line keys of code editors.</summary>
    internal static int? MoveRowKey(Key key, Key systemKey, ModifierKeys modifiers) =>
        key != Key.System || modifiers != ModifierKeys.Alt ? null
        : systemKey == Key.Up ? -1
        : systemKey == Key.Down ? 1
        : null;

    /// <summary>Alt+A ticks or unticks the focused row for the answer.</summary>
    internal static bool IsAnswerKey(Key key, Key systemKey, ModifierKeys modifiers) =>
        key == Key.System && systemKey == Key.A && modifiers == ModifierKeys.Alt;

    /// <summary>Alt+L, the LET names box's access key.</summary>
    internal static bool IsAnswerLetKey(Key key, Key systemKey, ModifierKeys modifiers) =>
        key == Key.System && systemKey == Key.L && modifiers == ModifierKeys.Alt;

    private static bool IsToggleDebugKey(KeyEventArgs e) =>
        IsToggleDebugKey(e.Key, e.SystemKey, Keyboard.Modifiers);

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        Change = CurrentChange();
        DialogResult = true;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private sealed record RowBox(string? OriginalKey, TextBox Name, CheckBox Answer, Grid Grid, int State)
    {
        public StateEditRow ToRow() => new(OriginalKey, Name.Text, "");
    }
}
