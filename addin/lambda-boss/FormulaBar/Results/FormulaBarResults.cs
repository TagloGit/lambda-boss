using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

using LambdaBoss.Common;
using LambdaBoss.FormulaBar.Editor;
using LambdaBoss.FormulaBar.Evaluation;
using LambdaBoss.FormulaBar.Folds;

namespace LambdaBoss.FormulaBar.Results;

/// <summary>
///     Results in the formula bar overlay (spec 0023, #4, #5, #6, #17, #21, #25): evaluates what a
///     gesture points at and shows it in a result card under the text.
///     <list type="bullet">
///         <item>Ctrl+Click a token, or select text and press F9 (a caret alone: the innermost call)</item>
///         <item>typing the <c>)</c> that closes a call, after 300 ms (option <c>auto-results</c>)</item>
///         <item>a pin keeps a card; pinned cards re-evaluate 400 ms after the text changes, per source cell</item>
///         <item>Ctrl+Shift+E, or "⚠ find error", lists where the formula's error starts</item>
///     </list>
///     Window thread only; the evaluator does Excel's part on Excel's thread.
/// </summary>
internal sealed class FormulaBarResults
{
    private const double ExtrasMaxHeight = 300;
    private const string GoneMessage = "Expression no longer in the formula.";

    private readonly FormulaBarOverlay _overlay;
    private readonly SpanHighlighter _highlighter;
    private readonly StackPanel _cards = new();
    private readonly ScrollViewer _scroll;
    private readonly ContentControl _errorBar = new() { Focusable = false, Visibility = Visibility.Collapsed };
    private readonly DispatcherTimer _autoTimer;
    private readonly DispatcherTimer _pinTimer;
    private readonly Dictionary<SourceCell, List<Pin>> _pins = new();

    private ResultCard? _current;
    private int _generation;
    private EvalTarget? _autoTarget;
    private CancellationTokenSource? _errorSearch;

