using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Shell;

using LambdaBoss.Common;

namespace LambdaBoss.UI.Theming;

/// <summary>
///     A window's outside in the look in force: its frame and title bar, its size and where it
///     opens, and the controls inside it. In the classic look, and always with the Labs switch off,
///     the window is left as it was built.
/// </summary>
internal sealed class LookFrame
{
    private static readonly ConcurrentDictionary<IntPtr, LookFrame> Frames = new();
    [ThreadStatic] private static ResourceDictionary? _controls;

    private readonly Window _window;
    private readonly string _id;
    private readonly Func<LookLayout, Size> _size;
    private readonly Action<LookLayout>? _arrange;
    private readonly bool _stays;
    private readonly bool _fits;

    private readonly WindowStyle _style;
    private readonly ResizeMode _resize;
    private readonly Size _classicSize;
    private bool _dressed;
    private bool _wasOn;
    private Size _sizeAtDragStart;
    private IntPtr _excel;
    private bool _placing;

    private LookFrame(Window window, string id, Func<LookLayout, Size> size, Action<LookLayout>? arrange, bool stays, bool fits)
    {
        _window = window;
        _id = id;
        _size = size;
        _arrange = arrange;
        _stays = stays;
        _fits = fits;
        _style = window.WindowStyle;
        _resize = window.ResizeMode;
        _classicSize = new Size(window.Width, window.Height);
    }

    /// <summary>
    ///     Gives a window the look's frame, now and whenever the look changes. Call it after
    ///     <see cref="Theme.Attach" /> and after the content is built.
    /// </summary>
    /// <param name="id">The name its size is remembered under.</param>
    /// <param name="size">Its size in each layout. Height 0: as tall as what it shows, up to the screen.</param>
    /// <param name="arrange">Arranges the content; told Classic for the classic look.</param>
    /// <param name="stays">Keep place and size when the look changes under it (Settings).</param>
    public static void Attach(Window window, string id, Func<LookLayout, Size> size, Action<LookLayout>? arrange = null, bool stays = false)
    {
        var frame = new LookFrame(window, id, size, arrange, stays, size(LookLayout.Form).Height == 0);
        Theme.OnRestyle(window, frame.Apply);
        window.SourceInitialized += (_, _) => frame.OnHandle();
        window.Loaded += (_, _) => frame.PlaceAgain();
        window.ContentRendered += (_, _) => frame.Settle();
        window.MouseLeftButtonDown += frame.Drag;
        if (!Theme.Options.On)
            return;
        // Tab goes round the controls only, without a stop at the window itself.
        window.IsTabStop = false;
        try
        {
            frame.Apply();
        }
        catch (Exception ex)
        {
            // A look must never be the reason a window can't open.
            Logger.Error("LookFrame", ex);
        }
    }

    /// <summary>Whether this window opens at a size the user gave it.</summary>
    public static bool Remembers(string id) =>
        Options.On && Settings.Current.Windows.ContainsKey(KeyOf(id, LayoutOf(fits: true)));

    /// <summary>The look's controls, font and title bar only, for the small windows that place and size themselves.</summary>
    public static void Dress(Window window)
    {
        if (!Options.On)
            return;
        window.SetResourceReference(Control.FontSizeProperty, ThemeKeys.SizeNote);
        if (!Options.Look.IsClassic)
        {
            window.Resources.MergedDictionaries.Add(Controls);
            window.SetResourceReference(Control.FontFamilyProperty, ThemeKeys.UiFont);
        }

        // Once the window has said what it is: its width and frame are set after this is called.
        window.SourceInitialized += (_, _) =>
        {
            window.Width *= Grow;
            // These looks' text and gaps are larger: the last line, how to close it, has to fit too.
            if (!Options.Look.IsClassic && !double.IsInfinity(window.MaxHeight))
                window.MaxHeight = Math.Min(window.MaxHeight * 1.15 * Grow, SystemParameters.WorkArea.Height * 0.94);
            if (!Options.Look.IsClassic && window.WindowStyle == WindowStyle.ToolWindow)
            {
                window.WindowStyle = WindowStyle.SingleBorderWindow;
                if (window.ResizeMode == ResizeMode.CanResizeWithGrip)
                    window.ResizeMode = ResizeMode.CanResize;
            }

            PaintTitleBar(window);
        };
    }

