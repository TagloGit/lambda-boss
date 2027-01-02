using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

using LambdaBoss.Common;
using LambdaBoss.FormulaBar.Editor;
using LambdaBoss.FormulaBar.Evaluation;
using LambdaBoss.FormulaBar.Folds;
using LambdaBoss.FormulaBar.Results;

namespace LambdaBoss.FormulaBar.Debugger;

/// <summary>
///     The debugger panel under the editor (spec 0023, #15–#17), toggled with Ctrl+Shift+G; in the
///     floating window it sits inside it. Tabs:
///     <list type="bullet">
///         <item>Steps: the Steps table of the fold at the caret, the current step highlighted; a click sets k; a breakpoint ("first step where …", "first error").</item>
///         <item>Watches: expressions read in the stepped body at the current steps, per cell for the session.</item>
///         <item>Variables: the LET names and LAMBDA parameters in scope at the caret, at the current steps.</item>
///         <item>Errors: where the formula's error starts (error origin), and the fold's first error step.</item>
///     </list>
///     Plain on purpose. Window thread only.
/// </summary>
internal sealed class DebuggerPanel : Border
{
    private const int CaretDelayMs = 250;
    private const double LeastHeight = 90;

    // The height the user dragged it to, for the session.
    private static double _height = FormulaBarTheme.PanelHeight;

    private readonly FormulaBarDebugger _owner;
    private readonly TabControl _tabs = new() { Padding = new Thickness(2) };
    private readonly TabItem _stepsTab;
    private readonly TabItem _watchesTab;
    private readonly TabItem _variablesTab;
    private readonly TabItem _errorsTab;
    private readonly DispatcherTimer _caretTimer;
    private readonly StackPanel _banner = new StackPanel { Visibility = Visibility.Collapsed }
        .Paint(Panel.BackgroundProperty, nameof(FormulaBarTheme.CurrentLine));
    private string? _bannerText;
    private bool _bannerAsks;
    private string? _asking;

    // Steps
    private readonly TextBlock _stepsTitle = Line();
    private readonly TextBlock _stepsStatus = Line(muted: true);
    private readonly ListView _stepsList = new ListView()
        .Paint(Control.FontFamilyProperty, nameof(FormulaBarTheme.Font)).Paint(Control.FontSizeProperty, nameof(FormulaBarTheme.SmallFontSize));
    private readonly Style _rowStyle = new(typeof(ListViewItem));
    private readonly TextBox _condition = Input();
    private readonly TextBlock _breakStatus = Line(muted: true);
    private Fold? _stepsFold;
    private string? _stepsKey;
    private int _stepsGeneration;

    // Watches
    private readonly TextBox _watchInput = Input();
    private readonly StackPanel _watchRows = new();
    private readonly TextBlock _watchStatus = Line(muted: true);
    private readonly Dictionary<SourceCell, List<string>> _watches = new();
    private int _watchGeneration;
    private string? _watchKey;

    // Variables
    private readonly StackPanel _variableRows = new();
    private readonly TextBlock _variableStatus = Line(muted: true);
    private int _variableGeneration;
    private string? _variableKey;

    // Errors
    private readonly StackPanel _originRows = new();
    private readonly TextBlock _originStatus = Line(muted: true);
    private readonly TextBlock _foldErrorStatus = Line(muted: true);
    private readonly Button _foldErrorJump;
    private CancellationTokenSource? _originSearch;
    private string? _foldErrorKey;
    private int _foldErrorGeneration;
    private int? _foldErrorStep;
    private Fold? _foldErrorFold;

    public DebuggerPanel(FormulaBarDebugger owner)
    {
        _owner = owner;
        Visibility = Visibility.Collapsed;
        Height = _height; // a fixed height: the docked overlay measures its extras unbounded
        this.Paint(BackgroundProperty, nameof(FormulaBarTheme.CardBackground)).Paint(BorderBrushProperty, nameof(FormulaBarTheme.ReadOnlyBorder));
        BorderThickness = new Thickness(0, 1, 0, 0);

        _caretTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(CaretDelayMs) };
        _caretTimer.Tick += (_, _) =>
        {
            _caretTimer.Stop();
            Refresh();
        };

