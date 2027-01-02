using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

using LambdaBoss.Common;
using LambdaBoss.FormulaBar.Editor;
using LambdaBoss.FormulaBar.Evaluation;
using LambdaBoss.FormulaBar.Folds;
using LambdaBoss.FormulaBar.Options;
using LambdaBoss.FormulaBar.Results;

namespace LambdaBoss.FormulaBar.Debugger;

/// <summary>
///     Fold steppers in the editor and the debugger panel (spec 0023, #7–#10, #15–#17, #26).
///     <list type="bullet">
///         <item>
///             With option <c>steppers</c> on, every fold <see cref="FoldFinder" /> finds gets a
///             <c>‹ k / n ›</c> after its LAMBDA's parameters (inline UI, never in the text). n is
///             counted at the outer folds' steps; a fold that can't be counted shows <c>–</c> with the
///             reason on hover. With it off, nothing is drawn or counted until asked.
///         </item>
///         <item>
///             Alt+Left/Right (Alt+Home/End for the first/last step) with the caret in the LAMBDA steps
///             it, in every setting. Stepping an outer fold counts the inner ones again (their k
///             clamped). Evaluation after a step waits for 120 ms of quiet (a held Alt+Right).
///         </item>
///         <item>
///             F9, Ctrl+Click and pins on a span in a LAMBDA's body evaluate at the folds' steps
///             (<see cref="FormulaBarResults.StepFor" />); after a step the value shown is read again.
///         </item>
///         <item>Ctrl+Shift+G toggles the <see cref="DebuggerPanel" /> under the editor.</item>
///     </list>
///     Evaluations go through the results' <see cref="EvalGate" />: what follows by itself never clears
///     Excel's undo list unless the user agreed. Window thread only.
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

    private SourceCell? _source;
    private int _countGeneration;
    private string? _activeKey;
    private bool _stepped;
    private bool _recountAsked;
    private SourceCell? _askedSource;
    private SourceCell? _panelSource;

    /// <summary>The step key whose count asks about the undo list, in the status line: F9 goes ahead with it.</summary>
    private StepMove? _askedCount;
    private bool _shutdown;

    /// <summary>The docked panel was closed by the end of an edit: the next edit opens it again.</summary>
    private bool _reopenOnEdit;

    public FormulaBarDebugger(FormulaBarOverlay overlay, FormulaBarResults results)
    {
        _overlay = overlay;
        _results = results;
        var editor = overlay.Editor;
        editor.TextArea.TextView.ElementGenerators.Add(_generator);

        Panel = new DebuggerPanel(this);
        overlay.ExtrasPanel.Children.Add(Panel);

        results.StepFor = StepForAsync;

        _countTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(CountDelayMs) };
        _countTimer.Tick += (_, _) => Recount();
        _stepTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(StepDelayMs) };
        _stepTimer.Tick += (_, _) => AfterStep();

        editor.TextChanged += (_, _) =>
        {
            ForgetCountQuestion();
            ScheduleCount();
        };
        editor.TextArea.PreviewKeyDown += OnEditorKeyDown;
        editor.TextArea.Caret.PositionChanged += (_, _) => Panel.CaretMoved();
        overlay.SourceChanged += (_, _) => OnSourceChanged();
        FormulaBarOptions.Changed += OnOptionsChanged;
        overlay.EditStarted += (_, _) =>
        {
            // The sheet's data may have changed since the counts: count again, using them meanwhile.
            State.MarkStale();
            ForgetCountQuestion(); // it said to click; in the edit F9 is the yes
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
            _askedSource = null;
            ForgetCountQuestion();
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

    /// <summary>The folds' evaluations, as something that follows by itself (see <see cref="EvalGate" />).</summary>
    /// <param name="wanted">False once a newer run took over: it then isn't evaluated.</param>
    public FoldStepper Stepper(Func<bool>? wanted = null) => Gate.Stepper(EvalAsk.Automatic, wanted);

    public EvalGate Gate => _results.Gate;

    public DebuggerPanel Panel { get; }

    private static bool InlineOn => FormulaBarOptions.IsOn(FormulaBarOptions.Steppers);

    /// <summary>
    ///     The folds are counted and stepped: the panel is open on this cell, the user stepped or asked
    ///     for a value in a LAMBDA, or the overlay edits with the inline steppers on.
    /// </summary>
    public bool IsLive =>
        !_shutdown && _overlay.Source is { } source
                   && ((_overlay.IsEditing && InlineOn) || (Panel.IsOpen && _panelSource == source) || _askedSource == source);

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

    /// <summary>Every fold is counted for the text shown: nothing is waiting because the formula is slow.</summary>
    public bool IsSettled => IsCurrent && State.Folds.All(f => !State.NeedsCount(f));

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
        _recountAsked = open;
        NeedsConfirm = null;
        Panel.Forget();
        Panel.SetOpen(open);
        _overlay.RequestLayout();
        ScheduleCount(immediately: true);
    }

    /// <summary>The switch went off: stop the timers and every evaluation still to come. Window thread.</summary>
    public void Shutdown()
    {
        _shutdown = true;
        FormulaBarOptions.Changed -= OnOptionsChanged;
        _countTimer.Stop();
        _stepTimer.Stop();
        _countGeneration++;
        _results.StepFor = null;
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
        _stepped = true;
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
            ForgetCountQuestion();
            State.Clear();
            _activeKey = null;
            _askedSource = null;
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
                Panel.Refresh();
                return;
            }

            var changed = State.Update(text);
            Redraw();
            if (Gate.IsSlow && !_recountAsked)
            {
                // Typing on with a slow formula: count again only when asked, and say so.
                Panel.Refresh();
                return;
            }

            _recountAsked = false;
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
            // Inner folds that can't be counted without asking stay uncounted: the step itself still shows.
            if (await CountMissing(generation) is null && (generation != _countGeneration || NeedsConfirm is null))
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
    private async Task<int?> CountMissing(int generation, EvalAsk ask = EvalAsk.Automatic)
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
            var result = await Gate.Stepper(ask, () => generation == _countGeneration).CountResultAsync(fold, ctx);
            var n = FoldStepper.AsInt(result);
            if (generation != _countGeneration || State.Formula != text || !IsLive)
                return null;
            if (result.NeedsConfirm)
            {
                // Left uncounted, so it is counted once the user agrees.
                NeedsConfirm = result;
                Redraw();
                Panel.Refresh(); // its banner asks
                return null;
            }

            NeedsConfirm = null;
            if (!State.SetCount(fold, n, n is null ? WhyNoCount(fold, result) : null, at))
                return null;
            counted++;
            Redraw();
        }

        return generation == _countGeneration ? counted : null;
    }

    /// <summary>The folds can't be counted until the user agrees to lose the undo list: what to say.</summary>
    public EvalResult? NeedsConfirm { get; private set; }

    private static string WhyNoCount(Fold fold, EvalResult result) =>
        result.Refusal ?? (fold.Kind == FoldKind.Map && fold.Arrays.Count > 1
            ? FoldStepper.ShapesDiffer
            : "The steps couldn't be counted: the fold's array is " + (result.ErrorText ?? "not one") + ".");

    /// <summary>Counts are in: the value shown, the pins and the panel follow the steps.</summary>
    private void Settled()
    {
        Redraw();
        if (_stepped && ActiveFold is { } fold && State.IsSteppable(fold))
            // The panel's table shows the body's value at the step already.
            _results.StepChanged(State.Formula, fold.Body, showBody: !Panel.IsOpen);
        _stepped = false;
        _results.RefreshPinsNow();
        Panel.Refresh();
    }

    // ------------------------------------------------------------ drawing

    private void Redraw()
    {
        if (!IsLive || !IsCurrent || !InlineOn)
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
            return NeedsConfirm is not null ? "Counting the steps would clear Excel's undo list: press Alt+Right, then F9."
                : Gate.IsSlow ? "Not counted again: the last evaluation was slow. Alt+Right counts."
                : "Counting the steps…";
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

    // ------------------------------------------------------------ values in a LAMBDA's body

    /// <summary>
    ///     Where a span is evaluated: the innermost fold whose body holds it, at the chosen steps. When
    ///     the user asks (F9, Ctrl+Click) and the folds aren't counted yet, they are now. Null for a span
    ///     in no fold's body.
    /// </summary>
    private async Task<StepAt?> StepForAsync(EvalTarget target, EvalAsk ask)
    {
        if (_shutdown || _overlay.Source is not { } source)
            return null;
        var asked = ask is EvalAsk.Asked or EvalAsk.Confirmed;
        var span = new TextSpan(target.Start, target.End);
        if (target.Formula != _overlay.Text)
            return null;
        if (State.Formula != target.Formula)
        {
            if (!asked && !IsLive)
                return null;
            State.Update(target.Formula);
        }

        var holder = State.Folds.Where(f => f.Body.Contains(span)).OrderByDescending(f => f.Depth).FirstOrDefault();
        if (holder is null)
            return null;
        if (!State.IsSteppable(holder) && asked)
        {
            _askedSource = source;
            await CountMissing(++_countGeneration, ask);
            if (NeedsConfirm is { } sentence && !State.IsSteppable(holder))
                return new StepAt(null, null, sentence with { NodeStart = target.Start, NodeEnd = target.End });
            if (_overlay.Source != source || State.Formula != target.Formula)
                return null;
        }

        if (!State.IsSteppable(holder))
            return asked
                ? new StepAt(null, null, EvalResult.Refused("It is in a LAMBDA that can't be stepped: "
                    + (holder.StepRefusal ?? State.Refusal(holder) ?? "its outer fold can't be stepped."), null, target.Start, target.End))
                : null;
        return new StepAt(State.ContextFor(holder, source.Sheet, source.Address, source.Workbook), StepLabel(holder));
    }

    /// <summary>Where the folds are, outermost first: <c>BYROW 1/2, SCAN 3/3</c>.</summary>
    private string StepLabel(Fold fold) =>
        "at " + string.Join(", ", fold.Chain().Select(f => f.Kind.ToString().ToUpperInvariant() + " step " + State.Label(f).Replace(" ", "")));

    /// <summary>
    ///     Steps the fold at the caret, counting the folds first when they aren't (the first press of
    ///     Alt+Right with the inline steppers off). When counting, or the step's value, would clear the
    ///     undo list it asks, and only F9 is the yes: Alt+Right is tapped faster than a question is read.
    /// </summary>
    private async void StepAtCaret(StepMove move, EvalAsk ask = EvalAsk.Asked)
    {
        try
        {
            if (IsAskingToCount || (move == StepMove.Next && _results.IsAskingAboutStep))
                return; // the question stays
            if (SteppableAt(_overlay.CaretOffset) is not { } fold)
            {
                _askedSource = _overlay.Source;
                State.Update(_overlay.Text);
                await CountMissing(++_countGeneration, ask);
                if (NeedsConfirm is not null)
                {
                    _askedCount = move;
                    if (_overlay.IsEditing)
                        _overlay.SetStatus(FormulaEvaluator.AskSentence);
                    else
                        _overlay.SetStatus(FormulaEvaluator.AskQuestion, ResultCard.GoAheadLink(() => AnswerQuestion(held: false)));
                    return;
                }

                _overlay.SetStatus(null);
                if (SteppableAt(_overlay.CaretOffset) is not { } counted)
                    return;
                // The first press shows where it is; Alt+End goes there at once.
                _activeKey = State.KeyOf(counted);
                _stepped = true;
                if (move is StepMove.Last)
                    Step(counted, move);
                if (_stepped && !_stepTimer.IsEnabled)
                    Settled();
                return;
            }

            Step(fold, move);
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/step", ex);
        }
    }

    /// <summary>The status line shows the question about counting.</summary>
    private bool IsAskingToCount =>
        _askedCount is not null && NeedsConfirm is not null && _overlay.Status.StartsWith(FormulaEvaluator.AskQuestion, StringComparison.Ordinal);

    private void ForgetCountQuestion()
    {
        if (IsAskingToCount)
            _overlay.SetStatus(null);
        _askedCount = null;
    }

    /// <summary>The user agreed to lose the undo list, or asked to count a slow formula again.</summary>
    public void GoAhead()
    {
        ForgetCountQuestion();
        Gate.Agree();
        NeedsConfirm = null;
        _recountAsked = true;
        Panel.Forget();
        ScheduleCount(immediately: true);
        _results.GoAhead();
    }

    /// <summary>F9 while a question shows, in the panel, the status line or a card. False when none does.</summary>
    private bool AnswerQuestion(bool held)
    {
        var (panel, count) = (Panel.ShowsQuestion, IsAskingToCount);
        if (!panel && !count && !_results.IsAsking)
            return false;
        if (held)
            return true;
        if (panel)
            GoAhead();
        else if (count)
        {
            var move = _askedCount!.Value;
            ForgetCountQuestion();
            StepAtCaret(move, EvalAsk.Confirmed);
        }
        else
            _results.GoAhead();
        return true;
    }

    private void OnOptionsChanged() => _overlay.Dispatcher.BeginInvoke(new Action(() =>
    {
        ClearMarks();
        ScheduleCount();
    }));

    // ------------------------------------------------------------ keys and clicks

    /// <summary>Alt+Left/Right/Home/End with the caret in a stepped LAMBDA's body (or on its parameters).</summary>
    private void OnEditorKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (Keyboard.Modifiers != ModifierKeys.Alt || key is not (Key.Left or Key.Right or Key.Home or Key.End))
            return;
        if (!_overlay.IsEditing && !IsLive)
            return;
        // Not in a fold's LAMBDA: the key isn't ours.
        if (FoldFinder.Find(_overlay.Text) is var folds && FoldFinder.InnermostAt(folds, _overlay.CaretOffset) is null
                                                        && FoldFinder.ByParameterAt(folds, _overlay.CaretOffset) is null)
            return;
        e.Handled = true;
        StepAtCaret(key switch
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
        else if (key == Key.F9 && Keyboard.Modifiers == ModifierKeys.None && AnswerQuestion(e.IsRepeat))
            e.Handled = true; // here, on the window: before the editor's own F9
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