    // The active cell's own value is an error (Excel's, read with the formula): offer "find error".
    private SourceCell? _errorCell;
    private string? _errorCellText;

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
            MaxHeight = ExtrasMaxHeight,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Visibility = Visibility.Collapsed
        };
        overlay.ExtrasPanel.Children.Add(_errorBar);
        overlay.ExtrasPanel.Children.Add(_scroll);

        _autoTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _autoTimer.Tick += (_, _) => AutoEvaluate();
        _pinTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _pinTimer.Tick += (_, _) => RefreshPins();

        editor.PreviewMouseLeftButtonDown += OnMouseDown;
        editor.TextArea.PreviewKeyDown += OnKeyDown;
        editor.TextArea.TextEntered += OnTextEntered;
        editor.TextChanged += (_, _) => OnTextChanged();
        overlay.SourceChanged += (_, _) => OnSourceChanged();
        overlay.EditStarted += (_, _) => UpdateErrorBar();
        overlay.EditEnded += (_, _) => UpdateErrorBar();
        overlay.EscapePressed += (_, _) =>
        {
            // Esc dismisses the unpinned card with the edit; pins stay.
            CancelErrorSearch();
            RemoveCurrent();
        };
    }

    /// <summary>
    ///     Fold steppers (#7–#10): the stepped context a span of the text is evaluated in (it lies in
    ///     a stepped LAMBDA body), or null to evaluate it as usual. Set by the debugger.
    /// </summary>
    public Func<string, int, int, FoldContext?>? StepContext { get; set; }

    private static readonly FoldStepper Stepper = new();

    /// <summary>Evaluates a span, through the fold stepper when <see cref="StepContext" /> gives a context.</summary>
    private Task<EvalResult> EvaluateSpan(string text, int start, int end, SourceCell source, bool asked = false) =>
        StepContext?.Invoke(text, start, end) is { } ctx
            ? Stepper.EvaluateAtStepAsync(text, start, end, ctx)
            : FormulaEvaluator.EvaluateAsync(text, start, end, source.Sheet, null, source.Address, source.Workbook, asked);

    /// <summary>The switch went off: stop the timers and the error search, ignore results still coming.</summary>
    public void Shutdown()
    {
        _autoTimer.Stop();
        _pinTimer.Stop();
        CancelErrorSearch();
        _generation++;
        StepContext = null;
    }

    /// <summary>Re-evaluates the shown cell's pins now (a stepper's step changed).</summary>
    public void RefreshPinsNow() => RefreshPins();

    /// <summary>
    ///     The shown cell's own value is <paramref name="errorText" /> (or not an error, null): offers
    ///     "⚠ find error" while the overlay shows that cell unedited. From the command, with the formula.
    /// </summary>
    public void SetCellError(SourceCell? cell, string? errorText)
    {
        _errorCell = errorText is null ? null : cell;
        _errorCellText = errorText;
        UpdateErrorBar();
    }

    /// <summary>
    ///     Shows the card for <c>[start, end)</c> of <paramref name="formula" />, a text other than the
    ///     editor's (a chain link's nested form, #25), evaluated in that text's LET scope.
    /// </summary>
    public void EvaluateIn(string formula, int start, int end) =>
        Evaluate(new EvalTarget(formula, start, end), auto: false);

    // ------------------------------------------------------------ gestures

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!IsCtrlClick() || _overlay.Source is null)
            return;
        var pos = _overlay.Editor.GetPositionFromPoint(e.GetPosition(_overlay.Editor));
        if (pos is null)
            return;
        e.Handled = true;
        var offset = _overlay.Editor.Document.GetOffset(pos.Value.Location);
        Evaluate(new EvalTarget(_overlay.Text, offset, offset), auto: false);
        if (!_overlay.IsEditing)
            _overlay.ReturnFocusToExcel();
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        if (_overlay.Source is null)
            return;

        if (key == Key.F9 && mods == ModifierKeys.None)
        {
            e.Handled = true;
            var text = _overlay.Text;
            if (_overlay.SelectionLength > 0)
                Evaluate(new EvalTarget(text, _overlay.SelectionStart, _overlay.SelectionStart + _overlay.SelectionLength),
                    auto: false);
            else
                Evaluate(ResultTargets.InnermostCall(text, _overlay.CaretOffset)
                         ?? new EvalTarget(text, _overlay.CaretOffset, _overlay.CaretOffset), auto: false);
        }
        else if (key == Key.E && mods == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            e.Handled = true;
            if (!e.IsRepeat) // held down, it would start a search per repeat
                FindErrorOrigin();
        }
    }

    /// <summary>Auto on close (#4): a typed <c>)</c> that closes a call evaluates it after a pause.</summary>
    private void OnTextEntered(object sender, TextCompositionEventArgs e)
    {
        if (e.Text == ")")
            ClosingBracketTyped();
    }

    /// <summary>A <c>)</c> was typed, or stepped over: the call it closes is evaluated after a moment (option <c>auto-results</c>).</summary>
    public void ClosingBracketTyped()
    {
        if (!_overlay.IsEditing || !Options.FormulaBarOptions.Is(Options.FormulaBarOptions.AutoResults, "paren"))
            return;
        var target = ResultTargets.ClosedCall(_overlay.Text, _overlay.CaretOffset);
        if (target is null)
            return;
        _autoTarget = target;
        _autoTimer.Stop();
        _autoTimer.Start();
    }

    private void AutoEvaluate()
    {
        _autoTimer.Stop();
        var target = _autoTarget;
        _autoTarget = null;
        if (target is not null && _overlay.IsEditing)
            Evaluate(target, auto: true);
    }

    // ------------------------------------------------------------ the current card

    /// <summary>
    ///     Evaluates <paramref name="target" /> into the current card (replacing it). An automatic
    ///     evaluation that is refused shows nothing.
    /// </summary>
    private void Evaluate(EvalTarget target, bool auto)
    {
        if (_overlay.Source is not { } source)
            return;
        var generation = ++_generation;
        var task = EvaluateSpan(target.Formula, target.Start, target.End, source, asked: !auto);
        OnUi(task, result =>
        {
            if (generation != _generation || _overlay.Source != source)
                return; // a newer evaluation, or another cell
            if (auto && (result.IsRefused || !SameText(target)))
                return;
            int start = result.NodeStart >= 0 ? result.NodeStart : target.Start;
            int end = result.NodeEnd >= 0 ? result.NodeEnd : target.End;
            var expression = SafeSubstring(target.Formula, start, end) ?? "";

            var card = ReplaceCurrent(pinnable: !result.IsRefused && end > start);
            card.ShowResult(expression, result);
            card.Tag = new Pin(card, expression, start, _overlay.Text.Length);
            if (SameText(target))
                _highlighter.SetEvaluated(start, end);
            else
                _highlighter.ClearEvaluated();
            UpdateErrorBar(result, start, end);
        });
    }

    /// <summary>True when the overlay still shows the text the target was made from (up to its span).</summary>
    private bool SameText(EvalTarget target)
    {
        var text = _overlay.Text;
        return text == target.Formula
               || (target.End <= text.Length && target.End <= target.Formula.Length
                   && string.CompareOrdinal(text, 0, target.Formula, 0, target.End) == 0);
    }

    private ResultCard ReplaceCurrent(bool pinnable)
    {
        RemoveCurrent();
        var card = new ResultCard(pinnable);
        card.PinClicked += (_, _) => PinCurrent(card);
        card.UnpinClicked += (_, _) =>
        {
            UnpinToCurrent(card);
            AfterButton();
        };
        card.CloseClicked += (_, _) =>
        {
            if (card == _current)
                RemoveCurrent();
            else
                Unpin(card);
            AfterButton();
        };
        _current = card;
        _cards.Children.Insert(0, card);
        Relayout();
        return card;
    }

    private void RemoveCurrent()
    {
        if (_current is null)
            return;
        _cards.Children.Remove(_current);
        _current = null;
        _highlighter.ClearEvaluated();
        _highlighter.ClearErrors();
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
        public int Generation { get; set; }
    }

    private void PinCurrent(ResultCard card)
    {
        if (card != _current || card.Tag is not Pin pin || _overlay.Source is not { } source)
            return;
        _current = null;
        _highlighter.ClearEvaluated();
        card.MarkPinned();
        if (!_pins.TryGetValue(source, out var list))
            _pins[source] = list = new List<Pin>();
        list.Insert(0, pin);
        AfterButton();
    }

    /// <summary>Unpin: the card stays, as the current (unpinned) one, replacing the current card.</summary>
    private void UnpinToCurrent(ResultCard card)
    {
        foreach (var list in _pins.Values)
            list.RemoveAll(p => p.Card == card);
        if (_current is not null && _current != card)
            _cards.Children.Remove(_current);
        _current = card;
        card.MarkUnpinned();
        _cards.Children.Remove(card);
        _cards.Children.Insert(0, card);
        Relayout();
    }

    private void Unpin(ResultCard card)
    {
        foreach (var list in _pins.Values)
            list.RemoveAll(p => p.Card == card);
        _cards.Children.Remove(card);
        Relayout();
    }

    private List<Pin> CurrentPins() =>
        _overlay.Source is { } source && _pins.TryGetValue(source, out var list) ? list : new List<Pin>();

    /// <summary>Re-finds every pin of the shown cell in the text and evaluates it again.</summary>
    private void RefreshPins()
    {
        _pinTimer.Stop();
        if (_overlay.Source is not { } source)
            return;
        var text = _overlay.Text;
        // Mid-typing the formula doesn't parse: the pins keep their last values until it does.
        if (!ResultTargets.Parses(text))
            return;
        foreach (var pin in CurrentPins())
        {
            var at = PinLocator.Relocate(text, pin.Expression, pin.Start, pin.TextLength);
            var generation = ++pin.Generation;
            if (at < 0)
            {
                pin.Card.ShowStale(GoneMessage);
                continue;
            }

            pin.Start = at;
            pin.TextLength = text.Length;
            var task = EvaluateSpan(text, at, at + pin.Expression.Length, source);
            var p = pin;
            OnUi(task, result =>
            {
                if (generation != p.Generation || _overlay.Source != source)
                    return;
                p.Card.ShowResult(p.Expression, result);
                Relayout();
            });
        }
    }

    // ------------------------------------------------------------ error origin (#17)

    private void CancelErrorSearch()
    {
        _errorSearch?.Cancel();
        _errorSearch?.Dispose();
        _errorSearch = null;
    }

    private void FindErrorOrigin()
    {
        if (_overlay.Source is not { } source)
            return;
        // One search at a time: a new one stops the last before it queues more evaluations.
        CancelErrorSearch();
        var search = _errorSearch = new CancellationTokenSource();
        var text = _overlay.Text;
        var generation = ++_generation;
        var card = ReplaceCurrent(pinnable: false);
        card.ShowLines("Errors", "searching…", Array.Empty<(string, bool)>());

        var task = ErrorOriginFinder.FindAsync(text, (s, e) =>
                FormulaEvaluator.EvaluateAsync(text, s, e, source.Sheet, null, source.Address, source.Workbook),
            cancel: search.Token);
        OnUi(task, report =>
        {
            if (_errorSearch == search)
            {
                _errorSearch = null;
                search.Dispose();
            }

            if (generation != _generation || card != _current || _overlay.Source != source)
                return;
            var lines = new List<(string, bool)>();
            if (report.Refusal is not null)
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
                    lines.Add(("Inside a LAMBDA: use the stepper.", true));
                if (report.MayIncludeUntaken)
                    lines.Add(("May include a branch that doesn't run (an IF, IFS, CHOOSE or SWITCH whose choice couldn't be told).", true));
                if (report.Capped)
                    lines.Add(($"Stopped after {ErrorOriginFinder.MaxEvaluations} evaluations: an outer expression may be listed.", true));
            }

            var meta = $"{report.Evaluations.ToString(CultureInfo.InvariantCulture)} evaluations";
            card.ShowLines(report.Error is null ? "Errors" : $"Errors: {report.Error}", meta, lines);
            if (_overlay.Text == text)
                _highlighter.SetErrors(report.Origins.Select(o => (o.Start, o.End)));
            Relayout();
        });
    }

    /// <summary>Shows "⚠ find error" when the shown cell's value, or a whole-formula result, is an error.</summary>
    private void UpdateErrorBar(EvalResult? whole = null, int start = -1, int end = -1)
    {
        string? error = null;
        if (!_overlay.IsEditing && _errorCell is not null && _overlay.Source == _errorCell)
            error = _errorCellText;
        if (whole is { IsError: true } && IsWholeFormula(start, end))
            error = whole.ErrorText;

        if (error is null)
        {
            _errorBar.Content = null;
            _errorBar.Visibility = Visibility.Collapsed;
        }
        else
        {
            _errorBar.Content = ResultCard.Link($"⚠ {error}: find where it starts (Ctrl+Shift+E)",
                "Evaluate the formula's parts to find the innermost ones giving this error", "Find error", () =>
                {
                    FindErrorOrigin();
                    AfterButton();
                });
            _errorBar.Visibility = Visibility.Visible;
        }

        Relayout();
    }

    private bool IsWholeFormula(int start, int end)
    {
        try
        {
            var root = FormulaParser.Parse(_overlay.Text).Root;
            return root.Start == start && root.End == end;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    // ------------------------------------------------------------ the overlay's events

    private void OnTextChanged()
    {
        // Typing again before the pause is up: the newest ) decides (OnTextEntered runs after this).
        _autoTimer.Stop();
        _autoTarget = null;
        _highlighter.ClearErrors();
        if (CurrentPins().Count > 0)
        {
            _pinTimer.Stop();
            _pinTimer.Start();
        }
    }

    private void OnSourceChanged()
    {
        // Another cell (or the same one re-read after a change): its pins, not the last cell's card.
        _autoTimer.Stop();
        _autoTarget = null;
        _pinTimer.Stop();
        CancelErrorSearch();
        _generation++;
        if (_current is not null)
        {
            _cards.Children.Remove(_current);
            _current = null;
        }

        _highlighter.ClearEvaluated();
        _highlighter.ClearErrors();
        _cards.Children.Clear();
        foreach (var pin in CurrentPins())
            _cards.Children.Add(pin.Card);
        UpdateErrorBar();
        if (CurrentPins().Count > 0)
            RefreshPins();
    }

    // ------------------------------------------------------------ helpers

    private void Relayout()
    {
        _scroll.Visibility = _cards.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _overlay.RequestLayout();
    }

    /// <summary>After a click on a card in the read-only view, Excel gets the keyboard back.</summary>
    private void AfterButton()
    {
        if (!_overlay.IsEditing)
            _overlay.ReturnFocusToExcel();
    }

    /// <summary>
    ///     Ctrl alone is held. Read from the physical keyboard: the read-only overlay isn't focused, so
    ///     its thread's key state may not have seen the Ctrl press that went to Excel.
    /// </summary>
    internal static bool IsCtrlClick() =>
        IsDown(VkControl) && !IsDown(VkShift) && !IsDown(VkMenu);

    private const int VkShift = 0x10;
    private const int VkControl = 0x11;
    private const int VkMenu = 0x12;

    private static bool IsDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private static string? SafeSubstring(string s, int start, int end) =>
        start >= 0 && end <= s.Length && end >= start ? s.Substring(start, end - start) : null;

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
