using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

using LambdaBoss.UI.Theming;

namespace LambdaBoss.UI;

/// <summary>
///     Display of a <see cref="GatherResult" /> with the Include checkbox
///     column (PR 10), the role toggle (PR 11), and live-editable binding
///     names (PR 12). Toggling Include or Role calls back into
///     <see cref="GatherEngine.Recompute" /> via <see cref="_recompute" />
///     and rebuilds the row list: re-included rows return as the engine
///     surfaces them, explicitly-excluded rows are kept visible (greyed
///     out, checkbox off) so the user can re-tick them, and rows the
///     engine no longer surfaces because their only path ran through a
///     cell the user demoted or excluded appear in a separate "Orphaned"
///     section beneath the active bindings (issue #157, mirrors the
///     excluded-row pattern). Editing a name takes a different path:
///     <see cref="RecomputeForNameOnly" /> runs the engine but updates
///     each existing VM's <see cref="GatherRowVm.Rhs" /> in place rather
///     than rebuilding the row list, so the focused TextBox keeps its
///     caret position while the user types — and it is debounced
///     (<see cref="_previewDebounce" />) so a typing burst costs one
///     engine run rather than one per character. Role overrides persist
///     across rebuilds via <see cref="_roleOverrides" /> and name
///     overrides via <see cref="_nameOverrides" />, so the user's
///     choices stay in effect through subsequent unrelated toggles.
///     Names are validated live: invalid (non-canonical, or already a name in the workbook)
///     names disable the Save button and freeze the preview at the
///     last valid state. Save returns the synthesised LET text from
///     the latest valid result so the caller writes that back to the
///     sink.
/// </summary>
public partial class GatherWindow
{
    private const string DefaultStatusText =
        "Save writes the LET into the sink cell · Esc to cancel";

    private string IdleStatus => Theme.Words(DefaultStatusText, $"Save writes the LET into {SavedTarget.A1Address}");

    /// <summary>
    ///     How long typing has to pause before the LET preview re-renders.
    ///     Long enough that a normal typing burst produces one engine run
    ///     instead of one per character, short enough to still read as
    ///     live feedback when the user stops.
    /// </summary>
    private static readonly TimeSpan PreviewDebounceDelay =
        TimeSpan.FromMilliseconds(300);

    /// <summary>With look and feel on: the cells are remembered now, so a run no longer waits for Excel.</summary>
    private static readonly TimeSpan PreviewSoon = TimeSpan.FromMilliseconds(120);

    // Snapshots of explicitly-excluded rows so they can re-appear in the
    // visible list after a Recompute (which only returns included
    // bindings). Stored as plain BindingRow data — no VM subscriptions to
    // manage across rebuilds. Re-checking removes the entry; the engine's
    // result is the source of truth for re-included rows.
    private readonly Dictionary<FormulaRef, BindingRow> _excluded = [];

    // Name overrides — what the user has typed into the editable Name
    // column (PR 12). The engine consumes only valid entries (dialog-
    // side validation gates pass-through), but the dictionary itself
    // mirrors the TextBox state including any in-progress invalid edit;
    // a rebuild reads the dict to seed the new VM's Name regardless of
    // validity, so the user's typed text survives unrelated Include or
    // Role toggles. An empty string is removed instead of stored: an
    // empty override is meaningless to the engine (no name = no
    // binding), and persisting it would muddle the "this row has been
    // user-edited" signal.
    private readonly Dictionary<FormulaRef, string> _nameOverrides = [];

    private readonly ObservableCollection<GatherRowVm> _orphans = [];

    // Debounce for the preview re-render behind live name editing. The
    // Name TextBox binds with UpdateSourceTrigger=PropertyChanged, so the
    // box itself, the override dictionary and the red-border validation
    // all still update on every keystroke — but
    // <see cref="RecomputeForNameOnly" /> re-runs the entire precedent
    // walk against live Excel COM (a formula read plus a spill probe per
    // cell, out-of-process), which is far too slow to do per character
    // and made typing in the rename column visibly lag. The expensive
    // half now runs once the user pauses. Every read of the recomputed
    // state flushes first (see <see cref="SaveButton_Click" />,
    // <see cref="NameTextBox_LostFocus" />) so nothing observes a name
    // the preview hasn't caught up with.
    private readonly DebouncedAction _previewDebounce;

    // Orphan tracker: precedents that fell out of the active list because
    // their only path ran through a cell the user demoted or excluded.
    // Surfaced in the Orphaned section below the bindings list and
    // removed when the user reverses the causing action — re-includes
    // an excluded cell, or promotes a demoted one back to a step.
    private readonly OrphanedRowTracker _orphanTracker = new();

    private readonly Func<IReadOnlyList<RowState>, GatherResult?> _recompute;

    // Role overrides persist across rebuilds: when the user demotes B1 to
    // input, that choice survives an unrelated checkbox toggle on A1
    // (which would otherwise re-run the engine without the override and
    // restore B1 to its natural classification). The dialog re-injects
    // overrides into every Recompute so the engine sees a consistent
    // view of user intent.
    private readonly Dictionary<FormulaRef, BindingRole> _roleOverrides = [];

    // #579: each row's role and name before its role was first changed. The role
    // anchors the order Alt+I goes round; the name stays on a hardcoded row, which
    // would otherwise be renumbered (step_1 to input_2).
    private readonly Dictionary<FormulaRef, (BindingRole Role, string Name)> _firstSeen = [];

    private readonly ObservableCollection<GatherRowVm> _rows = [];

    private GatherResult _result;

    // Spec 0019 (gather-next). Off: none of this exists, and the dialog is as it was.
    private readonly bool _gatherNext;
    private readonly Func<string, string?> _resolveExistingRefersTo;

    // Issue #470: how many columns right of the start cell the result is written
    // (Alt+Right / Alt+Left), and what the add-in read about those cells. Index
    // offset - 1; null with the switch off. The first target steps over the start
    // cell's own spill.
    private readonly IReadOnlyList<SinkCellInfo>? _sinkTargets;
    private readonly int _firstSinkOffset;
    private int _sinkOffset;

    // Why the first bad row name can't be used, or null when all are fine, as last
    // computed — Save needs it again when only the Lambda name changes.
    private string? _rowNameProblem;

    // Reentrancy guard: rebuilding the row list during a Recompute fires
    // INotifyPropertyChanged on each VM, which would re-enter the change
    // handler and trigger another Recompute. The guard short-circuits the
    // nested calls so a single user toggle yields exactly one Recompute.
    private bool _suppressRecompute;

    public GatherWindow(
        GatherResult initial,
        Func<IReadOnlyList<RowState>, GatherResult?> recompute,
        bool gatherNext = false,
        Func<string, string?>? resolveExistingRefersTo = null,
        IReadOnlyList<SinkCellInfo>? sinkTargets = null,
        int firstSinkOffset = 1,
        Func<FormulaRef, string?>? valueOf = null)
    {
        _valueOf = valueOf;
        Theme.Attach(this, onChanged: OnThemeChanged);
        InitializeComponent();
        Ui.SetKey(SaveButton, "Ctrl+Enter");
        Ui.ReadableWhenOff(SaveButton);
        Ui.SetKey(CancelButton, "Esc");
        RowKeys.Attach(BindingsList, LambdaNameBox);
        RowKeys.EnterPresses(LambdaNameBox, SaveButton, () => LambdaNameStatus.Visibility == Visibility.Visible);
        Ui.SetPlaceholder(LambdaNameBox, "Leave empty for a LET, or name a LAMBDA");
        var (original, _) = FormulaView.Over(OriginalFormulaText);
        var (_, preview) = FormulaView.Over(PreviewText);
        var layout = new DialogLayout(new DialogParts
        {
            Title = "Gather",
            Root = Root,
            Lead = new FrameworkElement[] { LeadPanel },
            Context = new (FrameworkElement, FrameworkElement, bool)[]
            {
                (SinkLabel, SinkPanel, true), (OriginalLabel, original, false)
            },
            EditLabel = EditLabel,
            Edit = EditPanel,
            Extras = new FrameworkElement[] { OrphansSection },
            Result = ResultPanel,
            Footer = Footer,
            Status = StatusText,
            Frames = new[] { EditFrame },
            Capped = new FrameworkElement[] { EditFrame },
            CanShowFormula = true
        });
        LookFrame.Attach(this, "gather", l => LookFrame.DialogSize(l), l =>
        {
            layout.Arrange(l);
            ArrangeHints(l);
        });
        _result = initial;
        _recompute = recompute;
        _gatherNext = gatherNext;
        _resolveExistingRefersTo = resolveExistingRefersTo ?? (_ => null);
        _sinkTargets = gatherNext ? sinkTargets ?? Array.Empty<SinkCellInfo>() : null;
        _firstSinkOffset = Math.Max(1, firstSinkOffset);
        _previewDebounce = new DebouncedAction(Theme.Options.On ? PreviewSoon : PreviewDebounceDelay, RecomputeForNameOnly);

        WalkHintText.Text = BuildWalkHint(initial);
        SinkAddressText.Text = initial.Sink.A1Address;
        OriginalFormulaText.Text = initial.OriginalFormula;
        PreviewText.Text = initial.SynthesisedLet;

        BuildRowsFromBindings(initial.Bindings);
        BindingsList.ItemsSource = _rows;
        preview?.Follow(BindingsList, row => (row as GatherRowVm)?.Name);
        OrphansList.ItemsSource = _orphans;

        BindingsList.GotKeyboardFocus += (_, e) => ShowFormulaRows((e.NewFocus as FrameworkElement)?.DataContext as GatherRowVm);
        ShowFormulaRows();
        ReadNextValue();

        if (_gatherNext)
        {
            LambdaNamePanel.Visibility = Visibility.Visible;
            Loaded += (_, _) => LambdaNameBox.Focus();
        }

        ArrangeHints(Theme.Options.Look.Layout);
    }

