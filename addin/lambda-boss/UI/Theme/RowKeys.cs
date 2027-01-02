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
    /// <param name="nameLast">The name is the last box in a row, where it is else the first.</param>
    public static void Attach(ItemsControl rows, TextBox? above = null, bool nameLast = false)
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
            if (!Go(rows, at + (down ? 1 : -1), down ? 1 : -1, nameLast) && !down && above is { IsVisible: true })
                above.Focus();
        };
        if (above != null)
            above.PreviewKeyDown += (_, e) =>
            {
                if (Theme.Options.On && e.Key == Key.Down && Keyboard.Modifiers == ModifierKeys.None && Go(rows, 0, 1, nameLast))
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
            if (!Theme.Options.On || e.Key != Key.Enter || IsHeld() || Keyboard.Modifiers != ModifierKeys.None
                || box.Text.Trim().Length == 0 || !button.IsEnabled || warned())
                return;
            e.Handled = true;
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        };
    }

    /// <summary>Whether the key being handled was already down: Windows repeats a key that is held.</summary>
    /// <remarks>
    ///     Not WPF's own <c>IsRepeat</c>. It asks whether this is the same key as the last one it saw go
    ///     down and not up, so after an Enter that closed a window the next Enter reads as a repeat.
    /// </remarks>
    public static bool IsHeld() => WasDown(System.Windows.Interop.ComponentDispatcher.CurrentKeyboardMessage.lParam);

    /// <summary>Bit 30 of a key message: the key was down before it.</summary>
    internal static bool WasDown(IntPtr keyMessage) => (keyMessage.ToInt64() & (1L << 30)) != 0;

    // The next row from there that has a name to edit.
    private static bool Go(ItemsControl rows, int at, int step, bool last = false)
    {
        for (; at >= 0 && at < rows.Items.Count; at += step)
            if (rows.ItemContainerGenerator.ContainerFromIndex(at) is { } row && NameIn(row, last) is { } box)
            {
                box.Focus();
                box.BringIntoView();
                return true;
            }

        return false;
    }

    private static TextBox? NameIn(DependencyObject under, bool last)
    {
        var count = VisualTreeHelper.GetChildrenCount(under);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(under, last ? count - 1 - i : i);
            if (child is TextBox { IsVisible: true, IsEnabled: true, IsReadOnly: false } box)
                return box;
            if (NameIn(child, last) is { } inside)
                return inside;
        }

        return null;
    }
}
