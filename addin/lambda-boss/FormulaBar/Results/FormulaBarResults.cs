using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Rendering;

using LambdaBoss.Common;
using LambdaBoss.FormulaBar.Editor;
using LambdaBoss.FormulaBar.Evaluation;
using LambdaBoss.FormulaBar.Folds;
using LambdaBoss.FormulaBar.Options;

namespace LambdaBoss.FormulaBar.Results;

/// <summary>Where a span is read inside stepped folds: the context and how to say it, or why it can't be.</summary>
internal sealed record StepAt(FoldContext? Context, string? Label, EvalResult? Refused = null);

/// <summary>
///     Results in the formula bar overlay (spec 0023, "Results on demand"): a value appears when asked
///     for, in the place the user chose, and goes away by itself.
///     <list type="bullet">
///         <item>
///             F9: the selection, else the innermost call at the caret, else the whole formula. Again:
///             the call around it. Shift+F9: back in. With option <c>f9</c> = replace, F9 puts the value
///             in the text instead; Alt+F9 always does the other one.
///         </item>
///         <item>Ctrl+Click: the call or name clicked, also read-only</item>
///         <item>without asking (option <c>auto-results</c>): on typing <c>)</c>, or for the call at the caret after a pause</item>
///         <item>
///             the place (option <c>results-place</c>): cards under the text, a small window by the caret's
///             line, a column at the side, or one line under the text
///         </item>
///         <item>a pin keeps a card; pinned cards are read again 400 ms after the text changes, per source cell</item>
///         <item>Ctrl+Shift+E lists where the formula's error starts</item>
///     </list>
///     Window thread only; the evaluator does Excel's part on Excel's thread, through <see cref="EvalGate" />.
/// </summary>
internal sealed class FormulaBarResults
{
    private const int SideKeeps = 8;
    private const string GoneMessage = "Expression no longer in the formula.";

    private readonly FormulaBarOverlay _overlay;
    private readonly SpanHighlighter _highlighter;
    private readonly StackPanel _cards = new();
    private readonly ScrollViewer _scroll;
    private readonly ContentControl _errorBar = new() { Focusable = false, Visibility = Visibility.Collapsed };
    private readonly StackPanel _host = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock _line;
    private readonly DispatcherTimer _autoTimer;
    private readonly DispatcherTimer _caretTimer;
    private readonly DispatcherTimer _pinTimer;
    private readonly DispatcherTimer _workingTimer;
    private readonly Dictionary<SourceCell, List<Pin>> _pins = new();

    private ResultWindow? _window;
    private string _place = "";
    private bool _placing;

    private Shown? _current;
    private int _generation;
    private int _pinRun; // newest wins
    private bool _saidPaused;
    private int _askedGeneration = -1; // the one F9 or a click is waiting for
    private EvalTarget? _autoTarget;
    private CancellationTokenSource? _errorSearch;

    // F9's ladder, for one state of the editor.
    private TargetLadder? _ladder;
    private EditorAt? _ladderAt;
    private readonly ResultClosing _closing = new();
    // What F9 does while the card shown asks about the undo list; null when it doesn't.
    private Action? _yes;
    private bool _askedByStep;