    /// <summary>
    ///     Issue #470: the cell Save writes to. The start cell unless Alt+Right moved it;
    ///     then the start cell is left as it is.
    /// </summary>
    public CellRef SavedTarget => GatherSinkTarget.At(_result.Sink, _sinkOffset);

    /// <summary>
    ///     Populated on Save; null when cancelled. The LET to write into the sink or,
    ///     when a Lambda name was given, the call <c>=name(args)</c> to write there.
    /// </summary>
    public string? SavedFormula { get; private set; }

    /// <summary>
    ///     Spec 0019: the LAMBDA to register when Save was pressed with a Lambda name;
    ///     null for a plain LET save.
    /// </summary>
    public GatherLambda? SavedLambda { get; private set; }

    /// <summary>
    ///     #579: the LET behind the save when a row is hardcoded, else null. The command writes it
    ///     first and compares the result with the original's.
    /// </summary>
    public string? SavedLetToCheck { get; private set; }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        // A name typed within the debounce window hasn't reached the
        // engine yet — flush before reading _result so Save can never
        // commit a LET built from stale names.
        _previewDebounce.Flush();

        // Ctrl+Enter reaches here without going through the button, so a refused
        // row name or Lambda name has to be re-checked.
        if (!SaveButton.IsEnabled)
            return;

        if (_result.Bindings.Any(b => b.Role == BindingRole.Value))
            SavedLetToCheck = _result.SynthesisedLet;

        if (_gatherNext)
        {
            var lambdaName = CurrentLambdaName();
            if (lambdaName.Length > 0)
            {
                var lambda = BuildLambda(lambdaName);
                if (lambda == null)
                    return;
                SavedLambda = lambda;
                SavedFormula = lambda.Call;
                DialogResult = true;
                Close();
                return;
            }
        }

