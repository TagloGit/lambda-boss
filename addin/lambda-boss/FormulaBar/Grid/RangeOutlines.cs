using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

using LambdaBoss.Commands;
using LambdaBoss.Common;
using LambdaBoss.FormulaBar.Editor;
using LambdaBoss.FormulaBar.Options;

namespace LambdaBoss.FormulaBar.OnSheet;

/// <summary>
///     The colours of a formula's ranges while it is edited, in the text and as outlines on the
///     sheet, as Excel shows them. The text is coloured at once; where the ranges are is asked of
///     Excel's thread after a pause in the typing (<see cref="FormulaBarCommand" />). Window thread.
/// </summary>
internal sealed class RangeOutlines
{
    private const int PauseMs = 100;
    private const int MostReferences = 100;

    private readonly FormulaBarOverlay _overlay;
    private readonly DispatcherTimer _pause;
    private OutlineWindow? _window;
    private SheetSight? _sight;
    private int _edit;
    private bool _on;
    private bool _drawing;
    private object? _colouredVersion;
    private IReadOnlyList<ColouredReference> _coloured = Array.Empty<ColouredReference>();

    private static volatile SightRequest? _request;

    /// <summary>Any thread: what to look for on the sheet, or null.</summary>
    public static SightRequest? RequestAnyThread => _request;

    public RangeOutlines(FormulaBarOverlay overlay)
    {
        _overlay = overlay;
        _pause = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(PauseMs) };
        _pause.Tick += (_, _) =>
        {
            Ask();
            Draw(); // what is known already
        };
        overlay.EditStarted += (_, _) =>
        {
            _edit++;
            _on = FormulaBarOptions.IsOn(FormulaBarOptions.GridColours);
            if (!_on)
                return;
            Ask();
            FormulaBarCommand.WatchSheet();
            overlay.RecolourRanges();
        };
        overlay.EditEnded += (_, _) =>
        {
            if (!_on)
                return;
            _pause.Stop();
            _on = false;
            _request = null;
            _sight = null;
            _colouredVersion = null;
            _window?.Hide();
            overlay.RecolourRanges();
        };
        overlay.Editor.TextChanged += (_, _) =>
        {
            if (!_on)
                return;
            _pause.Stop();
            _pause.Start();
        };
        overlay.Editor.TextArea.Caret.PositionChanged += (_, _) =>
        {
            // The dashes stop when the caret leaves the pointed reference.
            if (_on && !_pause.IsEnabled && _window is { IsVisible: true })
                DrawSoon();
        };
    }

    /// <summary>The references to colour in the text, or null when there are no such colours now.</summary>
    public IReadOnlyList<ColouredReference>? Coloured()
    {
        if (!_on || _overlay.Source is not { } source)
            return null;
        var version = _overlay.Editor.Document.Version;
        if (ReferenceEquals(version, _colouredVersion))
            return _coloured;
        var let = new HashSet<int>(_overlay.Syntax.Where(s => s.Kind == FormulaSpanKind.LetName).Select(s => s.Start));
        var (book, sheet) = _sight is { } seen ? (seen.Book, seen.Sheet) : (source.Workbook, source.Sheet);
        _colouredVersion = version;
        _coloured = RangeColours.Assign(_overlay.Text, r => r.Kind == SheetRefKind.Named
            ? !let.Contains(r.AddressStart) && _sight?.Ranges.TryGetValue(RangeColours.KeyOf(r), out var pieces) == true && pieces is not null
            : RangeColours.IsOn(r, source, book, sheet), FormulaBarTheme.Ranges.Length);
        return _coloured;
    }

    /// <summary>A reference was pointed at: its outline is what the next arrow goes by, so no pause.</summary>
    public void OnPointed()
    {
        if (_on)
            Ask();
    }

    private void Ask()
    {
        _pause.Stop();
        if (!_on || _overlay.Source is not { } source)
            return;
        var text = _overlay.Text;
        var references = text.TrimStart().StartsWith("=", StringComparison.Ordinal)
            ? ReferenceScan.FindNamed(text).Take(MostReferences).ToList()
            : new List<SheetRef>();
        _request = new SightRequest(_edit, source, references);
    }

    /// <summary>Excel's answer.</summary>
    public void OnSight(SheetSight sight)
    {
        if (!_on || sight.Edit != _edit)
            return;
        _sight = sight;
        DrawSoon();
    }

    /// <summary>Once, when no key is waiting.</summary>
    private void DrawSoon()
    {
        if (_drawing)
            return;
        _drawing = true;
        _overlay.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _drawing = false;
            if (!_on)
                return;
            var before = _coloured;
            _colouredVersion = null; // a name may have been found, or another sheet be on view
            if (!before.SequenceEqual(Coloured() ?? before))
                _overlay.RecolourRanges();
            Draw();
        }));
    }

    private void Draw()
    {
        if (!_on || _sight is not { } sight || sight.Area.IsEmpty || Coloured() is not { } coloured)
        {
            _window?.Hide();
            return;
        }

        var pointed = _overlay.PointedStart;
        var shapes = new List<OutlineShape>();
        var seen = new HashSet<string>();
        foreach (var c in coloured.OrderByDescending(c => c.Reference.Start == pointed))
        {
            var key = RangeColours.KeyOf(c.Reference);
            if (seen.Add(key) && sight.Ranges.TryGetValue(key, out var pieces) && pieces is not null)
                shapes.AddRange(pieces.Select(p => new OutlineShape(p, FormulaBarTheme.Ranges[c.Colour], c.Reference.Start == pointed)));
        }

        if (shapes.Count == 0)
        {
            _window?.Hide();
            return;
        }

        _window ??= new OutlineWindow();
        _window.Show(shapes, sight.Area, sight.Window, new WindowInteropHelper(_overlay).Handle);
    }

    public void Shutdown()
    {
        _pause.Stop();
        _request = null;
        _window?.CloseForGood();
        _window = null;
    }
}