    /// <summary>The sizes most dialogs use.</summary>
    public static Size DialogSize(LookLayout layout, bool hasResult = true) => layout switch
    {
        LookLayout.Form => new Size(720, 0),
        LookLayout.Panes => new Size(hasResult ? 1060 : 680, 0),
        // Wider where there is the screen for it, so that the formula can be larger with its lines unbroken.
        LookLayout.Side => new Size(hasResult && SystemParameters.WorkArea.Width >= 1400 ? 660 : 560, 0),
        LookLayout.Script => new Size(640, 0),
        _ => new Size(680, 0)
    };

    /// <summary>Forgets every remembered size and place.</summary>
    public static void Forget()
    {
        Settings.Current.Windows.Clear();
        Settings.Current.Save();
    }

    /// <summary>The looks' text box style, for a window whose own style would hide it.</summary>
    public static Style TextBoxStyle => (Style)Controls["Lb.TextBoxStyle"];

    public static Style RowStyle => (Style)Controls[typeof(ListBoxItem)];

    private static ResourceDictionary Controls => _controls ??=
        (ResourceDictionary)Application.LoadComponent(new Uri("/lambda-boss;component/UI/Theme/Controls.xaml", UriKind.Relative));

    /// <summary>Wider text needs a wider window, though not in full proportion.</summary>
    private static double Grow => 1 + (Options.TextScale - 1) * 0.8;

    private static LookOptions Options => Theme.Options;

    /// <summary>
    ///     The look's layout, with one exception: a dialog in two panes would hide most of a narrow
    ///     screen, so there, or when Tim asks for it, the formula goes below the list.
    /// </summary>
    private LookLayout Layout => LayoutOf(_fits);

    private static LookLayout LayoutOf(bool fits) =>
        fits && Options.Look.Layout == LookLayout.Panes && (Options.PreviewBelow || Options.InFormula || SystemParameters.WorkArea.Width < 1280)
            ? LookLayout.Form
            : Options.Look.Layout;

    private string Key => KeyOf(_id, Layout);

    // A width chosen for one column is no use for two.
    private static string KeyOf(string id, LookLayout layout) =>
        Options.Look.Id + ":" + id + (layout == Options.Look.Layout ? "" : ":below");

    private double[]? Remembered =>
        Options.On && Settings.Current.Windows.TryGetValue(Key, out var v) && v.Length == 4 ? v : null;

    private void Apply()
    {
        var options = Options;
        if (!options.On && !_wasOn)
            return;
        _wasOn = options.On;
        var dressed = !options.Look.IsClassic;

        var merged = _window.Resources.MergedDictionaries;
        if (dressed && !_dressed)
            merged.Add(Controls);
        else if (!dressed && _dressed)
            merged.Remove(Controls);
        _dressed = dressed;

        if (dressed)
        {
            _window.SetResourceReference(Control.FontFamilyProperty, ThemeKeys.UiFont);
            _window.SetResourceReference(Control.FontSizeProperty, ThemeKeys.SizeBody);
        }
        else
        {
            _window.ClearValue(Control.FontFamilyProperty);
            _window.ClearValue(Control.FontSizeProperty);
        }

        WindowChrome.SetWindowChrome(_window, options.Look.Borderless
            ? new WindowChrome
            {
                CaptionHeight = 0,
                ResizeBorderThickness = new Thickness(6),
                GlassFrameThickness = new Thickness(0, 0, 0, 1),
                CornerRadius = new CornerRadius(0),
                UseAeroCaptionButtons = false
            }
            : null);
        _window.WindowStyle = !dressed ? _style : options.Look.Borderless ? WindowStyle.None : WindowStyle.SingleBorderWindow;
        _window.ResizeMode = dressed ? ResizeMode.CanResize : _resize;

        _arrange?.Invoke(Layout);
        if (!options.On || !(_stays && _window.IsVisible))
            SetSize();
        PaintTitleBar(_window);
        // WPF puts its icon back after a change of frame, so once more when it has settled.
        if (_window.IsVisible)
            _window.Dispatcher.BeginInvoke(new Action(() => PaintTitleBar(_window)));
        PlaceAgain();
    }