        SavedFormula = _result.SynthesisedLet;
        DialogResult = true;
        Close();
    }

    private string CurrentLambdaName() =>
        _gatherNext ? LambdaNameBox.Text.Trim() : "";

    private GatherLambda? BuildLambda(string lambdaName) =>
        _result.Body == null
            ? null
            : GatherLambdaBuilder.Build(lambdaName, _result.Bindings, _result.Body);

    private void LambdaNameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateSaveButtonEnabled(_rowNameProblem);
        RefreshPreview();
    }

    /// <summary>
    ///     The preview: the LET, or with a Lambda name typed the LAMBDA it registers and
    ///     the call that goes in the sink.
    /// </summary>
    private void RefreshPreview()
    {
        WritePreview();
        ShowFormulaRows();
    }

    private void WritePreview()
    {
        var lambdaName = CurrentLambdaName();
        if (lambdaName.Length > 0 && ExcelNameValidator.Validate(lambdaName).IsValid)
        {
            var lambda = BuildLambda(lambdaName);
            if (lambda != null)
            {
                PreviewText.Text = lambda.Formula + "\n\n" + Theme.Words("Sink", $"Written to {SavedTarget.A1Address}") + ": " + lambda.Call;
                return;
            }
        }

        PreviewText.Text = _result.SynthesisedLet;
    }

    /// <summary>
    ///     The Lambda name's state: null when it is empty or fine, else the message that
    ///     blocks Save. An existing LAMBDA of that name is overwritten, with a warning;
    ///     any other existing name is refused, as in /LET to LAMBDA.
    /// </summary>
    private (bool Ok, string? Message, bool IsWarning) EvaluateLambdaName() =>
        GatherLambdaBuilder.ValidateName(
            CurrentLambdaName(), _result.Bindings, _resolveExistingRefersTo);

    private bool _closed;

    // The rows and the messages take their brushes from code, so they are asked for them again.
    private void OnThemeChanged()
    {
        RefreshPreview();
        ReadNextValue();
        foreach (var row in BindingsList.Items.OfType<GatherRowVm>().Concat(OrphansList.Items.OfType<GatherRowVm>()))
            row.Restyle();
        UpdateSaveButtonEnabled(_rowNameProblem);
    }

    /// <summary>
    ///     The sink's keys sit in its label in the classic look. Elsewhere the label may be beside
    ///     the sink, so they go on the line above, and the list gets column headings.
    /// </summary>
    private void ArrangeHints(LookLayout layout)
    {
        var classic = layout == LookLayout.Classic;
        EditLabel.Text = classic ? "Bindings" : "Names";
        SinkLabel.Text = classic ? "Sink" : "Writes to";
        if (!classic)
            LambdaNameBox.ToolTip = "Leave empty to write the LET. A name makes a LAMBDA and writes a call to it.";
        OrphansNote.Text = classic
            ? "Orphaned (re-include or promote a row above to bring them back)"
            : "Not used any more: tick or switch back the row above that left them out";
        // It is there to read, not to type in, so elsewhere it doesn't look like a box.
        if (classic)
            SinkAddressText.SetResourceReference(TextBlock.BackgroundProperty, ThemeKeys.Field);
        else
            SinkAddressText.Background = null;
        ColumnHeads.Visibility = layout is LookLayout.Form or LookLayout.Panes && !Theme.Options.InFormula ? Visibility.Visible : Visibility.Collapsed;
        _tableRow ??= BindingsList.ItemTemplate;
        var rows = Theme.Options.InFormula ? (DataTemplate)Resources["FormulaRow"] : _tableRow;
        if (!ReferenceEquals(BindingsList.ItemTemplate, rows))
            BindingsList.ItemTemplate = rows;
        // The frame arranges before the constructor has set the fields, and the constructor asks again.
        if (_result != null && !_gatherNext)
            WalkHintText.Text = classic ? BuildWalkHint(_result) : BuildPlainHint(_result);
        if (_result == null || !_gatherNext)
            return;
        const string keys = "Alt+\u2192 / Alt+\u2190 writes the result further right";
        SinkLabel.Text = classic ? $"Sink  ({keys})" : "Writes to";
        WalkHintText.TextWrapping = classic ? TextWrapping.NoWrap : TextWrapping.Wrap;
        WalkHintText.Text = classic ? BuildWalkHint(_result) : "\u2193 goes to the names \u00B7 Alt+\u2192 writes further right \u00B7 " + BuildPlainHint(_result);
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        SavedFormula = null;
        DialogResult = false;
        Close();
    }

    /// <summary>
    ///     Nothing reads the recomputed state after the dialog closes
    ///     (Save has already flushed; Cancel discards), so drop any
    ///     pending preview run rather than let the timer tick into a
    ///     closed window.
    /// </summary>
    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _previewDebounce.Cancel();
        base.OnClosed(e);
    }

    /// <summary>
    ///     Renders the header hint per spec 0005 §"Selection-restricted
    ///     walk". A free walk (single-cell selection, or a multi-selection
    ///     that happened to cover every walked cell) reads
    ///     <c>Walking N cells from &lt;addr&gt;</c>; a restriction that
    ///     actually narrowed the walk reads
    ///     <c>Walking M of N cells from &lt;addr&gt; — restricted by selection</c>.
    ///     The "M == N" case is treated as a free walk in the header even
    ///     when the selection was multi-cell, matching the issue's "behaves
    ///     like a free walk" wording — restricting and then happening to
    ///     cover everything is observationally indistinguishable from a
    ///     free walk and showing "N of N" reads as noise. The hint stays
    ///     stable across Include toggles — we anchor on the initial walk
    ///     so the user has one consistent reference point rather than a
    ///     count that drifts on every checkbox click.
    /// </summary>
    private static string BuildWalkHint(GatherResult result)
    {
        var addr = result.Sink.A1Address;
        var n = result.FreeWalkCount;
        var m = result.WalkedCount;
        if (m == n)
            return $"Walking {n} cells from {addr}";
        return $"Walking {m} of {n} cells from {addr} — restricted by selection";
    }

    private static string BuildPlainHint(GatherResult result)
    {
        var all = $"{result.FreeWalkCount} cell{(result.FreeWalkCount == 1 ? "" : "s")} behind {result.Sink.A1Address}";
        return result.WalkedCount == result.FreeWalkCount
            ? "Made from the " + all
            : $"Made from {result.WalkedCount} of the {all}, the ones you selected";
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Alt+key arrives as Key.System with the real key in SystemKey.
        if (_gatherNext
            && (Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt
            && HandleAltKey(e.Key == Key.System ? e.SystemKey : e.Key))
        {
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape)
        {
            CancelButton_Click(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter
            && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            SaveButton_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    /// <summary>
    ///     Spec 0019 §3 and §4. Alt+Up / Alt+Down move the focused input row among the
    ///     inputs (the order is the LAMBDA's parameter order); Alt+I moves the focused
    ///     row on to its next role (<see cref="GatherRoleCycle" />). True when the key was
    ///     one of these and the focused element is a row.
    /// </summary>
    private bool HandleAltKey(Key key)
    {
        if (key == Key.Left || key == Key.Right)
        {
            MoveSinkTarget(key == Key.Right ? 1 : -1);
            return true;
        }

        if (key != Key.Up && key != Key.Down && key != Key.I)
            return false;
        if ((Keyboard.FocusedElement as FrameworkElement)?.DataContext is not GatherRowVm vm
            || !_rows.Contains(vm))
            return false;

        if (key == Key.I)
        {
            if (vm.RoleToggleVisibility != Visibility.Visible || !vm.Include)
                return true;
            vm.IsStep = !vm.IsStep;
            FocusRowName(vm.Source);
            return true;
        }

        MoveInputRow(vm, key == Key.Up ? -1 : 1);
        return true;
    }

    /// <summary>
    ///     Issue #470: Alt+Right / Alt+Left move the cell the result is written to, one
    ///     column at a time, never left of the start cell.
    /// </summary>
    private void MoveSinkTarget(int delta)
    {
        var next = GatherSinkTarget.Move(_result.Sink, _sinkOffset, delta, _firstSinkOffset);
        if (_sinkTargets != null && next > _sinkTargets.Count)
            return;
        if (next == _sinkOffset)
            return;
        _sinkOffset = next;
        UpdateSaveButtonEnabled(_rowNameProblem);
        RefreshPreview();
    }

    /// <summary>
    ///     The target's check against the formula Save would write now: blocked when the
    ///     target is part of the calculation, a warning when it overwrites something.
    /// </summary>
    private SinkTargetCheck CheckSinkTarget()
    {
        if (_sinkOffset == 0 || _sinkTargets == null)
            return SinkTargetCheck.Fine;
        var formulas = new List<string> { _result.SynthesisedLet };
        var lambdaName = CurrentLambdaName();
        if (lambdaName.Length > 0 && ExcelNameValidator.Validate(lambdaName).IsValid)
        {
            var lambda = BuildLambda(lambdaName);
            if (lambda != null)
            {
                formulas.Add(lambda.Call);
                formulas.Add(lambda.Formula);
            }
        }

        return GatherSinkTarget.Check(
            _result.Sink, SavedTarget, _result.Bindings, formulas, _sinkTargets[_sinkOffset - 1]);
    }

    private void UpdateSinkDisplay(SinkTargetCheck check)
    {
        var start = _result.Sink.A1Address;
        SinkAddressText.Text = _sinkOffset == 0
            ? start
            : $"{SavedTarget.A1Address}   (written here; {start} is left as it is)";
        if (check.Message == null)
        {
            SinkTargetStatus.Visibility = Visibility.Collapsed;
            return;
        }

        SinkTargetStatus.Text = check.Message;
        SinkTargetStatus.Foreground = check.Blocked ? ErrorBrush : InfoBrush;
        SinkTargetStatus.Visibility = Visibility.Visible;
    }

    /// <summary>
    ///     A row that is a LAMBDA parameter: a plain included input (not a slice, an
    ///     inner-LET binding or an orphan).
    /// </summary>
    private static bool IsParameterRow(GatherRowVm vm) =>
        vm.Include && !vm.IsOrphan && !vm.IsExpansion && !vm.IsSlice
        && vm.RoleEnum == BindingRole.Input && !vm.IsStep;

    /// <summary>
    ///     Moves an input row past the next input row in <paramref name="delta" />'s
    ///     direction, then recomputes: the engine takes the input order from the order of
    ///     the rows it is given, and keeps each slice under its anchor.
    /// </summary>
    private void MoveInputRow(GatherRowVm vm, int delta)
    {
        if (!IsParameterRow(vm))
            return;
        var index = _rows.IndexOf(vm);
        var target = index + delta;
        while (target >= 0 && target < _rows.Count && !IsParameterRow(_rows[target]))
            target += delta;
        if (target < 0 || target >= _rows.Count)
            return;

        _rows.Move(index, target);
        Recompute(null);
        FocusRowName(vm.Source);
    }

    /// <summary>
    ///     The rebuild a role flip or a move triggers replaces every row, which drops
    ///     keyboard focus; put it back on the row's name box once the new rows are laid out.
    /// </summary>
    private void FocusRowName(FormulaRef source)
    {
        Dispatcher.BeginInvoke(
            new Action(() =>
            {
                BindingsList.UpdateLayout();
                foreach (var row in _rows)
                {
                    if (row.IsExpansion || !Equals(row.Source, source))
                        continue;
                    if (BindingsList.ItemContainerGenerator.ContainerFromItem(row) is DependencyObject container
                        && FindFirstTextBox(container) is { } box)
                    {
                        box.Focus();
                        // Focusing selects the whole name; a keyboard flip or move should
                        // leave the caret where typing continues.
                        box.Select(box.Text.Length, 0);
                    }
                    return;
                }
            }),
            System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private static TextBox? FindFirstTextBox(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is TextBox tb)
                return tb;
            var nested = FindFirstTextBox(child);
            if (nested != null)
                return nested;
        }

        return null;
    }

    /// <summary>
    ///     Selects the entire Name when the TextBox gains focus — covers
    ///     Tab navigation between rows so the user can immediately
    ///     overtype each name without backspacing. The mouse-click path
    ///     is hooked separately via
    ///     <see cref="NameTextBox_PreviewMouseLeftButtonDown" /> because
    ///     a click would otherwise position the caret and clear the
    ///     selection right after this handler ran.
    /// </summary>
    private void NameTextBox_GotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox tb)
            tb.SelectAll();
    }

    /// <summary>
    ///     First click into a TextBox that doesn't yet have keyboard
    ///     focus: hijack it to call <c>Focus()</c> ourselves and mark
    ///     the event handled, so the default click-to-position-caret
    ///     behavior never runs and the
    ///     <see cref="NameTextBox_GotFocus" /> SelectAll sticks.
    ///     Subsequent clicks (when the box already has focus) fall
    ///     through normally so the user can place the caret to edit
    ///     part of the name.
    /// </summary>
    private void NameTextBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not TextBox tb) return;
        if (tb.IsKeyboardFocusWithin) return;
        tb.Focus();
        e.Handled = true;
    }

    /// <summary>
    ///     Leaving a name box ends the typing burst, so render the preview
    ///     now instead of waiting out the rest of the debounce interval —
    ///     tabbing down the rename column keeps feeling immediate.
    /// </summary>
    private void NameTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        _previewDebounce.Flush();
    }

    private int PlaceIn(List<FormulaRef> before, FormulaRef source)
    {
        var at = before.IndexOf(source);
        for (var i = at + 1; at >= 0 && i < before.Count; i++)
            for (var row = 0; row < _rows.Count; row++)
                if (_rows[row].Source.Equals(before[i]))
                    return row;
        return _rows.Count;
    }

    private void BuildRowsFromBindings(IReadOnlyList<BindingRow> bindings)
    {
        _suppressRecompute = true;
        try
        {
            foreach (var v in _rows)
                v.PropertyChanged -= Row_PropertyChanged;
            var before = _rows.Select(r => r.Source).ToList();
            _rows.Clear();
            // Orphan rows are inert (no checkbox, no toggle) so they
            // never raise PropertyChanged events — clearing the list
            // is enough.
            _orphans.Clear();

            var surfaced = new HashSet<FormulaRef>();
            foreach (var binding in bindings)
            {
                var vm = new GatherRowVm(binding, true);
                // Restore unusable user-typed names across rebuilds.
                // Canonical overrides are already reflected in the engine's
                // binding.Name (the engine consumed them and possibly
                // collision-suffixed) so the constructor's
                // <c>vm.Name = binding.Name</c> already matches; non-
                // canonical overrides were filtered out by
                // <see cref="BuildRowStates" /> so the engine produced an
                // auto-derived name instead, and we re-apply the user's
                // typed text here so they can see what they wrote and
                // (with the red border) why Save is disabled. Inner-LET
                // expansions share Source with their host and are skipped.
                if (!binding.IsExpansion && HasUnusableOverride(binding.Source))
                    vm.Name = _nameOverrides[binding.Source];
                vm.PropertyChanged += Row_PropertyChanged;
                _rows.Add(vm);
                surfaced.Add(binding.Source);
            }

            // Explicitly-excluded rows that the engine didn't surface
            // appear at the bottom of the bindings list so the user can
            // find them to re-tick. An excluded ref the engine still
            // surfaces (e.g. an inner-expansion row sharing a host cell
            // that's still in the result) is suppressed here — surfacing
            // once avoids duplicate rows for a single Source.
            foreach (var (source, snapshot) in _excluded)
            {
                if (surfaced.Contains(source)) continue;
                var vm = new GatherRowVm(snapshot, false);
                vm.PropertyChanged += Row_PropertyChanged;
                // With look and feel on it stays where it was, in front of the row it stood before.
                _rows.Insert(Theme.Options.On ? PlaceIn(before, source) : _rows.Count, vm);
            }

            // Orphaned rows go into a separate section. Filtering rules
            // mirror the excluded lane: skip rows the engine just
            // surfaced (the orphan came back) and rows the user has
            // also explicitly excluded (excluded-row treatment wins —
            // the user's deliberate choice trumps the implicit drop).
            foreach (var (source, entry) in _orphanTracker.Orphans)
            {
                if (surfaced.Contains(source)) continue;
                if (_excluded.ContainsKey(source)) continue;
                var hint = entry.CausedBy.Start.A1Address;
                var vm = new GatherRowVm(entry.Snapshot, true, hint);
                _orphans.Add(vm);
            }
        }
        finally
        {
            _suppressRecompute = false;
        }

        // Run validation outside the suppress block so each VM's
        // IsNameValid lands with the right value (and so a non-canonical
        // typed-name restored from <see cref="_nameOverrides" /> shows
        // its red border immediately on rebuild).
        UpdateSaveButtonEnabled(RevalidateNames());

        OrphansSection.Visibility =
            _orphans.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        // Spec 0010: the frozen-geometry caveat is stated once, under the
        // list, and only when there is a slice row to which it applies —
        // a gather with no spill in it should carry no spill wording at all.
        SliceNoteText.Visibility =
            HasSliceRow(_rows) ? Visibility.Visible : Visibility.Collapsed;
        ShowFormulaRows();
        ReadNextValue();
    }

    private readonly Func<FormulaRef, string?>? _valueOf;
    private readonly Dictionary<FormulaRef, string?> _values = new();
    private DataTemplate? _tableRow;
    private GatherRowVm? _at;
    private bool _readingValues;
    private List<string> _names = new();
    private bool _grewForLambda;

    /// <summary>
    ///     Reads what the rows' cells hold, one at a time while nothing else is going on: the window
    ///     opens and takes keys without waiting for Excel.
    /// </summary>
    private void ReadNextValue()
    {
        if (_valueOf == null || _readingValues || !Theme.Options.On || Theme.Options.Look.IsClassic || !Theme.Options.ShowValues)
            return;
        foreach (var row in _rows)
        {
            var read = _values.TryGetValue(row.Source, out var known);
            row.Waiting = !row.IsExpansion && !read;
            if (!row.IsExpansion && read)
                row.Value = known;
        }

        var next = _rows.FirstOrDefault(r => !r.IsExpansion && !_values.ContainsKey(r.Source));
        if (next == null)
            return;
        _readingValues = true;
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
        {
            _readingValues = false;
            if (_closed)
                return;
            _values[next.Source] = _valueOf(next.Source);
            ReadNextValue();
        }));
    }

    /// <summary>
    ///     With names edited in the formula: gives each row what stands round it there, and writes the
    ///     end of the formula under the rows. <paramref name="at" /> is the row the keyboard came to,
    ///     whose name is marked wherever it is used.
    /// </summary>
    private void ShowFormulaRows(GatherRowVm? at = null)
    {
        if (at != null)
            _at = at;
        // The frame asks before the constructor has set the fields, and the constructor asks again.
        if (_result == null || BindingsList.ItemsSource == null)
            return;
        var on = Theme.Options.InFormula;
        FormulaTail.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on)
            return;

        var name = CurrentLambdaName();
        var lambda = name.Length > 0 && ExcelNameValidator.Validate(name).IsValid ? BuildLambda(name) : null;
        // The same list while the names are the same: a row whose line hasn't changed isn't drawn again.
        var names = _rows.Where(r => r.Include).Select(r => r.Name).ToList();
        if (names.SequenceEqual(_names))
            names = _names;
        _names = names;
        var marked = _rows.FirstOrDefault(r => _at != null && !r.IsExpansion && r.Source.Equals(_at.Source))?.Name;
        string Written(string text) => lambda == null ? text : LetToLambdaBuilder.AbsolutizeCellRefs(text, names);

        bool IsArgument(GatherRowVm row) => lambda != null && IsParameterRow(row);
        bool IsInner(GatherRowVm row) => row.Include && !IsArgument(row);
        var lastArgument = _rows.Count - 1;
        while (lastArgument >= 0 && !IsArgument(_rows[lastArgument]))
            lastArgument--;
        // A value, or a slice under its array, can stand among the arguments in the list, but the LET
        // only starts after the last of them. It is said there as it will be written.
        var early = _rows.Take(lastArgument + 1).Where(IsInner).ToList();
        var opening = "    LET(" + string.Concat(early.Select(e => $"\n        {e.Name}, {Written(e.RhsLine)},"));
        // With no names at all the formula is written without a LET.
        var bare = lambda == null && _result.Bindings.Count == 0;

        var inLet = lambda == null;
        var lead = lambda != null ? name + " = LAMBDA(" : bare ? "=" : "=LET(";
        for (var i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            if (!inLet && i > lastArgument && IsInner(row))
            {
                inLet = true;
                lead = lead.Length > 0 ? lead + "\n" + opening : opening;
            }

            var ahead = i < lastArgument && IsInner(row);
            var text = IsArgument(row) ? "" : ahead ? "= " + Written(row.RhsLine) : Written(row.RhsLine) + ",";
            row.ShowInFormula(
                lead.Length == 0 ? null : new CodeLine(lead, names),
                new CodeLine(text, names, marked != null && text.IndexOf(marked, StringComparison.OrdinalIgnoreCase) >= 0 ? marked : null),
                IsArgument(row), ahead, lambda != null && inLet);
            lead = "";
        }

        if (!inLet && early.Count > 0)
        {
            inLet = true;
            lead = lead.Length > 0 ? lead + "\n" + opening : opening;
        }

        var body = Written(_result.Body ?? "").Replace("\n", "\n    ");
        var tail = (lambda != null && inLet ? "        " : "    ") + body
                   + (bare ? "" : lambda == null ? "\n)" : (inLet ? "\n    )" : "") + "\n)");
        if (lambda != null)
            tail += $"\n\nWritten to {SavedTarget.A1Address}: {lambda.Call}";
        CodeLine.SetOf(FormulaTail, new CodeLine((lead.Length == 0 ? "" : lead + "\n") + tail, names, marked));
        if (lambda != null && !_grewForLambda && !LookFrame.Remembers("gather"))
        {
            // The first name adds a few lines: the window grows by them once, and keeps that size.
            _grewForLambda = true;
            EditScroll.UpdateLayout();
            if (EditScroll.ScrollableHeight > 0)
                LookFrame.MakeRoom(this, EditScroll.ScrollableHeight * ((EditPanel.LayoutTransform as System.Windows.Media.ScaleTransform)?.ScaleY ?? 1) + 1);
        }
    }

    /// <summary>
    ///     True when any row currently rendered in the bindings list is a
    ///     slice row — including an excluded one, which is still visible and
    ///     still subject to the fixed-position caveat the moment it is
    ///     re-ticked. Orphan rows live in their own collection and are
    ///     deliberately not scanned: they contribute nothing to the LET, so
    ///     the caveat does not apply to them. They <em>can</em> be slices —
    ///     unticking a spilling anchor cascades its slice rows out of the
    ///     bindings list and the tracker records each as orphaned by that
    ///     anchor — but the state is self-healing: re-ticking the anchor
    ///     forgets the orphans, returns the slices to the list, and runs
    ///     this check again.
    /// </summary>
    private static bool HasSliceRow(IEnumerable<GatherRowVm> rows)
    {
        foreach (var vm in rows)
            if (vm.IsSlice)
                return true;
        return false;
    }

    private void Row_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_suppressRecompute) return;
        if (sender is not GatherRowVm vm) return;

        if (e.PropertyName == nameof(GatherRowVm.Include))
        {
            SetValueNote(null);
            // Snapshot when unchecking so the row stays visible for re-tick;
            // forget the snapshot when re-checking so the engine result
            // owns the row's display (Role/Name/Rhs may have shifted as
            // other rows toggled in the meantime).
            FormulaRef? causedBy;
            if (!vm.Include)
            {
                _excluded[vm.Source] = Snapshot(vm);
                // Excluding a step drops any precedents reachable only
                // via this cell — same upstream effect as a demote.
                // Pass the cell as the cause so the tracker records
                // those drops as orphans instead of letting them
                // vanish silently. Reconcile no-ops on excludes that
                // don't drop anything (leaves, or steps with no sole-
                // path upstream cells).
                causedBy = vm.Source;
            }
            else
            {
                _excluded.Remove(vm.Source);
                // Re-including the cell reverses the exclude; any
                // orphans we attributed to it should clear up-front so
                // the rebuild after Recompute doesn't render stale
                // orphan rows. No-op when the cell never caused any.
                _orphanTracker.Forget(vm.Source);
                // The just-re-included cell may still be unreachable
                // because some unrelated cell is currently demoted or
                // excluded and cuts the path. Pass that cell as
                // causedBy so the unsurfaced row lands in the orphan
                // section attributed to the actual blocker, instead
                // of vanishing. Reconcile no-ops when the cell does
                // surface (the diff is empty), so this is safe in the
                // common case.
                causedBy = FindCurrentBlocker();
            }

            Recompute(causedBy);
            return;
        }

        if (e.PropertyName == nameof(GatherRowVm.Name))
        {
            // Inner-LET expansions share Source with their host cell —
            // their TextBox is read-only so users never reach this path,
            // but defensively skip the override write so we don't
            // corrupt the host cell's override slot.
            if (vm.IsExpansion)
                return;

            // Mirror the TextBox into the override dict. Empty strings
            // drop the entry entirely so an empty override (which would
            // never be canonical) doesn't sit in the dictionary and clog
            // up <see cref="BuildRowStates" />'s filtering.
            if (string.IsNullOrEmpty(vm.Name))
                _nameOverrides.Remove(vm.Source);
            else
                _nameOverrides[vm.Source] = vm.Name;

            // Recompute always runs — non-canonical overrides are
            // filtered out by <see cref="BuildRowStates" /> so the
            // engine emits a valid LET regardless. Validation just
            // gates the Save button (and lights the row's red border)
            // because committing a LET that differs from the user's
            // typed text would surprise them.
            // Validation is a pure string check — keep it per-keystroke so
            // the red border and the Save gate track what's on screen. Only
            // the engine run is deferred.
            UpdateSaveButtonEnabled(RevalidateNames());
            _previewDebounce.Trigger();
            return;
        }

        if (e.PropertyName == nameof(GatherRowVm.IsStep))
        {
            // The toggle's IsChecked drives the override, not the
            // engine's classification — record the user's chosen role
            // here so subsequent Recomputes (including unrelated
            // Include toggles) keep enforcing it. Setting an override
            // for a row that already matched its natural role is
            // harmless; the engine's defensive paths handle no-op
            // overrides without churn.
            var newRole = vm.IsStep ? BindingRole.Step : BindingRole.Input;
            if (vm.CanHardcode)
            {
                // #579: three roles, so the button's on/off only says it was pressed.
                if (!_firstSeen.ContainsKey(vm.Source))
                    _firstSeen[vm.Source] = (vm.RoleEnum, vm.Name);
                newRole = GatherRoleCycle.Next(
                    _firstSeen[vm.Source].Role, vm.RoleEnum, vm.CanToggleRole, vm.CanHardcode);
            }

            SetValueNote(null);
            _roleOverrides[vm.Source] = newRole;

            // If this row is currently marked excluded (snapshot in
            // _excluded), refresh that snapshot too so the cached row
            // carries the new role on its next re-render.
            if (_excluded.TryGetValue(vm.Source, out var existing))
                _excluded[vm.Source] = existing with { Role = newRole };

            // Promotion: drop any orphans this cell originally caused
            // (whether by a prior demote or a prior exclude). Done up-
            // front so the post-recompute reconcile pass doesn't see a
            // stale orphan record while the engine is still surfacing
            // the formerly-orphaned cell back into the active list. A
            // role flip on an excluded row is a snapshot-only edit
            // (the engine keeps treating the cell as excluded so the
            // override never takes effect) — we skip the tracker
            // hooks in that case so excluding a causer doesn't
            // accidentally lose its orphan attribution.
            FormulaRef? causedBy = null;
            if (vm.Include)
            {
                if (newRole == BindingRole.Step)
                    _orphanTracker.Forget(vm.Source);
                else
                    causedBy = vm.Source;
            }

            Recompute(causedBy, vm.Source);
        }
    }

    /// <summary>
    ///     Heuristic: pick any cell currently demoted-to-input or
    ///     excluded — those are the only user actions that can block a
    ///     path through the precedent graph. Used as the fallback
    ///     <c>causedBy</c> when re-including a cell, so a re-included
    ///     cell that still doesn't surface (because another override
    ///     cuts its only path) lands in the orphan section attributed
    ///     to whatever's plausibly blocking it. Returns the first
    ///     candidate found; when several blockers are in effect we
    ///     can't tell which one the user "really" meant, but the hint
    ///     just needs to point at *a* row above so the user knows
    ///     where to look — they can experiment to find the actual
    ///     cause. Returns null when nothing is currently overridden;
    ///     in that case a re-included cell that fails to surface
    ///     genuinely has no recoverable explanation, and falling out
    ///     of the UI is acceptable.
    /// </summary>
    private FormulaRef? FindCurrentBlocker()
    {
        foreach (var (src, role) in _roleOverrides)
            if (role != BindingRole.Step)
                return src;
        foreach (var src in _excluded.Keys)
            return src;
        return null;
    }

    /// <summary>
    ///     Rebuilds the plain <see cref="BindingRow" /> a VM was constructed
    ///     from, for the two places the dialog caches row data outside the
    ///     engine's result: the excluded-row snapshots (so an unticked row
    ///     stays renderable) and the pre-Recompute active snapshot the orphan
    ///     tracker diffs against. Every display-affecting field has to be
    ///     carried through — a single shared builder so a new
    ///     <c>BindingRow</c> field can't be forgotten on one of the two call
    ///     sites (which is exactly how the straddle marker went missing on
    ///     excluded rows).
    /// </summary>
    internal static BindingRow Snapshot(GatherRowVm vm)
    {
        return new BindingRow(
            vm.Source, vm.RoleEnum, vm.Name, vm.Rhs,
            vm.IsExpansion, vm.CanToggleRole, vm.SliceOf,
            vm.StraddlesSpillAnchor, vm.CanHardcode);
    }

    private void Recompute(FormulaRef? causedBy, FormulaRef? changedRole = null)
    {
        // A full recompute supersedes any pending preview-only one: it
        // reads the same, already-current <see cref="_nameOverrides" />
        // and rebuilds every row from the fresh result, so the deferred
        // run would be pure duplicate work. Drop it rather than flush it.
        _previewDebounce.Cancel();

        // Snapshot the active rows BEFORE the recompute. Used by the
        // orphan tracker to detect cells that fell off the active list
        // because of a demote or an exclude — diff'd against the new
        // active set returned by the engine. Skip expansion rows (they
        // share a Source with their host cell, so snapshotting them
        // would collide on the dictionary key) and excluded rows
        // (those have their own visual lane and are explicitly not
        // "active").
        var snapshotBefore = new Dictionary<FormulaRef, BindingRow>();
        foreach (var vm in _rows)
        {
            if (vm.IsExpansion) continue;
            if (!vm.Include) continue;
            if (snapshotBefore.ContainsKey(vm.Source)) continue;
            snapshotBefore[vm.Source] = Snapshot(vm);
        }

        var newResult = _recompute(BuildRowStates());
        // #579: a value that can't be used gives the row its next role, with the reason shown.
        // The row just changed goes first: undoing it may be all that's needed (two long texts are
        // over the limit together). Each pass settles at least one row, so this ends.
        var notes = new List<string>();
        while (newResult is { Diagnostic: null, ValueProblems.Count: > 0 })
        {
            foreach (var (source, problem) in newResult.ValueProblems)
            {
                if (changedRole != null && !source.Equals(changedRole) && newResult.ValueProblems.ContainsKey(changedRole))
                    continue;
                var row = newResult.Bindings.First(b => Equals(b.Source, source) && !b.IsExpansion);
                var first = _firstSeen.TryGetValue(source, out var seen) ? seen.Role : BindingRole.Input;
                _roleOverrides[source] = GatherRoleCycle.Next(
                    first, BindingRole.Value, row.CanToggleRole, canHardcode: true);
                if (_roleOverrides[source] == BindingRole.Step)
                    _orphanTracker.Forget(source);
                notes.Add($"{source.A1Address} can't be written as its value. {problem}");
            }

            newResult = _recompute(BuildRowStates());
        }

        if (newResult == null || newResult.Diagnostic != null)
        {
            // Defensive: a Recompute shouldn't return null or a
            // diagnostic for a sink that gathered cleanly the first
            // time — exclusion only removes nodes. If it does (e.g. the
            // workbook changed under us), leave the dialog state as-is
            // and skip the rebuild.
            return;
        }

        var activeAfter = new HashSet<FormulaRef>(
            newResult.Bindings.Count);
        foreach (var b in newResult.Bindings)
            activeAfter.Add(b.Source);

        _orphanTracker.Reconcile(
            snapshotBefore,
            activeAfter,
            new HashSet<FormulaRef>(_excluded.Keys),
            causedBy);

        // A range that takes in a hardcoded cell reads it live again.
        foreach (var (source, role) in _roleOverrides)
            if (role == BindingRole.Value && !activeAfter.Contains(source)
                && !_excluded.ContainsKey(source) && !_orphanTracker.Orphans.Any(o => o.Key.Equals(source))
                && newResult.Bindings.Any(b => b.Source.IsRange && b.Source.Covers(source.Start)))
                notes.Add($"{source.A1Address} is now read as part of a range, so its value isn't written.");
        if (notes.Count > 0)
            SetValueNote(string.Join("\n", notes));

        _result = newResult;
        RefreshPreview();
        var place = Theme.Options.On ? FocusedRow() : null;
        BuildRowsFromBindings(newResult.Bindings);
        if (place is { } at)
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => FocusRow(at.Source, at.Row, at.Control)));
    }

    // The rows are built afresh, and the keyboard was in one of them: with look and feel on it goes
    // back to the same place, where it would take a Tab for every control above to return (#584).
    private (FormulaRef Source, int Row, Type Control)? FocusedRow() =>
        Keyboard.FocusedElement is Control { DataContext: GatherRowVm vm } control && _rows.IndexOf(vm) is >= 0 and var row
            ? (vm.Source, row, control.GetType())
            : null;

    private void FocusRow(FormulaRef source, int row, Type control)
    {
        // Only when nothing in the window has the keyboard: a quick Tab or click may have moved on.
        if (_rows.Count == 0 || (Keyboard.FocusedElement is Control { IsVisible: true } now && now != this && IsAncestorOf(now)))
            return;
        var vm = _rows.FirstOrDefault(r => !r.IsExpansion && r.Source.Equals(source)) ?? _rows[Math.Min(row, _rows.Count - 1)];
        BindingsList.UpdateLayout();
        var item = BindingsList.ItemContainerGenerator.ContainerFromItem(vm);
        if (item != null && Find(item) is { } found)
            found.Focus();

        Control? Find(DependencyObject at)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(at); i++)
            {
                var child = VisualTreeHelper.GetChild(at, i);
                if (child is Control { IsVisible: true } c && c.GetType() == control)
                    return c;
                if (Find(child) is { } deeper)
                    return deeper;
            }

            return null;
        }
    }

    /// <summary>
    ///     Builds the <see cref="RowState" /> list passed to the engine.
    ///     Inner-LET expansion rows are skipped because they share a
    ///     <see cref="GatherRowVm.Source" /> with their host cell — the
    ///     host's row owns Include/Role/Name, so passing the inner rows'
    ///     state would double-flag their Source. Orphan rows live in a
    ///     separate collection (<see cref="_orphans" />) and are inert,
    ///     so they don't appear here at all. Role and name overrides
    ///     are layered onto each row's Include flag so the engine sees
    ///     a single consistent view of user intent. Name overrides are
    ///     filtered to canonical entries — an in-progress invalid edit
    ///     in <see cref="_nameOverrides" /> is held back so the engine
    ///     never sees a non-identifier as an override; the caller of
    ///     <see cref="RecomputeForNameOnly" /> already gates on
    ///     all-valid, but this filter also protects unrelated
    ///     Include/Role <see cref="Recompute" /> calls when one row
    ///     happens to be mid-edit. A reserved name (#578) does go through: the engine
    ///     suffixes it, and the row keeps showing the typed text and blocks Save
    ///     for as long as the name stays reserved.
    /// </summary>
    private List<RowState> BuildRowStates()
    {
        var states = new List<RowState>(_rows.Count);
        var seen = new HashSet<FormulaRef>();
        foreach (var vm in _rows)
        {
            if (vm.IsExpansion) continue;
            if (!seen.Add(vm.Source)) continue;
            BindingRole? roleOverride = null;
            if (_roleOverrides.TryGetValue(vm.Source, out var o))
                roleOverride = o;
            string? nameOverride = null;
            if (_nameOverrides.TryGetValue(vm.Source, out var n)
                && GatherNameValidator.IsCanonical(n))
                nameOverride = n;
            else if (roleOverride == BindingRole.Value && !_nameOverrides.ContainsKey(vm.Source)
                     && _firstSeen.TryGetValue(vm.Source, out var firstSeen))
                nameOverride = firstSeen.Name;
            states.Add(new RowState(vm.Source, vm.Include, roleOverride, nameOverride));
        }

        return states;
    }

    /// <summary>
    ///     Re-runs the engine and updates each editable row's Name and
    ///     Rhs in place rather than rebuilding the row VMs. Used for
    ///     live name editing so the focused TextBox keeps its caret
    ///     position while the user types — a full
    ///     <see cref="BuildRowsFromBindings" /> would tear down the
    ///     ItemsControl's children and lose focus on every keystroke.
    ///     Topology is stable across name-only changes (Include and Role
    ///     drive shape, not names), so the engine result's binding
    ///     sequence matches the existing engine-surfaced rows in
    ///     <see cref="_rows" /> 1:1.
    ///
    ///     Each row's Name is synced from the engine's
    ///     <see cref="BindingRow.Name" /> so the dialog reflects the
    ///     engine's collision-suffix resolution: when the user types
    ///     <c>"values"</c> in B and another row was already <c>"values"</c>,
    ///     the engine emits one as <c>"values_2"</c> and the
    ///     suffixed row's TextBox updates to match. The exception is
    ///     non-canonical user overrides (sanitiser-altered, empty,
    ///     reserved, cell-ref-shape) — those are filtered out by
    ///     <see cref="BuildRowStates" />, so the engine binds the row
    ///     with an auto-derived name; we keep the user's typed text
    ///     in the TextBox (with the red border via
    ///     <see cref="GatherRowVm.IsNameValid" />) so they can see
    ///     what they wrote and Save stays disabled until they fix it.
    ///     Re-entrancy is guarded by <see cref="_suppressRecompute" />.
    /// </summary>
    private void RecomputeForNameOnly()
    {
        var states = BuildRowStates();
        var newResult = _recompute(states);
        if (newResult == null || newResult.Diagnostic != null)
            return;

        _suppressRecompute = true;
        try
        {
            _result = newResult;
            RefreshPreview();

            var bindings = newResult.Bindings;
            var rows = _rows.Where(r => r.Include).ToList();
            var n = Math.Min(bindings.Count, rows.Count);
            for (var i = 0; i < n; i++)
            {
                var vm = rows[i];
                var binding = bindings[i];
                // Defensive: if positions diverge (shouldn't happen for
                // name-only changes), skip the in-place update for this
                // row rather than writing a mismatched Rhs onto the wrong
                // cell. The user's next non-name action will trigger a
                // full rebuild and resync everything.
                if (!Equals(vm.Source, binding.Source))
                    continue;
                vm.Rhs = binding.Rhs;
                if (!HasUnusableOverride(vm.Source))
                    vm.Name = binding.Name;
            }
        }
        finally
        {
            _suppressRecompute = false;
        }

        ShowFormulaRows();
    }

    private void SetValueNote(string? text)
    {
        ValueNoteText.Text = text ?? "";
        ValueNoteText.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private bool HasUnusableOverride(FormulaRef source)
    {
        return _nameOverrides.TryGetValue(source, out var n)
               && GatherNameValidator.Problem(n, _result.ReservedNames) != null;
    }

    /// <summary>
    ///     Stamps each editable row's <see cref="GatherRowVm.IsNameValid" />
    ///     based on per-row canonicality and the reserved names (#578), and
    ///     returns the first problem, or null when every editable row's name
    ///     can be used. Cross-row collisions are
    ///     <em>not</em> a validity concern — the engine resolves them
    ///     by suffixing user overrides, and the dialog reflects the
    ///     resolved name back into the row's TextBox. Save is gated
    ///     only on canonicality: a name like <c>"Hello World"</c>
    ///     can't be honored by the engine (the override is filtered
    ///     out by <see cref="BuildRowStates" />), so the user's typed
    ///     text would diverge from the LET — disabling Save until
    ///     they pick a name the engine can use. Inner-LET expansions,
    ///     orphan rows, and excluded rows skip the check: they don't
    ///     drive bindings the user is committing to.
    /// </summary>
    private string? RevalidateNames()
    {
        string? first = null;
        foreach (var vm in _rows)
        {
            if (vm.IsExpansion || vm.IsOrphan) continue;
            if (!vm.Include) continue;
            var problem = GatherNameValidator.Problem(vm.Name, _result.ReservedNames);
            vm.IsNameValid = problem == null;
            first ??= problem;
        }
        return first;
    }

    private void UpdateSaveButtonEnabled(string? nameProblem)
    {
        _rowNameProblem = nameProblem;
        var allValid = nameProblem == null;
        if (!_gatherNext)
        {
            SaveButton.IsEnabled = allValid;
            StatusText.Text = nameProblem ?? IdleStatus;
            return;
        }

        var (lambdaOk, lambdaMessage, isWarning) = EvaluateLambdaName();
        var sinkCheck = CheckSinkTarget();
        UpdateSinkDisplay(sinkCheck);
        SaveButton.IsEnabled = allValid && lambdaOk && !sinkCheck.Blocked;
        SaveButton.Content = CurrentLambdaName().Length > 0 ? "Save LAMBDA" : "Save";

        if (lambdaMessage == null)
        {
            LambdaNameStatus.Visibility = Visibility.Collapsed;
        }
        else
        {
            LambdaNameStatus.Text = isWarning && Theme.Options.On ? lambdaMessage + " Ctrl+Enter to do that." : lambdaMessage;
            LambdaNameStatus.Foreground = isWarning ? InfoBrush : ErrorBrush;
            LambdaNameStatus.Visibility = Visibility.Visible;
        }

        StatusText.Text = nameProblem != null
            ? nameProblem
            : !lambdaOk
                ? !_rows.Any(IsParameterRow) && ExcelNameValidator.Validate(CurrentLambdaName()).IsValid
                    ? Theme.Words("Fix the Lambda name before saving", "A LAMBDA needs an input: tick one, or clear the Lambda name")
                    : "Fix the Lambda name before saving"
                : sinkCheck.Blocked
                    ? "Can't write there: Alt+\u2192 / Alt+\u2190 to pick another cell"
                : CurrentLambdaName().Length > 0
                    ? Theme.Words(
                        "Save registers the LAMBDA and writes a call to it into the sink cell · Esc to cancel",
                        $"Save makes the LAMBDA and calls it in {SavedTarget.A1Address}")
                    : IdleStatus;
    }

    private static Brush ErrorBrush => Theme.Brush(ThemeKeys.FieldError);

    private static Brush InfoBrush => Theme.Brush(ThemeKeys.Warning);
}