internal sealed record OutlineShape(RangePiece Piece, Brush Colour, bool Pointed);

/// <summary>
///     A see-through window over the cells, owned by Excel's window and right under the editor. Clicks
///     go through it and it never takes the keyboard.
/// </summary>
internal sealed class OutlineWindow : Window
{
    private const int WsExTransparent = 0x20;
    private const uint SwpNoOwnerZOrder = 0x200;

    private static long _handle;

    private readonly OutlineCanvas _canvas = new();
    private PixelRect _rect;
    private IntPtr _owner;

    /// <summary>Any thread: the window's handle, or zero (for detaching it at shutdown).</summary>
    public static IntPtr HandleAnyThread => new(Interlocked.Read(ref _handle));

    public OutlineWindow()
    {
        Title = "Formula ranges";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        Content = _canvas;
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Interlocked.Exchange(ref _handle, hwnd.ToInt64());
            NativeMethods.SetWindowLong(hwnd, NativeMethods.GwlExStyle, NativeMethods.GetWindowLong(hwnd, NativeMethods.GwlExStyle)
                | WsExTransparent | NativeMethods.WsExToolWindow | NativeMethods.WsExNoActivate);
        };
    }

    public void Show(IReadOnlyList<OutlineShape> shapes, PixelRect area, IntPtr excel, IntPtr editor)
    {
        if (excel != _owner)
        {
            _owner = excel;
            new WindowInteropHelper(this).Owner = excel;
        }

        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        _canvas.Set(shapes, area);
        if (area != _rect || !IsVisible)
        {
            _rect = area;
            Place(hwnd, editor, area);
        }

        if (IsVisible)
            return;
        Show();
        Place(hwnd, editor, area);
    }

    private static void Place(IntPtr hwnd, IntPtr editor, PixelRect r) =>
        NativeMethods.SetWindowPos(hwnd, editor, r.Left, r.Top, r.Width, r.Height, NativeMethods.SwpNoActivate | SwpNoOwnerZOrder);

    public void CloseForGood()
    {
        Interlocked.Exchange(ref _handle, 0);
        Close();
    }

    private sealed class OutlineCanvas : FrameworkElement
    {
        private IReadOnlyList<OutlineShape> _shapes = Array.Empty<OutlineShape>();
        private PixelRect _area;

        public void Set(IReadOnlyList<OutlineShape> shapes, PixelRect area)
        {
            if (area == _area && shapes.SequenceEqual(_shapes))
                return;
            _shapes = shapes;
            _area = area;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            // Drawn in pixels, so the lines are sharp on any display.
            var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            var line = Math.Max(2, (int)Math.Round(2 * scale));
            dc.PushTransform(new ScaleTransform(1 / scale, 1 / scale));
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, _area.Width, _area.Height)));
            foreach (var shape in _shapes)
                Draw(dc, shape, line);
            dc.Pop();
            dc.Pop();
        }

        private void Draw(DrawingContext dc, OutlineShape shape, int line)
        {
            var p = shape.Piece;
            // As Excel: the line lies just outside the first row and column and ends with the last.
            double left = p.Rect.Left - _area.Left;
            double top = p.Rect.Top - _area.Top;
            double right = p.Rect.Right - _area.Left;
            double bottom = p.Rect.Bottom - _area.Top;
            dc.PushOpacity(FormulaBarTheme.RangeTint);
            dc.DrawRectangle(shape.Colour, null, new Rect(left, top, right - left, bottom - top));
            dc.Pop();
            if (p.Left)
                left = Math.Max(0, left - line);
            if (p.Top)
                top = Math.Max(0, top - line);

            void Side(bool there, double x, double y, double width, double height)
            {
                if (!there || width <= 0 || height <= 0)
                    return;
                if (!shape.Pointed)
                {
                    dc.DrawRectangle(shape.Colour, null, new Rect(x, y, width, height));
                    return;
                }

                // Dashes on white, as Excel's line round what is being pointed at.
                dc.DrawRectangle(FormulaBarTheme.Background, null, new Rect(x, y, width, height));
                var across = width > height;
                var length = across ? width : height;
                for (double at = 0; at < length; at += line * 5)
                {
                    var dash = Math.Min(line * 3, length - at);
                    dc.DrawRectangle(shape.Colour, null, across ? new Rect(x + at, y, dash, height) : new Rect(x, y + at, width, dash));
                }
            }

            Side(p.Top, left, top, right - left, line);
            Side(p.Bottom, left, bottom - line, right - left, line);
            Side(p.Left, left, top, line, bottom - top);
            Side(p.Right, right - line, top, line, bottom - top);

            double size = line * 2 + 1;
            void Corner(bool there, double x, double y)
            {
                if (there)
                    dc.DrawRectangle(shape.Colour, null, new Rect(Math.Round(x - size / 2), Math.Round(y - size / 2), size, size));
            }

            var half = line / 2.0;
            Corner(p.Left && p.Top, left + half, top + half);
            Corner(p.Right && p.Top, right - half, top + half);
            Corner(p.Left && p.Bottom, left + half, bottom - half);
            Corner(p.Right && p.Bottom, right - half, bottom - half);
        }
    }
}
