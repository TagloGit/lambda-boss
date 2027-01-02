using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GongSolutions.Wpf.DragDrop;

using LambdaBoss.UI.Theming;

namespace LambdaBoss.UI;

/// <summary>The fold to write once the LAMBDA is registered.</summary>
public record FoldWrite(string Formula, string Target);

public class LetInputRow : INotifyPropertyChanged
{
    public const string StateBadge = "state";
    public const string InputBadge = "input";

    private string _badge = "";
    private bool _isStateStepRow;
    private bool _isOptional;
    private bool _keep = true;
    private string _paramName = "";
    private string _defaultExpression = "";

    public string BindingName { get; set; } = "";
    public string RhsPreview { get; set; } = "";

    /// <summary>
    ///     The default expression for an optional param, editable in the row
    ///     template when <see cref="IsOptional" /> is set. Seeded with the
    ///     original RHS so the dialog opens showing the existing behaviour.
    /// </summary>
    public string DefaultExpression
    {
        get => _defaultExpression;
        set
        {
            _defaultExpression = value;
            OnChanged();
        }
    }

    /// <summary>
    ///     The read-only RHS preview is shown only while the row is not
    ///     optional; when optional, the editable default box takes its place.
    /// </summary>
    public bool ShowRhsPreview => !IsOptional;

    /// <summary>The row's role in a state step: <see cref="StateBadge" />, <see cref="InputBadge" /> or empty.</summary>
    public string Badge
    {
        get => _badge;
        set
        {
            _badge = value;
            OnChanged();
            OnChanged(nameof(ShowBadge));
            OnChanged(nameof(CanTakeInputBadge));
        }
    }

    public bool ShowBadge => Badge.Length > 0;

    /// <summary>
    ///     A state row's RHS is a whole SetVars call, so it's capped to leave room for the
    ///     parameter box. Ordinary rows stay uncapped.
    /// </summary>
    public double RhsPreviewMaxWidth => _isStateStepRow || !Theme.Options.Look.IsClassic ? 200 : double.PositiveInfinity;

    /// <summary>True on the rows of a state step that the input badge can move to.</summary>
    public bool CanTakeInputBadge => _isStateStepRow && Badge.Length == 0;

    public bool IsStateStepRow
    {
        get => _isStateStepRow;
        set
        {
            _isStateStepRow = value;
            OnChanged();
            OnChanged(nameof(CanTakeInputBadge));
        }
    }

    /// <summary>
    ///     Zero-based position in the original LET source order. Used to keep
    ///     unchecked rows sorted by source order.
    /// </summary>
    public int SourceIndex { get; set; }

    public string ParamName
    {
        get => _paramName;
        set
        {
            _paramName = value;
            OnChanged();
        }
    }

    public bool Keep
    {
        get => _keep;
        set
        {
            if (_keep == value) return;
            _keep = value;
            if (!_keep && _isOptional)
            {
                _isOptional = false;
                OnChanged(nameof(IsOptional));
                OnChanged(nameof(ShowRhsPreview));
            }
            OnChanged();
        }
    }