/// <summary>
///     Row view-model bound to <see cref="GatherWindow" />'s ItemsControl.
///     Carries the row's static identity (Source, IsExpansion,
///     CanToggleRole) plus the mutable Include flag, IsStep toggle, and
///     (PR 12) editable <see cref="Name" /> and <see cref="Rhs" />.
///     Role flips through <see cref="IsStep" /> trigger an override that
///     the dialog persists across rebuilds. Name edits flow through
///     <see cref="Name" />'s setter, fire INPC for the dialog handler to
///     pick up, and gate Save via <see cref="IsNameValid" />. Orphan
///     rows (issue #157) reuse this VM with
///     <see cref="OrphanedByAddress" /> set: the row stays visible in a
///     separate section, hides its checkbox and role toggle (those don't
///     apply to inert orphan rows), shows an "orphaned by &lt;addr&gt;"
///     hint, and stays muted regardless of the Include flag.
/// </summary>
public class GatherRowVm : INotifyPropertyChanged
{
    /// <summary>
    ///     Indent applied to a slice row's address column. Sized to read as
    ///     child-of-the-row-above without pushing longer block addresses
    ///     (<c>A2:A4</c>) out of the column — the address column is widened by
    ///     the same amount in the XAML to absorb it.
    /// </summary>
    internal const double SliceIndentPixels = 14;

