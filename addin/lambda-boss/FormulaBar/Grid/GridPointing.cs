using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

using ICSharpCode.AvalonEdit;

using LambdaBoss.Commands;
using LambdaBoss.Common;
using LambdaBoss.FormulaBar.Editor;
using LambdaBoss.FormulaBar.Options;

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
            Foreground = FormulaBarTheme.ModeForeground,
            FontSize = FormulaBarTheme.ModeFontSize,
            Margin = new Thickness(6, 2, 4, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Visibility = Visibility.Collapsed,
            ToolTip = "Enter and Point: the arrow keys point at cells. Edit: they move the caret. F2 switches."
        };
        System.Windows.Automation.AutomationProperties.SetAutomationId(_modeLabel, "EditMode");
        DockPanel.SetDock(_modeLabel, Dock.Right);
        overlay.SidePanel.Children.Add(_modeLabel);

        overlay.EditStarted += (_, _) =>
        {
            _editNumber++;
            _pending = null;
            _endKey = _extendKey = false;
            SetMode(enter: false);
        };
        overlay.EditEnded += (_, _) =>
        {
            _pending?.Cancel();
            _pending = null;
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
        _editor.TextChanged += (_, _) => Refresh();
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
            if (!_overlay.IsEditing || e.Handled || IsModifier(e))
                return;
            var mods = Keyboard.Modifiers;
            var key = KeyOf(e);
            var ctrl = (mods & ModifierKeys.Control) != 0;
            if (MoveFor(key, mods) is { } move)
            {
                if (ctrl && Move(move, ctrl, (mods & ModifierKeys.Shift) != 0))
                    e.Handled = true;
                return;
            }

            Settle();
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
        if (!live && (!_enterMode || !ArrowsPoint))
        {
            if (!sheetStep)
                return !ctrl && !shift && ToEndOfText(key);
        }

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
    ///     Writes the answer to the last pointing key. Called when it arrives, or before the next key:
    ///     then it waits a little if Excel hasn't answered. Excel's thread never waits for this one.
    /// </summary>
    public void Settle()
    {
        if (_pending is not { } request)
            return;
        if (!request.Wait())
        {
            Logger.Info($"FormulaBar: Excel didn't answer {request.Key} in {PointRequest.MostWaitMs} ms; dropped");
            request.Cancel();
            _pending = null;
            return;
        }

        _pending = null;
        if (request.Reference is { } reference && _overlay.IsEditing)
            _overlay.InsertPointedReference(reference);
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
