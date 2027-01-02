using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;

using LambdaBoss.Commands;
using LambdaBoss.Common;
using LambdaBoss.FormulaBar.Editor;
using LambdaBoss.FormulaBar.Options;
using LambdaBoss.FormulaBar.Undo;

namespace LambdaBoss.FormulaBar.OnSheet;

/// <summary>
///     Excel's Enter, Edit and Point modes for the editor (spec 0023, measured in Excel). A formula
///     begun with <c>=</c> starts in Enter mode, where the arrows point at cells; F2 or a click in the
///     text goes to Edit mode, where they move the caret. Also F4. Window thread; the cells themselves
///     are Excel's thread's (<see cref="FormulaBarCommand" />).
/// </summary>
internal sealed class GridPointing
{
    private readonly FormulaBarOverlay _overlay;
    private readonly TextEditor _editor;
    private readonly TextBlock _modeLabel;

    private bool _enterMode;
    private bool _endKey;
    private bool _extendKey;
    private PointRequest? _pending;

    // An answer that took too long: where it goes when it comes.
    private PointRequest? _late;
    private TextAnchor? _lateStart;
    private TextAnchor? _lateEnd;

    // Enter, an arrow or an editing key was pressed before that answer, and waits for it. The keys
    // after it are kept (KeyGate).
    private Action? _waiting;
    private int _hold;
    private string _tookTooLong = "";
    private readonly DispatcherTimer _patience;

    // Mirrors for Excel's thread.
    private static volatile int _editNumber;
    private static volatile int _spot;
    private static volatile bool _live;

    /// <summary>Any thread: counts the edits, so Excel's side knows when a new one has begun.</summary>
    public static int EditNumberAnyThread => _editNumber;

    /// <summary>Any thread: whether a reference can go at the caret.</summary>
    public static PointSpot SpotAnyThread => (PointSpot)_spot;

    /// <summary>Any thread: the caret is right after the reference last pointed at, which the next one replaces.</summary>
    public static bool LiveAnyThread => _live;

    public GridPointing(FormulaBarOverlay overlay)
    {
        _overlay = overlay;
        _editor = overlay.Editor;
        _modeLabel = new TextBlock
        {
            Margin = new Thickness(6, 2, 4, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Visibility = Visibility.Collapsed,
            ToolTip = "Enter and Point: the arrow keys point at cells. Edit: they move the caret. F2 switches."
        };
        _modeLabel.Paint(TextBlock.ForegroundProperty, nameof(FormulaBarTheme.ModeForeground))
            .Paint(TextBlock.FontSizeProperty, nameof(FormulaBarTheme.ModeFontSize));
        System.Windows.Automation.AutomationProperties.SetAutomationId(_modeLabel, "EditMode");
        DockPanel.SetDock(_modeLabel, Dock.Right);
        overlay.SidePanel.Children.Add(_modeLabel);
        _patience = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _patience.Tick += (_, _) => StopWaiting(_tookTooLong);

        overlay.EditStarted += (_, _) =>
        {
            _editNumber++;
            Forget();
            _endKey = _extendKey = false;
            SetMode(enter: false);
        };
        overlay.EditEnded += (_, _) =>
        {
            Forget();
            Refresh();
        };
        overlay.PreviewKeyDown += OnWindowKeyDown;
        _editor.TextArea.PreviewKeyDown += OnTextKeyDown;
        _editor.PreviewMouseLeftButtonDown += (_, _) =>
        {
            Settle();
            if (_overlay.IsEditing)
                SetMode(enter: false);
        };
        _editor.TextArea.Caret.PositionChanged += (_, _) => Refresh();
        _editor.TextArea.SelectionChanged += (_, _) => Refresh();
        _editor.TextChanged += (_, _) =>
        {
            _endKey = false;
            Refresh();
        };
    }

    private static bool ArrowsPoint => FormulaBarOptions.Is(FormulaBarOptions.Arrows, "excel");

    /// <summary>A formula was begun by typing <c>=</c>: the arrows point.</summary>
    public void BeginTyped() => SetMode(enter: true);

    /// <summary>The edited cell was clicked: back to the text.</summary>
    public void EditText() => SetMode(enter: false);

    /// <summary>A reference was written by pointing. Excel leaves Edit mode for it.</summary>
    public void OnPointed()
    {
        _enterMode = true;
        Refresh();
    }

    /// <summary>An arrow or a click moved on from a finished formula: enter it, then make that move.</summary>
    public void CommitAndMove()
    {
        if (_overlay.IsEditing)
            _overlay.CommitThenMove();
    }

    private void SetMode(bool enter)
    {
        _enterMode = enter;
        if (!enter)
            _overlay.ForgetPointed();
        Refresh();
    }

    private PointSpot Spot =>
        PointSpots.At(_editor.Text, _editor.SelectionLength > 0 ? _editor.SelectionStart : _editor.CaretOffset);

    private void Refresh()
    {
        var editing = _overlay.IsEditing;
        _live = editing && _overlay.PointedIsLive;
        _spot = (int)(editing ? Spot : PointSpot.Finished);
        if (!_live)
            _extendKey = false;
        _modeLabel.Text = _live ? "Point" : _enterMode ? "Enter" : "Edit";
        _modeLabel.Visibility = editing && ArrowsPoint ? Visibility.Visible : Visibility.Collapsed;
    }

    // ------------------------------------------------------------ keys

    /// <summary>
    ///     Before every other key handler: the answer to the last pointing key goes in the text first,
    ///     so what is typed next lands after it. Then the Ctrl keys that point, which the text
    ///     commands would otherwise take.
    /// </summary>
    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        try
        {
            // Only the formula's own keys: the rename and watch boxes are in this window too.
            if (!_overlay.IsEditing || e.Handled || IsModifier(e) || !_editor.TextArea.IsKeyboardFocusWithin)
                return;
            var mods = Keyboard.Modifiers;
            var key = KeyOf(e);
            var ctrl = (mods & ModifierKeys.Control) != 0;
            if (_late is not null && ActsOnText(key, mods))
            {
                e.Handled = true;
                HoldBack(key, mods);
                return;
            }

            if (MoveFor(key, mods) is { } move)
            {
                if (ctrl && Move(move, ctrl, (mods & ModifierKeys.Shift) != 0))
                    e.Handled = true;
                return;
            }

            Settle();
            if (_late is not null && ActsOnText(key, mods))
            {
                e.Handled = true;
                HoldBack(key, mods);
                return;
            }

            if (key != Key.End)
                _endKey = false;
            if (key == Key.Space && (mods is ModifierKeys.Control or ModifierKeys.Shift) && _overlay.PointedIsLive && ArrowsPoint)
            {
                e.Handled = true;
                Send(mods == ModifierKeys.Control ? PointKey.WholeColumns : PointKey.WholeRows, false, false);
            }
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/point keys", ex);
        }
    }