    private void SetSize()
    {
        _window.SizeToContent = SizeToContent.Manual;
        _window.ClearValue(FrameworkElement.MaxHeightProperty);
        _window.MinWidth = 320;
        if (Remembered is { } r)
        {
            _window.Width = r[0];
            _window.Height = r[1];
            return;
        }

        var grow = Grow;
        if (Options.Look.IsClassic)
        {
            _window.Width = _classicSize.Width * grow;
            _window.Height = _classicSize.Height * grow;
            return;
        }

        _window.MaxHeight = SystemParameters.WorkArea.Height * 0.94;
        var size = _size(Layout);
        _window.Width = size.Width * grow;
        if (size.Height > 0)
            _window.Height = size.Height * grow;
        else
            _window.SizeToContent = SizeToContent.Height;
    }

    /// <summary>A window sized to what it shows keeps that size from then on: it must not jump as you type.</summary>
    private void Settle()
    {
        if (!Options.On || !_fits || _window.SizeToContent == SizeToContent.Manual)
            return;
        var height = _window.ActualHeight;
        // The frame is styled after Windows has measured it, which costs the content a few pixels:
        // give back what it lacks, or a window with room to spare shows a scrollbar.
        if (_window.Content is FrameworkElement content)
        {
            var has = content.ActualHeight + content.Margin.Top + content.Margin.Bottom;
            content.Measure(new Size(content.ActualWidth + content.Margin.Left + content.Margin.Right, double.PositiveInfinity));
            height = Math.Min(_window.MaxHeight, height + Math.Max(0, Math.Ceiling(content.DesiredSize.Height - has) + 1));
            content.InvalidateMeasure();
        }

        _window.SizeToContent = SizeToContent.Manual;
        _window.Height = height;
        // By the height it has now: until here that was a guess.
        if (KeepsClear)
            PlaceAgain();
        KeepOnScreen();
    }

