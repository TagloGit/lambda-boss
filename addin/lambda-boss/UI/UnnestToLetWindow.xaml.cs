using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

using LambdaBoss.UI.Theming;

namespace LambdaBoss.UI;

/// <summary>
///     Spec 0009 / issue #272 — the <c>/Unnest</c> dialog. Shows the active
///     cell's original formula, one row per extracted step (leaf-first) with
///     an editable live-validated name, the read-only RHS (child references
///     already substituted to step names), an origin badge ("function: SUMSQ"
///     / "operator: −"), and an Include checkbox (default on — un-checking
///     inlines the step back into its parent), plus a live preview of the
///     synthesised LET. Save returns the preview text via
///     <see cref="SavedFormula" />; Cancel discards.
///     <para>
///         The code-behind is intentionally thin: every row-state change (rename
///         or Include toggle) calls back into the supplied <c>recompute</c>
///         delegate (which wraps <see cref="UnnestEngine.Recompute" />), and the
///         result replaces the preview + RHS text in place. Row Keys drive the
///         identity round-trip with the engine. There are no reorder controls —
///         step order is forced by data dependency.
///     </para>
/// </summary>
public partial class UnnestToLetWindow
{
    private const string InvalidNameStatusText = "Fix invalid names before saving";

    private readonly Func<IReadOnlyList<UnnestRowState>, UnnestResult> _recompute;
    private readonly ObservableCollection<UnnestStepRowVm> _rows = [];

    // Tracks the last name-validation outcome so the status bar can choose
    // between a validation error and the summary count.
    private bool _namesValid = true;

    private UnnestResult _result;

    // Reentrancy guard: rebuilding the row list during a Recompute fires
    // INotifyPropertyChanged on each VM, which would re-enter the change
    // handler. The guard short-circuits the nested calls so a single user
    // action yields exactly one engine call.
    private bool _suppressRecompute;

    public UnnestToLetWindow(
        UnnestResult initial,
        Func<IReadOnlyList<UnnestRowState>, UnnestResult> recompute)
    {
        Theme.Attach(this, onChanged: OnThemeChanged);
        InitializeComponent();
        Ui.SetKey(SaveButton, "Ctrl+Enter");
        Ui.ReadableWhenOff(SaveButton);
        Ui.SetKey(CancelButton, "Esc");
        RowKeys.Attach(StepsList);
        RowKeys.StartIn(this, StepsList);
        var (original, _) = FormulaView.Over(OriginalFormulaText);
        var (_, preview) = FormulaView.Over(PreviewText);
        var layout = new DialogLayout(new DialogParts
        {
            Title = "Unnest",
            Root = Root,
            Context = new (FrameworkElement, FrameworkElement, bool)[] { (OriginalLabel, original, false) },
            EditLabel = EditHeader,
            Edit = EditFrame,
            Result = ResultPanel,
            Footer = Footer,
            Status = StatusText,
            Frames = new[] { EditFrame },
            Capped = new FrameworkElement[] { EditFrame },
            CanShowFormula = true,
            KeepEditLabel = true
        });
        LookFrame.Attach(this, "unnest", l => LookFrame.DialogSize(l), l =>
        {
            layout.Arrange(l);
            Arrange();
        });
        _result = initial;
        _recompute = recompute;

        OriginalFormulaText.Text = initial.OriginalFormula;
        PreviewText.Text = initial.SynthesisedLet;

        BuildRowsFromSteps(initial.Steps);
        StepsList.ItemsSource = _rows;
        StepsList.GotKeyboardFocus += (_, e) => ShowFormulaRows((e.NewFocus as FrameworkElement)?.DataContext as UnnestStepRowVm);
        ShowFormulaRows();
        preview?.Follow(StepsList, row => (row as UnnestStepRowVm)?.Name);

        NoStepsText.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        UpdateSaveButtonEnabled(RevalidateNames());
        UpdateSelectAllState();
    }