    /// <summary>After the completion list, which keeps the arrows while it is open.</summary>
    private void OnTextKeyDown(object sender, KeyEventArgs e)
    {
        try
        {
            if (!_overlay.IsEditing || IsModifier(e))
                return;
            var mods = Keyboard.Modifiers;
            var key = KeyOf(e);
            if (MoveFor(key, mods) is { } move)
            {
                if ((mods & ModifierKeys.Control) == 0 && Move(move, false, (mods & ModifierKeys.Shift) != 0))
                    e.Handled = true;
                return;
            }

            if (mods != ModifierKeys.None)
                return;
            switch (key)
            {
                case Key.F2:
                    e.Handled = true;
                    SetMode(!_enterMode);
                    break;
                case Key.F4:
                    e.Handled = true;
                    CycleDollars();
                    break;
                case Key.F8 when _overlay.PointedIsLive && ArrowsPoint:
                    e.Handled = true;
                    _extendKey = !_extendKey;
                    break;
                case Key.End when _enterMode && ArrowsPoint:
                    e.Handled = true; // Excel's End mode: the next arrow goes to the edge
                    _endKey = !_endKey;
                    break;
                case Key.Delete when _overlay.PointedIsLive:
                    e.Handled = true; // as Excel: the reference stays, and is fixed
                    _overlay.ForgetPointed();
                    Refresh();
                    break;
            }
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/point keys", ex);
        }
    }

    private static Key KeyOf(KeyEventArgs e) => e.Key == Key.System ? e.SystemKey : e.Key;

    private static bool IsModifier(KeyEventArgs e) =>
        KeyOf(e) is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt
            or Key.LWin or Key.RWin or Key.CapsLock;

    private static PointKey? MoveFor(Key key, ModifierKeys mods)
    {
        if ((mods & ModifierKeys.Alt) != 0)
        {
            return (mods & ModifierKeys.Control) == 0
                ? key switch { Key.PageUp => PointKey.PageLeft, Key.PageDown => PointKey.PageRight, _ => null }
                : null;
        }

        var ctrl = (mods & ModifierKeys.Control) != 0;
        return key switch
        {
            Key.Left => PointKey.Left,
            Key.Right => PointKey.Right,
            Key.Up => PointKey.Up,
            Key.Down => PointKey.Down,
            Key.Home => PointKey.Home,
            Key.End when ctrl => PointKey.End,
            Key.PageUp => ctrl ? PointKey.PreviousSheet : PointKey.PageUp,
            Key.PageDown => ctrl ? PointKey.NextSheet : PointKey.PageDown,
            _ => null
        };
    }