    private static Brush ActiveAddressBrush => Theme.Brush(ThemeKeys.Hint);

    private static Brush ActiveRoleBrush => Theme.Brush(ThemeKeys.Muted);

    private static Brush ActiveNameBrush => Theme.Brush(ThemeKeys.Name);

    private static Brush ActiveRhsBrush => Theme.Brush(ThemeKeys.Text);

    private static Brush MutedBrush => Theme.Brush(ThemeKeys.Off);

    private static Brush InvalidNameBorderBrush => Theme.Brush(ThemeKeys.FieldError);

    private static Brush DefaultNameBorderBrush => Theme.Brush(ThemeKeys.FieldBorder);

    private bool _include;
    private bool _isNameValid = true;
    private bool _isStep;
    private string _name;
    private string _rhs;

    public GatherRowVm(BindingRow binding, bool include, string? orphanedByAddress = null)
    {
        Source = binding.Source;
        RoleEnum = binding.Role;
        _name = binding.Name;
        _rhs = binding.Rhs;
        IsExpansion = binding.IsExpansion;
        CanToggleRole = binding.CanToggleRole;
        CanHardcode = binding.CanHardcode;
        SliceOf = binding.SliceOf;
        StraddlesSpillAnchor = binding.StraddlesSpillAnchor;
        OrphanedByAddress = orphanedByAddress;
        _include = include;
        _isStep = binding.Role == BindingRole.Step;
    }