    /// <summary>Populated on Save; null when cancelled.</summary>
    public string? SavedFormula { get; private set; }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        SavedFormula = _result.SynthesisedLet;
        DialogResult = true;
        Close();
    }

    // The rows take their brushes from code, so they are asked for them again.
    private void OnThemeChanged()
    {
        foreach (var row in _rows)
            row.Restyle();
    }

    private DataTemplate? _tableRow;
    private UnnestStepRowVm? _at;

    private void Arrange()
    {
        _tableRow ??= StepsList.ItemTemplate;
        var rows = Theme.Options.InFormula ? (DataTemplate)Resources["FormulaRow"] : _tableRow;
        if (!ReferenceEquals(StepsList.ItemTemplate, rows))
            StepsList.ItemTemplate = rows;
        StepsHeading.Text = Theme.Options.InFormula ? "" : "Steps";
        if (Theme.Options.InFormula)
            EditHeader.Margin = new Thickness(0, 0, 0, 6);
        else
            EditHeader.SetResourceReference(MarginProperty, ThemeKeys.GapHeading);
        ShowFormulaRows();
    }

    /// <summary>
    ///     With names edited in the formula: each step's line in colour, and the formula's start and end
    ///     round them. <paramref name="at" /> is the row the keyboard came to.
    /// </summary>
    private void ShowFormulaRows(UnnestStepRowVm? at = null)
    {
        _at = at ?? _at;
        // The frame asks before the constructor has set the fields, and the constructor asks again.
        if (_result == null || StepsList.ItemsSource == null)
            return;
        var on = Theme.Options.InFormula;
        FormulaHead.Visibility = FormulaTail.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on)
            return;
        var names = _rows.Where(r => r.Include).Select(r => r.Name).ToList();
        CodeLine Line(string text) => new(text, names,
            _at is { Include: true } && text.IndexOf(_at.Name, StringComparison.OrdinalIgnoreCase) >= 0 ? _at.Name : null);
        foreach (var row in _rows)
            row.Code = Line(row.Rhs + ",");
        // With every step put back there is no LET.
        var bare = names.Count == 0;
        if (_result.Body == null)
        {
            // Some of it has no row: the whole formula goes under the rows that there are.
            FormulaHead.Visibility = Visibility.Collapsed;
            CodeLine.SetOf(FormulaTail, Line("\n" + _result.SynthesisedLet));
            return;
        }

        CodeLine.SetOf(FormulaHead, Line(bare ? "=" : "=LET("));
        CodeLine.SetOf(FormulaTail, Line("    " + _result.Body!.Replace("\n", "\n    ") + (bare ? "" : "\n)")));
    }

    // Colouring every line again at each letter holds up typing once the formula is long.
    private DebouncedAction? _rowsLater;

    private void ShowFormulaRowsSoon()
    {
        _rowsLater ??= new DebouncedAction(TimeSpan.FromMilliseconds(120), () => ShowFormulaRows());
        if (_result.SynthesisedLet.Length > 400)
            _rowsLater.Trigger();
        else
            ShowFormulaRows();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        SavedFormula = null;
        DialogResult = false;
        Close();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CancelButton_Click(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter
            && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control
            && SaveButton.IsEnabled)
        {
            SaveButton_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    /// <summary>
    ///     Include-all / inline-all in one click. We drive the rows explicitly
    ///     rather than trusting the three-state checkbox's own toggle: if every
    ///     row is already included, this inlines them all (collapsing toward a
    ///     nested formula); otherwise it includes them all. The header's tri-state
    ///     is then re-derived from the rows by <see cref="UpdateSelectAllState" />.
    /// </summary>
    private void SelectAllCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_rows.Count == 0) return;

        var includeAll = !_rows.All(r => r.Include);

        _suppressRecompute = true;
        try
        {
            foreach (var vm in _rows)
                vm.Include = includeAll;
        }
        finally
        {
            _suppressRecompute = false;
        }

        UpdateSaveButtonEnabled(RevalidateNames());
        RecomputeAndRefresh();
    }

    /// <summary>
    ///     Re-derives the header checkbox from the rows: checked when all are
    ///     included, unchecked when none, indeterminate when mixed. Disabled when
    ///     there are no rows. Setting <c>IsChecked</c> here never re-enters
    ///     <see cref="SelectAllCheck_Click" /> (that only fires on user clicks).
    /// </summary>
    private void UpdateSelectAllState()
    {
        if (_rows.Count == 0)
        {
            SelectAllCheck.IsEnabled = false;
            SelectAllCheck.IsChecked = false;
            return;
        }

        SelectAllCheck.IsEnabled = true;
        var included = _rows.Count(r => r.Include);
        SelectAllCheck.IsChecked = included == 0
            ? false
            : included == _rows.Count
                ? true
                : null;
    }

    private void NameTextBox_GotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox tb)
            tb.SelectAll();
    }

    private void NameTextBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not TextBox tb) return;
        if (tb.IsKeyboardFocusWithin) return;
        tb.Focus();
        e.Handled = true;
    }

    private void BuildRowsFromSteps(IReadOnlyList<UnnestStepRow> steps)
    {
        _suppressRecompute = true;
        try
        {
            foreach (var v in _rows)
                v.PropertyChanged -= Row_PropertyChanged;
            _rows.Clear();

            foreach (var step in steps)
            {
                var vm = new UnnestStepRowVm(step);
                vm.PropertyChanged += Row_PropertyChanged;
                _rows.Add(vm);
            }
        }
        finally
        {
            _suppressRecompute = false;
        }
    }

    private void Row_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_suppressRecompute) return;
        if (e.PropertyName is not (nameof(UnnestStepRowVm.Name)
            or nameof(UnnestStepRowVm.Include)))
            return;

        UpdateSaveButtonEnabled(RevalidateNames());
        RecomputeAndRefresh();
    }

    private void RecomputeAndRefresh()
    {
        var rowStates = _rows
            .Select(r => new UnnestRowState(r.Key, r.Name, r.Include))
            .ToList();

        var newResult = _recompute(rowStates);
        if (newResult.Diagnostic != null)
            return;

        _suppressRecompute = true;
        try
        {
            _result = newResult;
            PreviewText.Text = newResult.SynthesisedLet;

            // The engine re-renders each step's RHS as Include toggles change
            // which children collapse to names; push the fresh text back into
            // the existing VMs (matched by Key) so the row list stays stable.
            var rhsByKey = newResult.Steps.ToDictionary(s => s.Key, s => s.Rhs, StringComparer.Ordinal);
            foreach (var vm in _rows)
            {
                if (rhsByKey.TryGetValue(vm.Key, out var rhs))
                    vm.Rhs = rhs;
                if (newResult.Kept.ContainsKey(vm.Key))
                    vm.Include = true;
            }
        }
        finally
        {
            _suppressRecompute = false;
        }

        ShowFormulaRowsSoon();
        UpdateSaveButtonEnabled(RevalidateNames());
        UpdateSelectAllState();
    }

    /// <summary>
    ///     Stamps each row's <see cref="UnnestStepRowVm.IsNameValid" /> based on
    ///     per-row canonicality (shape, via <see cref="ExcelNameValidator" />)
    ///     and cross-row uniqueness among included rows. Un-included rows are
    ///     never invalid (their name isn't emitted). Returns true when every
    ///     included row is valid AND no duplicates exist.
    /// </summary>
    private bool RevalidateNames()
    {
        var included = _rows.Where(r => r.Include).ToList();
        var dupes = included
            .GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .SelectMany(g => g)
            .ToHashSet();

        var allValid = true;
        foreach (var vm in _rows)
        {
            bool valid;
            if (!vm.Include)
                valid = true;
            else
            {
                var shapeOk = ExcelNameValidator.Validate(vm.Name).IsValid;
                valid = shapeOk && !dupes.Contains(vm) && !_result.NameClashes.ContainsKey(vm.Key);
                if (!valid) allValid = false;
            }

            vm.IsNameValid = valid;
        }

        return allValid && _result.NameClashes.Count == 0;
    }

    private void UpdateSaveButtonEnabled(bool allValid)
    {
        _namesValid = allValid;
        // A zero-step formula (or one with every step inlined) still produces a
        // valid no-op rewrite, so Save stays enabled — there's simply nothing
        // to change. Only invalid names block Save.
        SaveButton.IsEnabled = allValid;
        RefreshStatusText();
    }

    private void RefreshStatusText()
    {
        if (!_namesValid)
        {
            StatusText.Text = _result.NameClashes.Values.FirstOrDefault() ?? InvalidNameStatusText;
            return;
        }

        if (_result.Kept.Count > 0)
        {
            StatusText.Text = NameMarks.KeptSummary(_result.Kept);
            return;
        }

        var stepCount = _rows.Count(r => r.Include);
        StatusText.Text = stepCount switch
        {
            0 => "No steps — nothing to unnest",
            1 => "1 step",
            _ => stepCount + " steps"
        };
    }
}