    /// <summary>A moving key. True when it was for the sheet; false leaves it to the text.</summary>
    private bool Move(PointKey key, bool ctrl, bool shift)
    {
        var sheetStep = key is PointKey.NextSheet or PointKey.PreviousSheet;
        var live = _pending is not null || _overlay.PointedIsLive;
        if (!sheetStep && (!ArrowsPoint || (!live && !_enterMode)))
            return !ctrl && !shift && ToEndOfText(key);
        if (key is PointKey.Left or PointKey.Right or PointKey.Up or PointKey.Down)
            ctrl |= _endKey;
        _endKey = false;
        if (!live)
        {
            switch (Spot)
            {
                case PointSpot.Inside:
                    return sheetStep;
                case PointSpot.Finished when (key is PointKey.Up or PointKey.Down) && !ctrl && ListKeepsArrows():
                    return true;
                case PointSpot.Finished:
                    // Excel's way: the formula is entered and the selection makes the move.
                    FormulaBarCommand.SetMoveAfterCommit(key, ctrl, shift);
                    CommitAndMove();
                    return true;
            }

            // A colon typed after a reference just pointed at carries on from it.
            if (!sheetStep && _overlay.TakeColon())
                return Send(key, ctrl, true, live: true);
        }

        return Send(key, ctrl, shift || _extendKey, live);
    }

    /// <summary>
    ///     A name typed a moment ago, its list not open yet: Up and Down were meant for the list, and
    ///     must not enter half a name as the formula.
    /// </summary>
    private bool ListKeepsArrows() =>
        !FormulaBarOptions.Is(FormulaBarOptions.Autocomplete, "off") && PointSpots.NameIsOpen(_editor.Text, _editor.CaretOffset);

    /// <summary>Up on the first line goes to the start of the text, Down on the last to its end, as Excel's bar does.</summary>
    private bool ToEndOfText(PointKey key)
    {
        var view = _editor.TextArea.TextView;
        var line = _editor.Document.GetLineByOffset(_editor.CaretOffset);
        view.EnsureVisualLines();
        if (key == PointKey.Up && line.PreviousLine is null)
            _editor.CaretOffset = 0;
        else if (key == PointKey.Down && line.NextLine is null)
            _editor.CaretOffset = _editor.Document.TextLength;
        else
            return false;
        _editor.TextArea.ClearSelection();
        return true;
    }

    private bool Send(PointKey key, bool ctrl, bool extend, bool live = true)
    {
        _pending = new PointRequest(key, ctrl, extend, live);
        FormulaBarCommand.SendPointKey(_pending);
        return true;
    }

    /// <summary>
    ///     Writes the answer to the last pointing key. Called before the next key: it waits a little if
    ///     Excel hasn't answered, then lets the typing go on and remembers where the answer belongs.
    ///     Excel's thread never waits for this one.
    /// </summary>
    public void Settle()
    {
        if (_pending is not { } request)
            return;
        _pending = null;
        if (request.Wait())
        {
            Write(request);
            return;
        }

        var document = _editor.Document;
        var (start, end) = _overlay.PointedIsLive && request.Live
            ? (_overlay.PointedStart, _editor.CaretOffset)
            : (_editor.SelectionLength > 0 ? _editor.SelectionStart : _editor.CaretOffset,
                _editor.SelectionLength > 0 ? _editor.SelectionStart + _editor.SelectionLength : _editor.CaretOffset);
        _late = request;
        _lateStart = document.CreateAnchor(start);
        _lateEnd = document.CreateAnchor(end);
        // What is typed here comes after the reference.
        _lateStart.MovementType = _lateEnd.MovementType = AnchorMovementType.BeforeInsertion;
        _overlay.ForgetPointed();
        _editor.TextArea.ClearSelection();
        _editor.CaretOffset = end;
        Logger.Info($"FormulaBar: Excel didn't answer {request.Key} in {PointRequest.MostWaitMs} ms; its reference follows");
    }