    public FormulaBarResults(FormulaBarOverlay overlay)
    {
        _overlay = overlay;
        var editor = overlay.Editor;
        _highlighter = new SpanHighlighter(editor.TextArea.TextView, editor.Document);
        editor.TextArea.TextView.BackgroundRenderers.Add(_highlighter);

        _scroll = new ScrollViewer
        {
            Content = _cards,
            Focusable = false,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        _host.Children.Add(_scroll);
        _host.Children.Add(_errorBar);
        _line = new TextBlock
        {
            Padding = new Thickness(6, 1, 6, 1),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Visibility = Visibility.Collapsed
        };
        _line.Paint(TextBlock.FontFamilyProperty, nameof(FormulaBarTheme.Font))
            .Paint(TextBlock.FontSizeProperty, nameof(FormulaBarTheme.SmallFontSize))
            .Paint(TextBlock.ForegroundProperty, nameof(FormulaBarTheme.CardHeader))
            .Paint(TextBlock.BackgroundProperty, nameof(FormulaBarTheme.CardBackground));
        FormulaBarTheme.Attach(_host, controls: true, changed: PlaceWindow);
        System.Windows.Automation.AutomationProperties.SetAutomationId(_line, "ResultLine");
        _line.MouseLeftButtonUp += (_, _) =>
        {
            if (_current?.Result is { IsRefused: false, IsFunction: false } r && ResultCard.CopyText(ValueText.Tabbed(r)))
                _line.Text = "copied";
            AfterButton();
        };
        overlay.ExtrasPanel.Children.Add(_line);

        _autoTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _autoTimer.Tick += (_, _) => AutoEvaluate();
        _caretTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _caretTimer.Tick += (_, _) => EvaluateAtCaret();
        _pinTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _pinTimer.Tick += (_, _) => RefreshPins();
        _workingTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _workingTimer.Tick += (_, _) => SayWorking();

        editor.PreviewMouseLeftButtonDown += OnMouseDown;
        editor.TextArea.PreviewKeyDown += OnKeyDown;
        editor.TextArea.TextEntered += OnTextEntered;
        editor.TextArea.Caret.PositionChanged += (_, _) => OnCaretMoved();
        editor.TextArea.TextView.ScrollOffsetChanged += (_, _) => FollowOverlay();
        editor.TextArea.SelectionChanged += (_, _) => NoteMove();
        editor.TextChanged += (_, _) => OnTextChanged();
        overlay.EscapeFirst = CloseByEscape;
        overlay.SourceChanged += (_, _) => OnSourceChanged();
        overlay.EditStarted += (_, _) =>
        {
            Gate.Forget();
            if (IsAsking)
                ClearUnpinned(); // it said to click; in the edit F9 is the yes
            Relayout();
        };
        overlay.EditEnded += (_, _) =>
        {
            // What was asked for in the edit goes with it; pins stay.
            Gate.Forget();
            CancelErrorSearch();
            _generation++;
            ClearUnpinned();
        };
        overlay.EscapePressed += (_, _) =>
        {
            CancelErrorSearch();
            ClearUnpinned();
        };
        overlay.LocationChanged += (_, _) => FollowOverlay();
        overlay.SizeChanged += (_, _) => FollowOverlay();
        overlay.MessageMoved += FollowOverlay;
        overlay.IsVisibleChanged += (_, _) => FollowOverlay();
        FormulaBarOptions.Changed += OnOptionsChanged;
        Relayout();
    }

    /// <summary>Decides which evaluations may run; the debugger evaluates through it too.</summary>
    public EvalGate Gate { get; } = new();

    /// <summary>
    ///     Fold steppers (#7–#10): where a span of the text is evaluated when it lies in a stepped
    ///     LAMBDA body, or null to evaluate it as usual. Set by the debugger.
    /// </summary>
    public Func<EvalTarget, EvalAsk, Task<StepAt?>>? StepFor { get; set; }

    /// <summary>F9 puts the value in the text (option <c>f9</c>).</summary>
    public static bool F9Replaces => FormulaBarOptions.Is(FormulaBarOptions.F9, "replace");

    private static string AutoMode => FormulaBarOptions.Get(FormulaBarOptions.AutoResults);

    /// <summary>The switch went off: stop the timers and the error search, ignore results still coming.</summary>
    public void Shutdown()
    {
        FormulaBarOptions.Changed -= OnOptionsChanged;
        _autoTimer.Stop();
        _caretTimer.Stop();
        _pinTimer.Stop();
        _workingTimer.Stop();
        CancelErrorSearch();
        _generation++;
        _pinRun++;
        StepFor = null;
        _overlay.EscapeFirst = null;
        CloseWindow();
    }

    /// <summary>Reads the shown cell's pins again now (a stepper's step changed).</summary>
    public void RefreshPinsNow() => RefreshPins();

    /// <summary>
    ///     Shows the value of <c>[start, end)</c> of <paramref name="formula" />, a text other than the
    ///     editor's (a chain link's nested form, #25), evaluated in that text's LET scope. Asked for
    ///     again in the same place, it widens as F9 does. <paramref name="byKey" />: F9 asked, not a click.
    /// </summary>
    public void EvaluateIn(string formula, int start, int end, bool byKey)
    {
        StopAutoTimer();
        var at = Now();
        if (byKey)
            _closing.Asked(at);
        if (_ladder is { } shown && _ladderAt == at && shown.Target.Formula == formula)
            _ladder = shown.Wider();
        else
            _ladder = new TargetLadder(new[] { new EvalTarget(formula, start, end) }
                .Concat(TargetLadder.Of(formula, start, end, end)?.Rungs.Where(r => r.Start < start || r.End > end)
                        ?? Enumerable.Empty<EvalTarget>()).ToList(), 0);
        _ladderAt = at;
        Evaluate(_ladder.Target, EvalAsk.Asked);
    }

    /// <summary>
    ///     A fold's step changed: reads again the value shown when it is inside <paramref name="body" />,
    ///     else shows the body's own value when <paramref name="showBody" />. The user stepped, so it
    ///     always shows something: the value, or why not.
    /// </summary>
    public void StepChanged(string formula, TextSpan body, bool showBody)
    {
        if (_current is { Target: { } t } && t.Formula == formula && body.Contains(new TextSpan(t.Start, t.End)))
            Evaluate(t, EvalAsk.Automatic, stepped: true);
        else if (showBody)
            Evaluate(new EvalTarget(formula, body.Start, body.End), EvalAsk.Automatic, stepped: true);
    }

    /// <summary>The undo question is on screen: F9 answers it, whatever else F9 does.</summary>
    public bool IsAsking => _yes is not null;

    /// <summary>It is about the value of a step: stepping on waits for the answer.</summary>
    public bool IsAskingAboutStep => IsAsking && _askedByStep;

    /// <summary>F9 while the question shows: go ahead with what asked. Does nothing when nothing did.</summary>
    public void GoAhead()
    {
        var yes = _yes;
        _yes = null;
        _closing.Asked(Now());
        yes?.Invoke();
    }

    private void GoAheadByClick()
    {
        GoAhead();
        AfterButton();
    }

    /// <summary>The card just shown asks about the undo list: <paramref name="yes" /> is what F9 (or a click) then does.</summary>
    private void Ask(Action yes, bool byStep = false)
    {
        _yes = yes;
        _askedByStep = byStep;
        if (_overlay.IsEditing)
            return;
        // Outside an edit the keyboard, and so F9, is Excel's: the answer is a click.
        _current?.Card.ShowQuestion(GoAheadByClick);
        _line.Text = FormulaEvaluator.AskQuestion;
        _line.Inlines.Add(ResultCard.GoAheadLink(GoAheadByClick));
        Relayout();
    }

    // ------------------------------------------------------------ gestures

    private EditorAt Now() => new(_overlay.Text, _overlay.SelectionStart, _overlay.SelectionLength, _overlay.CaretOffset, _overlay.Source);

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!IsCtrlClick() || _overlay.Source is null)
            return;
        var pos = _overlay.Editor.GetPositionFromPoint(e.GetPosition(_overlay.Editor));
        if (pos is null)
            return;
        e.Handled = true;
        var offset = _overlay.Editor.Document.GetOffset(pos.Value.Location);
        var formula = ResultTargets.Readable(_overlay.Text, offset) ?? _overlay.Text;
        Evaluate(new EvalTarget(formula, offset, offset), EvalAsk.Asked);
        if (!_overlay.IsEditing)
            _overlay.ReturnFocusToExcel();
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        if (_overlay.Source is null)
            return;