/// <summary>
///     Row view-model bound to <see cref="UnnestToLetWindow" />'s steps list.
///     Carries the step's <see cref="Key" /> identity (used to round-trip user
///     state back to the engine via <see cref="UnnestRowState" />), the
///     user-editable <see cref="Name" /> + <see cref="Include" />, the
///     read-only <see cref="Rhs" /> (refreshed by the engine as Include
///     toggles change which children collapse to names), and the origin
///     <see cref="BadgeText" />. <see cref="IsNameValid" /> is set by the
///     dialog on every validation pass and drives the red border on the Name
///     TextBox.
/// </summary>
public class UnnestStepRowVm : INotifyPropertyChanged
{
    private static Brush ActiveNameBrush => Theme.Brush(ThemeKeys.Name);

    private static Brush ActiveRhsBrush => Theme.Brush(ThemeKeys.Text);

    private static Brush MutedBrush => Theme.Brush(ThemeKeys.Off);

    private static Brush InvalidNameBorderBrush => Theme.Brush(ThemeKeys.FieldError);

    private static Brush DefaultNameBorderBrush => Theme.Brush(ThemeKeys.FieldBorder);

    private bool _include;
    private bool _isNameValid = true;
    private string _name;
    private string _rhs;

    public UnnestStepRowVm(UnnestStepRow step)
    {
        Key = step.Key;
        _name = step.Name;
        _rhs = step.Rhs;
        _include = step.Include;
        BadgeText = step.Origin switch
        {
            UnnestStepOrigin.Function => "function: " + step.OriginLabel,
            UnnestStepOrigin.Operator => "operator: " + step.OriginLabel,
            _ => "input" // UnnestStepOrigin.Value — an existing-LET input binding
        };
    }