    /// <summary>Excel has answered a pointing key.</summary>
    public void OnAnswered(PointRequest request)
    {
        if (request == _pending)
        {
            Settle();
            return;
        }

        if (request != _late || _lateStart is not { } start || _lateEnd is not { } end)
            return;
        _late = null;
        var placed = !start.IsDeleted && !end.IsDeleted && end.Offset >= start.Offset && request.Reference is not null;
        if (placed)
            _overlay.InsertLateReference(start.Offset, end.Offset - start.Offset, request.Reference!);
        Refresh();
        if (_waiting is not { } next)
            return;
        // A change of sheet has no reference.
        if (!placed && request.Key is not (PointKey.NextSheet or PointKey.PreviousSheet))
        {
            StopWaiting("Excel couldn't give the cells you pointed at, so nothing was written. Point at them again.");
            return;
        }

        _waiting = null;
        _patience.Stop();
        var hold = _hold;
        next();
        KeyGate.Release(hold); // a commit has begun a hold of its own by now, which goes on
    }

    /// <summary>
    ///     Before a commit: true when it has to wait for a reference still to come. It then goes on by
    ///     itself, or says why not; what is typed meanwhile is kept for the next cell.
    /// </summary>
    public bool KeepsWaiting(FinishKey finish)
    {
        Settle();
        if (_late is null)
            return false;
        WaitForAnswer(() => _overlay.FinishWaitingCommit(finish),
            "Excel is still busy finding the cells you pointed at, so nothing was written yet. Press Enter again in a moment.");
        return true;
    }

    private void WaitForAnswer(Action next, string tookTooLong)
    {
        _waiting = next;
        _tookTooLong = tookTooLong;
        _hold = KeyGate.Hold();
        _patience.Stop();
        _patience.Start();
    }

    /// <summary>
    ///     What this key does depends on the reference still to come, so it waits, and every key and
    ///     click after it. Typing goes on meanwhile; Enter, Tab and Esc have their own way.
    /// </summary>
    private static bool ActsOnText(Key key, ModifierKeys mods)
    {
        var (ctrl, alt) = ((mods & ModifierKeys.Control) != 0, (mods & ModifierKeys.Alt) != 0);
        return key switch
        {
            Key.Enter or Key.Tab or Key.Escape => false,
            Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown
                or Key.Back or Key.Delete or Key.Insert or (>= Key.F1 and <= Key.F12) => true,
            Key.Space when mods == ModifierKeys.Shift => true,
            _ => ctrl && !alt // with Alt it is AltGr, which types
        };
    }

    private void HoldBack(Key key, ModifierKeys mods) =>
        WaitForAnswer(() =>
        {
            if (Keyboard.Modifiers == mods)
            {
                _overlay.ForwardPress(KeyInterop.VirtualKeyFromKey(key));
            }
            else if (MoveFor(key, mods) is { } move)
            {
                Move(move, (mods & ModifierKeys.Control) != 0, (mods & ModifierKeys.Shift) != 0);
            }
            else
            {
                // Its Ctrl or Shift is up by now: it can't be done as pressed, so nor can what follows.
                KeyGate.Drop("a key that can't be pressed again");
                _overlay.SetStatus("Excel was busy, and the last keys were not used. Press them again.");
            }
        }, "Excel is still busy finding the cells you pointed at. The keys pressed since were not used; press them again in a moment.");

    private void StopWaiting(string why)
    {
        _patience.Stop();
        if (_waiting is null)
            return;
        _waiting = null;
        KeyGate.Drop("Excel didn't answer");
        _overlay.SetStatus(why);
    }

    private void Write(PointRequest request)
    {
        if (request.Reference is { } reference && _overlay.IsEditing)
            _overlay.InsertPointedReference(reference);
    }

    private void Forget()
    {
        _pending?.Cancel();
        _late?.Cancel();
        _pending = _late = null;
        _patience.Stop();
        if (_waiting is null)
            return;
        _waiting = null;
        KeyGate.Release(_hold);
    }

    // ------------------------------------------------------------ F4

    private void CycleDollars()
    {
        if (_overlay.PointedIsLive && _overlay.PointedText is { } pointed)
        {
            _overlay.InsertPointedReference(DollarCycle.CycleAll(pointed));
            return;
        }

        if (DollarCycle.Cycle(_editor.Text, _editor.CaretOffset, _editor.SelectionStart, _editor.SelectionLength) is not { } edit)
            return;
        _editor.Document.Replace(edit.Start, edit.Length, edit.Text);
        _editor.Select(edit.SelectionStart, edit.SelectionLength);
        if (edit.SelectionLength == 0)
            _editor.CaretOffset = edit.SelectionStart;
    }
}
