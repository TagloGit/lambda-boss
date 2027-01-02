using System.Windows;
using System.Windows.Input;

using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;

using LambdaBoss.Common;
using LambdaBoss.FormulaBar.Assist;
using LambdaBoss.FormulaBar.Editor;
using LambdaBoss.FormulaBar.Options;
using LambdaBoss.FormulaBar.Text;

namespace LambdaBoss.FormulaBar.Commands;

/// <summary>
///     The keys and clicks that make the editor feel like Excel's own bar (spec 0023, #543): Ctrl+arrows
///     by formula token, double-click on a whole reference, Ctrl+Shift+A for the argument names, plain
///     text in and out of the clipboard, and brackets closed as they're typed (option
///     <c>auto-brackets</c>). The rules are <see cref="EditorText" />'s and <see cref="AutoBrackets" />'s.
///     Window thread.
/// </summary>
internal sealed class TextKeys
{
    private readonly FormulaBarOverlay _overlay;
    private readonly TextEditor _editor;
    private readonly Func<AssistCatalog> _catalog;
    private readonly Func<bool> _occurrencesActive;
    private readonly Action _closingTyped;

    public TextKeys(FormulaBarOverlay overlay, Func<AssistCatalog> catalog, Func<bool> occurrencesActive,
        Action closingTyped)
    {
        _overlay = overlay;
        _editor = overlay.Editor;
        _catalog = catalog;
        _occurrencesActive = occurrencesActive;
        _closingTyped = closingTyped;
        // Excel copies nothing without a selection; AvalonEdit would take the whole line.
        _editor.Options.CutCopyWholeLine = false;
        _editor.Options.EnableRectangularSelection = false;

        _editor.PreviewKeyDown += OnKeyDown;
        _editor.PreviewMouseLeftButtonDown += OnMouseDown;
        _editor.TextArea.TextEntering += OnTextEntering;
        DataObject.AddPastingHandler(_editor.TextArea, OnPasting);
        DataObject.AddSettingDataHandler(_editor.TextArea, (_, e) =>
        {
            // Text only: pasted on the sheet, the HTML form would bring fonts and colours.
            if (e.Format == DataFormats.Html)
                e.CancelCommand();
        });
    }

    private static bool AutoBracketsOn => FormulaBarOptions.IsOn(FormulaBarOptions.AutoBrackets);

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || !_overlay.IsEditing || !_editor.TextArea.IsKeyboardFocused)
            return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        var ctrl = (mods & ModifierKeys.Control) != 0 && (mods & ModifierKeys.Alt) == 0;
        var shift = (mods & ModifierKeys.Shift) != 0;
        try
        {
            switch (key)
            {
                case Key.Left or Key.Right when ctrl:
                {
                    e.Handled = true;
                    var text = _editor.Text;
                    var caret = _editor.CaretOffset;
                    var to = key == Key.Right ? EditorText.NextStop(text, caret) : EditorText.PreviousStop(text, caret);
                    MoveCaret(to, shift);
                    break;
                }
                case Key.Back or Key.Delete when ctrl && !shift && _editor.SelectionLength == 0 && !_occurrencesActive():
                {
                    e.Handled = true;
                    var text = _editor.Text;
                    var caret = _editor.CaretOffset;
                    var to = key == Key.Delete ? EditorText.NextStop(text, caret) : EditorText.PreviousStop(text, caret);
                    if (to != caret)
                        _editor.Document.Remove(Math.Min(caret, to), Math.Abs(to - caret));
                    break;
                }
                case Key.Back when mods == ModifierKeys.None && AutoBracketsOn && _editor.SelectionLength == 0 && !_occurrencesActive()
                                   && AutoBrackets.DeletesPair(_editor.Text, _editor.CaretOffset):
                    e.Handled = true;
                    _editor.Document.Remove(_editor.CaretOffset - 1, 2);
                    break;
                case Key.A when ctrl && shift:
                    e.Handled = true;
                    if (EditorText.ArgumentNames(_editor.Text, _editor.CaretOffset, _catalog()) is { } names)
                        Apply(names);
                    else
                        _overlay.SetStatus("Ctrl+Shift+A: put the caret straight after a function's name or its opening bracket.");
                    break;
            }
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/text editing keys", ex);
        }
    }

    private void MoveCaret(int to, bool select)
    {
        var area = _editor.TextArea;
        var from = area.Caret.Position;
        area.Caret.Offset = to;
        if (select)
            area.Selection = area.Selection.StartSelectionOrSetEndpoint(from, area.Caret.Position);
        else
            area.ClearSelection();
        area.Caret.BringCaretToView();
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled || e.ClickCount != 2 || Keyboard.Modifiers != ModifierKeys.None)
            return;
        if (_editor.GetPositionFromPoint(e.GetPosition(_editor)) is not { } position)
            return;
        if (EditorText.WordAt(_editor.Text, _editor.Document.GetOffset(position.Location)) is not { } word)
            return;
        e.Handled = true;
        Keyboard.Focus(_editor.TextArea);
        _editor.Select(word.Start, word.Length);
    }

    private void OnTextEntering(object sender, TextCompositionEventArgs e)
    {
        if (e.Handled || e.Text.Length != 1 || !_overlay.IsEditing || !AutoBracketsOn || _occurrencesActive())
            return;
        try
        {
            if (AutoBrackets.Type(_editor.Text, _editor.SelectionStart, _editor.SelectionLength, e.Text[0]) is not { } edit)
                return;
            if (edit.Length == 1 && edit.Insert == e.Text)
            {
                // Stepping over changes nothing, so there's nothing to undo; what follows a typed )
                // still happens.
                e.Handled = true;
                _editor.Select(edit.Caret, 0);
                if (e.Text == ")")
                    _closingTyped();
                return;
            }

            e.Handled = true;
            Apply(edit);
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/auto brackets", ex);
        }
    }

    /// <summary>One undo step: the text, then the caret or selection.</summary>
    private void Apply(TypedEdit edit)
    {
        using (_editor.Document.RunUpdate())
        {
            _editor.Document.Replace(edit.Start, edit.Length, edit.Insert);
            _editor.Select(edit.Caret, edit.SelectLength);
        }

        _editor.TextArea.Caret.BringCaretToView();
    }

    private void OnPasting(object sender, DataObjectPastingEventArgs e)
    {
        try
        {
            if (!_overlay.IsEditing || e.SourceDataObject.GetData(DataFormats.UnicodeText, true) is not string clip)
                return;
            var text = EditorText.Pasted(_editor.Text, _editor.SelectionStart, _editor.SelectionLength, clip);
            e.DataObject = new DataObject(DataFormats.UnicodeText, text);
            e.FormatToApply = DataFormats.UnicodeText;
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/paste", ex);
        }
    }
}
