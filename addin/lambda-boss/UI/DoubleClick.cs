using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

using LambdaBoss.UI.Theming;

namespace LambdaBoss.UI;

/// <summary>A double-click on a list's row, with look and feel on.</summary>
internal static class DoubleClick
{
    /// <param name="run">Runs as the button comes up: on the way down, the rest of the click would land in what opens.</param>
    /// <param name="once">A single click, or null to leave it to the list.</param>
    public static void Attach(ListBox list, Action run, Action? once = null)
    {
        // The same row both times and on release: the first click can scroll another under the mouse.
        int first = -1, second = -1;
        list.PreviewMouseLeftButtonDown += (_, e) =>
        {
            var row = RowAt(list, e);
            second = e.ClickCount == 2 && row == first ? row : -1;
            first = e.ClickCount == 1 ? row : -1;
        };
        list.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (!Theme.Options.On)
                return;
            var twice = second >= 0 && second == RowAt(list, e) && second == list.SelectedIndex;
            second = -1;
            if (!twice)
            {
                once?.Invoke();
                return;
            }

            e.Handled = true;
            run();
        };
    }

    private static int RowAt(ListBox list, MouseEventArgs e) =>
        list.InputHitTest(e.GetPosition(list)) is DependencyObject at && ItemsControl.ContainerFromElement(list, at) is ListBoxItem row
            ? list.ItemContainerGenerator.IndexFromContainer(row)
            : -1;
}
