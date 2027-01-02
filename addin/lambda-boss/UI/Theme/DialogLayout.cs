using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace LambdaBoss.UI.Theming;

/// <summary>A dialog's parts by what they are for, so each look can arrange them its own way.</summary>
internal sealed class DialogParts
{
    /// <summary>The dialog's name, for a look with no title bar.</summary>
    public string Title { get; init; } = "";

    public Grid Root { get; init; } = null!;

    /// <summary>What comes first: a name to type, a line on what this is.</summary>
    public FrameworkElement[] Lead { get; init; } = Array.Empty<FrameworkElement>();

    /// <summary>What it works from, with its label. Not shown in <see cref="LookLayout.Minimal" /> unless kept.</summary>
    public (FrameworkElement Label, FrameworkElement Value, bool Keep)[] Context { get; init; } =
        Array.Empty<(FrameworkElement, FrameworkElement, bool)>();

    public FrameworkElement EditLabel { get; init; } = null!;

    /// <summary>The list you work on: it takes the room that is left.</summary>
    public FrameworkElement Edit { get; init; } = null!;

    /// <summary>Under the list.</summary>
    public FrameworkElement[] Extras { get; init; } = Array.Empty<FrameworkElement>();

    /// <summary>What you will get.</summary>
    public FrameworkElement? Result { get; init; }

    /// <summary>It opens almost empty and fills as you work: room for that from the start, as it never resizes itself.</summary>
    public bool Grows { get; init; }

    /// <summary>Too little to show for two panes: one column in every look.</summary>
    public bool OneColumn { get; init; }

    /// <summary>The least height of the list and of the result.</summary>
    public double EditRoom(double usual) => Grows ? Math.Max(usual, 120 * Theme.Options.TextScale) : usual;

    public double ResultRoom(double usual) => Grows ? Math.Max(usual, 280 * Theme.Options.TextScale) : usual;

    /// <summary>The list can show the formula itself, which leaves nothing for the result or the original to add.</summary>
    public bool CanShowFormula { get; init; }

    /// <summary>The heading over the list holds something to use, so it stays when the list is the formula.</summary>
    public bool KeepEditLabel { get; init; }

    public bool InFormula => CanShowFormula && Theme.Options.InFormula;

    public FrameworkElement Footer { get; init; } = null!;

    /// <summary>The boxes round lists, which <see cref="LookLayout.Minimal" /> does without.</summary>
    public Border[] Frames { get; init; } = Array.Empty<Border>();

    /// <summary>The line beside the buttons: it wraps rather than run under them.</summary>
    public TextBlock? Status { get; init; }

    /// <summary>Parts the classic look caps in height because nothing else gives way.</summary>
    public FrameworkElement[] Capped { get; init; } = Array.Empty<FrameworkElement>();
}

/// <summary>
///     Arranges a dialog for a look by moving its parts, and puts them back exactly as the XAML had
///     them for the classic one. The parts keep their names, values and handlers.
/// </summary>
internal sealed class DialogLayout
{
    private readonly DialogParts _parts;
    private readonly List<RowDefinition> _rows;
    private readonly List<(FrameworkElement Element, int Row)> _children;
    private readonly List<(FrameworkElement Element, double Max)> _caps;
    private readonly List<(FrameworkElement Element, double Max)> _contextCaps;
    private readonly List<Grid> _made = new();
    private LookLayout _layout;

    /// <summary>It has opened at its height, and its parts may now share that out.</summary>
    private bool _relaxed;

    /// <summary>Holds the list and the result one above the other. Null in panes and in the classic look.</summary>
    private Grid? _stack;

    public DialogLayout(DialogParts parts)
    {
        _parts = parts;
        _rows = parts.Root.RowDefinitions.ToList();
        _children = parts.Root.Children.Cast<FrameworkElement>().Select(e => (e, Grid.GetRow(e))).ToList();
        _contextCaps = parts.Context.Select(c => (c.Value, c.Value.MaxHeight)).ToList();
        _caps = parts.Capped.Select(e => (e, e.MaxHeight)).ToList();
        parts.Root.Loaded += (_, _) =>
        {
            Enlarge();
            Balance();
            RelaxLater();
        };
    }

