using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;

using LambdaBoss.FormulaBar.Editor;

namespace LambdaBoss.FormulaBar.Assist;

/// <summary>
///     The argument tip under the caret's line (option <c>hints</c>), as Excel's ScreenTip: the current
///     argument in bold, and a click on a written argument selects it. Never takes the keyboard.
/// </summary>
internal sealed class ArgumentTipPopup
{
    private readonly TextBlock _text = new()
    {
        FontFamily = FormulaBarTheme.ListFont,
        FontSize = FormulaBarTheme.ListFontSize,
        Foreground = FormulaBarTheme.Foreground,
        TextWrapping = TextWrapping.Wrap,
        MaxWidth = FormulaBarTheme.TipWidth,
        Padding = new Thickness(6, 2, 6, 3)
    };

    private string _key = "";

    public ArgumentTipPopup(PopupSurface surface) =>
        Popup = surface.NewPopup(PopupSurface.Frame(_text, FormulaBarTheme.TipBackground));

    public Popup Popup { get; }

    /// <summary>A written argument was clicked (its index in the call).</summary>
    public event Action<int>? ArgumentClicked;

    public void Show(ArgumentTip tip)
    {
        if (_key == tip.Key)
            return;
        _key = tip.Key;
        _text.Inlines.Clear();
        foreach (var part in tip.Parts)
        {
            var run = new Run(part.Text) { FontWeight = part.Current ? FontWeights.Bold : FontWeights.Normal };
            if (part.Argument >= 0)
            {
                var argument = part.Argument;
                run.Cursor = Cursors.Hand;
                run.MouseLeftButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    ArgumentClicked?.Invoke(argument);
                };
            }

            _text.Inlines.Add(run);
        }

        if (tip.Note.Length > 0)
        {
            _text.Inlines.Add(new LineBreak());
            _text.Inlines.Add(new Run(tip.Note) { Foreground = FormulaBarTheme.ListDetail });
        }
    }

    public void Open() => Popup.IsOpen = true;

    public void Close() => Popup.IsOpen = false;
}
