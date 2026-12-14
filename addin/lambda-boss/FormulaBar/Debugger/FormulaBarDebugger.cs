using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

using LambdaBoss.Common;
using LambdaBoss.FormulaBar.Editor;
using LambdaBoss.FormulaBar.Folds;
using LambdaBoss.FormulaBar.Results;

namespace LambdaBoss.FormulaBar.Debugger;

/// <summary>
///     Fold steppers in the editor and the debugger panel (spec 0023, #7–#10, #15–#17, #26).
///     <list type="bullet">
///         <item>
///             Every fold <see cref="FoldFinder" /> finds gets a <c>‹ k / n ›</c> after its LAMBDA's
///             parameters (inline UI, never in the text). n is counted at the outer folds' steps; a
///             fold that can't be counted shows <c>–</c> with the reason on hover.
///         </item>
///         <item>
///             Click ‹ ›, or with the caret in the LAMBDA's body Alt+Left/Right (Alt+Home/End for the
///             first/last step). Stepping an outer fold re-counts the inner ones (their k clamped).
///             Evaluation after a step waits for 120 ms of quiet (a held Alt+Right).
///         </item>
///         <item>
///             While steppers exist, F9 / Ctrl+Click / auto-on-<c>)</c> / pins on a span in a stepped
///             body evaluate at the current steps (<see cref="FormulaBarResults.StepContext" />), pins
///             re-evaluate on a step, and a step card shows the stepped fold's body at step k.
///         </item>
///         <item>Ctrl+Shift+G toggles the <see cref="DebuggerPanel" /> under the editor.</item>
///     </list>
///     Steppers are live while the overlay edits, or while the panel is open on the cell it was
///     opened on (Ctrl+Shift+G, or "Debug this cell" in it). Counting and the panel's evaluations
///     are COM writes, which clear Excel's undo, so a move of Excel's selection never starts them.
///     Window thread only.
/// </summary>
internal sealed class FormulaBarDebugger
{
    private const int CountDelayMs = 300;
    private const int StepDelayMs = 120;

    private readonly FormulaBarOverlay _overlay;
    private readonly FormulaBarResults _results;
    private readonly StepperGenerator _generator = new();
    private readonly DispatcherTimer _countTimer;
    private readonly DispatcherTimer _stepTimer;
    private readonly StackPanel _stepCardHost = new() { Visibility = Visibility.Collapsed };
    private readonly ResultCard _stepCard = new(pinnable: false);

    private SourceCell? _source;
    private int _countGeneration;
    private int _cardGeneration;
    private string? _activeKey;
    private bool _stepCardClosed;
    private SourceCell? _panelSource;
    private bool _shutdown;

    /// <summary>The docked panel was closed by the end of an edit: the next edit opens it again.</summary>
    private bool _reopenOnEdit;