    /// <summary>Call once the window has its height.</summary>
    private void RelaxLater()
    {
        // The room it opens with decides its height. After that it may shrink, so that on a small
        // screen nothing is pushed out of sight.
        if (_parts.Grows)
            _parts.Root.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(Relax));
    }

    /// <summary>
    ///     Shares the height between the list and the result by what each has to show, so that when
    ///     there is room for both, neither scrolls.
    /// </summary>
    public void Balance()
    {
        if (_stack == null || _parts.Result == null || _parts.InFormula)
            return;
        // A row added just now isn't counted until it has been laid out once.
        _parts.Root.UpdateLayout();
        var width = Math.Max(100, _parts.Root.ActualWidth);
        double Needs(FrameworkElement e)
        {
            e.Measure(new Size(width, double.PositiveInfinity));
            return Math.Max(40, e.DesiredSize.Height);
        }

        var rows = _stack.RowDefinitions;
        if (_parts.Grows && _relaxed)
        {
            // The list has what it needs and the result the rest, so the window keeps its height.
            var both = rows[Grid.GetRow(_parts.Edit)].ActualHeight + rows[Grid.GetRow(_parts.Result)].ActualHeight;
            var list = Math.Min(Needs(_parts.Edit), both * 0.6);
            rows[Grid.GetRow(_parts.Edit)].Height = Star(list);
            rows[Grid.GetRow(_parts.Result)].Height = Star(both - list);
            _parts.Edit.InvalidateMeasure();
            _parts.Result.InvalidateMeasure();
            return;
        }

        double edit = _parts.EditRoom(Needs(_parts.Edit)), result = _parts.ResultRoom(Needs(_parts.Result));
        // A very long one doesn't starve the other.
        edit = Math.Min(edit, result * 3);
        result = Math.Min(result, edit * 2);
        rows[Grid.GetRow(_parts.Edit)].Height = Star(edit);
        rows[Grid.GetRow(_parts.Result)].Height = Star(result);
        _parts.Edit.InvalidateMeasure();
        _parts.Result.InvalidateMeasure();
    }

    /// <summary>
    ///     In the look that is read at a glance, a short formula is shown larger: as large as leaves
    ///     its lines unbroken. Only as it opens, so that nothing changes size while you type.
    /// </summary>
    private void Enlarge()
    {
        var edit = _parts.Edit;
        edit.ClearValue(FrameworkElement.LayoutTransformProperty);
        if (_layout != LookLayout.Side || !_parts.InFormula)
            return;
        _parts.Root.UpdateLayout();
        // Less a scrollbar: one that shows for a moment would break a line that only just fits, and then stay.
        double width = _parts.Root.ActualWidth - SystemParameters.VerticalScrollBarWidth - 4, most = SystemParameters.WorkArea.Height * 0.55;
        double Height(double size)
        {
            edit.LayoutTransform = new System.Windows.Media.ScaleTransform(size, size);
            edit.UpdateLayout();
            edit.Measure(new Size(width, double.PositiveInfinity));
            return edit.DesiredSize.Height;
        }

        if (width < 100)
            return;
        var normal = Height(1);
        foreach (var size in new[] { 1.3, 1.2, 1.15, 1.1 })
        {
            var height = Height(size);
            if (height <= most && height <= normal * size * 1.03 + 2)
                return;
        }

        edit.ClearValue(FrameworkElement.LayoutTransformProperty);
    }

    private void Relax()
    {
        if (_layout == LookLayout.Classic || _parts.Edit.Parent is not Grid holder || holder == _parts.Root)
            return;
        holder.RowDefinitions[Grid.GetRow(_parts.Edit)].MinHeight = _stack == null ? 120 : 56;
        if (_stack != null && _parts.Result != null && !_parts.InFormula)
            _stack.RowDefinitions[Grid.GetRow(_parts.Result)].MinHeight = 80;
        _relaxed = true;
        Balance();
    }

    public void Arrange(LookLayout layout)
    {
        _layout = layout;
        _relaxed = false;
        foreach (var frame in _parts.Frames)
            frame.BorderThickness = new Thickness(layout == LookLayout.Minimal ? 0 : 1);
        if (_parts.Status != null)
            _parts.Status.TextWrapping = layout == LookLayout.Classic ? TextWrapping.NoWrap : TextWrapping.Wrap;
        foreach (var grid in _made)
            grid.Children.Clear();
        _made.Clear();
        _stack = null;
        var root = _parts.Root;
        root.Children.Clear();
        root.RowDefinitions.Clear();
        root.ColumnDefinitions.Clear();

        if (layout == LookLayout.Classic)
        {
            foreach (var row in _rows)
                root.RowDefinitions.Add(row);
            foreach (var (element, row) in _children)
            {
                Cell(element, row, 0, 1);
                root.Children.Add(element);
            }

            foreach (var (element, max) in _caps.Concat(_contextCaps))
                element.MaxHeight = max;
            return;
        }

        foreach (var (element, _) in _caps)
            element.MaxHeight = double.PositiveInfinity;

        // A long formula shows a few lines more than the classic window had room for.
        foreach (var (element, max) in _contextCaps)
            element.MaxHeight = max * 1.6;

        switch (layout)
        {
            case LookLayout.Form or LookLayout.Side or LookLayout.Minimal or LookLayout.Script:
                Form(root, minimal: layout == LookLayout.Minimal);
                break;
            case LookLayout.Panes when _parts is { Result: not null, OneColumn: false }:
                Panes(root);
                break;
            default:
                Column(root);
                break;
        }

        if (!root.IsLoaded)
            return;
        Enlarge();
        Balance();
        RelaxLater();
    }

    /// <summary>
    ///     A grid for everything but the buttons, which keep a row of their own below it: however
    ///     much there is to show, they stay in the window.
    /// </summary>
    private Grid Stack(Grid root)
    {
        root.RowDefinitions.Add(new RowDefinition { Height = Star(1) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var stack = Made();
        stack.ClipToBounds = true;
        Cell(stack, 0, 0, 1);
        Cell(_parts.Footer, 1, 0, 1);
        root.Children.Add(stack);
        root.Children.Add(_parts.Footer);
        return _stack = stack;
    }

    private void Form(Grid window, bool minimal)
    {
        var root = Stack(window);
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = Star(1) });
        if (minimal)
        {
            var title = new TextBlock { Text = _parts.Title, Margin = new Thickness(0, 0, 0, 8) };
            title.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.Muted);
            title.SetResourceReference(TextBlock.FontSizeProperty, ThemeKeys.SizeNote);
            Add(root, title, GridLength.Auto, 3);
        }

        foreach (var e in _parts.Lead)
            Add(root, e, GridLength.Auto, 3);
        foreach (var (label, value, keep) in _parts.Context)
        {
            // Excel's own formula bar shows the original; a narrow panel, or a low screen (150% on a
            // laptop), needs the room for the names and the result.
            if ((minimal || _layout == LookLayout.Side || SystemParameters.WorkArea.Height < 700 || _parts.InFormula) && !keep)
                continue;
            // Beside its box, a label has no use for the gaps it has above one: a copy stands in.
            var beside = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            beside.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Text") { Source = label });
            beside.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.Text);
            beside.SetResourceReference(TextBlock.FontSizeProperty, ThemeKeys.SizeBody);
            var row = Add(root, beside, GridLength.Auto, 1);
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(6) });
            Cell(value, row, 2, 1);
            root.Children.Add(value);
        }

        if (!_parts.InFormula || _parts.KeepEditLabel)
            Add(root, _parts.EditLabel, GridLength.Auto, 3);
        Add(root, _parts.Edit, Star(3), 3, _parts.EditRoom(56));
        foreach (var e in _parts.Extras)
            Add(root, e, GridLength.Auto, 3);
        if (_parts.Result != null && !_parts.InFormula)
            Add(root, _parts.Result, Star(2), 3, _parts.ResultRoom(80));
    }

    /// <summary>What you change on the left; what it came from and what you get on the right.</summary>
    private void Panes(Grid root)
    {
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = Star(11) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = Star(9) });
        root.RowDefinitions.Add(new RowDefinition { Height = Star(1) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var left = Made();
        foreach (var e in _parts.Lead)
            Add(left, e, GridLength.Auto);
        Add(left, _parts.EditLabel, GridLength.Auto);
        Add(left, _parts.Edit, Star(1), min: _parts.Grows ? 250 * Theme.Options.TextScale : 120);
        foreach (var e in _parts.Extras)
            Add(left, e, GridLength.Auto);

        var right = Made();
        foreach (var (label, value, _) in _parts.Context)
        {
            Add(right, label, GridLength.Auto);
            Add(right, value, GridLength.Auto);
        }

        Add(right, _parts.Result!, Star(1), min: 120);

        Cell(left, 0, 0, 1);
        Cell(right, 0, 2, 1);
        Cell(_parts.Footer, 1, 0, 3);
        root.Children.Add(left);
        root.Children.Add(right);
        root.Children.Add(_parts.Footer);
    }

    private void Column(Grid window)
    {
        var root = Stack(window);
        foreach (var e in _parts.Lead)
            Add(root, e, GridLength.Auto);
        foreach (var (label, value, _) in _parts.Context)
        {
            Add(root, label, GridLength.Auto);
            Add(root, value, GridLength.Auto);
        }

        Add(root, _parts.EditLabel, GridLength.Auto);
        Add(root, _parts.Edit, Star(3), min: _parts.EditRoom(56));
        foreach (var e in _parts.Extras)
            Add(root, e, GridLength.Auto);
        if (_parts.Result != null)
            Add(root, _parts.Result, Star(2), min: _parts.ResultRoom(80));
    }

    private Grid Made()
    {
        var grid = new Grid();
        _made.Add(grid);
        return grid;
    }

    private static int Add(Grid grid, FrameworkElement element, GridLength height, int span = 1, double min = 0)
    {
        var row = grid.RowDefinitions.Count;
        grid.RowDefinitions.Add(new RowDefinition { Height = height, MinHeight = min });
        Cell(element, row, 0, span);
        grid.Children.Add(element);
        return row;
    }

    private static void Cell(FrameworkElement element, int row, int column, int span)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        Grid.SetColumnSpan(element, span);
    }

    private static GridLength Star(double share) => new(share, GridUnitType.Star);
}
