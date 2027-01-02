using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace LambdaBoss.FormulaBar.Editor;

/// <summary>One line of the key sheet: where it applies, the keys, what they do.</summary>
internal sealed record KeyEntry(string Group, string Keys, string Action);

/// <summary>
///     Every key the formula bar overlay uses (spec 0023, section "Keys"), for the cheat sheet
///     (F1 or Ctrl+Shift+/ in the overlay). Keep it in step with the handlers and the spec. Pure.
/// </summary>
internal static class FormulaBarKeys
{
    public static readonly IReadOnlyList<KeyEntry> All = new[]
    {
        new KeyEntry("On the sheet", "F2", "Edit the active cell in the overlay, caret at the end"),
        new KeyEntry("On the sheet", "=", "Start a new formula in the overlay"),

        new KeyEntry("Editing", "Enter", "Write the cell (open brackets closed first) and move down, as Excel's Enter"),
        new KeyEntry("Editing", "Shift+Enter", "Write the cell and move up"),
        new KeyEntry("Editing", "Tab, Shift+Tab", "Write the cell and move right, left (inside a LET, Tab straight after a name completes it; option tab: two spaces)"),
        new KeyEntry("Editing", "Ctrl+Enter", "Write into every selected cell (option ctrl-enter: new line)"),
        new KeyEntry("Editing", "Ctrl+Shift+Enter", "Write as a legacy array formula"),
        new KeyEntry("Editing", "Alt+Enter", "New line"),
        new KeyEntry("Editing", "Ctrl+S", "Write the cell, stay on it, and save the workbook"),
        new KeyEntry("Editing", "Ctrl+W", "Close the window (a formula not in its cell yet holds it open once)"),
        new KeyEntry("Editing", "Esc", "Discard the edit (first closes the list, Ctrl+D, a result or this sheet)"),
        new KeyEntry("Editing", "F2", "Arrow keys: point at cells (Enter mode), or move in the text (Edit mode)"),
        new KeyEntry("Editing", "F4", "Turn $ on and off: A1, $A$1, A$1, $A1"),
        new KeyEntry("Editing", "Ctrl+Left, Ctrl+Right", "In Edit mode (F2): to the previous, next name, number, operator or bracket (Shift selects)"),
        new KeyEntry("Editing", "Double-click", "Select the whole reference or name (A1:B5, Sales[Amount])"),
        new KeyEntry("Editing", "Ctrl+Shift+A", "After a function's name or bracket: write its argument names"),
        new KeyEntry("Editing", "Ctrl+Shift+D", "Float or dock the editor"),
        new KeyEntry("Editing", "Ctrl+,", "Options (also on the sheet, the gear, or right-click)"),
        new KeyEntry("Editing", "F1, Ctrl+Shift+/", "This key sheet"),

        new KeyEntry("Pointing", "Arrows", "Point at a cell; after a finished value, enter the formula and move"),
        new KeyEntry("Pointing", "Shift, Ctrl, PgUp, PgDn, Home", "Extend, jump to the edge, move by a page, as on the sheet"),
        new KeyEntry("Pointing", "Ctrl+Space, Shift+Space", "The whole column, the whole row"),
        new KeyEntry("Pointing", "Click or drag on cells or headers", "Point at them; Shift extends, Ctrl adds another"),
        new KeyEntry("Pointing", "Ctrl+PgUp, Ctrl+PgDn, sheet tabs", "Another sheet"),

        new KeyEntry("Completion list", "Ctrl+Space", "Open the list, also without typing (a table's columns, match_mode's values)"),
        new KeyEntry("Completion list", "Up, Down, PgUp, PgDn", "Move in the list"),
        new KeyEntry("Completion list", "Tab", "Insert the selected item"),
        new KeyEntry("Completion list", "Enter", "Write the cell with what's typed (option accept: finish a half-typed word instead)"),
        new KeyEntry("Completion list", "Click", "Insert the item"),
        new KeyEntry("Completion list", "Esc", "Close the list"),

        new KeyEntry("Results", "F9", "Show the value of the selection, else the call at the caret, else the formula; again: the call around it (option: put the value in the text)"),
        new KeyEntry("Results", "Ctrl+Z after F9", "Only close the result; the next one undoes"),
        new KeyEntry("Results", "Shift+F9", "Back to the smaller part"),
        new KeyEntry("Results", "Alt+F9", "The other one: put the value in the text, or show it"),
        new KeyEntry("Results", "Ctrl+Click", "Show the value of the call or name clicked (also read-only)"),
        new KeyEntry("Results", "Click a value", "Copy it"),
        new KeyEntry("Results", "Pin on a card", "Keep the card; it is read again after edits"),
        new KeyEntry("Results", "Ctrl+Shift+E", "Find where the formula's error starts"),

        new KeyEntry("Text", "Ctrl+Shift+F", "Format: one LET binding per line"),
        new KeyEntry("Text", "Ctrl+Shift+M", "Minify to one line"),
        new KeyEntry("Text", "Ctrl+Shift+R", "Rename the name at the caret (Enter applies, Esc cancels)"),
        new KeyEntry("Text", "Ctrl+D", "Add the next occurrence; type over them all (Esc ends)"),
        new KeyEntry("Text", "Ctrl+Shift+[, Ctrl+Shift+]", "Fold, unfold at the caret (also read-only)"),
        new KeyEntry("Text", "Ctrl+Shift+Up", "Write the call at the caret as a dot chain (in Edit mode, F2: else it points)"),
        new KeyEntry("Text", "Ctrl+Shift+Down", "Expand the chain to nested calls (in Edit mode)"),

        new KeyEntry("Steppers, debugger", "Alt+Left, Alt+Right", "Previous, next step of the REDUCE, SCAN, MAP… at the caret, and its value"),
        new KeyEntry("Steppers, debugger", "Alt+Home, Alt+End", "First, last step"),
        new KeyEntry("Steppers, debugger", "Click < >", "Step"),
        new KeyEntry("Steppers, debugger", "Ctrl+Shift+G", "Debugger panel (docked, it closes with the edit and comes back with the next)"),

        new KeyEntry("Read-only, floating window focused", "Enter, F2", "Edit"),
        new KeyEntry("Read-only, floating window focused", "Esc", "Keyboard back to Excel")
    };