        _stepsTab = new TabItem { Header = "Steps", Content = BuildSteps() };
        _watchesTab = new TabItem { Header = "Watches", Content = BuildWatches() };
        _variablesTab = new TabItem { Header = "Variables", Content = BuildVariables() };
        _foldErrorJump = SmallButton("Jump", "Set the fold's step to its first error", () =>
        {
            if (_foldErrorFold is { } f && _foldErrorStep is { } k)
                _owner.Step(f, StepMove.To, k);
        });
        _errorsTab = new TabItem { Header = "Errors", Content = BuildErrors() };
        _tabs.Items.Add(_stepsTab);
        _tabs.Items.Add(_watchesTab);
        _tabs.Items.Add(_variablesTab);
        _tabs.Items.Add(_errorsTab);
        _tabs.Focusable = false;
        foreach (TabItem tab in _tabs.Items)
        {
            // A click picks the tab and leaves the keyboard in the formula.
            tab.Focusable = false;
            tab.PreviewMouseLeftButtonDown += (_, e) =>
            {
                // Clicks in the tab's content come through here too: it is the tab's logical child.
                if (e.OriginalSource is not System.Windows.Media.Visual v || !tab.IsAncestorOf(v))
                    return;
                tab.IsSelected = true;
                e.Handled = true;
            };
        }

