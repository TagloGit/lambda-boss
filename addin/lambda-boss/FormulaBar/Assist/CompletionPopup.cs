using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

using LambdaBoss.FormulaBar.Editor;

namespace LambdaBoss.FormulaBar.Assist;

/// <summary>
///     The autocomplete list (#24) in a popup that never takes the keyboard: no window is activated and
///     nothing in it is focusable, so every keystroke keeps going into the editor and the list only
///     follows. (AvalonEdit's CompletionWindow is an activating window; under fast typing it lost
///     keystrokes in the VM.) The rows in view are drawn directly, so following a key costs about a
///     millisecond however long the list is. The owner moves the selection and accepts.
/// </summary>
internal sealed class CompletionPopup
{
    private readonly Rows _rows = new();

    public CompletionPopup()
    {
        Panel = new FloatingPanel(PopupSurface.Frame(_rows, nameof(FormulaBarTheme.Background), _rows.UseLook));
        _rows.Clicked += item => Clicked?.Invoke(item);
    }

    public FloatingPanel Panel { get; }

    public CompletionItem? Selected => _rows.Selected;

    public IReadOnlyList<CompletionItem> Items => _rows.Items;

    /// <summary>An item was clicked.</summary>
    public event Action<CompletionItem>? Clicked;

    /// <summary>
    ///     Shows other items, the first selected, or the same one as before when <paramref name="keep" />:
    ///     true when it's still there.
    /// </summary>
    public bool Show(IReadOnlyList<CompletionItem> items, bool keep)
    {
        var index = keep && Selected is { } before ? IndexOf(items, before) : -1;
        _rows.Set(items, Math.Max(0, index));
        return index >= 0;
    }

    internal static int IndexOf(IReadOnlyList<CompletionItem> items, CompletionItem item)
    {
        for (var i = 0; i < items.Count; i++)
            if (items[i].Text == item.Text)
                return i;
        return -1;
    }

    /// <summary>Moves the selection by <paramref name="delta"/> rows, stopping at the ends.</summary>
    public void Move(int delta) => _rows.Select(_rows.SelectedIndex + delta);

    public void Close() => Panel.Close();

    /// <summary>The rows in view, drawn as text: name, what it is, and one line about it.</summary>
    private sealed class Rows : FrameworkElement
    {
        private const double Pad = 6;
        private const double ScrollWidth = 6;

        private Typeface _plain = null!;
        private Typeface _strong = null!;
        private double _rowHeight;
        private int _top;

        public Rows() => UseLook();

        /// <summary>The fonts of the look in force, and the row they need.</summary>
        public void UseLook()
        {
            var font = FormulaBarTheme.ListFont;
            _plain = new Typeface(font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            _strong = new Typeface(font, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            _rowHeight = Math.Ceiling(font.LineSpacing * FormulaBarTheme.ListFontSize) + 3;
            InvalidateMeasure();
            InvalidateVisual();
        }

        public IReadOnlyList<CompletionItem> Items { get; private set; } = Array.Empty<CompletionItem>();

        public int SelectedIndex { get; private set; }

        public CompletionItem? Selected => SelectedIndex >= 0 && SelectedIndex < Items.Count ? Items[SelectedIndex] : null;

        public event Action<CompletionItem>? Clicked;

        private int Shown => Math.Min(FormulaBarTheme.ListRows, Items.Count);

        public void Set(IReadOnlyList<CompletionItem> items, int selected)
        {
            var shown = Shown;
            Items = items;
            _top = 0;
            SelectedIndex = -1;
            Select(selected);
            if (Shown != shown)
                InvalidateMeasure();
            InvalidateVisual();
        }

        public void Select(int index)
        {
            SelectedIndex = Math.Max(0, Math.Min(Items.Count - 1, index));
            if (SelectedIndex < _top)
                _top = SelectedIndex;
            else if (SelectedIndex >= _top + Shown)
                _top = SelectedIndex - Shown + 1;
            InvalidateVisual();
        }

        protected override Size MeasureOverride(Size availableSize) => new(FormulaBarTheme.ListWidth, Shown * _rowHeight);

        protected override void OnRender(DrawingContext dc)
        {
            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var width = ActualWidth - (Items.Count > Shown ? ScrollWidth + 2 : 0);
            dc.DrawRectangle(FormulaBarTheme.Background, null, new Rect(0, 0, ActualWidth, ActualHeight));

            FormattedText Text(string s, Typeface face, Brush brush, double most)
            {
                var t = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, FormulaBarTheme.ListFontSize, brush, dpi)
                {
                    MaxLineCount = 1,
                    Trimming = TextTrimming.CharacterEllipsis
                };
                t.MaxTextWidth = Math.Max(10, most);
                return t;
            }

            var last = Math.Min(Items.Count, _top + Shown);
            var names = new List<FormattedText>();
            var nameWidth = 90.0;
            for (var i = _top; i < last; i++)
            {
                var name = Text(Items[i].Text, _strong, FormulaBarTheme.BrushFor(Items[i].Kind), width * 0.5);
                names.Add(name);
                nameWidth = Math.Max(nameWidth, name.Width);
            }

            for (var i = _top; i < last; i++)
            {
                var y = (i - _top) * _rowHeight;
                if (i == SelectedIndex)
                    dc.DrawRectangle(FormulaBarTheme.ListSelected, null, new Rect(0, y, ActualWidth, _rowHeight));
                dc.DrawText(names[i - _top], new Point(Pad, y + 1));
                var kind = Text(Items[i].KindName, _plain, FormulaBarTheme.ListKind, 130);
                dc.DrawText(kind, new Point(width - Pad - kind.Width, y + 1));
                var detailX = Pad + nameWidth + 14;
                var room = width - Pad - kind.Width - 12 - detailX;
                if (Items[i].Detail.Length > 0 && room > 20)
                    dc.DrawText(Text(Items[i].Detail.Replace('\n', ' '), _plain, FormulaBarTheme.ListDetail, room), new Point(detailX, y + 1));
            }

            if (Items.Count > Shown)
            {
                var height = Math.Max(12, ActualHeight * Shown / Items.Count);
                var y = (ActualHeight - height) * _top / (Items.Count - Shown);
                dc.DrawRectangle(FormulaBarTheme.ListThumb, null, new Rect(ActualWidth - ScrollWidth, y, ScrollWidth - 1, height));
            }
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            e.Handled = true;
            var index = _top + (int)(e.GetPosition(this).Y / _rowHeight);
            if (index >= 0 && index < Items.Count)
                Clicked?.Invoke(Items[index]);
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            e.Handled = true;
            _top = Math.Max(0, Math.Min(Items.Count - Shown, _top - Math.Sign(e.Delta) * 3));
            InvalidateVisual();
        }
    }
}