    public FormulaRef Source { get; }
    public BindingRole RoleEnum { get; }

    /// <summary>
    ///     The row's address as displayed in the dialog. A spilling anchor's
    ///     row renders the <em>spilled</em> form (<c>A2#</c>) because its
    ///     binding is the whole array, not the anchor cell's scalar value —
    ///     which is what tells it apart from a slice row for the scalar
    ///     reference <c>A2</c> to the same cell, since both rows would
    ///     otherwise read the bare <c>A2</c>.
    ///     <see cref="FormulaRef.A1Address" /> deliberately omits the suffix
    ///     (it is the dedupe/identity form), so the <c>#</c> is appended here,
    ///     in the display layer that needs it.
    /// </summary>
    public string Address => Source.IsSpilled ? Source.A1Address + "#" : Source.A1Address;

    /// <summary>
    ///     Spec 0010 PR 8. Left margin applied to the address column so slice
    ///     rows sit visibly indented under the anchor row they slice — the
    ///     engine already emits each anchor's slices immediately after it, so
    ///     the indent alone reads as parentage. Zero on every other row kind.
    /// </summary>
    public Thickness AddressIndent => IsSlice ? new Thickness(SliceIndentPixels, 0, 0, 0) : default;

    /// <summary>
    ///     Spec 0010: slice rows read "slice" rather than "input" so the
    ///     author can tell a named slice of a spill apart from a plain cell
    ///     input at a glance. They never carry a role toggle
    ///     (<see cref="BindingRow.CanToggleRole" /> is false), so the static
    ///     text is always the one rendered. Indentation under the anchor and
    ///     the fixed-slice-position note are spec 0010 PR 8.
    /// </summary>
    public string Role => IsSlice
        ? "slice"
        : RoleEnum switch
        {
            BindingRole.Input => "input",
            BindingRole.Value => "value",
            _ => "step"
        };