    /// <summary>Ctrl+, opens the options. Ctrl+Shift+O is Excel's: it selects the cells with notes.</summary>
    public static bool IsOptionsKey(Key key, ModifierKeys mods) => key == Key.OemComma && mods == ModifierKeys.Control;

    /// <summary>F1 or Ctrl+Shift+/ (the <c>/</c> key on a US layout).</summary>
    public static bool IsSheetKey(Key key, ModifierKeys mods) =>
        (key == Key.F1 && mods == ModifierKeys.None)
        || (key == Key.OemQuestion && mods == (ModifierKeys.Control | ModifierKeys.Shift));
}

/// <summary>The key sheet: a popup under the editor listing <see cref="FormulaBarKeys.All" />. Window thread.</summary>
internal sealed class KeySheetPopup
{
    private readonly Popup _popup;

    public KeySheetPopup(FrameworkElement target)
    {
        _popup = new Popup
        {
            PlacementTarget = target,
            Placement = PlacementMode.Bottom,
            StaysOpen = false,
            Focusable = false,
            Child = Build()
        };
    }

    public bool IsOpen => _popup.IsOpen;

    public void Toggle() => _popup.IsOpen = !_popup.IsOpen;

    public void Close() => _popup.IsOpen = false;

    private static UIElement Build()
    {
        var grid = new Grid { Margin = new Thickness(8, 6, 8, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var row = 0;
        string? group = null;
        foreach (var entry in FormulaBarKeys.All)
        {
            if (entry.Group != group)
            {
                group = entry.Group;
                var top = row == 0 ? 0 : 6;
                Add(grid, row++, 0, new TextBlock
                {
                    Text = group,
                    FontWeight = FontWeights.Bold,
                    Margin = new Thickness(0, top, 0, 1)
                }, span: 2);
            }

            Add(grid, row, 0, new TextBlock
            {
                Text = entry.Keys,
                Margin = new Thickness(8, 0, 12, 0)
            }.Paint(TextBlock.FontFamilyProperty, nameof(FormulaBarTheme.Font)));
            Add(grid, row++, 1, new TextBlock { Text = entry.Action, TextWrapping = TextWrapping.Wrap }
                .Paint(FrameworkElement.MaxWidthProperty, nameof(FormulaBarTheme.SheetTextWidth)));
        }

        Add(grid, row, 0, new TextBlock
        {
            Text = "F1 or Esc closes this.",
            Margin = new Thickness(0, 6, 0, 0)
        }.Paint(TextBlock.ForegroundProperty, nameof(FormulaBarTheme.SheetMuted)), span: 2);

        var border = new Border
        {
            BorderThickness = new Thickness(1),
            Child = new ScrollViewer
            {
                Content = grid,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Focusable = false
            }.Paint(FrameworkElement.MaxHeightProperty, nameof(FormulaBarTheme.SheetHeight))
        };
        border.Paint(Border.BackgroundProperty, nameof(FormulaBarTheme.Background))
            .Paint(Border.BorderBrushProperty, nameof(FormulaBarTheme.SheetBorder))
            .Paint(System.Windows.Documents.TextElement.ForegroundProperty, nameof(FormulaBarTheme.PanelText))
            .Paint(System.Windows.Documents.TextElement.FontSizeProperty, nameof(FormulaBarTheme.SmallFontSize));
        FormulaBarTheme.Attach(border, controls: true);
        System.Windows.Automation.AutomationProperties.SetAutomationId(border, "KeySheet");
        return border;
    }

    private static void Add(Grid grid, int row, int column, UIElement element, int span = 1)
    {
        while (grid.RowDefinitions.Count <= row)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        Grid.SetColumnSpan(element, span);
        grid.Children.Add(element);
    }
}