    public string Key { get; }
    public string BadgeText { get; }

    /// <summary>Beside its line of formula, which already shows the function or operator.</summary>
    public string LineNote => BadgeText == "input" ? BadgeText : "";

    /// <summary>A long formula takes another line rather than being cut, in the looks.</summary>
    public TextWrapping Wrap => Theme.Words("", "wrap").Length > 0 ? TextWrapping.Wrap : TextWrapping.NoWrap;

    public double WrapHeight => Wrap == TextWrapping.Wrap ? 64 : double.PositiveInfinity;

    private CodeLine? _code;

    /// <summary>Its formula in colour, when names are edited in the formula.</summary>
    public CodeLine? Code
    {
        get => _code;
        internal set
        {
            if (_code is { } was && value is { } now && was.Text == now.Text && was.Marked == now.Marked && was.Names.SequenceEqual(now.Names))
                return;
            _code = value;
            OnPropertyChanged();
        }
    }

    public string Name
    {
        get => _name;
        set
        {
            if (_name == value) return;
            _name = value;
            OnPropertyChanged();
        }
    }

    public string Rhs
    {
        get => _rhs;
        set
        {
            if (_rhs == value) return;
            _rhs = value;
            OnPropertyChanged();
        }
    }

    public bool Include
    {
        get => _include;
        set
        {
            if (_include == value) return;
            _include = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(NameBrush));
            OnPropertyChanged(nameof(RhsBrush));
        }
    }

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

    public Brush NameBrush => Include ? ActiveNameBrush : MutedBrush;
    public Brush RhsBrush => Include ? ActiveRhsBrush : MutedBrush;
    public Brush NameBorderBrush => IsNameValid ? DefaultNameBorderBrush : InvalidNameBorderBrush;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The theme changed: every bound value is read again, and what is being typed stays.</summary>
    internal void Restyle() => OnPropertyChanged("");

    private void OnPropertyChanged([CallerMemberName] string? prop = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
    }
}