using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Rendering;

namespace LambdaBoss.FormulaBar.Assist;

/// <summary>
///     The autocomplete list (#24) as a WPF <see cref="Popup"/> that never takes the keyboard: no
///     window is activated and nothing in it is focusable, so every keystroke keeps going into the
///     editor and the list only follows. (AvalonEdit's CompletionWindow is an activating window;
///     under fast typing it lost keystrokes in the VM.) The owner moves the selection and accepts.
/// </summary>
internal sealed class CompletionPopup
{
    internal const double RowWidth = 400;
    private const int MaxRows = 100;

    private static readonly Brush ArgumentBrush = Frozen(0x80, 0x80, 0x80);
    private static readonly Brush ScopeBrush = Frozen(0x7A, 0x3E, 0x9D);

    private readonly TextArea _area;
    private readonly Popup _popup;
    private readonly ListBox _list;
    private IReadOnlyList<CompletionItem> _items = Array.Empty<CompletionItem>();

    public CompletionPopup(TextArea area)
    {
        _area = area;
        var itemStyle = new Style(typeof(ListBoxItem));
        itemStyle.Setters.Add(new Setter(UIElement.FocusableProperty, false));
        itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(4, 1, 4, 1)));
        _list = new ListBox
        {
            Focusable = false,
            IsTabStop = false,
            MaxHeight = 220,
            Width = RowWidth + 30,
            FontSize = 12,
            ItemContainerStyle = itemStyle
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.PreviewMouseLeftButtonUp += OnClick;
        _popup = new Popup
        {
            Child = _list,
            StaysOpen = true,
            Focusable = false,
            AllowsTransparency = false,
            Placement = PlacementMode.Relative,
            PlacementTarget = area.TextView
        };
    }

    public bool IsOpen => _popup.IsOpen;

    /// <summary>Where the word the list completes starts.</summary>
    public int WordStart { get; private set; }

    public CompletionItem? Selected =>
        _list.SelectedIndex >= 0 && _list.SelectedIndex < _items.Count ? _items[_list.SelectedIndex] : null;

    /// <summary>An item was clicked.</summary>
    public event Action<CompletionItem>? Clicked;

    /// <summary>
    ///     Shows (or refilters) the list for the word starting at <paramref name="wordStart"/>. The
    ///     selection is the item spelled as typed, else the one selected before, else the first.
    /// </summary>
    public void Show(IReadOnlyList<CompletionItem> items, int wordStart, string typed)
    {
        var previous = Selected?.Text;
        _items = items.Count > MaxRows ? items.Take(MaxRows).ToList() : items;
        _list.ItemsSource = _items.Select(Row).ToList();
        var index = IndexOf(typed);
        if (index < 0 && previous is not null)
            index = IndexOf(previous);
        _list.SelectedIndex = index < 0 ? 0 : index;
        _list.ScrollIntoView(_list.SelectedItem);

        WordStart = wordStart;
        Place();
        _popup.IsOpen = true;
    }

    /// <summary>Moves the selection by <paramref name="delta"/> rows, stopping at the ends.</summary>
    public void Move(int delta)
    {
        if (_items.Count == 0)
            return;
        _list.SelectedIndex = Math.Max(0, Math.Min(_items.Count - 1, _list.SelectedIndex + delta));
        _list.ScrollIntoView(_list.SelectedItem);
    }

    public void Close()
    {
        _popup.IsOpen = false;
        _items = Array.Empty<CompletionItem>();
        _list.ItemsSource = null;
    }

    private int IndexOf(string text)
    {
        for (var i = 0; i < _items.Count; i++)
            if (string.Equals(_items[i].Text, text, StringComparison.OrdinalIgnoreCase))
                return i;
        return -1;
    }

    /// <summary>Under the word's first character.</summary>
    private void Place()
    {
        var view = _area.TextView;
        var document = _area.Document;
        var location = document.GetLocation(Math.Min(WordStart, document.TextLength));
        var point = view.GetVisualPosition(new TextViewPosition(location), VisualYPosition.LineBottom) - view.ScrollOffset;
        _popup.HorizontalOffset = Math.Max(0, point.X);
        _popup.VerticalOffset = point.Y + 2;
    }

    private void OnClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(_list, e.OriginalSource as DependencyObject) is not ListBoxItem container)
            return;
        var index = _list.ItemContainerGenerator.IndexFromContainer(container);
        if (index < 0 || index >= _items.Count)
            return;
        e.Handled = true;
        Clicked?.Invoke(_items[index]);
    }

    private static DockPanel Row(CompletionItem item)
    {
        var name = new TextBlock { Text = item.Text, FontWeight = FontWeights.SemiBold };
        if (item.Kind is CompletionKind.LetName or CompletionKind.LambdaParameter)
            name.Foreground = ScopeBrush;
        var args = new TextBlock
        {
            Text = item.Arguments,
            Foreground = ArgumentBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextAlignment = TextAlignment.Right,
            Margin = new Thickness(12, 0, 0, 0)
        };
        var dock = new DockPanel { Width = RowWidth, LastChildFill = true, ToolTip = item.Description };
        DockPanel.SetDock(name, Dock.Left);
        dock.Children.Add(name);
        dock.Children.Add(args);
        return dock;
    }

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