    public FormulaBarDebugger(FormulaBarOverlay overlay, FormulaBarResults results)
    {
        _overlay = overlay;
        _results = results;
        var editor = overlay.Editor;
        editor.TextArea.TextView.ElementGenerators.Add(_generator);

        _stepCard.CloseClicked += (_, _) =>
        {
            _stepCardClosed = true;
            HideStepCard();
            _overlay.ReturnFocusToExcel();
        };
        _stepCardHost.Children.Add(_stepCard);
        Panel = new DebuggerPanel(this);
        overlay.ExtrasPanel.Children.Add(_stepCardHost);
        overlay.ExtrasPanel.Children.Add(Panel);

        results.StepContext = (text, start, end) =>
            IsLive && _overlay.Source is { } src
                ? State.ContextForSpan(text, start, end, src.Sheet, src.Address, src.Workbook)
                : null;

        _countTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(CountDelayMs) };
        _countTimer.Tick += (_, _) => Recount();
        _stepTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(StepDelayMs) };
        _stepTimer.Tick += (_, _) => AfterStep();

        editor.TextChanged += (_, _) => ScheduleCount();
        editor.TextArea.PreviewKeyDown += OnEditorKeyDown;
        editor.TextArea.Caret.PositionChanged += (_, _) => Panel.CaretMoved();
        overlay.SourceChanged += (_, _) => OnSourceChanged();
        overlay.EditStarted += (_, _) =>
        {
            // The sheet's data may have changed since the counts: count again, using them meanwhile.
            State.MarkStale();
            if (_reopenOnEdit)
            {
                // Closed when the last edit ended (docked): back on the cell now being edited.
                _reopenOnEdit = false;
                OpenPanel(true);
                return;
            }

            ScheduleCount();
        };
        overlay.EditEnded += (_, _) =>
        {
            // Docked, the panel hangs under the bar over the grid's top rows, where clicks would land
            // on it: it closes with the edit and comes back on the next one. Floating, it stays.
            if (Panel.IsOpen && !_overlay.IsFloating && !_shutdown)
            {
                OpenPanel(false);
                _reopenOnEdit = true; // after OpenPanel, which forgets it
                return;
            }

            ScheduleCount();
        };
        overlay.PreviewKeyDown += OnWindowKeyDown;
        overlay.PreviewMouseLeftButtonDown += OnWindowMouseDown;
    }

    // ------------------------------------------------------------ for the panel

    public FormulaBarOverlay Overlay => _overlay;

    public StepperState State { get; } = new();

    public FoldStepper Stepper { get; } = new();

    public DebuggerPanel Panel { get; }

    /// <summary>
    ///     Steppers are drawn and used, and the panel evaluates: the overlay edits, or the panel is
    ///     open on the cell it was opened on.
    /// </summary>
    public bool IsLive =>
        !_shutdown && (_overlay.IsEditing
                       || (Panel.IsOpen && _panelSource is not null && _panelSource == _overlay.Source));

    /// <summary>The fold last stepped (still in the text), or null.</summary>
    public Fold? ActiveFold => _activeKey is null ? null : State.Folds.FirstOrDefault(f => State.KeyOf(f) == _activeKey);

    /// <summary>The context for <paramref name="fold" /> at the chosen steps, or null when no cell is shown.</summary>
    public FoldContext? ContextFor(Fold fold) =>
        _overlay.Source is { } src ? State.ContextFor(fold, src.Sheet, src.Address, src.Workbook) : null;

    /// <summary>A context with no fold stepped (variables read outside any fold), or null when no cell is shown.</summary>
    public FoldContext? EmptyContext() =>
        _overlay.Source is { } src
            ? new FoldContext(State.Formula, src.Sheet, Array.Empty<FoldStep>(), src.Address, src.Workbook)
            : null;

    /// <summary>True when the folds were found in the text the editor shows now.</summary>
    public bool IsCurrent => State.Formula == _overlay.Text;

    /// <summary>
    ///     Ctrl+Shift+G: opens the panel on the shown cell, or closes it. Open on another cell (the
    ///     selection moved), it moves to this one.
    /// </summary>
    public void TogglePanel()
    {
        var close = Panel.IsOpen && _panelSource == _overlay.Source;
        OpenPanel(!close);
    }

    /// <summary>Opens the panel on the shown cell (that cell may now be evaluated), or closes it.</summary>
    public void OpenPanel(bool open)
    {
        if (_shutdown)
            return;
        _reopenOnEdit = false; // an explicit open or close stands
        _panelSource = open ? _overlay.Source : null;
        Panel.SetOpen(open);
        _overlay.RequestLayout();
        ScheduleCount(immediately: true);
    }

    /// <summary>The switch went off: stop the timers and every evaluation still to come. Window thread.</summary>
    public void Shutdown()
    {
        _shutdown = true;
        _countTimer.Stop();
        _stepTimer.Stop();
        _countGeneration++;
        _cardGeneration++;
        _results.StepContext = null;
        Panel.Shutdown();
    }

    /// <summary>Moves <paramref name="fold" />'s step; evaluation follows after a short pause.</summary>
    public void Step(Fold fold, StepMove move, int to = 1)
    {
        if (!IsCurrent)
            return;
        var before = State.K(fold);
        State.Step(fold, move, to);
        if (State.K(fold) == before)
            return;
        // A count in flight was made at the old step: it mustn't be stored (AfterStep counts again).
        _countGeneration++;
        _activeKey = State.KeyOf(fold);
        _stepCardClosed = false;
        Redraw();
        Panel.StepChanged();
        _stepTimer.Stop();
        _stepTimer.Start();
    }

    // ------------------------------------------------------------ counting

    private void ScheduleCount(bool immediately = false)
    {
        _countTimer.Stop();
        if (_shutdown)
            return;
        if (immediately)
            Recount();
        else
            _countTimer.Start();
    }

    private void OnSourceChanged()
    {
        // Another cell: its folds start at step 1. The same cell re-read (after a commit) keeps them.
        if (_overlay.Source != _source)
        {
            _source = _overlay.Source;
            State.Clear();
            _activeKey = null;
            _stepCardClosed = false;
            HideStepCard();
            Panel.SourceChanged();
        }

        ScheduleCount();
    }

    /// <summary>Finds the folds in the text and counts the ones not counted yet, outer first.</summary>
    private async void Recount()
    {
        _countTimer.Stop();
        var generation = ++_countGeneration;
        if (_shutdown)
            return;
        try
        {
            var text = _overlay.Text;
            if (!IsLive || _overlay.Source is null || !ResultTargets.Parses(text))
            {
                // Mid-typing the text doesn't parse: the steppers go until it does. Their steps are
                // kept (also while not live), so they come back where they were.
                ClearMarks();
                HideStepCard();
                Panel.Refresh();
                return;
            }

            var changed = State.Update(text);
            Redraw();
            if (await CountMissing(generation) is not { } counted)
                return;
            if (changed || counted > 0)
                Settled();
            else
                Panel.Refresh();
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/steppers count", ex);
        }
    }

    /// <summary>A step changed: re-count the inner folds, then the step card, pins and panel.</summary>
    private async void AfterStep()
    {
        _stepTimer.Stop();
        var generation = ++_countGeneration;
        try
        {
            if (_shutdown || !IsLive || !IsCurrent)
                return;
            if (await CountMissing(generation) is null)
                return;
            Settled();
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/steppers step", ex);
        }
    }

    /// <summary>
    ///     Counts every fold not counted (or stale), outer before inner: how many it counted, or null
    ///     when a newer count or a step took over. A count is stored only at the outer steps it was
    ///     made at.
    /// </summary>
    private async Task<int?> CountMissing(int generation)
    {
        var text = State.Formula;
        var counted = 0;
        foreach (var fold in State.Folds.OrderBy(f => f.Depth).ToList())
        {
            if (!State.NeedsCount(fold))
                continue;
            if (fold.StepRefusal is { } why)
            {
                State.SetCount(fold, null, why);
                continue;
            }

            if (fold.Parent is { } parent && !State.IsSteppable(parent))
            {
                State.SetCount(fold, null, "Its outer fold can't be stepped.");
                continue;
            }

            if (ContextFor(fold) is not { } ctx)
                return null;
            var at = State.OuterSteps(fold);
            var n = await Stepper.CountAsync(fold, ctx);
            if (generation != _countGeneration || State.Formula != text || !IsLive)
                return null;
            if (!State.SetCount(fold, n, n is null ? WhyNoCount(fold) : null, at))
                return null;
            counted++;
            Redraw();
        }

        return generation == _countGeneration ? counted : null;
    }

    private static string WhyNoCount(Fold fold) =>
        fold.Kind == FoldKind.Map && fold.Arrays.Count > 1
            ? FoldStepper.ShapesDiffer
            : "The steps couldn't be counted: the fold's array is an error, or Excel didn't answer.";

    /// <summary>Counts are in: the step card, the pins and the panel follow the steps.</summary>
    private void Settled()
    {
        Redraw();
        ShowStepCard();
        _results.RefreshPinsNow();
        Panel.Refresh();
    }

    // ------------------------------------------------------------ drawing

    private void Redraw()
    {
        if (!IsLive || !IsCurrent)
        {
            ClearMarks();
            return;
        }

        var marks = State.Folds
            .Select(f => new StepperMark(StepperState.StepperOffset(f), f, State.Label(f), State.IsSteppable(f), ToolTipFor(f)))
            .GroupBy(m => m.Offset).Select(g => g.First())
            .OrderBy(m => m.Offset)
            .ToList();
        if (_generator.SetMarks(marks))
            _overlay.Editor.TextArea.TextView.Redraw();
    }

    private void ClearMarks()
    {
        if (_generator.SetMarks(Array.Empty<StepperMark>()))
            _overlay.Editor.TextArea.TextView.Redraw();
    }

    private string ToolTipFor(Fold fold)
    {
        if (!State.IsCounted(fold))
            return "Counting the steps…";
        if (!State.IsSteppable(fold))
            return State.Refusal(fold) ?? fold.StepRefusal ?? "Its outer fold can't be stepped.";
        var name = fold.Kind.ToString().ToUpperInvariant();
        var acc = fold.Kind is FoldKind.Reduce or FoldKind.Scan && fold.Parameters.Count > 0
            ? $" {fold.Parameters[0].Name} is the value going into the step."
            : "";
        return $"{name} step {State.K(fold).ToString(CultureInfo.InvariantCulture)} of "
               + $"{State.Count(fold)!.Value.ToString(CultureInfo.InvariantCulture)}.{acc} "
               + "Caret in the body: Alt+Left/Right, Alt+Home/End. Ctrl+Shift+G: debugger.";
    }

    // ------------------------------------------------------------ the step card

    /// <summary>The body of the fold last stepped, at its step (as the competitor shows under the stepper).</summary>
    private async void ShowStepCard()
    {
        var generation = ++_cardGeneration;
        try
        {
            if (_stepCardClosed || !IsLive || ActiveFold is not { } fold || !State.IsSteppable(fold)
                || ContextFor(fold) is not { } ctx)
            {
                HideStepCard();
                return;
            }

            var text = State.Formula;
            var body = text.Substring(fold.Body.Start, fold.Body.Length);
            var title = $"step {State.K(fold).ToString(CultureInfo.InvariantCulture)}/"
                        + $"{State.Count(fold)!.Value.ToString(CultureInfo.InvariantCulture)}: {body}";
            if (_stepCardHost.Visibility != Visibility.Visible)
            {
                _stepCard.ShowPending(title);
                _stepCardHost.Visibility = Visibility.Visible;
                _overlay.RequestLayout();
            }

            var result = await Stepper.EvaluateAtStepAsync(text, fold.Body.Start, fold.Body.End, ctx);
            if (generation != _cardGeneration)
                return;
            _stepCard.ShowResult(title, result);
            _overlay.RequestLayout();
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/step card", ex);
        }
    }

    private void HideStepCard()
    {
        _cardGeneration++;
        if (_stepCardHost.Visibility == Visibility.Collapsed)
            return;
        _stepCardHost.Visibility = Visibility.Collapsed;
        _overlay.RequestLayout();
    }

    // ------------------------------------------------------------ keys and clicks

    /// <summary>Alt+Left/Right/Home/End with the caret in a stepped LAMBDA's body (or on its parameters).</summary>
    private void OnEditorKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (Keyboard.Modifiers != ModifierKeys.Alt || key is not (Key.Left or Key.Right or Key.Home or Key.End))
            return;
        if (!IsLive || !IsCurrent || SteppableAt(_overlay.CaretOffset) is not { } fold)
            return;
        e.Handled = true;
        Step(fold, key switch
        {
            Key.Left => StepMove.Previous,
            Key.Right => StepMove.Next,
            Key.Home => StepMove.First,
            _ => StepMove.Last
        });
    }

    /// <summary>The fold the caret is in, or the nearest outer one that can be stepped.</summary>
    public Fold? SteppableAt(int caret)
    {
        for (var f = State.FoldAt(caret); f is not null; f = f.Parent)
            if (State.IsSteppable(f))
                return f;
        return null;
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.G && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            e.Handled = true;
            if (!e.IsRepeat)
                TogglePanel();
        }
    }

    /// <summary>
    ///     A click on a stepper is handled here, on the window, before the editor would start an
    ///     edit or move the caret: the read-only view stays read-only.
    /// </summary>
    private void OnWindowMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!StepperGenerator.IsInStepper(e.OriginalSource))
            return;
        e.Handled = true;
        if (StepperGenerator.ClickAt(e.OriginalSource) is { } click
            && State.Folds.Any(f => ReferenceEquals(f, click.Fold)))
            Step(click.Fold, click.Move);
        _overlay.ReturnFocusToExcel();
    }
}