    /// <summary>Makes room for a line that has appeared, rather than take it from the list above.</summary>
    public static void MakeRoom(Window window, double by)
    {
        if (!Options.On || Options.Look.IsClassic || !window.IsVisible || window.SizeToContent != SizeToContent.Manual)
            return;
        var hwnd = new WindowInteropHelper(window).Handle;
        Frames.TryGetValue(hwnd, out var frame);
        var known = NativeMethods.GetWindowRect(hwnd, out var before);
        window.Height = Math.Min(window.MaxHeight, window.ActualHeight + by);
        // Opened above its cells, it grows up and not over them.
        if (known && frame != null && NativeMethods.GetWindowRect(hwnd, out var now)
            && (Sources ?? Array.Empty<NativeMethods.Rect>()).Concat(ActiveCell is { } own ? new[] { own } : Array.Empty<NativeMethods.Rect>())
            .Any(c => c.Top >= before.Bottom && c.Top < now.Bottom && c.Left < now.Right && c.Right > now.Left))
            NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, now.Left, Math.Max(WorkOf(hwnd).Top, now.Top - (now.Bottom - before.Bottom)), 0, 0,
                NativeMethods.SwpNoSize | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);
        frame?.KeepOnScreen();
    }

    /// <summary>Moves it up if its new height runs off the bottom of the screen or over the taskbar.</summary>
    private void KeepOnScreen()
    {
        var hwnd = new WindowInteropHelper(_window).Handle;
        if (hwnd == IntPtr.Zero || !NativeMethods.GetWindowRect(hwnd, out var me))
            return;
        var work = WorkOf(hwnd);
        if (me.Bottom <= work.Bottom)
            return;
        NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, me.Left, Math.Max(work.Top, work.Bottom - me.Height), 0, 0,
            NativeMethods.SwpNoSize | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);
    }

    private static NativeMethods.Rect WorkOf(IntPtr hwnd)
    {
        var info = NativeMethods.Monitorinfo.Create();
        NativeMethods.GetMonitorInfo(NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MonitorDefaultToNearest), ref info);
        return info.rcWork;
    }

    private void Drag(object sender, MouseButtonEventArgs e)
    {
        // No title bar to hold, so the background is the handle.
        if (Options.Look.Borderless && e.ButtonState == MouseButtonState.Pressed && _window.IsVisible
            && !InDragList(e.OriginalSource as DependencyObject))
            _window.DragMove();
    }

    /// <summary>In a list whose rows are dragged into order, a drag is the row's.</summary>
    private static bool InDragList(DependencyObject? at)
    {
        for (; at != null; at = at is Visual ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at))
            if (at is UIElement element && GongSolutions.Wpf.DragDrop.DragDrop.GetIsDragSource(element))
                return true;
        return false;
    }

    // ------------------------------------------------------------ the frame Windows draws

    private void OnHandle()
    {
        PaintTitleBar(_window);
        // By handle: until it first shows, a window can't be found from its handle through WPF.
        var hwnd = new WindowInteropHelper(_window).Handle;
        Frames[hwnd] = this;
        if (Options.On)
            HideUntilDrawn(hwnd);
        _window.Closed += (_, _) => Frames.TryRemove(hwnd, out _);
        HwndSource.FromHwnd(hwnd)?.AddHook(OnMessage);
    }

    /// <summary>
    ///     Keeps the window off the screen until it has something to show: when the machine is busy,
    ///     Windows puts up an empty white frame first. It has the keyboard meanwhile.
    /// </summary>
    private void HideUntilDrawn(IntPtr hwnd)
    {
        const int cloak = 13;
        var hidden = true;
        void Reveal()
        {
            if (!hidden)
                return;
            hidden = false;
            Set(hwnd, cloak, 0);
        }

        Set(hwnd, cloak, 1);
        _window.ContentRendered += (_, _) => _window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(Reveal));
        // Whatever happens to the first drawing, never for long.
        _window.IsVisibleChanged += (_, _) =>
        {
            if (!hidden || !_window.IsVisible)
                return;
            var timer = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(800) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                Reveal();
            };
            timer.Start();
        };
    }

    private IntPtr OnMessage(IntPtr hwnd, int message, IntPtr w, IntPtr l, ref bool handled)
    {
        const int enterSizeMove = 0x0231, exitSizeMove = 0x0232;
        if (message == enterSizeMove)
            _sizeAtDragStart = new Size(_window.ActualWidth, _window.ActualHeight);
        else if (message == exitSizeMove && Options.On)
            Remember(hwnd);
        return IntPtr.Zero;
    }

    /// <summary>Keeps a size or place Tim chose by hand, for this look and window.</summary>
    private void Remember(IntPtr hwnd)
    {
        var resized = Math.Abs(_window.ActualWidth - _sizeAtDragStart.Width) > 1
                      || Math.Abs(_window.ActualHeight - _sizeAtDragStart.Height) > 1;
        if (!resized && Options.Place != LookPlace.Left)
            return;
        double left = 0, top = 0;
        if (NativeMethods.GetWindowRect(hwnd, out var me) && NativeMethods.GetWindowRect(_excel, out var excel))
        {
            left = me.Left - excel.Left;
            top = me.Top - excel.Top;
        }

        Settings.Current.Windows[Key] = new[] { Math.Round(_window.ActualWidth), Math.Round(_window.ActualHeight), left, top };
        Settings.Current.Save();
    }

    private static void PaintTitleBar(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
            return;
        var options = Options;
        var classic = options.Look.IsClassic;

        // Attributes an older Windows doesn't know are refused and do no harm.
        Set(hwnd, 20, classic ? 0 : options.Dark ? 1 : 0);
        Set(hwnd, 33, classic ? 0 : 2);
        Set(hwnd, 35, classic ? -1 : ColorRef(ThemeKeys.Window));
        Set(hwnd, 36, classic ? -1 : ColorRef(ThemeKeys.Text));
        Set(hwnd, 34, classic ? -1 : ColorRef(ThemeKeys.Edge));
        const string framed = "Lb.DialogFrame";
        if (classic && window.Resources.Contains(framed))
        {
            window.Resources.Remove(framed);
            _ = NativeMethods.SetWindowLong(hwnd, NativeMethods.GwlExStyle,
                NativeMethods.GetWindowLong(hwnd, NativeMethods.GwlExStyle) & ~0x0001);
        }

        if (classic || window.WindowStyle != WindowStyle.SingleBorderWindow)
            return;
        window.Resources[framed] = true;

        // A dialog's title bar: no icon, nothing to minimise to, just the close button.
        const int gwlStyle = -16, minimizeAndMaximize = 0x00030000, dialogFrame = 0x0001;
        _ = NativeMethods.SetWindowLong(hwnd, gwlStyle, NativeMethods.GetWindowLong(hwnd, gwlStyle) & ~minimizeAndMaximize);
        _ = NativeMethods.SetWindowLong(hwnd, NativeMethods.GwlExStyle,
            NativeMethods.GetWindowLong(hwnd, NativeMethods.GwlExStyle) | dialogFrame);
        SendMessage(hwnd, 0x0080, IntPtr.Zero, IntPtr.Zero);
        SendMessage(hwnd, 0x0080, new IntPtr(1), IntPtr.Zero);
        NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
            NativeMethods.SwpNoSize | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate | 0x0002 | 0x0020);
    }

    private static int ColorRef(string key)
    {
        var c = ((SolidColorBrush)Theme.Brush(key)).Color;
        return c.R | (c.G << 8) | (c.B << 16);
    }

    private static void Set(IntPtr hwnd, int attribute, int value) => _ = DwmSetWindowAttribute(hwnd, attribute, ref value, 4);

    // ------------------------------------------------------------ where it opens

    /// <summary>The active cell on screen, noted on Excel's thread before a window opens beside it.</summary>
    public static NativeMethods.Rect? ActiveCell
    {
        get => (NativeMethods.Rect?)_activeCell;
        set => _activeCell = value;
    }

    private static volatile object? _activeCell;

    /// <summary>Where the cells are that the next window is about; noted like <see cref="ActiveCell" />, and used once.</summary>
    public static IReadOnlyList<NativeMethods.Rect>? Sources
    {
        get => _sources;
        set => _sources = value;
    }

    private static volatile IReadOnlyList<NativeMethods.Rect>? _sources;

    /// <summary>
    ///     Places a window where the look or the settings say. False when there is nothing to say and
    ///     it should be centred on Excel as always.
    /// </summary>
    public static bool TryPlace(IntPtr excel, IntPtr hwnd)
    {
        if (!Options.On || !Frames.TryGetValue(hwnd, out var frame))
            return false;
        frame._excel = excel;
        return frame.Place(hwnd);
    }

    private void PlaceAgain()
    {
        if (!Options.On || _placing || _excel == IntPtr.Zero || (_stays && _window.IsVisible))
            return;
        var hwnd = new WindowInteropHelper(_window).Handle;
        if (hwnd != IntPtr.Zero)
            WindowPositioner.CenterOnExcel(_excel, hwnd);
    }

    private bool Place(IntPtr hwnd)
    {
        var place = Options.Place ?? Options.Look.OwnPlace;
        if (!NativeMethods.GetWindowRect(_excel, out var excel))
            return false;
        var monitor = NativeMethods.MonitorFromWindow(_excel, NativeMethods.MonitorDefaultToNearest);
        var info = NativeMethods.Monitorinfo.Create();
        NativeMethods.GetMonitorInfo(monitor, ref info);
        var work = info.rcWork;
        var scale = NativeMethods.GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1;
        var sheet = SheetArea(_excel) ?? excel;

        _placing = true;
        try
        {
            _window.MaxHeight = work.Height / scale * 0.92;
            if (_window.Width > work.Width / scale)
                _window.Width = work.Width / scale;
            // A dialog ends where its content does, unless asked to be as tall as the sheet.
            var fits = Options.SideFits || (_fits && Options.Place == null);
            if (place is LookPlace.Right or LookPlace.Side && Layout == LookLayout.Side && Remembered == null && !fits)
            {
                // As tall as the sheet, and taller where a small screen or big text leaves that too little.
                _window.SizeToContent = SizeToContent.Manual;
                _window.Height = Math.Max(Math.Min(_window.MaxHeight, 620 * Options.TextScale), sheet.Height / scale);
            }
        }
        finally
        {
            _placing = false;
        }

        if (!NativeMethods.GetWindowRect(hwnd, out var me) || !MoveTo(hwnd, me, place, excel, sheet, work, scale))
            return false;
        // Moving to a screen with other scaling changes its size in pixels: place it by the new one.
        if (NativeMethods.GetWindowRect(hwnd, out var now) && (now.Width != me.Width || now.Height != me.Height))
            MoveTo(hwnd, now, place, excel, sheet, work, scale);
        return true;
    }

    /// <summary>The look in force opens dialogs clear of the cells they are about.</summary>
    public static bool WantsSources =>
        Options is { On: true, Place: null, Look: { IsClassic: false, OwnPlace: LookPlace.Centre or LookPlace.Top } };

    /// <summary>A dialog left to the look's own place moves off the cells it is about. Classic stays where it always was.</summary>
    private bool KeepsClear => _fits && Options.Place == null && !Options.Look.IsClassic;

    private bool MoveTo(IntPtr hwnd, NativeMethods.Rect me, LookPlace place, NativeMethods.Rect excel,
        NativeMethods.Rect sheet, NativeMethods.Rect work, double scale)
    {
        int left, top;
        switch (place)
        {
            case LookPlace.Cell when ActiveCell is { } cell:
                left = cell.Left;
                top = cell.Bottom + 4;
                if (top + me.Height > work.Bottom)
                    top = cell.Top - me.Height - 4;
                // No room above or below: beside it, so the cell stays in view.
                if (top < work.Top)
                {
                    top = Math.Max(work.Top, work.Bottom - me.Height);
                    left = cell.Right + 8;
                    if (left + me.Width > work.Right)
                        left = cell.Left - me.Width - 8;
                }

                break;
            case LookPlace.Top or LookPlace.Centre when place == LookPlace.Top || KeepsClear:
                left = excel.Left + (excel.Width - me.Width) / 2;
                top = excel.Top + (place == LookPlace.Top ? excel.Height / 8 : (excel.Height - me.Height) / 2);
                left = Math.Max(work.Left, Math.Min(left, work.Right - me.Width));
                top = Math.Max(work.Top, Math.Min(top, work.Bottom - me.Height));
                if (KeepsClear)
                    (left, top) = ClearPlace.Choose(me.Width, me.Height, (left, top), ActiveCell,
                        Sources ?? Array.Empty<NativeMethods.Rect>(), sheet, work, (int)(10 * scale));
                break;
            case LookPlace.Right or LookPlace.Side:
                left = sheet.Right - me.Width - (int)(20 * scale);
                top = sheet.Top;
                if (place == LookPlace.Side && ActiveCell is { } active && active.Right > left
                    && active.Left < sheet.Right && active.Bottom > sheet.Top && active.Top < sheet.Bottom
                    && active.Left > sheet.Left + me.Width + 8)
                    left = sheet.Left;
                break;
            case LookPlace.Left when Remembered is { } r:
                left = excel.Left + (int)r[2];
                top = excel.Top + (int)r[3];
                break;
            default:
                return false;
        }

        left = Math.Max(work.Left, Math.Min(left, work.Right - me.Width));
        top = Math.Max(work.Top, Math.Min(top, work.Bottom - me.Height));
        NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, left, top, 0, 0,
            NativeMethods.SwpNoSize | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);
        return true;
    }

    /// <summary>The grid of the workbook in front, in screen pixels: Excel's window less its ribbon and bars.</summary>
    private static NativeMethods.Rect? SheetArea(IntPtr excel)
    {
        var desk = FindWindowEx(excel, IntPtr.Zero, "XLDESK", null);
        var grid = desk == IntPtr.Zero ? IntPtr.Zero : FindWindowEx(desk, IntPtr.Zero, "EXCEL7", null);
        return grid != IntPtr.Zero && NativeMethods.GetWindowRect(grid, out var r) && r is { Width: > 200, Height: > 200 } ? r : null;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string? title);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr w, IntPtr l);
}
