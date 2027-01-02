using System.Windows;
using System.Windows.Controls;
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
        TextWrapping = TextWrapping.Wrap,
        Padding = new Thickness(6, 2, 6, 3)
    };

    private string _key = "";

    public ArgumentTipPopup()
    {
        _text.Paint(TextBlock.FontFamilyProperty, nameof(FormulaBarTheme.ListFont))
            .Paint(TextBlock.FontSizeProperty, nameof(FormulaBarTheme.ListFontSize))
            .Paint(TextBlock.ForegroundProperty, nameof(FormulaBarTheme.PopupText))
            .Paint(FrameworkElement.MaxWidthProperty, nameof(FormulaBarTheme.TipWidth));
        Panel = new FloatingPanel(PopupSurface.Frame(_text, nameof(FormulaBarTheme.TipBackground)));
    }

    public FloatingPanel Panel { get; }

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
            _text.Inlines.Add(new Run(tip.Note).Paint(TextElement.ForegroundProperty, nameof(FormulaBarTheme.ListDetail)));
        }
    }

    public void Close() => Panel.Close();
}
