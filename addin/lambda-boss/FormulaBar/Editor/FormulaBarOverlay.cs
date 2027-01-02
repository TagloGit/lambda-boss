using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Folding;

using LambdaBoss.Common;
using LambdaBoss.FormulaBar.Options;
using LambdaBoss.FormulaBar.Undo;
using LambdaBoss.UI.Theming;

namespace LambdaBoss.FormulaBar.Editor;

/// <summary>The cell the overlay shows or edits: workbook and sheet names, and its relative A1 address.</summary>
internal sealed record SourceCell(string Workbook, string Sheet, string Address)
{
    public override string ToString() => $"[{Workbook}]{Sheet}!{Address}";
}

/// <summary>An edit to write: the text, its cell, the key that ended it, and whether the text is still the cell's own.</summary>
internal sealed record CommitRequest(string Text, SourceCell Source, FinishKey Finish, bool Unchanged)
{
    /// <summary>The cells Ctrl+Enter fills (an Excel Range), noted as the commit begins: another workbook can come in front.</summary>
    public object? Fill { get; init; }

    /// <summary>It goes into all the cells selected, so there is something to write even when the text is unchanged.</summary>
    public bool Fills => Finish is FinishKey.CtrlEnter or FinishKey.CtrlShiftEnter;
}

/// <summary>
///     The formula bar POC's editor surface (spec 0023, #543; features #1, #11, #19, #22): an
///     AvalonEdit editor in a borderless window owned by Excel's <c>XLMAIN</c>, laid over the formula
///     bar's <c>EXCEL&lt;</c> window and following it. Outside editing it shows the active cell's
///     formula read-only; editing happens here, never in Excel's edit mode, so Excel stays in Ready
///     mode and takes COM calls throughout.
///     <para>
///         <b>Threading.</b> Everything here runs on the add-in's WPF window thread
///         (<see cref="LambdaBoss.Commands.ShowLambdaPopupCommand.InvokeOnWindowThread"/>) except the members
///         marked "any thread". Excel work (reading cells, writing the formula) is done by
///         <see cref="LambdaBoss.Commands.FormulaBarCommand"/> on Excel's thread; this class raises
///         <see cref="CommitRequested"/> / <see cref="CancelRequested"/> and is told the outcome.
///     </para>
///     <para>
///         <b>For later PRs</b> (results, steppers, panels): <see cref="Editor"/>, <see cref="Text"/>,
///         <see cref="CaretOffset"/>, <see cref="SelectionStart"/>/<see cref="SelectionLength"/>,
///         <see cref="Source"/>, <see cref="IsEditing"/>, <see cref="ExtrasPanel"/> (content under the
///         text; call <see cref="RequestLayout"/> after changing it), <see cref="SetStatus"/>, and the
///         events <see cref="EditStarted"/>, <see cref="EditEnded"/>, <see cref="SourceChanged"/>.
///     </para>
/// </summary>
internal sealed class FormulaBarOverlay : Window
{
    private const int PollMs = 150;
    private const int AwakeMs = 50;
    private const double ChromeDips = 2 /* border */ + 2 /* editor padding */;

    // The floating window's place, kept for the session (also across a switch off and on).
    private static Rect? _floatingRect;

    /// <summary>
    ///     From taking the keyboard to <see cref="EditSettled" />. Keys typed while the overlay opens may
    ///     still be waiting for Excel's thread to pass them on, and come out of order if it's busy with
    ///     our work by then (=SUM as =UsM). This makes that rarer; it doesn't rule it out.
    /// </summary>
    private static readonly TimeSpan SettleDelay = TimeSpan.FromMilliseconds(60);

    private const int WmSettingChange = 0x1A;

    private readonly DispatcherTimer _settle;
    private readonly DispatcherTimer _poll;
    private readonly DispatcherTimer _awake;
    private static volatile int _awakeAt;
    private readonly FormulaColorizer _colorizer = new();
    private readonly BracketHighlightRenderer _brackets = new();
    private readonly Border _frame;
    private readonly TextBlock _status;
    private bool _statusPasses;
    private int _passesFrom; // not with the move to the next cell, which comes right after an entry
    private readonly Button _floatButton;
    private readonly ContextMenu _menu;
    private readonly KeySheetPopup _keySheet;

    private IntPtr _xlMain;
    private PixelRect? _lastRect;
    private PixelRect? _editPlace;
    private string? _place;
    private CellView _view = CellView.Excels;
    private bool _barThere;
    private OptionsWindow? _options;
    private int _rowsShown;
    private bool _layoutPending;
    private string _shownText = "";
    private PointedReference? _pointed;
    private bool _committing;
    private bool _stayAway;
    private FinishKey _finish;
    private bool _refocusWhenMouseUp;
    private bool _refocusFromCellsOnly;
    private bool _returnAfterClick;
    private bool _clickedBox;

    // Mirrors for Excel's thread (the key hook and the selection handler read them).
    private static volatile bool _editingFlag;
    private static volatile bool _openingFlag;
    private static volatile Opening? _lastOpening; // given up, its edit gets no keys
    private static volatile bool _canTakeKeysFlag;
    private static long _openedIn;
    private static volatile bool _committingFlag;
    private static volatile bool _isInFlag;
    private static volatile bool _typedFlag;
    private static volatile int _typedAt;
    private static volatile int _beganAt;
    private static volatile int _enteredAt;
    private static volatile SourceCell? _editSourceFlag;
    private static long _handleFlag;