        _tabs.SelectionChanged += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, _tabs))
                Refresh();
        };

        var close = SmallButton("✕", "Close the debugger (Ctrl+Shift+G)", () => _owner.TogglePanel());
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.VerticalAlignment = VerticalAlignment.Top;
        var handle = new Thumb { Height = 5, Cursor = Cursors.SizeNS, Focusable = false, Opacity = 0.01, ToolTip = "Drag to resize" };
        handle.DragDelta += (_, e) =>
        {
            Height = _height = Math.Max(LeastHeight, Height + e.VerticalChange);
            _owner.Overlay.RequestLayout();
        };
        var grid = new Grid();
        grid.Children.Add(_tabs);
        grid.Children.Add(close);
        var dock = new DockPanel();
        DockPanel.SetDock(_banner, Dock.Top);
        DockPanel.SetDock(handle, Dock.Bottom);
        dock.Children.Add(_banner);
        dock.Children.Add(handle);
        dock.Children.Add(grid);
        Child = dock;
        FormulaBarTheme.Attach(this, controls: true, changed: DressRows);
        DressRows();
    }

    /// <summary>The panel waits for the user to agree to lose Excel's undo list (F9, or its link).</summary>
    public bool IsAsking => IsOpen && (_asking is not null || _owner.NeedsConfirm is not null);

    /// <summary>The banner with that question is on screen, so F9 answers it.</summary>
    public bool ShowsQuestion => IsAsking && _bannerAsks;

    /// <summary>Forgets what was evaluated, so the next refresh does it again.</summary>
    public void Forget()
    {
        _asking = null;
        _stepsKey = null;
        _watchKey = null;
        _variableKey = null;
        _foldErrorKey = null;
    }

    /// <summary>A result that wasn't read because it would clear the undo list: the banner asks. True then.</summary>
    private bool Asks(EvalResult result)
    {
        if (!result.NeedsConfirm)
            return false;
        _asking = result.Refusal;
        UpdateBanner();
        return true;
    }

    /// <summary>The line over the tabs: why nothing is read, and the link that reads it.</summary>
    private void UpdateBanner()
    {
        var (text, link) =
            !_owner.IsLive ? ("", "Debug this cell (Ctrl+Shift+G)")
            : IsAsking ? ("Stepping writes to a hidden sheet, which clears Excel's undo list. ", _owner.Overlay.IsEditing ? "Go ahead (F9)" : "Go ahead")
            : _owner.Gate.IsSlow && !_owner.IsSettled ? ("Not read again: the last evaluation was slow. ", "Read now")
            : ("", "");
        _bannerAsks = _owner.IsLive && IsAsking;
        if (text + link == _bannerText)
            return;
        _bannerText = text + link;
        _banner.Children.Clear();
        _banner.Visibility = link.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (link.Length == 0)
            return;
        var row = new WrapPanel { Margin = new Thickness(4, 1, 24, 1) };
        var line = Line();
        line.Text = text;
        row.Children.Add(line);
        row.Children.Add(ResultCard.Link(link, "", link, () =>
        {
            if (_owner.IsLive)
                _owner.GoAhead();
            else
                _owner.OpenPanel(true);
        }));
        _banner.Children.Add(row);
    }

    public bool IsOpen => Visibility == Visibility.Visible;

    public void SetOpen(bool open)
    {
        Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (!open)
            CancelOriginSearch();
        Refresh();
    }

    // ------------------------------------------------------------ from the controller

    /// <summary>The caret moved: refresh after a pause (the fold or scope at the caret may differ).</summary>
    public void CaretMoved()
    {
        if (!IsOpen || !_owner.IsLive)
            return;
        _caretTimer.Stop();
        _caretTimer.Start();
    }

    /// <summary>A step changed: highlight it at once (the evaluations follow on <see cref="Refresh" />).</summary>
    public void StepChanged()
    {
        if (IsOpen && _tabs.SelectedItem == _stepsTab)
            HighlightStep();
    }

    /// <summary>The switch went off: no more evaluations from here.</summary>
    public void Shutdown()
    {
        _caretTimer.Stop();
        CancelOriginSearch();
        _stepsGeneration++;
        _watchGeneration++;
        _variableGeneration++;
        _foldErrorGeneration++;
    }

    /// <summary>Another cell: its watches, nothing of the last cell's.</summary>
    public void SourceChanged()
    {
        CancelOriginSearch();
        Forget();
        _stepsFold = null;
        ClearStepsTable();
        _originRows.Children.Clear();
        _originStatus.Text = "";
        Refresh();
    }

    /// <summary>Brings the open tab up to date with the text, the caret and the steps.</summary>
    public void Refresh()
    {
        if (!IsOpen)
            return;
        // Open on another cell (the selection moved): nothing is evaluated until asked.
        var live = _owner.IsLive;
        UpdateBanner();
        _tabs.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        if (!live || _owner.NeedsConfirm is not null || (_owner.Gate.IsSlow && !_owner.IsSettled))
            return;
        try
        {
            if (_tabs.SelectedItem == _stepsTab)
                RefreshSteps();
            else if (_tabs.SelectedItem == _watchesTab)
                RefreshWatches();
            else if (_tabs.SelectedItem == _variablesTab)
                RefreshVariables();
            else if (_tabs.SelectedItem == _errorsTab)
                RefreshFoldError();
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/debugger refresh", ex);
        }
    }

    /// <summary>The fold the panel is about: the one at the caret, else the one last stepped.</summary>
    private Fold? CurrentFold() =>
        !_owner.IsCurrent ? null : _owner.State.FoldAt(_owner.Overlay.CaretOffset) ?? _owner.ActiveFold;

    private string FoldName(Fold fold) =>
        $"{fold.Kind.ToString().ToUpperInvariant()}({string.Join(", ", fold.Parameters.Select(p => p.Name))})";

    /// <summary>The fold's outer steps, for telling one Steps computation from another.</summary>
    private string StepsKeyOf(Fold fold) =>
        _owner.State.Formula + "\u0001" + _owner.State.KeyOf(fold) + "\u0001"
        + string.Join(",", fold.Chain().Where(f => !ReferenceEquals(f, fold)).Select(f => _owner.State.K(f)));

    // ------------------------------------------------------------ Steps (#15)

    private UIElement BuildSteps()
    {
        _stepsList.SelectionMode = SelectionMode.Single;
        VirtualizingPanel.SetIsVirtualizing(_stepsList, true);
        ScrollViewer.SetCanContentScroll(_stepsList, true);
        _stepsList.Focusable = false;
        _rowStyle.Setters.Add(new Setter(FocusableProperty, false));
        _rowStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        _rowStyle.Setters.Add(new Setter(MinHeightProperty, 0.0));
        // A click steps there; the keyboard stays in the formula (so no selection by focus).
        _stepsList.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (_stepsFold is { } fold
                && ItemsControl.ContainerFromElement(_stepsList, e.OriginalSource as DependencyObject) is ListViewItem row
                && _stepsList.ItemContainerGenerator.IndexFromContainer(row) is var index and >= 0)
                _owner.Step(fold, StepMove.To, index + 1);
        };

        var run = SmallButton("Go", "Jump to the first step where the condition holds (Enter)", () => RunBreakpoint(false));
        var firstError = SmallButton("First error", "Jump to the first step whose result is an error", () => RunBreakpoint(true));
        System.Windows.Automation.AutomationProperties.SetAutomationId(_condition, "StepCondition");
        System.Windows.Automation.AutomationProperties.SetAutomationId(_watchInput, "NewWatch");
        _condition.Width = 170;
        OnEnter(_condition, () => RunBreakpoint(false));
        var label = Line(muted: true);
        label.Text = "First step where";
        label.VerticalAlignment = VerticalAlignment.Center;
        _stepsTitle.VerticalAlignment = VerticalAlignment.Center;
        _stepsTitle.Margin = new Thickness(2, 1, 12, 1);

        var top = new StackPanel();
        var row1 = new WrapPanel();
        foreach (var part in new UIElement[] { _stepsTitle, label, _condition, run, firstError, _breakStatus })
            row1.Children.Add(part);
        top.Children.Add(row1);
        top.Children.Add(_stepsStatus);
        var dock = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        dock.Children.Add(top);
        dock.Children.Add(_stepsList);
        return dock;
    }

    private void DressRows() => _stepsList.ItemContainerStyle = FormulaBarTheme.Styles?["Bar.StepRow"] as Style ?? _rowStyle;

    /// <summary>Enter in a box acts and gives the keyboard back to the formula; Esc only gives it back.</summary>
    private void OnEnter(TextBox box, Action act) => box.PreviewKeyDown += (_, e) =>
    {
        if (e.Key is not (Key.Enter or Key.Escape))
            return;
        e.Handled = true;
        if (e.Key == Key.Enter)
            act();
        if (_owner.Overlay.IsEditing)
            Keyboard.Focus(_owner.Overlay.Editor.TextArea);
        else
            _owner.Overlay.ReturnFocusToExcel();
    };

    private async void RefreshSteps()
    {
        var fold = CurrentFold();
        if (fold is null || _owner.ContextFor(fold) is not { } ctx)
        {
            _stepsFold = null;
            _stepsKey = null;
            _stepsGeneration++;
            ClearStepsTable();
            SetText(_breakStatus, "");
            _stepsTitle.Text = "Put the caret in a LAMBDA passed to REDUCE, SCAN, MAP, BYROW, BYCOL or MAKEARRAY.";
            SetText(_stepsStatus, "");
            return;
        }

        _stepsFold = fold;
        _stepsTitle.Text = FoldName(fold) + StepText(fold);
        var names = FoldStepper.StepsHeaders(fold);
        _condition.ToolTip = $"An Excel condition over {string.Join(", ", names)}, e.g. result>100."
                             + (fold.Kind is FoldKind.Reduce or FoldKind.Scan && fold.Parameters.Count > 0
                                 ? $" {fold.Parameters[0].Name} is the value going into the step."
                                 : "");

        var key = StepsKeyOf(fold);
        if (key == _stepsKey)
        {
            // Shown, or being computed: don't start a second one for the same fold and steps.
            HighlightStep();
            return;
        }

        _stepsKey = key;
        var generation = ++_stepsGeneration;
        ClearStepsTable();
        SetText(_stepsStatus, "evaluating…");
        try
        {
            var table = await _owner.Stepper(() => generation == _stepsGeneration).StepsAsync(fold, ctx);
            if (generation != _stepsGeneration)
                return; // stale: another fold, steps or text since
            if (Asks(table.Result))
            {
                SetText(_stepsStatus, "");
                return;
            }

            if (table.Refusal is { } why)
            {
                SetText(_stepsStatus, why);
                return;
            }

            SetColumns(table.Headers);
            var rows = new List<string[]>();
            for (var r = 0; r < table.Rows.Count; r++)
            {
                var cells = new string[table.Headers.Count + 1];
                cells[0] = (r + 1).ToString(CultureInfo.InvariantCulture);
                for (var c = 0; c < table.Headers.Count; c++)
                    cells[c + 1] = c < table.Rows[r].Count ? Cell(table.Rows[r][c]) : "";
                rows.Add(cells);
            }

            _stepsList.ItemsSource = rows;
            SetText(_stepsStatus, table.IsCapped ? $"The first {FoldStepper.MaxSteps:N0} steps." : "");
            HighlightStep();
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/steps table", ex);
            if (generation == _stepsGeneration)
            {
                SetText(_stepsStatus, "The steps table failed: " + ex.Message);
                _stepsKey = null;
            }
        }
    }

    private string StepText(Fold fold) =>
        _owner.State.IsSteppable(fold)
            ? $": step {_owner.State.K(fold).ToString(CultureInfo.InvariantCulture)} / {_owner.State.Count(fold)!.Value.ToString(CultureInfo.InvariantCulture)}"
            : _owner.State.Refusal(fold) is { } why ? " (not stepped: " + why + ")" : "";

    /// <summary>No rows and no column headers (another fold's headers would read as this one's).</summary>
    private void ClearStepsTable()
    {
        _stepsList.ItemsSource = null;
        _stepsList.View = null;
    }

    private void SetColumns(IReadOnlyList<string> headers)
    {
        var view = new GridView();
        view.Columns.Add(new GridViewColumn { Header = "step", DisplayMemberBinding = new Binding("[0]") });
        for (var i = 0; i < headers.Count; i++)
            view.Columns.Add(new GridViewColumn
            {
                Header = headers[i],
                DisplayMemberBinding = new Binding("[" + (i + 1).ToString(CultureInfo.InvariantCulture) + "]")
            });
        _stepsList.View = view;
    }

    /// <summary>Selects the current step's row without stepping again.</summary>
    private void HighlightStep()
    {
        if (_stepsFold is not { } fold || _stepsList.ItemsSource is not List<string[]> rows)
            return;
        _stepsTitle.Text = FoldName(fold) + StepText(fold);
        var index = _owner.State.K(fold) - 1;
        _stepsList.SelectedIndex = index < rows.Count ? index : -1;
        if (index < rows.Count)
            _stepsList.ScrollIntoView(rows[index]);
    }

    private async void RunBreakpoint(bool firstError)
    {
        if (_stepsFold is not { } fold || _owner.ContextFor(fold) is not { } ctx)
        {
            SetText(_breakStatus, "Put the caret in a fold's LAMBDA first.");
            return;
        }

        StepCondition condition;
        if (firstError)
            condition = StepCondition.Error;
        else
        {
            var expression = _condition.Text.Trim();
            if (expression.Length == 0)
            {
                SetText(_breakStatus, "Write a condition, e.g. result>100.");
                return;
            }

            if (FoldStepper.ConditionRefusal(fold, expression) is { } why)
            {
                SetText(_breakStatus, why);
                return;
            }

            condition = StepCondition.Where(expression);
        }

        SetText(_breakStatus, "searching…");
        var startedAt = StepsKeyOf(fold);
        try
        {
            var found = await _owner.Stepper().FirstStepResultAsync(fold, condition, ctx);
            var k = FoldStepper.AsInt(found);
            if (Asks(found))
            {
                SetText(_breakStatus, "");
                return;
            }

            if (!ReferenceEquals(fold, _stepsFold) || StepsKeyOf(fold) != startedAt)
            {
                // The text or an outer step changed meanwhile: that step belongs to the old one.
                SetText(_breakStatus, "The steps changed while searching: search again.");
                return;
            }
            if (k is null)
            {
                SetText(_breakStatus, found.Refusal is { } refusal ? refusal
                    : found.IsError && found.ErrorText != "#N/A" ? "The steps couldn't be read: " + found.ErrorText
                    : firstError
                    ? "No step's result is an error."
                    : "No step matches.");
                return;
            }

            SetText(_breakStatus, $"Step {k.Value.ToString(CultureInfo.InvariantCulture)}.");
            _owner.Step(fold, StepMove.To, k.Value);
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/breakpoint", ex);
            SetText(_breakStatus, "The search failed: " + ex.Message);
        }
    }

    // ------------------------------------------------------------ Watches (#16)

    private UIElement BuildWatches()
    {
        var add = SmallButton("+ Watch", "Watch this expression", () => AddWatch(_watchInput.Text));
        var addSelection = SmallButton("+ Watch selection", "Watch the text selected in the editor", () =>
        {
            var editor = _owner.Overlay.Editor;
            AddWatch(editor.SelectionLength > 0 ? editor.SelectedText : _watchInput.Text);
        });
        _watchInput.ToolTip = "An expression read in the stepped LAMBDA's body, e.g. acc*2";
        OnEnter(_watchInput, () => AddWatch(_watchInput.Text));
        var row = new DockPanel();
        DockPanel.SetDock(addSelection, Dock.Right);
        DockPanel.SetDock(add, Dock.Right);
        row.Children.Add(addSelection);
        row.Children.Add(add);
        row.Children.Add(_watchInput);

        var dock = new DockPanel();
        var top = new StackPanel();
        top.Children.Add(row);
        top.Children.Add(_watchStatus);
        DockPanel.SetDock(top, Dock.Top);
        dock.Children.Add(top);
        dock.Children.Add(Scroll(_watchRows));
        return dock;
    }

    private List<string> CurrentWatches()
    {
        if (_owner.Overlay.Source is not { } source)
            return new List<string>();
        if (!_watches.TryGetValue(source, out var list))
            _watches[source] = list = new List<string>();
        return list;
    }

    private void AddWatch(string? expression)
    {
        var text = (expression ?? "").Trim().TrimStart('=').Trim();
        if (text.Length == 0 || _owner.Overlay.Source is null)
            return;
        var list = CurrentWatches();
        if (!list.Contains(text))
            list.Add(text);
        _watchInput.Text = "";
        RefreshWatches();
    }

    private async void RefreshWatches()
    {
        var list = CurrentWatches().ToList();
        if (list.Count == 0)
        {
            _watchGeneration++;
            _watchKey = null;
            _watchRows.Children.Clear();
            _watchStatus.Text = "Select an expression in the editor and press \"+ Watch selection\", or type one.";
            return;
        }

        var fold = CurrentFold();
        var ctx = fold is not null && _owner.State.IsSteppable(fold) ? _owner.ContextFor(fold) : _owner.EmptyContext();
        if (ctx is null || !_owner.IsCurrent)
            return;
        var key = ContextKey(ctx) + "\u0001" + string.Join("\u0002", list);
        if (key == _watchKey)
            return; // shown, or being evaluated
        _watchKey = key;
        var generation = ++_watchGeneration;
        _watchStatus.Text = fold is not null && _owner.State.IsSteppable(fold)
            ? "In " + FoldName(fold) + StepText(fold)
            : "In the whole formula";
        try
        {
            // In no fold, read where the formula ends: all its LET names are in scope.
            TextSpan? scope = ctx.Steps.Count > 0 ? null : FoldStepper.WatchScope(ctx.Formula, new TextSpan(0, ctx.Formula.Length));
            var results = await EvaluateEach(list, ctx, scope, () => generation == _watchGeneration);
            if (results is null)
                return;
            _watchRows.Children.Clear();
            for (var i = 0; i < list.Count; i++)
            {
                var expression = list[i];
                _watchRows.Children.Add(ValueRow(expression, results[i], () =>
                {
                    CurrentWatches().Remove(expression);
                    RefreshWatches();
                }));
            }
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/watches", ex);
            if (generation == _watchGeneration)
                _watchKey = null;
        }
    }

    // ------------------------------------------------------------ Variables (#15)

    private UIElement BuildVariables()
    {
        var dock = new DockPanel();
        DockPanel.SetDock(_variableStatus, Dock.Top);
        dock.Children.Add(_variableStatus);
        dock.Children.Add(Scroll(_variableRows));
        return dock;
    }

    private async void RefreshVariables()
    {
        if (!_owner.IsCurrent)
            return;
        var at = ScopeVariables.At(_owner.State.Formula, _owner.Overlay.CaretOffset);
        if (at.Scope is not { } scope || at.Names.Count == 0)
        {
            _variableGeneration++;
            _variableKey = null;
            _variableRows.Children.Clear();
            _variableStatus.Text = "Put the caret inside a LET or a LAMBDA's body.";
            return;
        }

        var fold = _owner.State.SteppedFoldFor(scope.Start, scope.End);
        var ctx = fold is not null ? _owner.ContextFor(fold) : _owner.EmptyContext();
        if (ctx is null)
            return;
        // One run per scope and steps: a held arrow or a repeated refresh doesn't queue it again.
        var key = ContextKey(ctx) + "\u0001" + scope.Start.ToString(CultureInfo.InvariantCulture) + ","
                  + scope.End.ToString(CultureInfo.InvariantCulture);
        if (key == _variableKey)
            return;
        _variableKey = key;
        var generation = ++_variableGeneration;
        _variableStatus.Text = (fold is not null ? "At " + FoldName(fold) + StepText(fold) + ". " : "")
                               + (at.Names.Count >= ScopeVariables.MaxNames ? $"The innermost {ScopeVariables.MaxNames}." : "");
        try
        {
            var names = at.Names.Select(n => n.Name).ToList();
            var results = await EvaluateEach(names, ctx, scope, () => generation == _variableGeneration);
            if (results is null)
                return;
            _variableRows.Children.Clear();
            for (var i = 0; i < names.Count; i++)
                _variableRows.Children.Add(ValueRow(names[i] + (at.Names[i].IsParameter ? " (parameter)" : ""), results[i], null));
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/variables", ex);
            if (generation == _variableGeneration)
                _variableKey = null;
        }
    }

    /// <summary>
    ///     Evaluates the expressions one at a time, stopping as soon as <paramref name="current" />
    ///     says a newer run took over (so a stale run queues at most one more evaluation); null then.
    /// </summary>
    private async Task<List<EvalResult>?> EvaluateEach(IReadOnlyList<string> expressions, FoldContext ctx,
        TextSpan? scope, Func<bool> current)
    {
        var results = new List<EvalResult>();
        foreach (var expression in expressions)
        {
            if (!current() || !_owner.IsLive)
                return null;
            var one = await _owner.Stepper(current).WatchAsync(new[] { expression }, ctx, scope);
            if (Asks(one[0]))
                return null;
            results.Add(one[0]);
        }

        return current() ? results : null;
    }

    /// <summary>A context's text and steps, for telling one run from another.</summary>
    private static string ContextKey(FoldContext ctx) =>
        ctx.Formula + "\u0001" + string.Join(",", ctx.Steps.Select(s => s.K.ToString(CultureInfo.InvariantCulture)));

    // ------------------------------------------------------------ Errors (#17)

    private UIElement BuildErrors()
    {
        var find = SmallButton("Find where the formula's error starts", "Evaluate the formula's parts to find the innermost ones giving its error",
            FindOrigins);
        find.HorizontalAlignment = HorizontalAlignment.Left;
        var foldRow = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        DockPanel.SetDock(_foldErrorJump, Dock.Right);
        _foldErrorJump.Visibility = Visibility.Collapsed;
        foldRow.Children.Add(_foldErrorJump);
        foldRow.Children.Add(_foldErrorStatus);

        var stack = new StackPanel();
        stack.Children.Add(find);
        stack.Children.Add(_originStatus);
        stack.Children.Add(_originRows);
        stack.Children.Add(foldRow);
        return Scroll(stack);
    }

    private void CancelOriginSearch()
    {
        _originSearch?.Cancel();
        _originSearch?.Dispose();
        _originSearch = null;
    }

    /// <summary>Error origin (the results PR's engine): the innermost expressions giving the formula's error.</summary>
    private async void FindOrigins()
    {
        if (_owner.Overlay.Source is not { } source)
            return;
        CancelOriginSearch();
        var search = _originSearch = new CancellationTokenSource();
        var text = _owner.Overlay.Text;
        _originRows.Children.Clear();
        _originStatus.Text = "searching…";
        try
        {
            EvalResult? asks = null; // a part not read: without it the origin may be wrong
            var report = await ErrorOriginFinder.FindAsync(text, async (s, e) =>
                {
                    var part = await _owner.Gate.SpanAsync(text, s, e, source, EvalAsk.Automatic, () => !search.IsCancellationRequested);
                    if (part.NeedsConfirm)
                        asks = part;
                    return part;
                },
                cancel: search.Token);
            if (_originSearch != search)
                return;
            _originSearch = null;
            search.Dispose();
            if (asks is not null && Asks(asks))
                _originStatus.Text = "Go ahead above, then search again.";
            else if (report.Refusal is not null)
                _originStatus.Text = report.Refusal;
            else if (report.Error is null)
                _originStatus.Text = "The formula's result isn't an error.";
            else
            {
                _originStatus.Text = $"{report.Error}: {report.Origins.Count.ToString(CultureInfo.InvariantCulture)} place(s), "
                                     + $"{report.Evaluations.ToString(CultureInfo.InvariantCulture)} evaluations"
                                     + (report.InsideLambda ? ". Inside a LAMBDA: step it (Steps tab, First error)." : ".");
                foreach (var origin in report.Origins)
                {
                    var o = origin;
                    var link = ResultCard.Link($"{ResultTargets.Shorten(o.Expression, 70)} → {report.Error}",
                        "Select it in the editor", "Select origin", () =>
                        {
                            if (_owner.Overlay.Text == text && o.End <= text.Length)
                                _owner.Overlay.Editor.Select(o.Start, o.End - o.Start);
                        });
                    _originRows.Children.Add(link);
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/debugger error origin", ex);
            _originStatus.Text = "The search failed: " + ex.Message;
        }
    }

    /// <summary>The fold at the caret's first error step, with a jump button.</summary>
    private async void RefreshFoldError()
    {
        var fold = CurrentFold();
        if (fold is null || _owner.ContextFor(fold) is not { } ctx)
        {
            _foldErrorKey = null;
            _foldErrorGeneration++;
            _foldErrorStatus.Text = "Put the caret in a fold's LAMBDA to find its first error step.";
            _foldErrorJump.Visibility = Visibility.Collapsed;
            return;
        }

        var key = StepsKeyOf(fold);
        if (key == _foldErrorKey)
            return;
        _foldErrorKey = key;
        var generation = ++_foldErrorGeneration;
        _foldErrorFold = fold;
        _foldErrorStep = null;
        _foldErrorJump.Visibility = Visibility.Collapsed;
        _foldErrorStatus.Text = FoldName(fold) + ": looking for the first error step…";
        try
        {
            var found = await _owner.Stepper(() => generation == _foldErrorGeneration).FirstStepResultAsync(fold, StepCondition.Error, ctx);
            if (generation != _foldErrorGeneration || Asks(found))
                return;
            var k = FoldStepper.AsInt(found);
            _foldErrorStep = k;
            _foldErrorStatus.Text = found.Refusal is { } why ? FoldName(fold) + ": " + why
                : k is null && found.IsError && found.ErrorText != "#N/A" ? FoldName(fold) + ": the steps couldn't be read: " + found.ErrorText
                : k is null
                ? FoldName(fold) + ": no step's result is an error."
                : $"{FoldName(fold)}: the first error is at step {k.Value.ToString(CultureInfo.InvariantCulture)}.";
            _foldErrorJump.Visibility = k is null || !_owner.State.IsSteppable(fold) ? Visibility.Collapsed : Visibility.Visible;
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/fold error", ex);
            _foldErrorKey = null;
        }
    }

    // ------------------------------------------------------------ helpers

    /// <summary>A row: a name or expression, its value on one line, and an optional ✕.</summary>
    private static UIElement ValueRow(string name, EvalResult result, Action? remove)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 1) };
        if (remove is not null)
        {
            var x = SmallButton("✕", "Remove this watch", remove);
            DockPanel.SetDock(x, Dock.Right);
            row.Children.Add(x);
        }

        var label = new TextBlock
        {
            Text = ResultTargets.Shorten(name, 40),
            ToolTip = name,
            Width = 190,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        Code(label, nameof(FormulaBarTheme.PanelText));
        DockPanel.SetDock(label, Dock.Left);
        row.Children.Add(label);

        if (result.FromAddIn is { } functions)
        {
            var hint = Line(muted: true);
            hint.Text = "from another add-in";
            hint.ToolTip = ResultCard.AddInHint(functions);
            DockPanel.SetDock(hint, Dock.Right);
            row.Children.Add(hint);
        }

        var full = ValueText.Line(result, max: 2000);
        var value = new TextBlock
        {
            Text = ValueText.Line(result),
            ToolTip = full,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontStyle = result.IsRefused ? FontStyles.Italic : FontStyles.Normal,
            VerticalAlignment = VerticalAlignment.Center
        };
        Code(value, result.IsRefused ? nameof(FormulaBarTheme.CardMuted) : result.IsError ? nameof(FormulaBarTheme.CardError) : nameof(FormulaBarTheme.PanelText));
        row.Children.Add(value);
        return row;
    }

    private static void Code(TextBlock text, string colour) => text
        .Paint(TextBlock.FontFamilyProperty, nameof(FormulaBarTheme.Font))
        .Paint(TextBlock.FontSizeProperty, nameof(FormulaBarTheme.SmallFontSize))
        .Paint(TextBlock.ForegroundProperty, colour);

    private static void SetText(TextBlock line, string text)
    {
        line.Text = text;
        line.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>A Steps table cell's text.</summary>
    internal static string Cell(object? value) => value switch
    {
        // A text that reads as a number is marked, so "12" isn't taken for 12.
        string t when double.TryParse(t, NumberStyles.Any, CultureInfo.InvariantCulture, out _) => ValueText.Literal(t),
        _ => ValueText.Show(value)
    };

    private static ScrollViewer Scroll(UIElement content) => new()
    {
        Content = content,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
    };

    private static TextBlock Line(bool muted = false) => new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 1, 2, 1)
        }.Paint(TextBlock.FontSizeProperty, nameof(FormulaBarTheme.SmallFontSize))
        .Paint(TextBlock.ForegroundProperty, muted ? nameof(FormulaBarTheme.CardMuted) : nameof(FormulaBarTheme.PanelText));

    private static TextBox Input() => new TextBox
    {
        Margin = new Thickness(2, 1, 2, 1),
        VerticalContentAlignment = VerticalAlignment.Center
    }.Paint(Control.FontFamilyProperty, nameof(FormulaBarTheme.Font)).Paint(Control.FontSizeProperty, nameof(FormulaBarTheme.SmallFontSize))
        .Paint(TextBoxBase.SelectionOpacityProperty, nameof(FormulaBarTheme.BoxSelection));

    private static Button SmallButton(string text, string tip, Action onClick)
    {
        var button = new Button
        {
            Content = text,
            ToolTip = tip,
            Padding = new Thickness(6, 0, 6, 0),
            Margin = new Thickness(2, 1, 2, 1),
            Focusable = false
        }.Paint(Control.FontSizeProperty, nameof(FormulaBarTheme.SmallFontSize));
        button.Click += (_, _) => onClick();
        return button;
    }
}
