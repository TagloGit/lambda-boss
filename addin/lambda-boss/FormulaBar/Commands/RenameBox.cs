using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Rendering;

using LambdaBoss.FormulaBar.Editor;

namespace LambdaBoss.FormulaBar.Commands;

/// <summary>
///     The inline rename box (#13): a small text box laid over the name being renamed, holding the
///     current name selected. Enter asks <see cref="Submit" />'s handler to rename (it answers with
///     an error to show, or null to close); Esc or a click elsewhere cancels. An adorner on the text
///     area, so it stays in the overlay's window and takes the keyboard there. Window thread.
/// </summary>
internal sealed class RenameBox : Adorner
{
    private readonly TextBox _box;
    private readonly Border _frame;
    private readonly TextEditor _editor;
    private readonly int _offset;
    private readonly Func<string, string?> _submit;
    private readonly Action _closed;
    private AdornerLayer? _layer;
    private bool _closing;

    private RenameBox(TextEditor editor, int offset, string name, Func<string, string?> submit, Action closed)
        : base(editor.TextArea)
    {
        _editor = editor;
        _offset = offset;
        _submit = submit;
        _closed = closed;
        _box = new TextBox
        {
            Text = name,
            MinWidth = 90,
            FontFamily = editor.FontFamily,
            FontSize = editor.FontSize,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(1, 0, 1, 0),
            ToolTip = "Rename everywhere in its scope: Enter to rename, Esc to cancel"
        };
        AutomationProperties.SetName(_box, "Rename");
        AutomationProperties.SetAutomationId(_box, "RenameBox");
        _frame = new Border
        {
            BorderThickness = new Thickness(1),
            Child = _box
        };
        _box.Paint(System.Windows.Controls.Primitives.TextBoxBase.SelectionOpacityProperty, nameof(FormulaBarTheme.BoxSelection));
        _frame.Paint(Border.BorderBrushProperty, nameof(FormulaBarTheme.RenameBorder)).Paint(Border.BackgroundProperty, nameof(FormulaBarTheme.Background));
        FormulaBarTheme.Attach(_frame, controls: true);
        AddVisualChild(_frame);
        _box.PreviewKeyDown += OnKey;
        _box.LostKeyboardFocus += (_, _) => Close();
    }

    /// <summary>Opens the box over the name at <paramref name="offset" />; null when the editor has no adorner layer.</summary>
    public static RenameBox? Open(TextEditor editor, int offset, string name, Func<string, string?> submit, Action closed)
    {
        var layer = AdornerLayer.GetAdornerLayer(editor.TextArea);
        if (layer is null)
            return null;
        var box = new RenameBox(editor, offset, name, submit, closed) { _layer = layer };
        layer.Add(box);
        layer.UpdateLayout();
        // At once: a name typed straight after the shortcut must go into the box, not the formula.
        box.TakeKeyboard();
        if (!box._box.IsKeyboardFocused)
            box.Dispatcher.BeginInvoke(new Action(box.TakeKeyboard), System.Windows.Threading.DispatcherPriority.Loaded);
        return box;
    }

    private void TakeKeyboard()
    {
        Keyboard.Focus(_box);
        _box.SelectAll();
    }

    /// <summary>Removes the box and gives the editor the keyboard back.</summary>
    public void Close()
    {
        if (_closing)
            return;
        _closing = true;
        _layer?.Remove(this);
        _closed();
        Keyboard.Focus(_editor.TextArea);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                var error = _submit(_box.Text);
                if (error is null)
                    Close();
                else
                    _box.ToolTip = error;
                break;
            case Key.Escape:
                e.Handled = true;
                Close();
                break;
        }
    }

    protected override int VisualChildrenCount => 1;

    protected override Visual GetVisualChild(int index) => _frame;

    protected override Size MeasureOverride(Size constraint)
    {
        _frame.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return _frame.DesiredSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var view = _editor.TextArea.TextView;
        var at = new Point(0, 0);
        try
        {
            var location = _editor.Document.GetLocation(Math.Min(_offset, _editor.Document.TextLength));
            var p = view.GetVisualPosition(new TextViewPosition(location), VisualYPosition.LineTop) - view.ScrollOffset;
            at = view.TranslatePoint(p, _editor.TextArea);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            // Not laid out yet: top left.
        }

        _frame.Arrange(new Rect(new Point(at.X - 2, at.Y - 1), _frame.DesiredSize));
        return finalSize;
    }
}