    public bool IsOptional
    {
        get => _isOptional;
        set
        {
            if (_isOptional == value) return;
            _isOptional = value;
            OnChanged();
            OnChanged(nameof(ShowRhsPreview));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnChanged([CallerMemberName] string? prop = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
    }
}

public partial class LetToLambdaWindow
{
    private static Brush ErrorBrush => Theme.Brush(ThemeKeys.Error);
    private static Brush InfoBrush => Theme.Brush(ThemeKeys.Warning);

    private readonly Func<string, string?> _resolveExistingRefersTo;
    private readonly ParsedLet _parsed;
    private readonly ObservableCollection<LetInputRow> _rows;
    private readonly bool _isStateStep;
    private readonly bool _stepsReadCells;
    private readonly IReadOnlyList<(string Input, LetCell Cell)> _cells = Array.Empty<(string, LetCell)>();
    private readonly string _absoluteNote;
    private string _foldName = "";
    private bool _madeRoom;
    private readonly EditedLambda? _edited;

    /// <summary>
    ///     Creates the dialog. <paramref name="resolveExistingRefersTo" />
    ///     returns the <c>RefersTo</c> of an existing workbook name (or
    ///     <c>null</c> if the name isn't taken). When the existing name is a
    ///     LAMBDA, Save proceeds as an overwrite so authors can round-trip
    ///     via Edit Lambda and re-register with the same name.
    ///     <paramref name="stateStep" /> is the recognised state step, or null to
    ///     treat the LET as an ordinary one.
    /// </summary>
    public LetToLambdaWindow(
        ParsedLet parsed,
        Func<string, string?> resolveExistingRefersTo,
        StateStep? stateStep = null)
        : this(parsed, resolveExistingRefersTo, stateStep, null)
    {
    }

    /// <param name="edited">The LAMBDA this LET came from by Edit Lambda: its name and inputs are where the dialog starts.</param>
    internal LetToLambdaWindow(
        ParsedLet parsed,
        Func<string, string?> resolveExistingRefersTo,
        StateStep? stateStep,
        EditedLambda? edited)
    {
        Theme.Attach(this, onChanged: OnThemeChanged);
        InitializeComponent();
        Ui.SetKey(SaveButton, "Ctrl+Enter");
        Ui.ReadableWhenOff(SaveButton);
        RowKeys.Attach(InputsList, LambdaNameBox, nameLast: true);
        _absoluteNote = OptionalWarningText.Text;
        WrapNameNote();
        RowKeys.EnterPresses(LambdaNameBox, SaveButton, () => NameErrorText.Visibility == Visibility.Visible);
        Ui.SetKey(CancelButton, "Esc");
        var layout = new DialogLayout(new DialogParts
        {
            Title = "LET to LAMBDA",
            Root = Root,
            Lead = new FrameworkElement[] { LeadLabel, LambdaNameBox, NameErrorText },
            EditLabel = EditLabel,
            Edit = EditFrame,
            Extras = new FrameworkElement[] { OptionalWarningText, FoldPanel },
            Footer = Footer,
            Status = StatusText
        });
        LookFrame.Attach(this, "let-to-lambda", l => LookFrame.DialogSize(l, hasResult: false), layout.Arrange);
        if (edited != null)
            parsed = LambdaEdits.WithInputs(parsed, edited);
        _parsed = parsed;
        _resolveExistingRefersTo = resolveExistingRefersTo;
        _isStateStep = stateStep != null;
        _edited = edited;
        EditedInput? Was(string name) => edited?.Inputs.FirstOrDefault(i => i.Cell == null && FormulaScopes.NameEquals(i.InLet, name));

        var rowBindings = stateStep != null
            ? StateStepParser.DialogBindings(parsed, stateStep)
            : parsed.Bindings.Where(b => !b.IsCalculation).ToList();

        _rows = new ObservableCollection<LetInputRow>(
            rowBindings.Select((b, i) => new LetInputRow
            {
                BindingName = b.Name,
                ParamName = b.Name,
                RhsPreview = b.RhsText,
                DefaultExpression = b.RhsText,
                // REDUCE passes exactly two arguments, so only the step's roles start kept.
                Keep = edited != null ? Was(b.Name) != null : stateStep == null || b == stateStep.StateBinding || b == stateStep.InputBinding,
                Badge = stateStep == null ? ""
                    : b == stateStep.StateBinding ? LetInputRow.StateBadge
                    : b == stateStep.InputBinding ? LetInputRow.InputBadge
                    : "",
                IsStateStepRow = stateStep != null,
                SourceIndex = i
            }));

        // A cell that a step reads itself stays as it is in the LAMBDA unless it is made an input.
        if (Theme.Options.On && stateStep == null)
        {
            // A name that stands nowhere in the formula, so that it can't be taken for another there.
            var taken = new HashSet<string>(parsed.Bindings.SelectMany(b => NameMarks.Words(b.RhsText).Prepend(b.Name))
                .Concat(NameMarks.Words(parsed.Body))
                .Concat(edited?.Inputs.Select(i => i.Name) ?? Enumerable.Empty<string>()), StringComparer.OrdinalIgnoreCase);
            var number = 1;
            string Free()
            {
                while (!taken.Add($"input_{number}") || resolveExistingRefersTo($"input_{number}") != null)
                    number++;
                return $"input_{number}";
            }

            _cells = LetCells.In(parsed).Select(c => (Free(), c)).ToList();
            foreach (var (input, cell) in _cells)
                _rows.Add(new LetInputRow
                {
                    BindingName = input,
                    ParamName = input,
                    RhsPreview = cell.Cell + (cell.ReadBy == null ? ", read by the result" : $", read by {cell.ReadBy}"),
                    DefaultExpression = cell.Cell,
                    Keep = false,
                    SourceIndex = _rows.Count
                });
        }

        // The inputs in the order its callers give them, and optional where they were; then the rest.
        if (edited != null)
        {
            var at = 0;
            foreach (var input in edited.Inputs)
            {
                var name = input.Cell == null ? input.InLet
                    : _cells.FirstOrDefault(c => string.Equals(c.Cell.Cell, input.Cell, StringComparison.OrdinalIgnoreCase)).Input;
                if (name == null || _rows.FirstOrDefault(r => FormulaScopes.NameEquals(r.BindingName, name)) is not { } row)
                    continue;
                row.Keep = true;
                row.ParamName = input.Name;
                _rows.Move(_rows.IndexOf(row), at++);
                row.IsOptional = input.Default != null;
                if (input.DefaultNow(input.Cell ?? row.RhsPreview) is { } value)
                    row.DefaultExpression = value;
            }
        }

        foreach (var row in _rows)
            row.PropertyChanged += Row_PropertyChanged;
        _rows.CollectionChanged += Rows_CollectionChanged;

        InputsList.ItemsSource = _rows;

        var keepHandler = new KeptRowReorderHandler();
        GongSolutions.Wpf.DragDrop.DragDrop.SetDragHandler(InputsList, keepHandler);
        GongSolutions.Wpf.DragDrop.DragDrop.SetDropHandler(InputsList, keepHandler);

        if (stateStep != null)
        {
            ShowFold(parsed, stateStep);

            // An Edit Lambda stepper prototype names its step: offer it, so saving back is one Enter (#447).
            var stepName = StateStepper.PrototypeStepName(stateStep.StateBinding.RhsText, resolveExistingRefersTo);
            if (stepName != null)
            {
                LambdaNameBox.Text = stepName;
                LambdaNameBox.SelectAll();
            }
        }

        if (edited != null)
        {
            LambdaNameBox.Text = edited.Name;
            LambdaNameBox.SelectAll();
        }

        // The note is about these references too, so it can be there from the start.
        var names = parsed.Bindings.Select(b => b.Name).ToList();
        _stepsReadCells = parsed.Bindings.Where(b => b.IsCalculation).Select(b => b.RhsText).Append(parsed.Body)
            .Any(text => LetToLambdaBuilder.AbsolutizeCellRefs(text, names) != text);
        UpdateAbsolutizeWarningVisibility();

        LambdaNameBox.Focus();
        UpdateSaveEnabled();
    }

    /// <summary>
    ///     Populated on successful Save. Null if cancelled.
    /// </summary>
    public LambdaGenerationRequest? Result { get; private set; }

    /// <summary>
    ///     Populated on Save when the fold is complete and has a target cell.
    /// </summary>
    public FoldWrite? FoldToWrite { get; private set; }

    private void ShowFold(ParsedLet parsed, StateStep step)
    {
        if (!LookFrame.Remembers("let-to-lambda"))
            Height += 110;
        FoldPanel.Visibility = Visibility.Visible;
        FoldBox.Text = StateFold.Build(StateFold.Seed(parsed, step), "");

        // Name, fold, target: the path under the clock, ahead of the input rows.
        LambdaNameBox.TabIndex = 0;
        FoldBox.TabIndex = 1;
        FoldTargetBox.TabIndex = 2;

        UpdateAbsolutizeWarningVisibility();
    }

    private void FoldBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Queued, because tabbing into a TextBox selects its text after this event.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            var caret = StateFold.InputsCaret(FoldBox.Text);
            if (caret >= 0) FoldBox.CaretIndex = caret;
        }));
    }

    private void Fold_TextChanged(object sender, TextChangedEventArgs e)
    {
        var target = FoldTargetBox.Text.Trim();
        var complete = StateFold.IsComplete(FoldBox.Text);

        if (target.Length == 0)
            FoldHintText.Text = "Blank writes nothing. Ctrl+C copies the fold.";
        else if (!StateFold.IsCellAddress(target))
            FoldHintText.Text = "Not a cell on this sheet, so nothing will be written.";
        else if (!complete)
            FoldHintText.Text = "Needs a seed and inputs before it can be written.";
        else
            FoldHintText.Text = $"Written to {target.ToUpperInvariant()} after Save.";
    }

    private void MakeInput_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: LetInputRow row }) return;

        var previous = _rows.FirstOrDefault(r => r.Badge == LetInputRow.InputBadge);
        if (previous != null)
        {
            previous.Badge = "";
            previous.Keep = false;
        }

        row.Badge = LetInputRow.InputBadge;
        row.Keep = true;

        var stateIndex = _rows.IndexOf(_rows.First(r => r.Badge == LetInputRow.StateBadge));
        _rows.Move(_rows.IndexOf(row), stateIndex + 1);

        // The clicked button has just collapsed, so give the keyboard somewhere to be.
        LambdaNameBox.Focus();
    }

    private void CopyFold()
    {
        try
        {
            Clipboard.SetText(FoldBox.Text);
            FoldHintText.Text = "Fold copied.";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            // Another app holds the clipboard; say so rather than pretend.
            FoldHintText.Text = "Clipboard busy: copy again.";
        }
    }

    private void Row_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LetInputRow.Keep) && sender is LetInputRow row)
            RepositionAfterKeepChanged(row);

        if (e.PropertyName is nameof(LetInputRow.IsOptional) or nameof(LetInputRow.Keep))
            UpdateAbsolutizeWarningVisibility();

        UpdateSaveEnabled();
    }

    private void UpdateAbsolutizeWarningVisibility()
    {
        var anyAbsolutized = _stepsReadCells || _rows.Any(r => (r.Keep && r.IsOptional) || !r.Keep);
        OptionalWarningText.Visibility = anyAbsolutized ? Visibility.Visible : Visibility.Collapsed;
        var left = _cells.Where(c => _rows.Any(r => r.BindingName == c.Input && !r.Keep)).Select(c => c.Cell.Cell).ToList();
        OptionalWarningText.Text = left.Count == 0 ? _absoluteNote
            : $"Every call will read {string.Join(", ", left)} itself, whichever row it is in. Tick {(left.Count == 1 ? "it" : "one")} above to make it an input.";
        if (!anyAbsolutized || _madeRoom || !IsVisible)
            return;
        _madeRoom = true;
        OptionalWarningText.Measure(new Size(Math.Max(100, Root.ActualWidth), double.PositiveInfinity));
        LookFrame.MakeRoom(this, OptionalWarningText.DesiredSize.Height);
    }

    /// <summary>
    ///     Maintain the invariant that <see cref="_rows" /> is [kept rows in
    ///     user-chosen order] followed by [unchecked rows in source order] by
    ///     moving the row that just changed Keep into its correct slot.
    /// </summary>
    private void RepositionAfterKeepChanged(LetInputRow row)
    {
        var currentIndex = _rows.IndexOf(row);
        if (currentIndex < 0) return;

        int targetIndex;
        if (row.Keep)
        {
            // Append to end of kept section.
            targetIndex = _rows.Count(r => r != row && r.Keep);
        }
        else
        {
            var keptCount = _rows.Count(r => r != row && r.Keep);
            var uncheckedBefore = _rows.Count(r =>
                r != row && !r.Keep && r.SourceIndex < row.SourceIndex);
            targetIndex = keptCount + uncheckedBefore;
        }

        if (targetIndex != currentIndex)
            _rows.Move(currentIndex, targetIndex);
    }

    private void MoveRowUp(LetInputRow row)
    {
        if (!row.Keep) return;
        var index = _rows.IndexOf(row);
        if (index <= 0) return;
        // Find previous kept row.
        for (var i = index - 1; i >= 0; i--)
        {
            if (_rows[i].Keep)
            {
                _rows.Move(index, i);
                UpdateSaveEnabled();
                return;
            }
        }
    }

    private void MoveRowDown(LetInputRow row)
    {
        if (!row.Keep) return;
        var index = _rows.IndexOf(row);
        if (index < 0) return;
        for (var i = index + 1; i < _rows.Count; i++)
        {
            if (_rows[i].Keep)
            {
                _rows.Move(index, i);
                UpdateSaveEnabled();
                return;
            }
        }
    }

    private void InputRow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var alt = (Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt;
        if (!alt) return;
        if (e.Key != Key.Up && e.Key != Key.Down && e.SystemKey != Key.Up && e.SystemKey != Key.Down)
            return;

        if (sender is not FrameworkElement { DataContext: LetInputRow row }) return;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Up)
            MoveRowUp(row);
        else if (key == Key.Down)
            MoveRowDown(row);
        e.Handled = true;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CancelButton_Click(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }

        if (_isStateStep
            && e.Key == Key.C
            && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control
            && Keyboard.FocusedElement is not TextBox { SelectionLength: > 0 })
        {
            CopyFold();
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

    private void Rows_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // Reorder via drag/drop fires Move; keep validation in sync.
        if (e.Action == NotifyCollectionChangedAction.Move)
            UpdateSaveEnabled();
    }

    private void LambdaNameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isStateStep) SyncFoldName();

        UpdateSaveEnabled();
    }

    private void SyncFoldName()
    {
        var name = LambdaNameBox.Text.Trim();
        if (name.Length > 0 && !ExcelNameValidator.Validate(name).IsValid) return;

        // An unreadable fold stays as it is and keeps the old name, so a later change still finds it.
        var updated = StateFold.WithLambdaName(FoldBox.Text, _foldName, name);
        if (updated == FoldBox.Text) return;

        var caret = FoldBox.CaretIndex;
        FoldBox.Text = updated;
        FoldBox.CaretIndex = caret;
        _foldName = name;
    }

    private void UpdateSaveEnabled()
    {
        var name = LambdaNameBox.Text.Trim();
        var validation = ExcelNameValidator.Validate(name);

        if (!validation.IsValid)
        {
            ShowNameError(validation.Error!);
            SaveButton.IsEnabled = false;
            return;
        }

        var existingRefersTo = _resolveExistingRefersTo(name);
        if (existingRefersTo != null)
        {
            if (LambdaSignatureParser.IsLambdaFormula(existingRefersTo))
            {
                var breaks = Theme.Options.On ? BreaksCalls(existingRefersTo) : null;
                ShowNameInfo(!Theme.Options.On ? $"'{name}' already exists — Save will overwrite the existing LAMBDA."
                    : breaks == null && _edited != null && FormulaScopes.NameEquals(name, _edited.Name)
                        ? $"This is {name}. Ctrl+Enter saves over it, and the calls to it still fit."
                    : breaks != null ? $"'{name}' already exists. {breaks} Ctrl+Enter overwrites it."
                    : $"'{name}' already exists. Ctrl+Enter overwrites it.");
            }
            else
            {
                ShowNameError(
                    $"'{name}' already exists in this workbook and is not a LAMBDA. Choose another name.");
                SaveButton.IsEnabled = false;
                return;
            }
        }
        else
        {
            HideNameError();
        }

        // Validate rows: kept rows must have non-empty unique param names
        // not colliding with any retained LET binding name.
        var keptRows = _rows.Where(r => r.Keep).ToList();
        if (keptRows.Any(r => string.IsNullOrWhiteSpace(r.ParamName)))
        {
            StatusText.Text = "Every kept input needs a parameter name.";
            SaveButton.IsEnabled = false;
            return;
        }

        var dup = keptRows
            .GroupBy(r => r.ParamName.Trim(), StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(g => g.Count() > 1);
        if (dup != null)
        {
            StatusText.Text = $"Duplicate parameter name: '{dup.Key}'.";
            SaveButton.IsEnabled = false;
            return;
        }

        var blankDefault = keptRows
            .FirstOrDefault(r => r.IsOptional && string.IsNullOrWhiteSpace(r.DefaultExpression));
        if (blankDefault != null)
        {
            StatusText.Text = $"Optional input '{blankDefault.ParamName}' needs a default value.";
            SaveButton.IsEnabled = false;
            return;
        }

        var retainedBindingNames = _parsed.Bindings
            .Where(b => (b.IsCalculation && keptRows.All(r => r.BindingName != b.Name))
                || _rows.Any(r => r.BindingName == b.Name && !r.Keep))
            .Select(b => b.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var collidingParam = keptRows
            .FirstOrDefault(r => retainedBindingNames.Contains(r.ParamName.Trim()));
        if (collidingParam != null)
        {
            StatusText.Text =
                $"Parameter '{collidingParam.ParamName}' collides with an internal binding.";
            SaveButton.IsEnabled = false;
            return;
        }

        // A new name can mean something else inside the formula (#629): the builder knows.
        try
        {
            LetToLambdaBuilder.Build(Request());
        }
        catch (InvalidOperationException ex)
        {
            StatusText.Text = ex.Message;
            SaveButton.IsEnabled = false;
            return;
        }

        StatusText.Text = "";
        SaveButton.IsEnabled = true;
    }

    private string? BreaksCalls(string refersTo)
    {
        try
        {
            return LambdaEdits.BreaksCalls(LambdaSignatureParser.Parse(refersTo),
                _rows.Where(r => r.Keep).Select(r => new NewInput(r.BindingName, r.ParamName.Trim(), r.IsOptional)).ToList());
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private void ShowNameError(string message)
    {
        NameErrorText.Text = message;
        NameErrorText.Foreground = ErrorBrush;
        NameErrorText.Visibility = Visibility.Visible;
    }

    private void ShowNameInfo(string message)
    {
        NameErrorText.Text = message;
        NameErrorText.Foreground = InfoBrush;
        NameErrorText.Visibility = Visibility.Visible;
    }

    private void HideNameError()
    {
        NameErrorText.Text = "";
        NameErrorText.Visibility = Visibility.Collapsed;
    }

    private LambdaGenerationRequest Request()
    {
        var inputs = _rows
            .Where(r => r.Keep || _cells.All(c => c.Input != r.BindingName))
            .Select(r => new InputChoice(
                r.BindingName,
                r.ParamName.Trim(),
                r.Keep,
                r.IsOptional,
                r.IsOptional ? r.DefaultExpression.Trim() : null))
            .ToList();

        var roles = _isStateStep
            ? new StateStepRoles(
                _rows.First(r => r.Badge == LetInputRow.StateBadge).BindingName,
                _rows.FirstOrDefault(r => r.Badge == LetInputRow.InputBadge)?.BindingName)
            : null;
        var let = _cells.Where(c => _rows.Any(r => r.BindingName == c.Input && r.Keep))
            .Aggregate(_parsed, (made, c) => LetCells.WithInput(made, c.Input, c.Cell.Cell));
        return new LambdaGenerationRequest(LambdaNameBox.Text.Trim(), let, inputs, roles);
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isStateStep)
        {
            var target = FoldTargetBox.Text.Trim();
            if (StateFold.IsCellAddress(target) && StateFold.IsComplete(FoldBox.Text))
                FoldToWrite = new FoldWrite(FoldBox.Text.Trim(), target);
        }

        Result = Request();
        DialogResult = true;
        Close();
    }

    // The name's message takes its brush from code, so it is set again.
    private void OnThemeChanged()
    {
        WrapNameNote();
        UpdateSaveEnabled();
    }

    private void WrapNameNote() =>
        NameErrorText.TextWrapping = Theme.Options.On ? TextWrapping.Wrap : TextWrapping.NoWrap;

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        Result = null;
        DialogResult = false;
        Close();
    }
}

/// <summary>
///     Restricts gong-wpf-dragdrop reorder to kept rows on both ends.
///     Unchecked rows can't be dragged or dropped onto, which preserves
///     the kept-rows-first invariant in <c>_rows</c>. The base
///     <see cref="DefaultDropHandler" /> already does the right
///     <c>ObservableCollection.Move</c> for same-collection reorders.
/// </summary>
internal class KeptRowReorderHandler : DefaultDropHandler, IDragSource
{
    private readonly DefaultDragHandler _dragBase = new();

    public override void DragOver(IDropInfo dropInfo)
    {
        if (dropInfo.Data is LetInputRow source
            && dropInfo.TargetItem is LetInputRow target
            && source.Keep
            && target.Keep)
        {
            base.DragOver(dropInfo);
        }
        else
        {
            dropInfo.Effects = DragDropEffects.None;
            dropInfo.DropTargetAdorner = null;
        }
    }

    public void StartDrag(IDragInfo dragInfo)
    {
        if (dragInfo.SourceItem is LetInputRow row && row.Keep)
            _dragBase.StartDrag(dragInfo);
        else
            dragInfo.Effects = DragDropEffects.None;
    }

    public bool CanStartDrag(IDragInfo dragInfo) =>
        dragInfo.SourceItem is LetInputRow row && row.Keep && _dragBase.CanStartDrag(dragInfo);

    public void Dropped(IDropInfo dropInfo) => _dragBase.Dropped(dropInfo);

    public void DragDropOperationFinished(DragDropEffects operationResult, IDragInfo dragInfo) =>
        _dragBase.DragDropOperationFinished(operationResult, dragInfo);

    public void DragCancelled() => _dragBase.DragCancelled();

    public bool TryCatchOccurredException(Exception exception) =>
        _dragBase.TryCatchOccurredException(exception);
}