    public FormulaBarOverlay()
    {
        Title = "Formula editor";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = false;
        // First, so that nothing is drawn in one look and then in another.
        FormulaBarTheme.Use(BarLook.For(Theme.Options, FormulaBarOptions.Is(FormulaBarOptions.Look, "lambda-boss")));
        this.Paint(BackgroundProperty, nameof(FormulaBarTheme.Background)).Paint(ForegroundProperty, nameof(FormulaBarTheme.WindowText));
        FormulaBarTheme.Attach(this);
        SizeToContent = SizeToContent.Manual;
        Width = 600;
        Height = 24;

        Editor = new TextEditor
        {
            IsReadOnly = true,
            Padding = new Thickness(2, 1, 2, 1),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden
        };
        Editor.Options.EnableHyperlinks = false;
        Editor.Options.EnableEmailHyperlinks = false;
        Editor.Options.ConvertTabsToSpaces = true;
        Editor.Options.IndentationSize = 2;
        Editor.TextArea.TextView.CurrentLineBorder = null;
        DressEditor();
        Editor.TextArea.TextView.LineTransformers.Add(_colorizer);
        LongLineText.Attach(Editor, _colorizer);
        Editor.TextArea.TextView.BackgroundRenderers.Add(_brackets);
        Editor.TextArea.Caret.PositionChanged += (_, _) => UpdateBrackets();
        Editor.TextChanged += (_, _) =>
        {
            UpdateBrackets();
            UpdateLineNumbers();
            if (IsEditing)
            {
                _typedAt = Environment.TickCount;
                NoteTyped();
                RequestLayout();
            }

            NoteFirstKey();
        };
        // A line wrapped, or unwrapped: the docked window follows once the lines are laid out.
        Editor.TextArea.TextView.VisualLinesChanged += (_, _) =>
        {
            if (!IsEditing || _rowsShown == VisibleRowCount() || _layoutPending)
                return;
            _layoutPending = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _layoutPending = false;
                RequestLayout();
            }), DispatcherPriority.Render);
        };
        Editor.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (!IsEditing && _view == CellView.Spilled)
            {
                e.Handled = true;
                FocusExcel();
                return;
            }

            // A click enters edit mode; the click itself then places the caret. Ctrl+Click evaluates
            // (FormulaBarResults) without editing.
            if (!IsEditing && !Results.FormulaBarResults.IsCtrlClick())
                BeginEdit(null, caretAtEnd: false);
        };
        Editor.TextArea.PreviewKeyDown += OnEditorKeyDown;
        AutomationProperties.SetName(this, "Formula editor");
        AutomationProperties.SetAutomationId(this, "LambdaBossFormulaEditor");
        AutomationProperties.SetName(Editor, "Formula text");
        AutomationProperties.SetAutomationId(Editor, "FormulaText");

        _floatButton = new Button
        {
            Content = "⇲",
            FontFamily = new FontFamily("Segoe UI Symbol"),
            Width = 18,
            Padding = new Thickness(0),
            Focusable = false,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Top,
            ToolTip = "Float or dock the formula editor (Ctrl+Shift+D)"
        };
        DressButton(_floatButton);
        _floatButton.Click += (_, _) => ToggleFloating();
        AutomationProperties.SetName(_floatButton, "Float or dock");
        AutomationProperties.SetAutomationId(_floatButton, "FloatButton");

        var optionsButton = new Button
        {
            Content = "\u2699",
            FontFamily = new FontFamily("Segoe UI Symbol"),
            Width = 18,
            Padding = new Thickness(0),
            Focusable = false,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Top,
            ToolTip = "Formula bar options (Ctrl+,)"
        };
        DressButton(optionsButton);
        optionsButton.Click += (_, _) => OpenOptions();
        AutomationProperties.SetName(optionsButton, "Options");
        AutomationProperties.SetAutomationId(optionsButton, "OptionsButton");

        _status = new TextBlock
        {
            Padding = new Thickness(6, 2, 6, 2),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };
        _status.Paint(TextBlock.BackgroundProperty, nameof(FormulaBarTheme.StatusBackground))
            .Paint(TextBlock.ForegroundProperty, nameof(FormulaBarTheme.StatusForeground))
            .Paint(TextBlock.FontSizeProperty, nameof(FormulaBarTheme.SmallFontSize));

        // After the layout, so that what is placed by the message finds it where it is now.
        void Moved() => Dispatcher.BeginInvoke(new Action(() => MessageMoved?.Invoke()), DispatcherPriority.Loaded);
        _status.IsVisibleChanged += (_, _) => Moved();
        _status.SizeChanged += (_, _) => Moved();

        ExtrasPanel = new StackPanel();
        SidePanel = new DockPanel { LastChildFill = false };

        var dock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_status, Dock.Bottom);
        DockPanel.SetDock(ExtrasPanel, Dock.Bottom);
        DockPanel.SetDock(_floatButton, Dock.Right);
        DockPanel.SetDock(optionsButton, Dock.Right);
        DockPanel.SetDock(SidePanel, Dock.Right);
        dock.Children.Add(_status);
        dock.Children.Add(ExtrasPanel);
        dock.Children.Add(_floatButton);
        dock.Children.Add(optionsButton);
        dock.Children.Add(SidePanel);
        dock.Children.Add(Editor);

        _frame = new Border
        {
            BorderThickness = new Thickness(1),
            Child = dock
        }.Paint(Border.BorderBrushProperty, nameof(FormulaBarTheme.ReadOnlyBorder));
        Content = _frame;
        _menu = BuildMenu();
        _frame.ContextMenu = _menu;

        _keySheet = new KeySheetPopup(Editor);
        PreviewKeyDown += (_, e) =>
        {
            if (_waitsForKey && !_firstKeyCame && e.Key is not (Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl))
            {
                _firstKeyCame = true;
                StepTimes.Opening.Step("first key came");
            }

            // Ctrl+Shift+D anywhere in the window, also when the editor isn't focused.
            if (IsFloatKey(e))
            {
                e.Handled = true;
                ToggleFloating();
                return;
            }

            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (FormulaBarKeys.IsOptionsKey(key, Keyboard.Modifiers))
            {
                e.Handled = true;
                if (!e.IsRepeat)
                    OpenOptions();
                return;
            }

            // The key sheet: F1 or Ctrl+Shift+/ toggles it, Esc closes it before anything else.
            if (FormulaBarKeys.IsSheetKey(key, Keyboard.Modifiers))
            {
                e.Handled = true;
                if (!e.IsRepeat)
                    _keySheet.Toggle();
            }
            else if (_keySheet.IsOpen && key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
            {
                e.Handled = true;
                _keySheet.Close();
            }
        };
        Deactivated += (_, _) => _keySheet.Close();
        Activated += (_, _) =>
        {
            if (IsMouseDown())
                NoteClick(null);
        };
        PreviewMouseDown += (_, e) =>
        {
            KeyGate.NoteClick();
            NoteClick(e.OriginalSource as DependencyObject);
        };
        AddHandler(PreviewMouseUpEvent, new MouseButtonEventHandler((_, _) =>
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(ReturnKeyboardAfterClick))), handledEventsToo: true);
        LocationChanged += (_, _) => RememberFloatingRect();
        SizeChanged += (_, _) => RememberFloatingRect();
        DpiChanged += (_, _) => _lastRect = null; // WPF resized it: back over the bar

        _settle = new DispatcherTimer(DispatcherPriority.Normal) { Interval = SettleDelay };
        _settle.Tick += (_, _) =>
        {
            _settle.Stop();
            if (IsEditing)
                EditSettled?.Invoke(this, EventArgs.Empty);
        };
        _awake = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(AwakeMs) };
        _awake.Tick += (_, _) => _awakeAt = Environment.TickCount;
        _poll = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(PollMs) };
        _poll.Tick += (_, _) => Poll();
    }

    // ------------------------------------------------------------ the API later PRs build on

    /// <summary>The AvalonEdit editor. Add line transformers, background renderers or inline UI here.</summary>
    public TextEditor Editor { get; }

    /// <summary>The text in the editor (the cell's formula, or what is being edited).</summary>
    public string Text => Editor.Text;

    public int CaretOffset => Editor.CaretOffset;

    public int SelectionStart => Editor.SelectionStart;

    public int SelectionLength => Editor.SelectionLength;

    /// <summary>The cell shown, or being edited; null when there is none (a chart sheet, no workbook).</summary>
    public SourceCell? Source { get; private set; }

    /// <summary>True from <see cref="BeginEdit"/> until the edit is committed or cancelled.</summary>
    public bool IsEditing { get; private set; }

    /// <summary>True while the overlay is a floating window rather than docked over the bar.</summary>
    public bool IsFloating { get; private set; }

    /// <summary>
    ///     Content under the text (result grids, steppers). While it has visible children the docked
    ///     overlay grows to show it, editing or not. Call <see cref="RequestLayout"/> after a change.
    /// </summary>
    public StackPanel ExtrasPanel { get; }

    /// <summary>A strip at the right of the text, left of the float button (the minimap).</summary>
    public DockPanel SidePanel { get; }

    /// <summary>
    ///     Enter: given the text about to be written, returns the text to write instead (dot chaining
    ///     transpiled, an over-long layout minified), or null to stay in edit mode (the filter says why
    ///     with <see cref="SetStatus"/>). Text equal to the cell's own then writes nothing.
    /// </summary>
    public Func<string, string?>? CommitFilter { get; set; }

    /// <summary>
    ///     Pointing: given a pointed reference, returns true when it was placed already (in every
    ///     Ctrl+D occurrence), so the overlay only takes the keyboard back.
    /// </summary>
    public Func<string, bool>? PointingOverride { get; set; }

    /// <summary>The Excel main window the overlay is owned by and docks to.</summary>
    public IntPtr ExcelWindow => _xlMain;

    /// <summary>The looks options were applied (at the start, and after each change).</summary>
    public event EventHandler? OptionsApplied;

    public event EventHandler? EditStarted;

    /// <summary>A moment after an edit began: work for Excel's thread starts here, not at <see cref="EditStarted" />.</summary>
    public event EventHandler? EditSettled;

    public event EventHandler? EditEnded;

    /// <summary>The shown cell changed (selection moved, or a commit re-read the cell).</summary>
    public event EventHandler? SourceChanged;

    /// <summary>
    ///     Enter, Tab and so on: write the cell and move as that key does. The handler answers with
    ///     <see cref="CommitSucceeded"/> or <see cref="CommitFailed"/>; until then
    ///     <see cref="KeyGate"/> keeps what is typed.
    /// </summary>
    public event Action<CommitRequest>? CommitRequested;

    /// <summary>
    ///     Esc: the edit was dropped. Put Excel's selection back on the cell if pointing moved it, give
    ///     Excel the keyboard and release the <see cref="KeyGate"/>.
    /// </summary>
    public event Action<SourceCell>? CancelRequested;

    /// <summary>Enter, before the text is read: a handler may finish the text (close open brackets).</summary>
    public event EventHandler? CommitStarting;

    /// <summary>Esc was pressed in the overlay (an edit discarded, or the read-only view left).</summary>
    public event EventHandler? EscapePressed;

    /// <summary>Asked before Esc ends the edit (true: a repeat of a held key): true when Esc closed something else.</summary>
    public Func<bool, bool>? EscapeFirst { get; set; }

    /// <summary>The message in the strip under the editor, or empty.</summary>
    public string Status { get; private set; } = "";

    /// <summary>The message came, went or changed its size.</summary>
    public event Action? MessageMoved;

    /// <summary>Where the message is, in screen pixels; null when there is none.</summary>
    public PixelRect? MessageRect
    {
        get
        {
            if (!_status.IsVisible || _status.ActualHeight <= 0)
                return null;
            var from = _status.PointToScreen(new Point(0, 0));
            var to = _status.PointToScreen(new Point(_status.ActualWidth, _status.ActualHeight));
            return new PixelRect((int)from.X, (int)from.Y, (int)Math.Ceiling(to.X - from.X), (int)Math.Ceiling(to.Y - from.Y));
        }
    }

    /// <summary>A save waits for this formula, and nothing is on its way: said behind every message, whatever keeps it.</summary>
    private bool _isNotSaved;

    /// <summary>A message in the strip under the editor, or null to hide it.</summary>
    public void SetStatus(string? message)
    {
        _statusPasses = false;
        _noticeAt = null;
        Status = message ?? "";
        _status.Text = _isNotSaved && IsEditing ? $"{Status} {SaveHold.NotSaved}".TrimStart() : Status;
        _status.Visibility = _status.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        RequestLayout();
    }

    /// <summary>A message outside an edit, until another cell is shown.</summary>
    public void SetPassingStatus(string message)
    {
        if (IsEditing)
            return;
        if (_noticeAt is not null)
        {
            Tell($"{message} {Status}"); // what has to be acted on stays, with this before it
            return;
        }

        SetStatus(message);
        _statusPasses = true;
        _passesFrom = Environment.TickCount + 1000;
    }

    /// <summary>
    ///     A message the user has to act on, in an edit as well as outside one. There it stays for as long as
    ///     <see cref="Notice" /> says, also on a cell where the bar is hidden.
    /// </summary>
    public void Tell(string message)
    {
        if (_noticeAt is not null && _keysMessage is { } keys && Status.EndsWith(keys, StringComparison.Ordinal) && !message.EndsWith(keys, StringComparison.Ordinal))
            message = $"{message} {keys}"; // both are for the user to know
        SetStatus(message);
        if (IsEditing)
            return;
        _noticeAt = Environment.TickCount;
        FollowNotice();
    }

    private int? _noticeAt;
    private NoticeStrip? _notice;

    /// <summary>Takes the message away once it's no longer due, and shows it under Excel's bar while ours is hidden.</summary>
    private void FollowNotice()
    {
        try
        {
            var isInFront = KeyGate.IsOurs(FormulaBarNative.GetForegroundWindow());
            _noticeAt = Notice.CountsFrom(_noticeAt, isInFront, Environment.TickCount);
            if (_noticeAt is { } at && !Notice.IsDue(at, KeyGate.ExcelActedAt, Environment.TickCount))
                SetStatus(null);
            var bar = _noticeAt is null || !isInFront || IsVisible || !_barThere ? null : FormulaBarNative.RectOf(FormulaBarNative.FindFormulaBar(_xlMain));
            if (bar is not { IsEmpty: false } rect)
            {
                if (_notice?.IsVisible == true)
                    _notice.Hide();
                return;
            }

            _notice ??= new NoticeStrip(new WindowInteropHelper(this).EnsureHandle());
            _notice.ShowUnder(rect, _status.Text, VisualTreeHelper.GetDpi(this).DpiScaleY);
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/notice", ex);
        }
    }

    /// <summary>A save goes through without the formula. Said before it is made: the user can still cancel a Save As.</summary>
    public void TellSavedWithout()
    {
        _isNotSaved = false;
        Tell("This save leaves the formula in the bar out: it isn't in its cell yet.");
    }

    /// <summary>What the strip shows: <see cref="Status" />, and that the workbook isn't saved.</summary>
    internal string ShownStatus => _status.Text;

    /// <summary>The edit goes on, with this message: the keyboard comes back to it.</summary>
    public void GoOnEditing(string message)
    {
        if (!IsEditing || _committing)
            return;
        SetStatus(message);
        Activate();
        Keyboard.Focus(Editor.TextArea);
    }

    /// <summary>A message with a link after it.</summary>
    public void SetStatus(string message, System.Windows.Documents.Inline link)
    {
        SetStatus(message);
        _status.Inlines.Add(link);
        RequestLayout();
    }

    /// <summary>
    ///     Outside editing, gives the keyboard back to Excel (after a click on the read-only overlay
    ///     or a card). Does nothing while editing.
    /// </summary>
    public void ReturnFocusToExcel()
    {
        if (!IsEditing)
            FocusExcel();
    }

    /// <summary>Re-sizes the docked overlay at once (after the text or <see cref="ExtrasPanel"/> changes).</summary>
    public void RequestLayout()
    {
        _lastRect = null;
        if (IsLoaded)
            Poll();
    }

    // ------------------------------------------------------------ any thread (for Excel's thread)

    /// <summary>Any thread: the overlay is editing, or about to (<see cref="Opening" />).</summary>
    public static bool EditingAnyThread => _openingFlag || (_editingFlag && _lastOpening?.IsGivenUp != true);

    /// <summary>
    ///     Excel's thread: F2 or <c>=</c> was taken and <see cref="BeginEdit" /> is on its way. A click on
    ///     the sheet until then is the editor's, not Excel's (<see cref="KeyGate.KeepClick" />).
    /// </summary>
    /// <param name="window">The Excel window the key was typed in, or zero.</param>
    public static void Opening(Opening? opening = null, IntPtr window = default)
    {
        if (opening is not null)
        {
            Interlocked.Exchange(ref _openedIn, window.ToInt64()); // also when it isn't known: never the last edit's
            _beganAt = Environment.TickCount;
        }

        _lastOpening = opening ?? _lastOpening;
        _openingFlag = true;
    }

    /// <summary>Any thread: the Excel window this edit, or the last one, was typed or clicked in; zero when not known.</summary>
    public static IntPtr OpenedInAnyThread => new(Interlocked.Read(ref _openedIn));

    /// <summary>The overlay has the keyboard, or couldn't open.</summary>
    public static void Opened() => _openingFlag = false;

    /// <summary>For the log. Any thread.</summary>
    public static string OpeningState => _lastOpening?.State ?? "none";

    /// <summary>The edit just begun really has the keyboard, or will when the user is back from another program.</summary>
    public bool HasKeyboard =>
        IsEditing && (FormulaBarNative.GetFocus() == new WindowInteropHelper(this).Handle || !KeyGate.IsOurs(FormulaBarNative.GetForegroundWindow()));

    /// <summary>An edit that couldn't have the keyboard: as if it had never begun. Excel's thread takes the keyboard back.</summary>
    public void CancelOpening()
    {
        if (!IsEditing)
            return;
        var source = Source;
        EndEdit();
        ShowCell(source, _shownText, _view);
    }

    /// <summary>Any thread: between <see cref="Opening" /> and <see cref="Opened" />.</summary>
    public static bool OpeningAnyThread => _openingFlag;

    /// <summary>Any thread: the cell being edited (pointing qualifies references against it).</summary>
    public static SourceCell? EditSourceAnyThread => _editSourceFlag;

    /// <summary>Any thread: the overlay's window handle, or zero (for detaching it at shutdown).</summary>
    public static IntPtr HandleAnyThread => new(Interlocked.Read(ref _handleFlag));

    /// <summary>Any thread: the formula is on its way into the cell; Excel may be in its own edit.</summary>
    public static bool CommittingAnyThread => _committingFlag;

    /// <summary>Any thread: the formula is on its way, and not in its cell yet.</summary>
    public static bool GoingInAnyThread => _committingFlag && !_isInFlag;

    /// <summary>Any thread: the edit holds something its cell doesn't.</summary>
    public static bool HasTypedAnyThread => _typedFlag;

    /// <summary>Any thread: when the last edit began, with the key that asked for it.</summary>
    public static int BeganAtAnyThread => _beganAt;

    /// <summary>Any thread: when a formula was last on its way to the cell.</summary>
    public static int EnteredAtAnyThread => _enteredAt;

    /// <summary>Any thread: when it last changed.</summary>
    public static int TypedAtAnyThread => _typedAt;

    /// <summary>Any thread: it is in, though the overlay hasn't heard of it yet.</summary>
    public static void NoteIsIn() => _isInFlag = true;

    /// <summary>Any thread: F2 or = would be taken (the overlay is showing a cell and not editing).</summary>
    public static bool CanTakeKeysAnyThread => _canTakeKeysFlag;

    /// <summary>Any thread: how long ago, in ms, its thread last ran; up to <see cref="AwakeMs" /> or so when it is free.</summary>
    public static int AwakeAgoAnyThread => unchecked(Environment.TickCount - _awakeAt);

    // ------------------------------------------------------------ lifecycle

    /// <summary>Starts following the formula bar of <paramref name="xlMain"/>.</summary>
    public void Start(IntPtr xlMain)
    {
        SetExcelWindow(xlMain);
        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        Interlocked.Exchange(ref _handleFlag, hwnd.ToInt64());
        // For UI Automation scripts: AutomationElement.FromHandle(hwnd). An owned window is listed
        // under its owner (XLMAIN) in the UIA tree, not as a child of the desktop.
        Logger.Info($"FormulaBar: overlay window 0x{hwnd.ToInt64():X} (\"Formula editor\", owner XLMAIN 0x{xlMain.ToInt64():X})");
        ApplyOptions();
        FormulaBarOptions.Changed += OnOptionsChanged;
        Theme.Changed += OnOptionsChanged;
        HwndSource.FromHwnd(hwnd)?.AddHook(OnWindowsColours);
        HwndSource.FromHwnd(hwnd)?.AddHook(OnSystemClose);
        _awakeAt = Environment.TickCount;
        _awake.Start();
        _poll.Start();
        Poll();
    }

    /// <summary>Stops following and closes the window.</summary>
    public void Shutdown()
    {
        FormulaBarOptions.Changed -= OnOptionsChanged;
        Theme.Changed -= OnOptionsChanged;
        _options?.Close();
        _keySheet.Close();
        _notice?.Close();
        _notice = null;
        _noticeAt = null;
        _awake.Stop();
        _poll.Stop();
        _settle.Stop();
        _editingFlag = false;
        _openingFlag = false;
        _canTakeKeysFlag = false;
        _editSourceFlag = null;
        Interlocked.Exchange(ref _handleFlag, 0);
        Close();
    }

    /// <summary>Owns the overlay by <paramref name="xlMain"/> (each workbook window can have its own).</summary>
    public void SetExcelWindow(IntPtr xlMain)
    {
        if (xlMain == IntPtr.Zero || xlMain == _xlMain)
            return;
        _xlMain = xlMain;
        try
        {
            var window = new WindowInteropHelper(this) { Owner = xlMain };
            if (window.Handle != IntPtr.Zero && KeyGate.IsOurs(FormulaBarNative.GetForegroundWindow()))
                FormulaBarNative.Raise(window.Handle); // the new owner has just come in front of it
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/owner", ex);
        }

        _lastRect = null;
    }

    /// <summary>
    ///     Another Excel window came in front while editing (one click on it, as in Excel's own bar,
    ///     does only that): the edit goes on there, and what's typed next is still for it.
    /// </summary>
    public void FollowMidEdit(IntPtr xlMain)
    {
        if (!IsEditing || _committing)
            return;
        SetExcelWindow(xlMain);
        FinishPointing();
    }

    /// <summary>
    ///     Protected View is in front: Excel's own bar shows there. An edit waits, out of sight, for its
    ///     window to come back.
    /// </summary>
    public void StayAway(bool stay)
    {
        if (_stayAway == stay)
            return;
        _stayAway = stay;
        Poll();
    }

    // ------------------------------------------------------------ showing (#22)

    /// <summary>
    ///     Shows a cell's formula read-only, or steps aside for Excel's own bar. Ignored while
    ///     editing: then a new selection is pointing.
    /// </summary>
    public void ShowCell(SourceCell? cell, string text, CellView view)
    {
        if (IsEditing)
            return;
        if (view != _view)
        {
            _view = view;
            UpdateColours();
        }

        var changed = cell != Source || text != _shownText;
        Source = cell;
        _shownText = text;
        if (Editor.Text != text)
        {
            Editor.Document.Text = text;
            Editor.Document.UndoStack.ClearAll();
        }

        Editor.TextArea.ClearSelection();
        Editor.CaretOffset = 0;
        Editor.ScrollToHome();
        // At once: waiting for the next look at the bar would show the last cell's formula on this one.
        if (IsVisible != (IsFloating || view != CellView.Excels))
            Poll();
        else
            StayInFront();
        UpdateFlags();
        if (changed && _statusPasses && Environment.TickCount - _passesFrom >= 0)
            SetStatus(null);
        if (changed)
            SourceChanged?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------ editing (#1)

    /// <summary>
    ///     Enters edit mode: takes the keyboard, and (docked) grows to fit the text.
    ///     <paramref name="initialText"/> replaces the text (a new formula started with <c>=</c>).
    /// </summary>
    /// <param name="opening">Checked again before the keyboard is taken; null: the user asked here, not in Excel.</param>
    public bool BeginEdit(string? initialText, bool caretAtEnd, Opening? opening = null)
    {
        if (Source is null || (!IsEditing && _view == CellView.Spilled && initialText is null))
            return false;
        if (opening is null)
        {
            _lastOpening = null;
            if (!IsEditing)
                Interlocked.Exchange(ref _openedIn, _xlMain.ToInt64()); // clicked: on the bar of this window
        }

        var starting = !IsEditing;
        if (starting)
        {
            if (opening is null)
                _beganAt = Environment.TickCount;
            IsEditing = true;
            UpdateColours();
            _pointed = null;
            _committing = false;
            Editor.IsReadOnly = false;
            _frame.Paint(Border.BorderBrushProperty, nameof(FormulaBarTheme.EditingBorder));
            Editor.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            if (IsFloating)
                Editor.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            UpdateFlags();
            EditStarted?.Invoke(this, EventArgs.Empty);
        }

        StepTimes.Opening.Step("edit begun");
        if (initialText is not null)
        {
            Editor.Document.Text = initialText;
            Editor.Document.UndoStack.ClearAll(); // Ctrl+Z mustn't bring the old formula back
            // A selection left from before shrinks to nothing but still counts as one, and the next
            // character typed would go in behind the caret.
            Editor.TextArea.ClearSelection();
            Pointing?.BeginTyped();
        }

        StepTimes.Opening.Step("text set");
        if (opening?.TakeKeyboard() == false)
            return false;
        FollowFront();
        if (!IsVisible)
        {
            _lastRect = null;
            Poll(); // in its place first
            ShowOverlay();
            FollowFront(); // the first showing takes a while
            StepTimes.Opening.Step("shown");
        }

        Activate();
        StepTimes.Opening.Step("in front");
        Editor.Focus();
        Keyboard.Focus(Editor.TextArea);
        StepTimes.Opening.Step("keyboard");
        if (starting)
        {
            _settle.Stop();
            _settle.Start();
        }

        if (caretAtEnd || initialText is not null)
        {
            Editor.CaretOffset = Editor.Document.TextLength;
            Editor.TextArea.Caret.BringCaretToView();
        }

        RequestLayout();
        StepTimes.Opening.Step("open");
        _waitsForKey = starting;
        _firstKeyCame = false;
        return true;
    }

    /// <summary>
    ///     Types into the editor once, before the user does: the first key and the first drawing of a
    ///     session load code and fonts for a quarter of a second, which the first edit would wait for.
    ///     All in one go, so nothing of it is drawn on the screen.
    /// </summary>
    public void WarmUp(string sample)
    {
        if (IsEditing)
            return;
        var text = Editor.Text;
        try
        {
            _ = InputMethod.Current;
            Editor.IsReadOnly = false;
            foreach (var example in new[] { sample, sample + "+" + string.Concat(Enumerable.Repeat(sample.Substring(1) + "+", 12)) + "1" })
            {
                Editor.Document.Text = example;
                Editor.CaretOffset = example.Length;
                Editor.TextArea.PerformTextInput("(");
                Editor.TextArea.PerformTextInput(")");
                System.Windows.Documents.EditingCommands.Backspace.Execute(null, Editor.TextArea);
                Editor.TextArea.Caret.BringCaretToView();
                UpdateLayout();
            }
        }
        finally
        {
            Editor.IsReadOnly = true;
            Editor.Document.Text = text;
            Editor.Document.UndoStack.ClearAll();
            Editor.CaretOffset = 0;
            Editor.ScrollToHome();
        }
    }

    /// <summary>The write worked: leave edit mode. Excel has the keyboard, and the cell to show comes next.</summary>
    public void CommitSucceeded()
    {
        _view = CellView.Covered; // stays until the next cell is read, so it doesn't blink
        var keys = _keysLater;
        EndEdit();
        if (keys is not null)
            TellOfKeys(keys);
    }

    /// <summary>Excel refused the formula: keep the text and the caret, and say why under it. The caller gives up the keys kept.</summary>
    /// <param name="isNotSaved">A save waited for it.</param>
    public void CommitFailed(string message, bool isNotSaved = false)
    {
        _committing = false;
        var keys = _keysLater;
        _keysLater = null;
        _isNotSaved = isNotSaved;
        UpdateFlags();
        SetStatus(message);
        if (keys is not null)
            TellOfKeys(keys);
        Activate();
        Keyboard.Focus(Editor.TextArea);
    }

    /// <summary>
    ///     Keys or clicks of the user's are gone: said behind what is there already. After an edit, which is when
    ///     a click made during the commit is found not to be ours to make, it stays like any <see cref="Tell" />,
    ///     whatever cell is selected next.
    /// </summary>
    public void TellOfKeys(string message)
    {
        if (_committing)
        {
            _keysLater = message; // the end of the edit takes the status away
            return;
        }

        var before = _keysMessage is { } last && Status.EndsWith(last, StringComparison.Ordinal) ? Status.Substring(0, Status.Length - last.Length).TrimEnd() : Status;
        _keysMessage = message; // the count goes up
        Tell($"{before} {message}".TrimStart()); // in an edit no more than SetStatus
    }

    private string? _keysMessage;
    private string? _keysLater; // told once the formula is in

    /// <summary>The edit is open, and nothing has been typed in it yet.</summary>
    private bool _waitsForKey;
    private bool _firstKeyCame;

    private void NoteFirstKey()
    {
        if (!_waitsForKey)
            return;
        _waitsForKey = false;
        StepTimes.Opening.Step("first key in the text");
        // Loaded comes straight after the drawing.
        Dispatcher.BeginInvoke(new Action(() =>
        {
            StepTimes.Opening.Step("drawn");
            if (StepTimes.Opening.End("first key drawn", over: StepTimes.SlowMs) is { } times)
                KeyGate.Log($"FormulaBar: slow to open: {times}");
        }), DispatcherPriority.Loaded);
    }

    /// <summary>
    ///     Pointing (spec 0023, P3): a selection made on the sheet while editing types its reference
    ///     at the caret (replacing the one pointing typed just before, if the caret is still after
    ///     it). The overlay takes the keyboard back once the mouse button is up.
    /// </summary>
    public void InsertPointedReference(string reference)
    {
        if (!IsEditing || _committing)
            return;
        Pointing?.Settle(); // a key pressed before this click comes first
        if (PointingOverride?.Invoke(reference) == true)
        {
            _refocusFromCellsOnly = false;
            _refocusWhenMouseUp = true;
            RefocusIfMouseUp();
            return;
        }

        // An edit of the reference only, so undo, folds and the scroll position survive. Moving on
        // from a pointed reference is one undo step with it.
        var text = Editor.Text;
        var result = PointingText.Insert(text, Editor.CaretOffset, Editor.SelectionStart, Editor.SelectionLength, _pointed, reference);
        var replaced = text.Length + reference.Length - result.Text.Length;
        var undo = Editor.Document.UndoStack;
        var again = PointedIsLive;
        if (again)
            undo.StartContinuedUndoGroup();
        else
            undo.StartUndoGroup();
        try
        {
            Editor.Document.Replace(result.Inserted.Start, replaced, reference);
        }
        finally
        {
            undo.EndUndoGroup();
        }

        _pointed = result.Inserted;
        Editor.Select(result.Caret, 0);
        Editor.CaretOffset = result.Caret;
        Editor.TextArea.Caret.BringCaretToView();
        Pointing?.OnPointed();
        _refocusFromCellsOnly = false;
        _refocusWhenMouseUp = true;
        RefocusIfMouseUp();
    }

    /// <summary>Arrow keys, F2 and F4 (<see cref="OnSheet.GridPointing" />).</summary>
    internal OnSheet.GridPointing? Pointing { get; set; }

    /// <summary>The caret is right after the reference last pointed at: the next one replaces it.</summary>
    internal bool PointedIsLive =>
        _pointed is { } p && Editor.SelectionLength == 0 && Editor.CaretOffset == p.End && p.End <= Editor.Document.TextLength
        && Editor.Document.GetText(p.Start, p.Text.Length) == p.Text;

    /// <summary>Where the reference being pointed at starts, or -1.</summary>
    internal int PointedStart => PointedIsLive ? _pointed!.Start : -1;

    internal string? PointedText => _pointed?.Text;

    /// <summary>
    ///     A reference that took its time goes where it belongs, before what was typed since. The next
    ///     arrow or F4 still finds the one last pointed at: this one, or one clicked meanwhile.
    /// </summary>
    internal void InsertLateReference(int start, int length, string reference)
    {
        var later = _pointed is { } p && p.Start >= start + length ? p : null;
        Editor.Document.Replace(start, length, reference);
        _pointed = later is null ? new PointedReference(start, reference) : later with { Start = later.Start + reference.Length - length };
    }

    /// <summary>The reference last pointed at is text like any other from now on.</summary>
    internal void ForgetPointed() => _pointed = null;

    /// <summary>
    ///     A colon was typed right after a pointed cell: the next pointing makes a range from that cell,
    ///     replacing both. False when that isn't so.
    /// </summary>
    internal bool TakeColon()
    {
        if (_pointed is not { } p || Editor.SelectionLength > 0 || Editor.CaretOffset != p.End + 1
            || Editor.Document.GetText(p.Start, p.Text.Length + 1) != p.Text + ":"
            || p.Text.IndexOfAny(new[] { ':', ',', '#', '[' }) >= 0)
            return false;
        _pointed = p with { Text = p.Text + ":" };
        return true;
    }

    /// <summary>Enters the formula, then makes the move that asked for it.</summary>
    internal void CommitThenMove()
    {
        if (!KeyGate.KeepsMove())
            Commit(FinishKey.Pointed);
    }

    /// <summary>
    ///     A save in Excel was called off for the edit that began then: enters it. False: that edit has ended.
    /// </summary>
    internal bool CommitForSave(int began)
    {
        if (!IsEditing || _beganAt != began)
            return false;
        CommitAndStay(FinishKey.Stay);
        if (!_committing && IsEditing)
        {
            Activate(); // the save took the keyboard to Excel
            Keyboard.Focus(Editor.TextArea);
        }

        return true;
    }

    internal void CommitAndStay(FinishKey finish)
    {
        if (_committing)
            return;
        _isNotSaved = true; // until the formula is on its way
        if (KeyGate.KeepsMove())
        {
            SetStatus(null);
            return;
        }

        Commit(finish);
        if (!_committing)
            SetStatus(Status); // what keeps it is said already, or it waits for an answer of Excel's
    }

    /// <summary>
    ///     A key that reached Excel's grid mid-edit and isn't text: pressed again here, so a shortcut
    ///     acts on the formula and never on the cells.
    /// </summary>
    public void ForwardPress(int virtualKey)
    {
        if (IsTooLate(virtualKey))
            return;
        Activate();
        Keyboard.Focus(Editor.TextArea);
        if (PresentationSource.FromVisual(Editor.TextArea) is { } source)
            InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount,
                KeyInterop.KeyFromVirtualKey(virtualKey)) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
    }

    /// <summary>
    ///     An Enter or Esc forwarded just before has ended the formula: typed into the old one, the key would vanish,
    ///     and what follows it would end in the cells. Before the keyboard is taken: Excel needs it for its edit.
    /// </summary>
    private bool IsTooLate(int virtualKey)
    {
        if (IsEditing && !_committing)
            return false;
        Undo.KeyGate.LoseKey((ushort)virtualKey);
        return true;
    }

    /// <summary>The pointing gesture ended (mouse up): take the keyboard back.</summary>
    public void FinishPointing()
    {
        if (_committing)
            return;
        _refocusFromCellsOnly = false;
        _refocusWhenMouseUp = true;
        RefocusIfMouseUp();
    }

    /// <summary>A click took the keyboard during a play-back: back, unless the user is in a dialog or the ribbon by then.</summary>
    public void TakeKeyboardBack()
    {
        if (_committing)
            return;
        _refocusFromCellsOnly = _refocusWhenMouseUp = true;
        RefocusIfMouseUp();
    }

    /// <summary>
    ///     An editing key that reached Excel's grid while editing (focus had gone to Excel): the
    ///     overlay takes the keyboard back and applies the key, so Excel never acts on it.
    /// </summary>
    public void ForwardKey(ForwardedKey key, string? text, int virtualKey)
    {
        if (IsTooLate(virtualKey))
            return;
        Activate();
        Keyboard.Focus(Editor.TextArea);
        Pointing?.Settle();
        switch (key)
        {
            case ForwardedKey.Text when !string.IsNullOrEmpty(text):
                Editor.TextArea.PerformTextInput(text!);
                break;
            case ForwardedKey.Backspace:
                System.Windows.Documents.EditingCommands.Backspace.Execute(null, Editor.TextArea);
                break;
            case ForwardedKey.Delete:
                System.Windows.Documents.EditingCommands.Delete.Execute(null, Editor.TextArea);
                break;
            case ForwardedKey.Tab:
                Tab();
                break;
            case ForwardedKey.Enter:
                Commit(FinishKey.Enter);
                break;
            case ForwardedKey.ShiftEnter:
                Commit(FinishKey.ShiftEnter);
                break;
            case ForwardedKey.Escape when EscapeFirst?.Invoke(false) == true:
                break;
            case ForwardedKey.Escape:
                Cancel();
                EscapePressed?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    /// <summary>The last finishing key again (a commit that waited on the names).</summary>
    public void RetryCommit()
    {
        if (IsEditing)
            Commit(_finish, waited: true);
    }

    /// <param name="waited">The key came earlier, and its time counts from then.</param>
    private void Commit(FinishKey finish, bool waited = false)
    {
        if (_committing || Source is null)
            return;
        if (waited)
            StepTimes.Commit.Step("waited");
        else
            StepTimes.Commit.Start();
        if (Pointing?.KeepsWaiting(finish) == true)
            return;
        _finish = finish;
        CommitStarting?.Invoke(this, EventArgs.Empty);
        var text = Editor.Text.Replace("\r\n", "\n").Replace('\r', '\n');
        if (CommitFilter is { } filter)
        {
            if (filter(text) is not { } filtered)
                return;
            text = filtered.Replace("\r\n", "\n").Replace('\r', '\n');
        }

        _enteredAt = Environment.TickCount;
        _isInFlag = false;
        _committing = true;
        _isNotSaved = false;
        _refocusWhenMouseUp = false; // the keyboard is Excel's until the formula is in
        UpdateFlags();
        SetStatus(null);
        // Typed from here on is for the next cell: kept until Excel has the keyboard.
        KeyGate.Hold(entering: finish != FinishKey.Pointed);
        // A cell in a spill holds none of its anchor's text, whatever it shows.
        var unchanged = _view != CellView.Spilled && text == _shownText.Replace("\r\n", "\n").Replace('\r', '\n');
        StepTimes.Commit.Step("text checked");
        CommitRequested?.Invoke(new CommitRequest(text, Source, finish, unchanged));
    }

    /// <summary>The reference an Enter waited for is in: commit now.</summary>
    internal void FinishWaitingCommit(FinishKey finish) => Commit(finish, waited: true);

    private void Cancel()
    {
        var source = Source;
        EndEdit();
        ShowCell(source, _shownText, _view);
        if (source is not null)
        {
            KeyGate.Hold(entering: true);
            // Excel's thread gives the sheet the keyboard. Asked from here as well, at about the same time,
            // Excel's window often came in front of ours.
            CancelRequested?.Invoke(source);
            FocusExcelIfStillHere();
        }
        else
        {
            FocusExcel();
        }
    }

    /// <summary>
    ///     Excel is busy, or couldn't go back to the cell: the keyboard mustn't stay here without an edit. Below
    ///     500 ms, as keys typed after Esc are kept for at least that long. One timer, started again by each Esc:
    ///     an earlier one could ask just as Excel's thread does.
    /// </summary>
    private void FocusExcelIfStillHere()
    {
        if (_stillHere is null)
        {
            _stillHere = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _stillHere.Tick += (_, _) =>
            {
                _stillHere.Stop();
                if (!IsActive || IsEditing || _committing || _menu.IsOpen || Keyboard.FocusedElement is TextBox)
                    return;
                Logger.Info("FormulaBar: 400 ms after Esc the bar still had the keyboard: given to Excel from here");
                FocusExcel();
            };
        }

        _stillHere.Stop();
        _stillHere.Start();
    }

    private DispatcherTimer? _stillHere;

    /// <summary>
    ///     The edit opened on a cell that isn't the active one (a click before the bar had caught up):
    ///     leave it, unless something was typed already; then <see cref="CommitRequested" /> is refused.
    /// </summary>
    public void LeaveWrongCell()
    {
        if (!IsEditing || _committing || Editor.Text != _shownText)
            return;
        EndEdit();
        FocusExcel();
    }

    /// <summary>Tab with no list open: Excel's (write and move right), or two spaces.</summary>
    private void Tab()
    {
        if (FormulaBarOptions.Is(FormulaBarOptions.Tab, "spaces"))
            Editor.TextArea.Selection.ReplaceSelectionWithText("  ");
        else
            Commit(FinishKey.Tab);
    }

    private void EndEdit()
    {
        if (!IsEditing)
            return;
        IsEditing = _isNotSaved = false;
        _keysLater = null;
        _settle.Stop();
        _committing = false;
        _pointed = null;
        _refocusWhenMouseUp = false;
        _editPlace = null;
        UpdateColours();
        Editor.IsReadOnly = true;
        _frame.Paint(Border.BorderBrushProperty, nameof(FormulaBarTheme.ReadOnlyBorder));
        if (!IsFloating)
        {
            Editor.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
            Editor.HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden;
        }

        SetStatus(null);
        _keySheet.Close();
        UpdateFlags();
        RequestLayout();
        EditEnded?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Ctrl+W: close the window, as Excel does.</summary>
    public event Action? CloseRequested;

    private void OnEditorKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;

        if (IsFloatKey(e))
        {
            e.Handled = true;
            ToggleFloating();
            return;
        }

        if (!IsEditing)
        {
            // The floating window, focused but read-only: Enter or F2 starts editing.
            if ((key is Key.Enter or Key.F2) && mods == ModifierKeys.None)
            {
                e.Handled = true;
                BeginEdit(null, caretAtEnd: true);
            }
            else if (key == Key.Escape && mods == ModifierKeys.None)
            {
                e.Handled = true;
                EscapePressed?.Invoke(this, EventArgs.Empty);
                FocusExcel();
            }

            return;
        }

        switch (key)
        {
            case Key.Enter when mods == ModifierKeys.None:
                e.Handled = true;
                Commit(FinishKey.Enter);
                break;
            case Key.Enter when mods == ModifierKeys.Shift:
                // Excel's Shift+Enter: write and move back (up).
                e.Handled = true;
                Commit(FinishKey.ShiftEnter);
                break;
            case Key.Enter when mods == (ModifierKeys.Control | ModifierKeys.Shift):
                e.Handled = true;
                Commit(FinishKey.CtrlShiftEnter);
                break;
            case Key.Enter when mods == ModifierKeys.Control && !FormulaBarOptions.Is(FormulaBarOptions.CtrlEnter, "newline"):
                e.Handled = true;
                Commit(FinishKey.CtrlEnter);
                break;
            case Key.Enter when mods is ModifierKeys.Control or ModifierKeys.Alt:
                e.Handled = true;
                Editor.TextArea.Selection.ReplaceSelectionWithText("\n");
                break;
            case Key.Escape when mods == ModifierKeys.None:
                e.Handled = true;
                if (EscapeFirst?.Invoke(e.IsRepeat) == true)
                    break;
                Cancel();
                EscapePressed?.Invoke(this, EventArgs.Empty);
                break;
            case Key.Tab when mods == ModifierKeys.None:
                e.Handled = true;
                Tab();
                break;
            case Key.Tab when mods == ModifierKeys.Shift:
                e.Handled = true;
                Commit(FinishKey.ShiftTab);
                break;
            case Key.S when mods == ModifierKeys.Control:
                e.Handled = true;
                if (!e.IsRepeat)
                    CommitAndStay(FinishKey.Save);
                break;
            case Key.W when mods == ModifierKeys.Control:
                e.Handled = true;
                if (!e.IsRepeat)
                    CloseRequested?.Invoke();
                break;
        }
    }

    // ------------------------------------------------------------ options

    /// <summary>Where the edited cell is on screen (option <c>place</c> = <c>cell</c>); null: over the bar.</summary>
    public void SetEditPlace(PixelRect? cell)
    {
        _editPlace = cell;
        if (IsEditing)
            RequestLayout();
    }

    /// <summary>Opens the options window, brings it to the front, or closes it when it is the one in front.</summary>
    public void ToggleOptions()
    {
        if (_options is { IsActive: true })
            _options.Close();
        else
            OpenOptions();
    }

    /// <summary>Opens the options window, or brings it to the front. The edit goes on.</summary>
    public void OpenOptions()
    {
        if (_options is null)
        {
            var window = new OptionsWindow(this);
            _options = window;
            var hadKeyboard = false;
            window.Closing += (_, _) => hadKeyboard = window.IsActive;
            window.Closed += (_, _) =>
            {
                _options = null;
                if (!hadKeyboard)
                    return;
                if (IsEditing)
                {
                    Activate();
                    Keyboard.Focus(Editor.TextArea);
                }
                else
                {
                    FocusExcel();
                }
            };
            PlaceOptions(window);
            window.Show();
        }

        _options.Activate();
    }

    /// <summary>The options window goes and comes back with Excel's, whether or not the bar shows there (Protected View).</summary>
    private void ShowOptionsWithExcel()
    {
        var excelShown = FormulaBarNative.IsWindowVisible(_xlMain) && !FormulaBarNative.IsIconic(_xlMain);
        if (_options is not { } window || window.IsVisible == excelShown)
            return;
        window.ShowActivated = false;
        if (excelShown)
            window.Show();
        else
            window.Hide();
    }

    private void PlaceOptions(Window window)
    {
        var bar = IsVisible ? new WindowInteropHelper(this).Handle : FormulaBarNative.FindFormulaBar(_xlMain);
        if (FormulaBarNative.RectOf(bar == IntPtr.Zero ? _xlMain : bar) is not { } under)
            return;
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleY;
        FormulaBarNative.MoveTo(new WindowInteropHelper(window).EnsureHandle(), OverlayGeometry.UnderBar(under,
            OverlayGeometry.ToPixels(window.Width, scale), OverlayGeometry.ToPixels(window.Height, scale),
            OverlayGeometry.ToPixels(8, scale), FormulaBarNative.WorkArea(_xlMain)));
    }

    /// <summary>An option, or Lambda Boss's look (raised on any thread, which doesn't wait).</summary>
    private void OnOptionsChanged() => Dispatcher.BeginInvoke(new Action(ApplyOptions));

    /// <summary>
    ///     Alt+F4 in the bar is for Excel, and the floating bar's own X docks it again. Before, both closed the
    ///     overlay for good, and the text with it.
    /// </summary>
    private IntPtr OnSystemClose(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == FormulaBarNative.WmSysCommand && (wParam.ToInt64() & 0xFFF0) == FormulaBarNative.ScClose)
        {
            handled = true;
            if (IsFloating && !KeyGate.IsDown(CommitKeys.VkMenu))
                ToggleFloating();
            else if (_xlMain != IntPtr.Zero && FormulaBarNative.IsWindowEnabled(_xlMain)) // not past a dialog
                FormulaBarNative.PostMessage(_xlMain, message, wParam, IntPtr.Zero);
        }

        return IntPtr.Zero;
    }

    /// <summary>Windows went light or dark: a look that follows it changes now, not when a dialog next opens.</summary>
    private IntPtr OnWindowsColours(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WmSettingChange && lParam != IntPtr.Zero && Marshal.PtrToStringUni(lParam) == "ImmersiveColorSet")
            Dispatcher.BeginInvoke(new Action(Theme.Refresh));
        return IntPtr.Zero;
    }

    /// <summary>The editor's own colours and font. Text, caret, selection and undo stay as they are.</summary>
    private void DressEditor()
    {
        Editor.FontFamily = FormulaBarTheme.Font;
        Editor.Background = FormulaBarTheme.Background;
        Editor.LineNumbersForeground = FormulaBarTheme.LineNumbers;
        Editor.TextArea.TextView.CurrentLineBackground = FormulaBarTheme.CurrentLine;
        DressSelection(Editor);
        FoldingMargin.SetFoldingMarkerBrush(Editor, FormulaBarTheme.FoldMarker);
        FoldingMargin.SetFoldingMarkerBackgroundBrush(Editor, FormulaBarTheme.Background);
        FoldingMargin.SetSelectedFoldingMarkerBrush(Editor, FormulaBarTheme.FoldMarkerSelected);
        FoldingMargin.SetSelectedFoldingMarkerBackgroundBrush(Editor, FormulaBarTheme.Background);
        FoldingElementGenerator.TextBrush = FormulaBarTheme.FoldMarker;
    }

    internal static void DressSelection(TextEditor editor)
    {
        editor.TextArea.SelectionBrush = FormulaBarTheme.Look.Selection;
        editor.TextArea.SelectionBorder = FormulaBarTheme.Look.SelectionEdge;
        // Selected text keeps its colour. By default commas and the like go white, for Windows' blue.
        editor.TextArea.SelectionForeground = null;
    }

    private static void DressButton(Button button) => FormulaBarTheme.Attach(button
        .Paint(ForegroundProperty, nameof(FormulaBarTheme.ButtonForeground))
        .Paint(FontSizeProperty, nameof(FormulaBarTheme.SmallFontSize)), controls: true);

    /// <summary>Applies the options this window draws; the others are read where they are used.</summary>
    private void ApplyOptions()
    {
        FormulaBarTheme.Use(BarLook.For(Theme.Options, FormulaBarOptions.Is(FormulaBarOptions.Look, "lambda-boss")));
        DressEditor();
        Editor.FontSize = int.Parse(FormulaBarOptions.Get(FormulaBarOptions.FontSize),
            System.Globalization.CultureInfo.InvariantCulture) * 96.0 / 72.0 * FormulaBarTheme.Look.TextScale;
        Editor.WordWrap = FormulaBarOptions.IsOn(FormulaBarOptions.Wrap);
        Editor.Options.HighlightCurrentLine = FormulaBarOptions.IsOn(FormulaBarOptions.CurrentLine);
        UpdateLineNumbers();
        UpdateColours();
        // Only when this option changed: Ctrl+Shift+D may have floated or docked it since.
        var place = FormulaBarOptions.Get(FormulaBarOptions.Place);
        if (place != _place)
        {
            _place = place;
            if (place == "floating" != IsFloating)
                ToggleFloating();
            if (place != "cell")
                _editPlace = null;
        }

        OptionsApplied?.Invoke(this, EventArgs.Empty);
        RequestLayout();
    }

    private void UpdateLineNumbers()
    {
        var show = FormulaBarOptions.Get(FormulaBarOptions.LineNumbers) switch
        {
            "on" => true,
            "multi" => Editor.Document.LineCount > 1,
            _ => false
        };
        if (Editor.ShowLineNumbers != show)
            Editor.ShowLineNumbers = show;
    }

    /// <summary>Another cell's formula in grey; else the syntax colours, when wanted.</summary>
    private void UpdateColours()
    {
        var spilled = !IsEditing && _view == CellView.Spilled;
        Editor.Foreground = spilled ? FormulaBarTheme.SpilledForeground : FormulaBarTheme.Foreground;
        _colorizer.Enabled = !spilled;
        Editor.TextArea.TextView.Redraw();
        Editor.TextArea.TextView.InvalidateLayer(_brackets.Layer);
    }

    private ContextMenu BuildMenu()
    {
        var menu = FormulaBarTheme.Attach(new ContextMenu(), controls: true);
        foreach (var command in new[] { ApplicationCommands.Cut, ApplicationCommands.Copy, ApplicationCommands.Paste })
            menu.Items.Add(new MenuItem { Command = command, CommandTarget = Editor.TextArea });
        menu.Items.Add(new Separator());
        var options = new MenuItem { Header = "Formula bar options\u2026", InputGestureText = "Ctrl+," };
        options.Click += (_, _) => OpenOptions();
        menu.Items.Add(options);
        menu.Closed += (_, _) =>
        {
            if (!IsEditing && _options is not { IsActive: true })
                FocusExcel();
        };
        return menu;
    }

    private static bool IsFloatKey(KeyEventArgs e) =>
        (e.Key == Key.System ? e.SystemKey : e.Key) == Key.D
        && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift);

    private void FocusExcel()
    {
        if (_xlMain != IntPtr.Zero)
            FormulaBarNative.SetForegroundWindow(_xlMain);
        StayInFront();
    }

    private void RefocusIfMouseUp()
    {
        if (!_refocusWhenMouseUp || !IsEditing || _committing)
            return; // while the formula is being written, Excel needs the keyboard
        if (IsMouseDown())
            return; // still dragging a range on the sheet: taking focus now would end Excel's drag
        if (!MayTakeKeyboard(KeyGate.IsInWindowOfAddIn, () => KeyGate.IsInCells, ref _refocusFromCellsOnly))
            return; // looked at again with the next poll
        if (_refocusFromCellsOnly)
            FollowFront();
        _refocusWhenMouseUp = _refocusFromCellsOnly = false;
        Activate();
        Keyboard.Focus(Editor.TextArea);
    }

    /// <summary>
    ///     The popup, Gather and the like keep the keyboard, and so does the small window that has it until
    ///     they are up. After one of them it comes back only from the cells: the user can have gone on to a dialog.
    /// </summary>
    internal static bool MayTakeKeyboard(bool inWindowOfAddIn, Func<bool> isInCells, ref bool fromCellsOnly)
    {
        if (inWindowOfAddIn)
            fromCellsOnly = true;
        return !inWindowOfAddIn && (!fromCellsOnly || isInCells());
    }

    /// <summary>The user can have gone to another workbook: the overlay comes in front of that one, not of ours with ours.</summary>
    private void FollowFront()
    {
        var front = FormulaBarNative.GetForegroundWindow();
        if (front == _xlMain || !KeyGate.IsOurs(front) || FormulaBarNative.ClassOf(front) != FormulaBarNative.ExcelMainClass)
            return;
        Logger.Info("FormulaBar: another workbook is in front: the editor opens there");
        SetExcelWindow(front);
    }

    private static bool IsMouseDown() =>
        (GetAsyncKeyState(VkLButton) & 0x8000) != 0 || (GetAsyncKeyState(VkRButton) & 0x8000) != 0;

    private void NoteClick(DependencyObject? on)
    {
        _returnAfterClick = !IsEditing;
        _clickedBox = false;
        for (; on is not null && !_clickedBox; on = on is Visual ? VisualTreeHelper.GetParent(on) : LogicalTreeHelper.GetParent(on))
            _clickedBox = on is TextBox;
    }

    /// <summary>
    ///     A click outside an edit never keeps the keyboard: keys belong to the sheet. Except one in
    ///     a box to type in (the debugger's), which gives it back itself. What has the focus doesn't
    ///     tell: coming back to the window, that is the box used last, wherever the click was.
    /// </summary>
    private void ReturnKeyboardAfterClick()
    {
        if (!_returnAfterClick || IsMouseDown())
            return;
        _returnAfterClick = false;
        if (!IsEditing && IsActive && !_clickedBox && !_menu.IsOpen)
            FocusExcel();
    }

    private void UpdateBrackets()
    {
        _brackets.SetMatch(BracketMatcher.At(Editor.Text, Editor.CaretOffset));
        Editor.TextArea.TextView.InvalidateLayer(_brackets.Layer);
    }

    private void NoteTyped() => _typedFlag = IsEditing && Editor.Text is var text && text != _shownText && text.Trim() != "=";

    private void UpdateFlags()
    {
        _editingFlag = IsEditing;
        _editSourceFlag = IsEditing ? Source : null;
        _committingFlag = IsEditing && _committing;
        NoteTyped();
        // Hidden for a cell that is Excel's, or for Excel's own edit, it can still open: the key hook sees for
        // itself that the edit is over.
        _canTakeKeysFlag = !IsEditing && Source is not null && _barThere;
    }

    // ------------------------------------------------------------ following the bar

    private void Poll()
    {
        FollowBar();
        FollowNotice();
    }

    private void FollowBar()
    {
        try
        {
            RefocusIfMouseUp();
            ReturnKeyboardAfterClick(); // the button came up outside the window, or moved it

            // The workbook window in front is the one to follow (Ctrl+N books have their own XLMAIN).
            var front = FormulaBarNative.ForegroundExcelMain();
            if (front != IntPtr.Zero)
                SetExcelWindow(front);

            if (_xlMain == IntPtr.Zero || !FormulaBarNative.IsWindow(_xlMain))
            {
                _xlMain = IntPtr.Zero;
                HideByPoll();
                return;
            }

            var excelShown = !_stayAway && FormulaBarNative.IsWindowVisible(_xlMain) && !FormulaBarNative.IsIconic(_xlMain);
            ShowOptionsWithExcel();
            if (IsFloating)
            {
                _barThere = excelShown;
                if (excelShown)
                    ShowOverlay();
                else
                    HideByPoll();
                return;
            }

            var bar = FormulaBarNative.FindFormulaBar(_xlMain);
            var rect = bar != IntPtr.Zero && FormulaBarNative.IsWindowVisible(bar) ? FormulaBarNative.RectOf(bar) : null;
            // Excel editing a cell itself (a double-click, a typed constant): show its own edit line.
            var excelEditing = !IsEditing && FormulaBarKeyHook.ExcelEditingAnyThread;
            _barThere = excelShown && rect is { IsEmpty: false };
            if (!_barThere || excelEditing || rect is not { } barRect || (!IsEditing && _view == CellView.Excels))
            {
                HideByPoll();
                return;
            }

            // Place it first, then show it, so it never flashes at a default spot.
            var hwnd = new WindowInteropHelper(this).EnsureHandle();
            var scale = VisualTreeHelper.GetDpi(this).DpiScaleY;
            var grow = IsEditing || HasExtras() || Editor.FontSize > FormulaBarTheme.FontSize;
            if (IsEditing && _editPlace is { IsEmpty: false } cell && FormulaBarNative.RectOf(_xlMain) is { } excel)
                barRect = OverlayGeometry.AtCell(cell, OverlayGeometry.ToPixels(TextWidthDips(), scale), excel.Left, excel.Right);
            var target = OverlayGeometry.Docked(barRect, ContentHeightDips(), scale, grow, FormulaBarNative.WorkAreaBottom(hwnd));
            if (_lastRect != target)
            {
                _lastRect = target;
                FormulaBarNative.MoveTo(hwnd, target);
            }

            ShowOverlay();
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/poll", ex);
        }
    }

    private bool HasExtras() => ExtrasPanel.Children.OfType<UIElement>().Any(c => c.Visibility == Visibility.Visible);

    /// <summary>The height the docked overlay wants, in DIPs: the text's lines plus the panels under it.</summary>
    private double ContentHeightDips()
    {
        var lineHeight = Editor.TextArea.TextView.DefaultLineHeight;
        if (double.IsNaN(lineHeight) || lineHeight <= 0)
            lineHeight = FormulaBarTheme.FontSize * 1.3;

        var extra = ChromeDips;
        var width = Math.Max(50, ActualWidth);
        foreach (UIElement panel in new UIElement[] { ExtrasPanel, _status })
        {
            if (panel.Visibility != Visibility.Visible)
                continue;
            panel.Measure(new Size(width, double.PositiveInfinity));
            extra += panel.DesiredSize.Height;
        }

        _rowsShown = IsEditing ? VisibleRowCount() : 1;
        return OverlayGeometry.ContentHeight(_rowsShown, lineHeight, extra);
    }

    /// <summary>Room for the longest line, the line numbers and the buttons, in DIPs.</summary>
    private double TextWidthDips()
    {
        var longest = Editor.Document.Lines.Max(l => l.Length);
        return Math.Max(FormulaBarTheme.CellEditMinWidth, (longest + 4) * Editor.TextArea.TextView.WideSpaceWidth + 90);
    }

    /// <summary>The rows the text takes: its lines, a wrapped one as many as it fills, less those folded away.</summary>
    private int VisibleRowCount()
    {
        var view = Editor.TextArea.TextView;
        return OverlayGeometry.Rows(Editor.Document.LineCount, view.DocumentHeight, view.DefaultLineHeight, Editor.WordWrap);
    }

    private void ShowOverlay()
    {
        if (!IsVisible)
        {
            new WindowInteropHelper(this).EnsureHandle();
            Show();
        }

        StayInFront();
        UpdateFlags();
    }

    /// <summary>
    ///     Excel's window can come in front of ours, though it owns it, when two threads bring it to the front at
    ///     about the same time: Excel's own bar covered ours then, and the options window was gone.
    /// </summary>
    private void StayInFront()
    {
        if (!IsVisible || _xlMain == IntPtr.Zero || !FormulaBarNative.IsWindow(_xlMain))
            return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (FormulaBarNative.IsBehind(hwnd, _xlMain))
            FormulaBarNative.PutInFrontOf(hwnd, _xlMain);
    }

    private void HideByPoll()
    {
        if (IsVisible)
            Hide();
        _lastRect = null;
        UpdateFlags();
    }

    // ------------------------------------------------------------ float / dock (#19)

    /// <summary>Switches between docked over the bar and a free, resizable tool window.</summary>
    public void ToggleFloating()
    {
        if (!IsFloating)
        {
            var start = _floatingRect ?? new Rect(Left, Top + Math.Max(ActualHeight, 24) + 8, Math.Min(Math.Max(ActualWidth, 400), 900), 240);
            IsFloating = true;
            WindowStyle = WindowStyle.ToolWindow;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            Left = start.Left;
            Top = start.Top;
            Width = start.Width;
            Height = start.Height;
            Editor.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            Editor.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            _floatButton.ToolTip = "Dock the formula editor over the formula bar (Ctrl+Shift+D)";
            _floatingRect = start;
        }
        else
        {
            RememberFloatingRect();
            IsFloating = false;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            if (!IsEditing)
            {
                Editor.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
                Editor.HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden;
            }

            _floatButton.ToolTip = "Float or dock the formula editor (Ctrl+Shift+D)";
            _lastRect = null;
            Poll();
        }

        if (IsEditing)
            Keyboard.Focus(Editor.TextArea);
    }

    private void RememberFloatingRect()
    {
        if (IsFloating && IsVisible && WindowState == WindowState.Normal && ActualWidth > 0)
            _floatingRect = new Rect(Left, Top, ActualWidth, ActualHeight);
    }

    private const int VkLButton = 0x01;
    private const int VkRButton = 0x02;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);
}