    public bool IsExpansion { get; }
    public bool CanToggleRole { get; }

    /// <summary>#579: the row can be switched to the value it holds now.</summary>
    public bool CanHardcode { get; }

    public string RoleToolTip => !CanHardcode
        ? "Click to flip between input and step"
        : CanToggleRole
            ? "Click (Alt+I) for the next role: input, step, or the value it holds now"
            : "Click (Alt+I) to flip between input and the value it holds now";

    /// <summary>
    ///     The anchor row this row is a slice of, or null on ordinary rows.
    /// </summary>
    public FormulaRef? SliceOf { get; }

    public bool IsSlice => SliceOf != null;

    /// <summary>
    ///     Spec 0010 PR 5. The spill anchor this row's range is partly inside,
    ///     or null on every other row. A straddling range cannot be expressed
    ///     as a slice of the anchor's array, so it stays a literal range input
    ///     — correct, just not self-contained — and the row carries a warning
    ///     marker rather than a diagnostic or a refusal. Held as the
    ///     <see cref="CellRef" /> rather than just its address so
    ///     <see cref="GatherWindow" /> can round-trip the flag back into a
    ///     <see cref="BindingRow" /> when it snapshots an excluded row; a
    ///     snapshot that dropped it made the marker disappear until the row was
    ///     re-ticked.
    /// </summary>
    public CellRef? StraddlesSpillAnchor { get; }

    public string? StraddledSpillAnchorAddress => StraddlesSpillAnchor?.A1Address;

    public bool IsStraddlingSpill => StraddledSpillAnchorAddress != null;

    /// <summary>
    ///     Tooltip on the straddle warning marker, naming the anchor so the
    ///     author can see which spill the range half-overlaps. Spec 0010's
    ///     wording verbatim.
    /// </summary>
    public string StraddleWarningText =>
        StraddledSpillAnchorAddress == null
            ? ""
            : $"Partly inside {StraddledSpillAnchorAddress}'s spill range — left as a cell reference.";

    public Visibility StraddleWarningVisibility =>
        IsStraddlingSpill ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    ///     The binding name as displayed in (and edited from) the dialog.
    ///     Two-way bound to the Name TextBox; the setter fires INPC so
    ///     <see cref="GatherWindow" /> can validate and recompute. Inner-
    ///     LET expansion rows and orphan rows expose this read-only
    ///     (<see cref="IsNameEditable" /> = false) — the engine owns
    ///     their names and a user edit would corrupt the host's
    ///     override slot.
    /// </summary>
    public string Name
    {
        get => _name;
        set
        {
            var v = value;
            if (_name == v) return;
            _name = v;
            OnPropertyChanged();
        }
    }

    /// <summary>
    ///     The binding's right-hand-side text. Mutable so
    ///     <see cref="GatherWindow.RecomputeForNameOnly" /> can update
    ///     it in place without rebuilding the row collection — that's
    ///     what keeps focus stable during live name editing.
    /// </summary>
    public string Rhs
    {
        get => _rhs;
        set
        {
            var v = value;
            if (_rhs == v) return;
            _rhs = v;
            OnPropertyChanged();
            OnPropertyChanged(nameof(RhsLine));
            OnPropertyChanged(nameof(RhsShown));
            OnPropertyChanged(nameof(CellNote));
        }
    }

    /// <summary>What its cells hold now, once read (look and feel).</summary>
    internal string? Value
    {
        get => _value;
        set
        {
            if (_value == value)
                return;
            _value = value;
            OnPropertyChanged(nameof(RhsShown));
            OnPropertyChanged(nameof(CellNote));
        }
    }