        if (key == Key.F9 && mods is (ModifierKeys.None or ModifierKeys.Shift or ModifierKeys.Alt))
        {
            e.Handled = true;
            if (!e.IsRepeat)
                OnF9(mods);
        }
        else if (key == Key.E && mods == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            e.Handled = true;
            if (!e.IsRepeat) // held down, it would start a search per repeat
                FindErrorOrigin();
        }
        else if (key == Key.Z && mods == ModifierKeys.Control && _overlay.IsEditing && CloseByUndo(e.IsRepeat))
            e.Handled = true;
        else if (_place == "near" && _current is not null && !IsModifier(key)
                 && !(mods == ModifierKeys.Alt && key is (Key.Left or Key.Right or Key.Home or Key.End)))
            ClearUnpinned(); // the small card goes at the next key
    }

    private static bool IsModifier(Key key) => key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
        or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.CapsLock;

    /// <summary>A result that was asked for is shown, or on its way.</summary>
    public bool IsOpen => _current is { Auto: false } || AwaitsAsked;

    /// <summary>Ctrl+Z straight after F9 only closes the result; false: undo as usual.</summary>
    public bool CloseByUndo(bool repeat)
    {
        var closes = _closing.OnUndo(IsOpen, repeat);
        if (closes && !repeat)
            CloseCurrent();
        return closes;
    }

    /// <summary>Esc closes the result before it ends the edit.</summary>
    private bool CloseByEscape(bool repeat)
    {
        var closes = _closing.OnEscape(IsOpen, repeat);
        if (closes && !repeat)
            CloseCurrent();
        return closes;
    }

    /// <summary>The result shown goes, and one on its way is dropped. Pins and the side list's older ones stay.</summary>
    private void CloseCurrent()
    {
        CancelErrorSearch();
        _generation++;
        _askedGeneration = -1;
        _ladder = null;
        EndWorking();
        if (_current is { } shown)
            RemoveCard(shown.Card);
    }

    private const string Working = "Working out the value…";

    /// <summary>The value asked for takes a while: says so, unless another message is there.</summary>
    private void SayWorking()
    {
        _workingTimer.Stop();
        if (!AwaitsAsked || (_overlay.Status.Length > 0 && !_saidPaused))
            return;
        _saidPaused = false;
        _overlay.SetStatus(_overlay.IsEditing ? Working + " Esc drops it." : Working);
    }

    private void EndWorking()
    {
        if (AwaitsAsked)
            return;
        _workingTimer.Stop();
        if (_overlay.Status.StartsWith(Working, StringComparison.Ordinal))
            _overlay.SetStatus(null);
    }

    private void NoteMove()
    {
        if (_closing.IsWatching)
            _closing.Moved(Now());
    }

    private void OnF9(ModifierKeys mods)
    {
        StopAutoTimer();
        var at = Now();
        _closing.Asked(at);
        var replace = mods != ModifierKeys.Shift && F9Replaces != (mods == ModifierKeys.Alt) && _overlay.IsEditing;
        var known = !replace && _ladder is not null && _ladderAt == at && _current is not null;
        if (known)
            _ladder = mods == ModifierKeys.Shift ? _ladder!.Narrower() : _ladder!.Wider();
        else
        {
            _ladder = TargetLadder.Of(at.Text, at.SelectionStart, at.SelectionStart + at.SelectionLength, at.Caret);
            if (mods == ModifierKeys.Shift)
                _ladder = _ladder?.Narrower();
        }

        _ladderAt = at;
        if (_ladder is null)
            Refuse(at.Text.Trim(' ', '=', '\n').Length == 0
                ? "There is nothing to evaluate yet."
                : "This can't be read as a formula: check its brackets and quotes, or select a whole part.");
        else if (replace)
            Replace(at.SelectionLength > 0 ? _ladder.Rungs[0] : _ladder.Rungs[_ladder.Rungs.Count - 1], EvalAsk.Asked);
        else
            Evaluate(_ladder.Target, EvalAsk.Asked);
    }

    /// <summary>A typed <c>)</c> that closes a call evaluates it after a pause (<c>auto-results</c> = paren).</summary>
    private void OnTextEntered(object sender, TextCompositionEventArgs e)
    {
        if (e.Text == ")")
            ClosingBracketTyped();
    }

    /// <summary>A <c>)</c> was typed, or stepped over: the call it closes is evaluated after a moment (option <c>auto-results</c>).</summary>
    public void ClosingBracketTyped()
    {
        if (!_overlay.IsEditing || AutoMode != "paren")
            return;
        var target = ResultTargets.ClosedCall(_overlay.Text, _overlay.CaretOffset);
        if (target is null)
            return;
        _autoTarget = target;
        _autoTimer.Stop();
        _autoTimer.Start();
    }

    /// <summary>A <c>)</c> typed just before: its value would take the place of the one asked for.</summary>
    private void StopAutoTimer()
    {
        _autoTimer.Stop();
        _autoTarget = null;
    }

    private void AutoEvaluate()
    {
        _autoTimer.Stop();
        var target = _autoTarget;
        _autoTarget = null;
        if (target is not null && _overlay.IsEditing && !AwaitsAsked && !Paused())
            Evaluate(target, EvalAsk.Free);
    }

    private void OnCaretMoved()
    {
        NoteMove();
        FollowOverlay();
        _caretTimer.Stop();
        if (_overlay.IsEditing && AutoMode == "caret")
            _caretTimer.Start();
    }

    /// <summary>A value asked for is still being worked out: one that comes by itself would push it aside.</summary>
    private bool AwaitsAsked => _askedGeneration == _generation;

    /// <summary>The call at the caret, after a pause (<c>auto-results</c> = caret).</summary>
    private void EvaluateAtCaret()
    {
        _caretTimer.Stop();
        if (!_overlay.IsEditing || AutoMode != "caret" || _overlay.SelectionLength > 0 || AwaitsAsked)
            return;
        // A value asked for stays; only one that came by itself is replaced.
        if (_current is { Auto: false } && _ladderAt == Now())
            return;
        var target = ResultTargets.InnermostCall(_overlay.Text, _overlay.CaretOffset);
        if (target is null)
        {
            if (_current is { Auto: true })
                ClearUnpinned();
            return;
        }

        if (_current is { Auto: true } c && c.Target == target)
            return;
        if (!Paused())
            Evaluate(target, EvalAsk.Free);
    }

    /// <summary>The last evaluation was slow: nothing by itself until one asked for is quick. Says so on the card.</summary>
    private bool Paused()
    {
        if (!Gate.IsSlow)
        {
            if (_saidPaused)
                _overlay.SetStatus(null);
            _saidPaused = false;
            return false;
        }

        if (IsAsking)
            return true; // the question stays readable
        _current?.Card.MarkOld(PausedText(Gate.LastMs));
        if (_current is not null)
            _line.Text = PausedText(Gate.LastMs);
        else if (!_saidPaused)
            _overlay.SetStatus($"The last value took {(Gate.LastMs / 1000).ToString("0.0", CultureInfo.InvariantCulture)} s, so none show by themselves for now. F9 shows one.");
        _saidPaused = true;
        return true;
    }

    private static string PausedText(double ms, string which = "the last") =>
        $"not read again: {which} took {(ms / 1000).ToString("0.0", CultureInfo.InvariantCulture)} s. F9 shows it.";

    // ------------------------------------------------------------ evaluating

    private sealed record Outcome(EvalResult Result, IReadOnlyList<DateKind>? Dates, string? Step);

    /// <summary>Evaluates a target, at the folds' steps when it is in a stepped body.</summary>
    private async Task<Outcome> EvaluateAsync(EvalTarget target, SourceCell source, EvalAsk ask, Func<bool> wanted)
    {
        var at = StepFor is { } stepFor ? await stepFor(target, ask) : null;
        if (at?.Refused is { } refused)
            return new Outcome(refused, null, null);

        EvalResult result;
        if (target.IsText)
        {
            var context = at?.Context ?? new FoldContext(target.Formula, source.Sheet, Array.Empty<FoldStep>(), source.Address, source.Workbook);
            var read = await Gate.Stepper(ask, wanted).WatchAsync(new[] { target.Expression }, context, ScopeAround(target));
            result = read[0] with { NodeStart = target.Start, NodeEnd = target.End };
        }
        else if (at?.Context is { } context)
            result = await Gate.Stepper(ask, wanted).EvaluateAtStepAsync(target.Formula, target.Start, target.End, context);
        else
            result = await Gate.SpanAsync(target.Formula, target.Start, target.End, source, ask, wanted);
        return new Outcome(result, await DateReader.ReadAsync(result, source.Workbook), at?.Label);
    }

    /// <summary>The smallest part of the formula around a free text: the names it may read are those in scope there.</summary>
    private static TextSpan ScopeAround(EvalTarget target)
    {
        var node = StateStepParser.Walk(FormulaParser.Parse(target.Formula).Root)
            .Where(n => n.Start <= target.Start && target.End <= n.End)
            .OrderBy(n => n.End - n.Start).First();
        return new TextSpan(node.Start, node.End);
    }

    /// <summary>The result shown now, not pinned.</summary>
    private sealed record Shown(ResultCard Card, EvalTarget? Target, EvalResult? Result, string Expression, bool Auto);

    /// <summary>
    ///     Evaluates <paramref name="target" /> and shows it. One nobody asked for that gives nothing to
    ///     show is dropped, unless it follows a step the user took (<paramref name="stepped" />).
    /// </summary>
    private async void Evaluate(EvalTarget target, EvalAsk ask, bool stepped = false)
    {
        if (_overlay.Source is not { } source)
            return;
        var generation = ++_generation;
        if (ask >= EvalAsk.Asked)
        {
            _askedGeneration = generation;
            _workingTimer.Stop();
            _workingTimer.Start();
        }

        try
        {
            var (result, dates, step) = await EvaluateAsync(target, source, ask,
                () => generation == _generation && (stepped || ask >= EvalAsk.Asked || !Gate.IsSlow));
            if (_askedGeneration == generation)
                _askedGeneration = -1;
            if (generation != _generation || _overlay.Source != source)
                return; // a newer evaluation, an edit, or another cell
            var auto = ask < EvalAsk.Asked && !stepped;
            if (auto && (result.IsRefused || !SameText(target)))
            {
                if (_current is { Auto: true } && ask == EvalAsk.Free)
                    ClearUnpinned();
                return;
            }

            int start = result.NodeStart >= 0 ? result.NodeStart : target.Start;
            int end = result.NodeEnd >= 0 ? result.NodeEnd : target.End;
            var found = target with { Start = start, End = end };
            var expression = end > start ? found.Expression : "";
            Show(found, expression, result, dates, step, auto);
            if (result.NeedsConfirm)
            {
                var asking = end > start ? found : target with { Start = 0, End = target.Formula.Length };
                Ask(() => Evaluate(asking, EvalAsk.Confirmed), stepped);
            }

            if (SameText(target))
                _highlighter.SetEvaluated(start, end);
            else
                _highlighter.ClearEvaluated();
            OfferErrorOrigin(result, found);
        }
        catch (Exception ex)
        {
            _askedGeneration = -1;
            Logger.Error("FormulaBar/results", ex);
        }
        finally
        {
            EndWorking();
        }
    }

    private void Show(EvalTarget? target, string expression, EvalResult result, IReadOnlyList<DateKind>? dates, string? step, bool auto)
    {
        _yes = null;
        // The same expression again (a step, a second F9): its card changes in place.
        var card = _current is { } c && c.Expression == expression && expression.Length > 0 ? c.Card : NewCard();
        card.CanPin = !result.IsRefused && target is { IsText: false } && expression.Length > 0;
        card.ShowResult(expression, result, dates, step, brief: auto);
        if (auto && Gate.IsSlow)
            card.AddMeta("slow, so no more by themselves");
        if (target is not null)
            card.Tag = new Pin(card, expression, target.Start, _overlay.Text.Length);
        _current = new Shown(card, target, result, expression, auto);
        var line = ValueText.Line(result, dates);
        var meta = ResultCard.Meta(expression, result with { Rows = 1, Cols = 1, Values = new object?[0, 0] }, step);
        _line.Text = line + (meta.Length > 0 ? "   " + meta : "");
        _line.ToolTip = expression + (result.IsRefused ? "" : "\nClick to copy");
        Relayout();
    }

    private void Refuse(string why)
    {
        _generation++;
        _highlighter.ClearEvaluated();
        Show(null, "", EvalResult.Refused(why), null, null, auto: false);
    }

    /// <summary>
    ///     F9 as Excel's own: the span becomes its value, written as a literal. One step for the
    ///     editor's Ctrl+Z.
    /// </summary>
    private async void Replace(EvalTarget target, EvalAsk ask)
    {
        if (_overlay.Source is not { } source)
            return;
        var at = Now();
        if (ResultTargets.ReplaceRefusal(at.Text, target) is { } refusal)
        {
            Refuse(refusal);
            return;
        }

        var generation = _askedGeneration = ++_generation;
        _workingTimer.Stop();
        _workingTimer.Start();
        try
        {
            var (result, _, _) = await EvaluateAsync(target, source, ask, () => true);
            if (_askedGeneration == generation)
                _askedGeneration = -1;
            if (generation != _generation || Now() != at || !_overlay.IsEditing)
                return; // typed on meanwhile: the value no longer belongs there
            if (result.NeedsConfirm)
            {
                Show(null, target.Expression, result, null, null, auto: false);
                Ask(() => Replace(target, EvalAsk.Confirmed));
                return;
            }

            var literal = ValueText.Literal(result, out var why);
            var start = !target.IsText && result.NodeStart >= 0 ? result.NodeStart : target.Start;
            var end = !target.IsText && result.NodeEnd >= 0 ? result.NodeEnd : target.End;
            if (literal is not null && at.Text.Length - (end - start) + literal.Length > ValueText.MaxFormula)
                (literal, why) = (null, "With that value the formula would be longer than Excel allows.");
            if (literal is null)
            {
                Show(null, target.Expression, EvalResult.Refused(why!), null, null, auto: false);
                return;
            }

            ClearUnpinned();
            var editor = _overlay.Editor;
            editor.Document.Replace(start, end - start, literal);
            editor.CaretOffset = start + literal.Length;
            editor.Select(start, literal.Length); // as Excel leaves it
            if (result.FromAddIn is { } functions)
                _overlay.SetStatus(ResultCard.AddInHint(functions));
        }
        catch (Exception ex)
        {
            _askedGeneration = -1;
            Logger.Error("FormulaBar/replace", ex);
        }
        finally
        {
            EndWorking();
        }
    }

    /// <summary>True when the overlay still shows the text the target was made from (up to its span).</summary>
    private bool SameText(EvalTarget target)
    {
        var text = _overlay.Text;
        return text == target.Formula
               || (target.End <= text.Length && target.End <= target.Formula.Length
                   && string.CompareOrdinal(text, 0, target.Formula, 0, target.End) == 0);
    }

    // ------------------------------------------------------------ cards

    private ResultCard NewCard()
    {
        RetireCurrent();
        var card = new ResultCard();
        card.PinClicked += (_, _) => PinCard(card);
        card.UnpinClicked += (_, _) =>
        {
            UnpinCard(card);
            AfterButton();
        };
        card.CloseClicked += (_, _) =>
        {
            foreach (var list in _pins.Values)
                list.RemoveAll(p => p.Card == card);
            RemoveCard(card);
            AfterButton();
        };
        card.Copied += (_, _) => AfterButton();
        _cards.Children.Insert(0, card);
        return card;
    }

    /// <summary>A new result comes: the one shown goes, or (at the side) moves down the list.</summary>
    private void RetireCurrent()
    {
        if (_current is not { } old)
            return;
        _current = null;
        _yes = null;
        if (_place != "side" || old.Result is not { IsRefused: false })
        {
            _cards.Children.Remove(old.Card);
            return;
        }

        foreach (var extra in _cards.Children.OfType<ResultCard>().Where(c => !c.IsPinned).Skip(SideKeeps - 1).ToList())
            _cards.Children.Remove(extra);
    }

    private void RemoveCard(ResultCard card)
    {
        _cards.Children.Remove(card);
        if (_current?.Card == card)
        {
            _yes = null;
            _current = null;
            _ladder = null;
            _highlighter.ClearEvaluated();
            _highlighter.ClearErrors();
            SetErrorBar(null);
        }

        Relayout();
    }

    /// <summary>Everything not pinned goes, and the marks in the text with it.</summary>
    private void ClearUnpinned()
    {
        _current = null;
        _ladder = null;
        _yes = null;
        _line.Text = "";
        foreach (var card in _cards.Children.OfType<ResultCard>().Where(c => !c.IsPinned).ToList())
            _cards.Children.Remove(card);
        _highlighter.ClearEvaluated();
        _highlighter.ClearErrors();
        SetErrorBar(null);
        Relayout();
    }

    // ------------------------------------------------------------ pins (#6)

    /// <summary>A pinned card: its expression's text and where it was last found.</summary>
    private sealed class Pin
    {
        public Pin(ResultCard card, string expression, int start, int textLength)
        {
            Card = card;
            Expression = expression;
            Start = start;
            TextLength = textLength;
        }

        public ResultCard Card { get; }
        public string Expression { get; }
        public int Start { get; set; }
        public int TextLength { get; set; }

        /// <summary>How long its last evaluation took, in ms: a slow one isn't read again by itself.</summary>
        public double Ms { get; set; }
    }

    private void PinCard(ResultCard card)
    {
        if (card.Tag is not Pin pin || _overlay.Source is not { } source)
            return;
        if (_current?.Card == card)
        {
            _yes = null;
            _current = null;
            _ladder = null;
            _highlighter.ClearEvaluated();
        }

        pin.Ms = card.Shown?.ElapsedMs ?? 0;
        card.MarkPinned();
        if (!_pins.TryGetValue(source, out var list))
            _pins[source] = list = new List<Pin>();
        list.Insert(0, pin);
        Relayout();
        AfterButton();
    }

    /// <summary>Unpinned, a card stays until the next result takes its place.</summary>
    private void UnpinCard(ResultCard card)
    {
        foreach (var list in _pins.Values)
            list.RemoveAll(p => p.Card == card);
        if (_place != "side" && _current is not null)
            _cards.Children.Remove(_current.Card);
        else
            RetireCurrent();
        card.MarkUnpinned();
        _cards.Children.Remove(card);
        _cards.Children.Insert(0, card);
        _current = new Shown(card, null, card.Shown, (card.Tag as Pin)?.Expression ?? "", Auto: false);
        Relayout();
    }

    /// <summary>The shown cell's pins; none in the one-line place, which has no room for them.</summary>
    private List<Pin> CurrentPins() =>
        _place != "line" && _overlay.Source is { } source && _pins.TryGetValue(source, out var list) ? list : new List<Pin>();

    /// <summary>Finds every pin of the shown cell in the text again and evaluates it.</summary>
    private void RefreshPins()
    {
        _pinTimer.Stop();
        if (_overlay.Source is not { } source)
            return;
        var text = _overlay.Text;
        var run = ++_pinRun;
        // Mid-typing the formula doesn't parse: the pins keep their last values, greyed, until it does.
        if (!ResultTargets.Parses(text))
        {
            foreach (var pin in CurrentPins().Where(p => p.Card.Shown is not null))
                pin.Card.MarkOld("before the last edit");
            return;
        }

        foreach (var pin in CurrentPins())
        {
            var at = PinLocator.Relocate(text, pin.Expression, pin.Start, pin.TextLength);
            if (at < 0)
            {
                pin.Card.ShowStale(GoneMessage);
                continue;
            }

            pin.Start = at;
            pin.TextLength = text.Length;
            if (Gate.IsSlow || pin.Ms > EvalGate.SlowMs)
                pin.Card.MarkOld(pin.Ms > EvalGate.SlowMs ? PausedText(pin.Ms, "it") : PausedText(Gate.LastMs));
            else
                Refresh(pin, new EvalTarget(text, at, at + pin.Expression.Length), source, run);
        }

        Relayout();
    }

    private async void Refresh(Pin pin, EvalTarget target, SourceCell source, int run)
    {
        try
        {
            var (result, dates, step) = await EvaluateAsync(target, source, EvalAsk.Automatic,
                () => run == _pinRun && !Gate.IsSlow);
            if (run != _pinRun || _overlay.Source != source)
                return;
            pin.Ms = EvalGate.TimeOf(result) ?? pin.Ms;
            if (ReferenceEquals(result.Refusal, EvalGate.Superseded.Refusal))
                pin.Card.MarkOld(PausedText(Gate.LastMs)); // one before it was slow
            else if (result.Refusal is { } why && pin.Card.Shown is not null
                && (result.NeedsConfirm || why == FormulaEvaluator.NeverSentence))
                pin.Card.MarkOld("not read again: it would clear undo");
            else if (result.NeedsConfirm)
                pin.Card.ShowStale("Not read: it would clear Excel's undo list.");
            else
                pin.Card.ShowResult(pin.Expression, result, dates, step, brief: true);
            Relayout();
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/pin", ex);
        }
    }

    // ------------------------------------------------------------ error origin (#17)

    private void CancelErrorSearch()
    {
        _errorSearch?.Cancel();
        _errorSearch?.Dispose();
        _errorSearch = null;
    }

    private void FindErrorOrigin(bool confirmed = false)
    {
        if (_overlay.Source is not { } source)
            return;
        // One search at a time: a new one stops the last before it queues more evaluations.
        CancelErrorSearch();
        var search = _errorSearch = new CancellationTokenSource();
        var text = _overlay.Text;
        if (confirmed)
            Gate.Agree();
        var generation = ++_generation;
        ShowLines("Errors", "searching…", Array.Empty<(string, bool)>());

        // A part that would clear the undo list stops the answer: without it the origin may be wrong.
        var asks = false;
        var task = ErrorOriginFinder.FindAsync(text, async (s, e) =>
        {
            var part = await Gate.SpanAsync(text, s, e, source, EvalAsk.Asked);
            asks |= part.NeedsConfirm;
            return part;
        }, cancel: search.Token);
        OnUi(task, report =>
        {
            if (_errorSearch == search)
            {
                _errorSearch = null;
                search.Dispose();
            }

            if (generation != _generation || _overlay.Source != source)
                return;
            var lines = new List<(string, bool)>();
            if (asks)
            {
                report = report with { Error = null, Origins = Array.Empty<ErrorOrigin>() };
                lines.Add((FormulaEvaluator.AskSentence, true));
            }
            else if (report.Refusal is not null)
                lines.Add((report.Refusal, true));
            else if (report.Error is null)
                lines.Add(("The formula's result isn't an error.", true));
            else
            {
                foreach (var group in report.Origins.GroupBy(o => o.Expression))
                {
                    var n = group.Count();
                    var places = n > 1 ? $" ({n.ToString(CultureInfo.InvariantCulture)} places)" : "";
                    lines.Add(($"{ResultTargets.Shorten(group.Key, 70)} → {report.Error}{places}", false));
                }

                if (report.Origins.Count == 0)
                    lines.Add(("No single expression gives it.", true));
                if (report.InsideLambda)
                    lines.Add(("Inside a LAMBDA: step it (Ctrl+Shift+G, First error).", true));
                if (report.MayIncludeUntaken)
                    lines.Add(("May include a branch that doesn't run (an IF, IFS, CHOOSE or SWITCH whose choice couldn't be told).", true));
                if (report.Capped)
                    lines.Add(($"Stopped after {ErrorOriginFinder.MaxEvaluations} evaluations: an outer expression may be listed.", true));
            }

            ShowLines(report.Error is null ? "Errors" : $"Errors: {report.Error}", "", lines);
            if (asks)
                Ask(() => FindErrorOrigin(confirmed: true));
            if (_overlay.Text == text)
                _highlighter.SetErrors(report.Origins.Select(o => (o.Start, o.End)));
        });
    }

    private void ShowLines(string title, string meta, IReadOnlyList<(string Text, bool Muted)> lines)
    {
        _yes = null;
        var card = _current is { Target: null, Result: null } c ? c.Card : NewCard();
        card.CanPin = false;
        card.ShowLines(title, meta, lines);
        _highlighter.ClearEvaluated();
        SetErrorBar(null);
        _current = new Shown(card, null, null, "", Auto: false);
        _line.Text = lines.Count == 0 ? title + ": " + meta : string.Join("   ", lines.Select(l => l.Text));
        _line.ToolTip = null;
        Relayout();
    }

    /// <summary>A whole-formula value that is an error offers to find where it starts.</summary>
    private void OfferErrorOrigin(EvalResult result, EvalTarget target)
    {
        SetErrorBar(result.IsError && IsWholeFormula(target) ? result.ErrorText : null);
        Relayout();
    }

    private void SetErrorBar(string? error)
    {
        _errorBar.Content = error is null
            ? null
            : ResultCard.Link($"⚠ {error}: find where it starts (Ctrl+Shift+E)",
                "Evaluate the formula's parts to find the innermost ones giving this error", "Find error", () =>
                {
                    FindErrorOrigin();
                    AfterButton();
                });
        _errorBar.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private static bool IsWholeFormula(EvalTarget target)
    {
        try
        {
            var root = FormulaParser.Parse(target.Formula).Root;
            return root.Start == target.Start && root.End == target.End;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    // ------------------------------------------------------------ the overlay's events

    private void OnTextChanged()
    {
        NoteMove();
        // Typing again before the pause is up: the newest ) decides (OnTextEntered runs after this).
        _autoTimer.Stop();
        _autoTarget = null;
        _highlighter.ClearErrors();
        if (_overlay.IsEditing)
        {
            _caretTimer.Stop();
            if (AutoMode == "caret")
                _caretTimer.Start();
            // What is shown, or on its way, is about the text before.
            _generation++;
            CancelErrorSearch();
            EndWorking();
            if (_place == "side")
            {
                // The list stays, greyed.
                RetireCurrent();
                _ladder = null;
                SetErrorBar(null);
                foreach (var card in _cards.Children.OfType<ResultCard>().Where(c => !c.IsPinned))
                    card.MarkOld("before the last edit");
                _highlighter.ClearEvaluated();
                if (_cards.Children.Count > 0)
                    Relayout();
            }
            else if (_current is not null)
                ClearUnpinned();
            else
                _ladder = null;
        }

        if (CurrentPins().Count > 0)
        {
            _pinTimer.Stop();
            _pinTimer.Start();
        }
    }

    private void OnSourceChanged()
    {
        // Another cell (or the same one read again after a change): its pins, not the last cell's values.
        _autoTimer.Stop();
        _autoTarget = null;
        _caretTimer.Stop();
        _pinTimer.Stop();
        Gate.Forget();
        CancelErrorSearch();
        _generation++;
        EndWorking();
        _pinRun++;
        ClearUnpinned();
        ShowPins();
    }

    private void ShowPins()
    {
        foreach (var card in _cards.Children.OfType<ResultCard>().Where(c => c.IsPinned).ToList())
            _cards.Children.Remove(card);
        foreach (var pin in CurrentPins())
            _cards.Children.Add(pin.Card);
        Relayout();
        if (CurrentPins().Count > 0)
            RefreshPins();
    }

    private void OnOptionsChanged() => _overlay.Dispatcher.BeginInvoke(new Action(() =>
    {
        _autoTimer.Stop();
        _caretTimer.Stop();
        if (_place == FormulaBarOptions.Get(FormulaBarOptions.ResultsPlace))
            return;
        Relayout();
        ShowPins();
    }));

    // ------------------------------------------------------------ the place

    /// <summary>Puts the cards (or the line) where the option says, and shows or hides them.</summary>
    private void Relayout()
    {
        var place = FormulaBarOptions.Get(FormulaBarOptions.ResultsPlace);
        if (place != _place)
        {
            _place = place;
            CloseWindow();
            _overlay.ExtrasPanel.Children.Remove(_host);
            if (place is "near" or "side")
                _window = new ResultWindow(_host);
            else
                _overlay.ExtrasPanel.Children.Insert(0, _host);
            if (place == "side")
                _scroll.MaxHeight = double.PositiveInfinity;
            else
                _scroll.Paint(FrameworkElement.MaxHeightProperty, nameof(FormulaBarTheme.CardsHeight));
        }

        var any = place != "line" && _cards.Children.Count > 0;
        _host.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        _line.Visibility = place == "line" && _current is not null ? Visibility.Visible : Visibility.Collapsed;
        PlaceWindow();
        _overlay.RequestLayout();
    }

    private void CloseWindow()
    {
        _window?.Release();
        _window?.Close();
        _window = null;
    }

    /// <summary>The overlay, its caret or its scroll moved: the results' window goes with it, once it's laid out.</summary>
    private void FollowOverlay()
    {
        if (_window is null || _placing || (!_window.IsVisible && _host.Visibility != Visibility.Visible))
            return;
        _placing = true;
        _overlay.Dispatcher.BeginInvoke(new Action(() =>
        {
            _placing = false;
            PlaceWindow();
        }), DispatcherPriority.Loaded);
    }

    private void PlaceWindow()
    {
        if (_window is not { } window)
            return;
        try
        {
            // By the caret, pins show only while editing: over the sheet they would be in the way.
            var show = _host.Visibility == Visibility.Visible && _overlay.IsVisible
                                                              && (_place == "side" || _overlay.IsEditing || _current is not null);
            if (!show || FormulaBarNative.RectOf(new System.Windows.Interop.WindowInteropHelper(_overlay).Handle) is not { } overlay)
            {
                if (window.IsVisible)
                    window.Hide();
                return;
            }

            window.Owner ??= _overlay; // not before: WPF refuses an owner that was never shown
            var screen = FormulaBarNative.WorkArea(new System.Windows.Interop.WindowInteropHelper(_overlay).Handle);
            if (_place == "near")
                window.ShowNear(LineRect(overlay), screen);
            else
                window.ShowSide(SideArea(overlay, screen));
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/results place", ex);
        }
    }

    /// <summary>The caret's line (read-only: the value's) from the caret on, in screen pixels.</summary>
    private PixelRect LineRect(PixelRect overlay)
    {
        var view = _overlay.Editor.TextArea.TextView;
        view.EnsureVisualLines();
        var document = _overlay.Editor.Document;
        var offset = _overlay.IsEditing ? _overlay.CaretOffset : _current?.Target?.Start ?? 0;
        var position = new TextViewPosition(document.GetLocation(Math.Min(offset, document.TextLength)));
        var top = view.PointToScreen(view.GetVisualPosition(position, VisualYPosition.LineTop) - view.ScrollOffset);
        var bottom = view.PointToScreen(view.GetVisualPosition(position, VisualYPosition.LineBottom) - view.ScrollOffset);
        var height = Math.Max(1, (int)(bottom.Y - top.Y));
        // The argument tip sits under this line too: leave it its row.
        var tip = _overlay.IsEditing && FormulaBarOptions.Get(FormulaBarOptions.Hints) is ("tip" or "both") ? height * 3 / 2 : 0;
        height += tip;
        // A message under the text has to be read: below it, and below the tip, which goes there too.
        if (_overlay.MessageRect is { } message)
            height = Math.Max(height, message.Bottom + tip - (int)top.Y);
        // Something open under the text (the debugger): below all of it, not over its buttons.
        if (_overlay.ExtrasPanel.ActualHeight > 0)
            height = Math.Max(height, overlay.Bottom - (int)top.Y);
        return new PixelRect((int)top.X, (int)top.Y, 1, height);
    }

    /// <summary>
    ///     Docked: from under the overlay down the right edge of Excel's window, short of its scroll bar
    ///     and status bar. Floating: beside the window, on the side with room.
    /// </summary>
    private PixelRect SideArea(PixelRect overlay, PixelRect screen)
    {
        var scale = System.Windows.Media.VisualTreeHelper.GetDpi(_overlay).DpiScaleY;
        if (!_overlay.IsFloating && FormulaBarNative.RectOf(_overlay.ExcelWindow) is { } excel)
        {
            var right = Math.Min(excel.Right, screen.Right) - OverlayGeometry.ToPixels(22, scale);
            var bottom = Math.Min(excel.Bottom, screen.Bottom) - OverlayGeometry.ToPixels(50, scale);
            return new PixelRect(Math.Max(excel.Left, screen.Left), overlay.Bottom + 2,
                right - Math.Max(excel.Left, screen.Left), Math.Max(60, bottom - overlay.Bottom));
        }

        var width = OverlayGeometry.ToPixels(FormulaBarTheme.SideWidth, scale);
        var left = overlay.Right + width <= screen.Right ? overlay.Right : Math.Max(screen.Left, overlay.Left - width);
        // ShowSide takes half the area at most: give it twice the width, ending where the panel ends.
        return new PixelRect(left - width, overlay.Top, 2 * width, Math.Max(60, screen.Bottom - overlay.Top));
    }

    // ------------------------------------------------------------ helpers

    /// <summary>After a click on a card in the read-only view, Excel gets the keyboard back.</summary>
    private void AfterButton()
    {
        if (!_overlay.IsEditing)
            _overlay.ReturnFocusToExcel();
    }

    /// <summary>
    ///     Ctrl alone is held. Read from the physical keyboard: the read-only overlay isn't focused, so
    ///     its thread's key state may not have seen the Ctrl press that went to Excel. And from that key
    ///     state: when the click is handled late, Ctrl may be up by now though it was down at the click.
    /// </summary>
    internal static bool IsCtrlClick() =>
        IsDown(VkControl) && !IsDown(VkShift) && !IsDown(VkMenu);

    private const int VkShift = 0x10;
    private const int VkControl = 0x11;
    private const int VkMenu = 0x12;

    private static bool IsDown(int vk) => ((GetAsyncKeyState(vk) | GetKeyState(vk)) & 0x8000) != 0;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int vKey);

    /// <summary>Runs <paramref name="then" /> with the task's result on the overlay's thread.</summary>
    private void OnUi<T>(Task<T> task, Action<T> then)
    {
        task.ContinueWith(t =>
        {
            if (t.Status != TaskStatus.RanToCompletion)
            {
                if (t.Exception is { } ex)
                    Logger.Error("FormulaBar/results", ex);
                return;
            }

            _overlay.Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    then(t.Result);
                }
                catch (Exception ex)
                {
                    Logger.Error("FormulaBar/results", ex);
                }
            }));
        }, TaskScheduler.Default);
    }
}
