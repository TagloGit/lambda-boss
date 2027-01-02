using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace LambdaBoss.UI.Theming;

/// <summary>
///     Moves between the names in a list of rows with Up and Down, which a one-line box has no use
///     for, while look and feel is on. Tab still stops at everything.
/// </summary>
internal static class RowKeys
{
    /// <param name="rows">The list.</param>
    /// <param name="above">A box over the list: Down goes from it to the first name, and Up back.</param>
    public static void Attach(ItemsControl rows, TextBox? above = null)
    {
        rows.PreviewKeyDown += (_, e) =>
        {
            if (!Theme.Options.On || Keyboard.Modifiers != ModifierKeys.None || e.Key is not (Key.Up or Key.Down)
                || Keyboard.FocusedElement is not FrameworkElement { DataContext: { } row })
                return;
            var down = e.Key == Key.Down;
            var at = rows.Items.IndexOf(row);
            if (at < 0)
                return;
            e.Handled = true;
            if (!Go(rows, at + (down ? 1 : -1), down ? 1 : -1) && !down && above is { IsVisible: true })
                above.Focus();
        };
        if (above != null)
            above.PreviewKeyDown += (_, e) =>
            {
                if (Theme.Options.On && e.Key == Key.Down && Keyboard.Modifiers == ModifierKeys.None && Go(rows, 0, 1))
                    e.Handled = true;
            };
    }

    /// <summary>Starts in the first name, once the rows are there.</summary>
    public static void StartIn(Window window, ItemsControl rows)
    {
        window.ContentRendered += (_, _) =>
        {
            if (Theme.Options.On && (Keyboard.FocusedElement is not DependencyObject at || ReferenceEquals(at, window)))
                Go(rows, 0, 1);
        };
    }

    /// <summary>Enter in a box that has something in it presses the button, as Ctrl+Enter does.</summary>
    /// <param name="warned">True while there is a warning to read, such as a name that is taken: then only Ctrl+Enter saves.</param>
    public static void EnterPresses(TextBox box, ButtonBase button, Func<bool> warned)
    {
        box.PreviewKeyDown += (_, e) =>
        {
            // Not a key still held from the popup, nor on an empty box: a second Enter would save unseen.
            if (!Theme.Options.On || e.Key != Key.Enter || e.IsRepeat || Keyboard.Modifiers != ModifierKeys.None
                || box.Text.Trim().Length == 0 || !button.IsEnabled || warned())
                return;
            e.Handled = true;
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        };
    }

    // The next row from there that has a name to edit.
    private static bool Go(ItemsControl rows, int at, int step)
    {
        for (; at >= 0 && at < rows.Items.Count; at += step)
            if (rows.ItemContainerGenerator.ContainerFromIndex(at) is { } row && NameIn(row) is { } box)
            {
                box.Focus();
                box.BringIntoView();
                return true;
            }

        return false;
    }

    private static TextBox? NameIn(DependencyObject under)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(under); i++)
        {
            var child = VisualTreeHelper.GetChild(under, i);
            if (child is TextBox { IsVisible: true, IsEnabled: true, IsReadOnly: false } box)
                return box;
            if (NameIn(child) is { } inside)
                return inside;
        }

        return null;
    }
}