    /// <summary>Its cells are still to be read: the note keeps about the room the value will take, so no line breaks later.</summary>
    internal bool Waiting
    {
        get => _waiting;
        set
        {
            if (_waiting == value)
                return;
            _waiting = value;
            OnPropertyChanged(nameof(CellNote));
        }
    }

    private string? _value;
    private bool _waiting;
    private bool _isArgument;

    private static bool ShowsValues =>
        Theme.Options.On && !Theme.Options.Look.IsClassic && Theme.Options.ShowValues;

    /// <summary>
    ///     The table's last column. An input's formula is only its address again, so it can show what
    ///     the cell holds.
    /// </summary>
    /// <summary>A long formula takes another line rather than being cut, in the looks.</summary>
    public TextWrapping Wrap => Theme.Words("", "wrap").Length > 0 ? TextWrapping.Wrap : TextWrapping.NoWrap;

    public double WrapHeight => Wrap == TextWrapping.Wrap ? 64 : double.PositiveInfinity;

    public string RhsShown => RoleEnum == BindingRole.Input && !IsSlice && !IsExpansion && Value != null && ShowsValues
        ? Rhs == Address ? Value : RhsLine + " = " + Value
        : RhsLine;

    /// <summary>Beside the row's line of formula: its cell where the line doesn't say, and what it holds.</summary>
    public string CellNote
    {
        get
        {
            if (IsExpansion)
                return "";
            // An input's line is its address, with its sheet, unless it is an argument: then it isn't in the line.
            var cell = RoleEnum != BindingRole.Input || IsSlice ? Address : _isArgument ? RhsLine : "";
            var value = Value ?? (_waiting ? "\u2007\u2007\u2007\u2026" : null);
            return value == null || !ShowsValues ? cell : cell.Length == 0 ? value : cell + " = " + value;
        }
    }

    public CodeLine? Lead { get; private set; }
    public CodeLine? Code { get; private set; }
    public Thickness NameIndent { get; private set; }

    /// <summary>After the name, except where the row is only listed here and written further down.</summary>
    public string Comma { get; private set; } = ",";

    /// <param name="ahead">It stands among the arguments but is written in the LET after them.</param>
    internal void ShowInFormula(CodeLine? lead, CodeLine code, bool isArgument, bool ahead, bool isInner)
    {
        var indent = new Thickness((isInner ? 48 : 24) + (IsSlice ? 20 : 0), 0, 0, 0);
        var comma = ahead ? "" : ",";
        // Only what has changed is drawn again: this runs for every row at every move of the keyboard.
        var (newLead, newCode, newNote, newIndent, newComma) =
            (!Equals(Lead, lead), !Equals(Code, code), _isArgument != isArgument, NameIndent != indent, Comma != comma);
        (Lead, Code, _isArgument, NameIndent, Comma) = (lead, code, isArgument, indent, comma);
        if (newLead)
            OnPropertyChanged(nameof(Lead));
        if (newCode)
            OnPropertyChanged(nameof(Code));
        if (newNote)
            OnPropertyChanged(nameof(CellNote));
        if (newIndent)
            OnPropertyChanged(nameof(NameIndent));
        if (newComma)
            OnPropertyChanged(nameof(Comma));
    }

    /// <summary><see cref="Rhs" /> on one line: a hardcoded text can hold line breaks.</summary>
    public string RhsLine => RoleEnum != BindingRole.Value ? Rhs : Rhs.Replace("\r\n", "\u21b5").Replace('\n', '\u21b5').Replace('\r', '\u21b5');

    /// <summary>
    ///     False when the user's typed <see cref="Name" /> isn't a
    ///     canonical identifier (would be silently changed by the
    ///     sanitizer or is empty after sanitization) or collides with
    ///     another row's name. Drives the red-border style on the Name
    ///     TextBox via <see cref="NameBorderBrush" /> and the Save
    ///     button's enabled state at the dialog level. Defaults to true
    ///     so engine-derived initial names (which are canonical by
    ///     construction) display cleanly until the dialog runs its
    ///     first validation pass.
    /// </summary>
    public bool IsNameValid
    {
        get => _isNameValid;
        set
        {
            if (_isNameValid == value) return;
            _isNameValid = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(NameBorderBrush));
        }
    }

    /// <summary>
    ///     Inner-LET expansion rows and orphan rows aren't user-editable:
    ///     expansion rows share Source with their host (an edit would
    ///     wrongly slot into the host's override key) and orphan rows
    ///     are inert by definition. Editable rows render the Name as a
    ///     plain TextBox with a TwoWay binding; non-editable rows render
    ///     the same TextBox but IsReadOnly so the column layout stays
    ///     consistent.
    /// </summary>
    public bool IsNameEditable => !IsExpansion && !IsOrphan;

    /// <summary>
    ///     Inverse of <see cref="IsNameEditable" /> for the TextBox's
    ///     <c>IsReadOnly</c> binding — WPF doesn't have a built-in
    ///     inverse converter, so the VM exposes the negated form.
    /// </summary>
    public bool IsNameReadOnly => !IsNameEditable;

    /// <summary>
    ///     Address of the cell whose demote-or-exclude orphaned this
    ///     row, or null when the row isn't an orphan. Drives the
    ///     "orphaned by &lt;addr&gt;" hint in the orphan section and
    ///     gates which controls render on the row.
    /// </summary>
    public string? OrphanedByAddress { get; }

    public bool IsOrphan => OrphanedByAddress != null;

    public string OrphanHintText =>
        OrphanedByAddress == null ? "" : Theme.Words($"orphaned by {OrphanedByAddress}", $"off with {OrphanedByAddress}");

    public bool Include
    {
        get => _include;
        set
        {
            if (_include == value) return;
            _include = value;
            OnPropertyChanged();
            // Brushes change with Include — mute when off so excluded
            // rows visibly read as "kept around for re-tick" rather than
            // active bindings.
            OnPropertyChanged(nameof(AddressBrush));
            OnPropertyChanged(nameof(RoleBrush));
            OnPropertyChanged(nameof(NameBrush));
            OnPropertyChanged(nameof(RhsBrush));
        }
    }

    /// <summary>
    ///     Two-way bound to the role toggle button. The setter fires the
    ///     PropertyChanged event the dialog handler watches for to spawn
    ///     a Recompute with the override applied. The natural-role
    ///     baseline is the engine-classified <see cref="RoleEnum" />, so
    ///     IsStep is initialised to <c>RoleEnum == Step</c> at
    ///     construction; toggling flips the override.
    /// </summary>
    public bool IsStep
    {
        get => _isStep;
        set
        {
            if (_isStep == value) return;
            _isStep = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    ///     Inner-LET expansion rows hide their checkbox: the host cell
    ///     drives the toggle, and a checkbox here would be a confusing
    ///     no-op (the engine doesn't expose per-inner-binding exclusion).
    ///     Orphan rows hide it too — they're inert until the user
    ///     reverses the action on the row above (re-include or
    ///     promote) that orphaned them.
    /// </summary>
    public Visibility IncludeCheckboxVisibility =>
        IsExpansion || IsOrphan ? Visibility.Hidden : Visibility.Visible;

    /// <summary>
    ///     Show the role toggle button only on rows where promote/demote
    ///     is meaningful — cell rows with a source formula (range rows,
    ///     literal-cell inputs, and inner-LET expansions all keep the
    ///     toggle hidden). When hidden, the static Role text takes the
    ///     same column slot via <see cref="RoleStaticVisibility" />.
    ///     Orphan rows always render the static text so they read as
    ///     read-only — toggling on an orphan row would imply you can
    ///     edit it, which you can't.
    /// </summary>
    public Visibility RoleToggleVisibility =>
        (CanToggleRole || CanHardcode) && !IsOrphan ? Visibility.Visible : Visibility.Collapsed;

    public Visibility RoleStaticVisibility =>
        (CanToggleRole || CanHardcode) && !IsOrphan ? Visibility.Collapsed : Visibility.Visible;

    // Orphan rows always render muted regardless of Include — they're
    // visually distinct from active rows by design (the user lost them
    // from view, the muted treatment communicates "this isn't in the
    // LET right now").
    public Brush AddressBrush => Include && !IsOrphan ? ActiveAddressBrush : MutedBrush;
    public Brush RoleBrush => Include && !IsOrphan ? ActiveRoleBrush : MutedBrush;
    public Brush NameBrush => Include && !IsOrphan ? ActiveNameBrush : MutedBrush;
    public Brush RhsBrush => Include && !IsOrphan ? ActiveRhsBrush : MutedBrush;

    /// <summary>
    ///     Border brush for the Name TextBox: red when
    ///     <see cref="IsNameValid" /> is false to flag the bad input,
    ///     the dialog's neutral border colour otherwise. The
    ///     setter on <see cref="IsNameValid" /> fires INPC for this
    ///     property too so the binding refreshes without an explicit
    ///     trigger.
    /// </summary>
    public Brush NameBorderBrush => IsNameValid ? DefaultNameBorderBrush : InvalidNameBorderBrush;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The theme changed: every bound value is read again, and what is being typed stays.</summary>
    internal void Restyle() => OnPropertyChanged("");

    private void OnPropertyChanged([CallerMemberName] string? prop = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
    }
}