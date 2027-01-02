using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Threading;

using ExcelDna.Integration;

using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;

using LambdaBoss.Common;
using LambdaBoss.FormulaBar.Editor;
using LambdaBoss.FormulaBar.Options;

namespace LambdaBoss.FormulaBar.Assist;

/// <summary>
///     Help while typing in the formula bar overlay (spec 0023, #543): the completion list (option
///     <c>autocomplete</c>), the argument tip and grey argument names (<c>hints</c>), red markers for
///     missing and extra arguments (<c>problems</c>), and closing open brackets on Enter. Runs on the
///     overlay's WPF thread; the workbook's names are read on Excel's thread when editing starts and
///     posted back.
///     <para>
///         <b>Typing always wins.</b> A key only changes the text; the list, the tip and the markers are
///         worked out in one pass once it's drawn (<see cref="SchedulePass"/>), and nothing typed is
///         ever held back or replaced: only Tab (and Enter, option <c>accept</c>) accepts from the list.
///         The list and the tip are windows that never take the keyboard (<see cref="FloatingPanel" />). Tab, Enter and the arrows first
///         run a pass that's waiting, so they act on what was typed, not on an older list.
///     </para>
/// </summary>
internal sealed class FormulaBarAssist
{
    /// <summary>The pause before the list opens with <c>autocomplete</c> on <c>pause</c>.</summary>
    private static readonly TimeSpan OpenDelay = TimeSpan.FromMilliseconds(250);

    /// <summary>The pause before the red markers show with <c>problems</c> on <c>pause</c>, and after an Enter that was refused.</summary>
    private static readonly TimeSpan ProblemDelay = TimeSpan.FromMilliseconds(700);

    /// <summary>Names read for the same workbook less than this ago aren't read again.</summary>
    private static readonly TimeSpan NamesReuse = TimeSpan.FromSeconds(3);

    /// <summary>How long the count of the workbook's functions is kept.</summary>
    private static readonly TimeSpan UsageReuse = TimeSpan.FromMinutes(3);

    private readonly FormulaBarOverlay _overlay;
    private readonly TextEditor _editor;
    private readonly HintGenerator _ghosts = new(HintStyle.Ghost);
    private readonly HintGenerator _problems = new(HintStyle.Problem);
    private readonly Dispatcher _dispatcher;
    private readonly PopupSurface _surface;
    private readonly CompletionPopup _list;
    private readonly ArgumentTipPopup _tip;
    private readonly DispatcherTimer _openTimer;
    private readonly DispatcherTimer _problemTimer;
    private readonly KeyTrace? _trace;

    // The workbook's names, and what's built from them.
    private AssistCatalog _catalog = NewCatalog(AssistNames.Empty);
    private CompletionSource _source;
    private SourceCell? _namesFor;
    private DateTime _namesUtc;
    private int _libraryCount;
    private string? _usageFor;
    private DateTime _usageUtc;

    // The text's scan, kept until the text changes.
    private FormulaScan _scan = FormulaScan.Scan("");

    private bool _passPending;
    private bool _typed;          // the text changed by typing since the last pass
    private bool _openNow;        // the next pass opens the list whatever the option (Ctrl+Space, the pause is up)
    private bool _moved;          // the user moved the list's selection
    private CompletionSpot? _spot; // what the open list completes
    private string _spotText = "";
    private (int Start, int Length)? _closedAt; // Esc, or an accept: don't open again for this word
    private int _afterBracket = -1; // the caret after a column's ] that accepting wrote: typing ] there is done already
    private ScannedCall? _tipCall;
    private bool _showProblems;
    private bool _checkAll;
    private bool _fixingCaret;
    private bool _rightKey;
    private bool _tabCompletes;

    private FormulaBarAssist(FormulaBarOverlay overlay)
    {
        _overlay = overlay;
        _editor = overlay.Editor;
        _dispatcher = overlay.Dispatcher;
        _source = new CompletionSource(_catalog);
        _surface = new PopupSurface(_editor.TextArea);
        _list = new CompletionPopup();
        _list.Clicked += item =>
        {
            Accept(item);
            Keyboard.Focus(_editor.TextArea);
        };
        _tip = new ArgumentTipPopup();
        _tip.ArgumentClicked += SelectArgument;
        _trace = KeyTrace.Attach(overlay);

        void CreatePanels()
        {
            var owner = new System.Windows.Interop.WindowInteropHelper(overlay).Handle;
            if (owner == IntPtr.Zero)
                return;
            _list.Panel.Create(owner);
            _tip.Panel.Create(owner);
        }

        CreatePanels();
        overlay.SourceInitialized += (_, _) => CreatePanels();
        // Another display scaling (changed in Windows, or the overlay is on another screen now): a panel
        // waiting off the screen keeps the old one until it's first shown, and the keys typed at that
        // moment were lost. So make them again now.
        var remaking = false;
        void RemakePanels()
        {
            if (remaking)
                return;
            remaking = true;
            _dispatcher.BeginInvoke(new Action(() =>
            {
                remaking = false;
                HidePopups();
                _list.Panel.Destroy();
                _tip.Panel.Destroy();
                CreatePanels();
                SchedulePass();
            }));
        }

        overlay.DpiChanged += (_, _) => RemakePanels();
        overlay.MessageMoved += () =>
        {
            if (!_passPending && _overlay.IsEditing)
                PlacePopups();
        };
        _list.Panel.ScreensChanged += RemakePanels;

        _openTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = OpenDelay };
        _openTimer.Tick += (_, _) =>
        {
            _openTimer.Stop();
            _openNow = true;
            SchedulePass();
        };
        _problemTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = ProblemDelay };
        _problemTimer.Tick += (_, _) =>
        {
            _problemTimer.Stop();
            _showProblems = true;
            SchedulePass();
        };

        var view = _editor.TextArea.TextView;
        view.ElementGenerators.Add(_ghosts);
        view.ElementGenerators.Add(_problems);

        // Until the pass, the hints move with the text: what's typed at one goes before it.
        _editor.Document.Changed += (_, e) => OnDocumentChanged(e);
        _editor.TextChanged += (_, _) => SchedulePass();
        _editor.TextArea.Caret.PositionChanged += (_, _) => OnCaretMoved();
        // On the editor, so it runs before the overlay's own keys (on the text area): an accepting Enter
        // mustn't also commit.
        _editor.PreviewKeyDown += OnPreviewKeyDown;
        _editor.TextArea.TextEntering += (_, e) =>
        {
            if (string.IsNullOrEmpty(e.Text))
                return;
            _typed = true;
            if (e.Text == "]" && _editor.SelectionLength == 0 && _editor.CaretOffset == _afterBracket)
                e.Handled = true;
            _afterBracket = -1;
        };
        overlay.EditStarted += (_, _) => OnEditStarted();
        overlay.EditSettled += (_, _) => ReadNamesIfOld();
        overlay.EditEnded += (_, _) => OnEditEnded();
        overlay.CommitStarting += (_, _) => CloseOpenBrackets();
        overlay.Deactivated += (_, _) => HidePopups();
        overlay.Activated += (_, _) => SchedulePass();
        overlay.LocationChanged += (_, _) => SchedulePass();
        overlay.SizeChanged += (_, _) => SchedulePass();
        // The rename box, or anything else in the window, has the keyboard.
        _editor.TextArea.LostKeyboardFocus += (_, _) => HidePopups();
        _editor.TextArea.GotKeyboardFocus += (_, _) => SchedulePass();

        // An option or the look: the hints are drawn again, and the list and the tip placed again at their new size.
        overlay.OptionsApplied += (_, _) =>
        {
            view.Redraw();
            SchedulePass();
        };
        overlay.Closed += (_, _) =>
        {
            _list.Panel.Destroy();
            _tip.Panel.Destroy();
        };
    }

    /// <summary>Adds the assistance to an overlay. Window thread.</summary>
    public static FormulaBarAssist Attach(FormulaBarOverlay overlay) => new(overlay);

    /// <summary>
    ///     Works out and lays out the list, the tip and the hints once, off the screen, before the first
    ///     edit needs them (see <see cref="FormulaBarOverlay.WarmUp" />).
    /// </summary>
    public void WarmUp(string sample)
    {
        if (_overlay.IsEditing)
            return;
        var open = sample.LastIndexOf('(') + 1;
        foreach (var text in new[] { sample.Substring(0, open), sample.Substring(0, open) + "S" })
        {
            var scan = FormulaScan.Scan(text);
            if (CompletionSpots.At(scan, text.Length, _catalog, _source.AnyStartsWith, true) is { } spot)
                _list.Show(_source.Match(scan, spot), keep: false);
            if (ArgumentTip.At(scan, text.Length, _catalog) is { } tip)
                _tip.Show(tip);
            ArgumentHints.Ghosts(scan, text.Length, _catalog);
            ArgumentHints.Problems(scan, text.Length, _catalog, true);
            _list.Panel.Measure();
            _list.Panel.Child.UpdateLayout();
            _tip.Panel.Measure();
            _tip.Panel.Child.UpdateLayout();
        }

        _tip.Close();
        _list.Close();
    }

    /// <summary>The names and signatures of the workbook being edited.</summary>
    public AssistCatalog Catalog => _catalog;

    /// <summary>
    ///     Accepts at every occurrence Ctrl+D is editing: given the edit for the word so many characters
    ///     further on, true when it did. Null or false: only the word at the caret.
    /// </summary>
    public Func<Func<int, CompletionEdit>, bool>? AcceptLinked { get; set; }

    private static AssistCatalog NewCatalog(AssistNames names) =>
        new(names, LambdaHints.Catalog.TryGetDoc, () => LambdaHints.Catalog.Names());

    // ------------------------------------------------------------ the pass after a key

    /// <summary>
    ///     Works out the list, the tip and the hints once what was typed is drawn: Background comes
    ///     after rendering and after keys already waiting, and keys typed meanwhile share one pass.
    /// </summary>
    private void SchedulePass()
    {
        if (_passPending || !_overlay.IsEditing)
            return;
        _passPending = true;
        _dispatcher.BeginInvoke(new Action(() =>
        {
            if (_passPending)
                Pass();
        }), DispatcherPriority.Background);
    }

    private void Pass()
    {
        _passPending = false;
        var from = KeyTrace.Now;
        try
        {
            if (!_overlay.IsEditing)
            {
                HidePopups();
                SetHints(Array.Empty<InlineHint>(), Array.Empty<InlineHint>());
                return;
            }

            var text = _editor.Text;
            if (!ReferenceEquals(text, _scan.Text) && text != _scan.Text)
                _scan = FormulaScan.Scan(text);
            if (_libraryCount != LambdaHints.Catalog.Count)
                UseNames(_catalog.Workbook); // the library arrived meanwhile
            var caret = _editor.CaretOffset;

            UpdateList(text, caret);
            UpdateTip(caret);
            PlacePopups();
            UpdateHints(caret);
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/assist", ex);
            HidePopups();
        }
        finally
        {
            _typed = false;
            _openNow = false;
            _trace?.Pass(from);
        }
    }

    /// <summary>A key is about to use the list: bring it up to date with the text first.</summary>
    private void CatchUp()
    {
        if (_passPending)
            Pass();
    }

    private void HidePopups()
    {
        CloseList();
        _tip.Close();
        _tipCall = null;
    }

    private void OnEditStarted()
    {
        _checkAll = false;
        _showProblems = false;
        _typed = false;
        _closedAt = null;
        // Another workbook's names don't belong here; this one's last ones do, until they're read again.
        if (_overlay.Source is { } source && _namesFor?.Workbook != source.Workbook)
            UseNames(AssistNames.Empty);
        SchedulePass();
    }

    private void ReadNamesIfOld()
    {
        if (_overlay.Source is { } source && (_namesFor != source || DateTime.UtcNow - _namesUtc > NamesReuse))
            CaptureNames(source);
    }

    private void OnEditEnded()
    {
        _problemTimer.Stop();
        _passPending = false;
        HidePopups();
        SetHints(Array.Empty<InlineHint>(), Array.Empty<InlineHint>());
    }

    // ------------------------------------------------------------ the list (#24)

    private void UpdateList(string text, int caret)
    {
        var mode = FormulaBarOptions.Get(FormulaBarOptions.Autocomplete);
        if (mode == "off" || !_editor.TextArea.IsKeyboardFocused || _editor.SelectionLength > 0)
        {
            CloseList();
            return;
        }

        var open = _spot is not null;
        // The caret moved without typing: the list belongs to the word that was being typed.
        if (open && !_typed && !_openNow && (text != _spotText || _spot is null || caret != _spot.End))
        {
            CloseList();
            return;
        }

        if (!_typed && !_openNow)
            return;

        var spot = CompletionSpots.At(_scan, caret, _catalog, _source.AnyStartsWith,
            FormulaBarOptions.IsOn(FormulaBarOptions.Chaining));
        if (spot is null)
        {
            CloseList();
            return;
        }

        if (_closedAt is { } closed && !_openNow)
        {
            if (spot.Start == closed.Start && spot.Typed.Length >= closed.Length && spot.Typed.Length > 0)
                return;
            _closedAt = null;
        }

        var items = _source.Match(_scan, spot);
        var wanted = _openNow
            ? items.Count > 0
            : CompletionSource.OpensByItself(spot, items) && (open || mode == "instant");
        if (!wanted)
        {
            CloseList();
            if (mode == "pause" && CompletionSource.OpensByItself(spot, items))
                _openTimer.Start();
            return;
        }

        _openTimer.Stop();
        var sameWord = open && _spot?.Start == spot.Start && _spot.Kind == spot.Kind;
        if (!sameWord)
            _moved = false;
        _spot = spot;
        _spotText = text;
        _moved = _list.Show(items, keep: sameWord && _moved); // a pick that has left the list is no pick
    }

    private void CloseList()
    {
        _openTimer.Stop();
        _moved = false;
        _spot = null;
        _list.Close();
    }

    /// <summary>Puts <paramref name="item" /> in place of the word the list is for.</summary>
    private void Accept(CompletionItem item)
    {
        if (_spot is not { } spot)
            return;
        CloseList();
        var text = _editor.Text;
        var caret = _editor.CaretOffset;
        var brackets = FormulaBarOptions.IsOn(FormulaBarOptions.AutoBrackets);
        // The same word further on by `by` characters (Ctrl+D: each occurrence gets its own brackets).
        CompletionEdit At(int by) => CompletionSource.Accept(text, caret + by,
            spot with { Start = spot.Start + by, WordEnd = spot.WordEnd + by }, item, brackets);
        var edit = At(0);
        if (AcceptLinked?.Invoke(At) != true)
        {
            var document = _editor.Document;
            document.BeginUpdate();
            try
            {
                if (document.GetText(edit.Start, edit.Length) != edit.Insert)
                    document.Replace(edit.Start, edit.Length, edit.Insert);
                _editor.CaretOffset = Math.Min(document.TextLength, edit.Caret);
            }
            finally
            {
                document.EndUpdate();
            }
        }

        _editor.TextArea.Caret.BringCaretToView();
        // What comes next may have a list of its own (a function's first argument, a column after @),
        // but the word just put in doesn't need one.
        _closedAt = (_editor.CaretOffset - (edit.Caret - edit.Start), 1);
        _afterBracket = edit.ClosesTable ? _editor.CaretOffset : -1;
        _typed = true;
        SchedulePass();
    }

    // ------------------------------------------------------------ the argument tip

    private void UpdateTip(int caret)
    {
        var tip = FormulaBarOptions.Get(FormulaBarOptions.Hints) is "tip" or "both" && _editor.TextArea.IsKeyboardFocused
            ? ArgumentTip.At(_scan, caret, _catalog)
            : null;
        _tipCall = tip?.Call;
        if (tip is null)
            _tip.Close();
        else
            _tip.Show(tip);
    }

    private void SelectArgument(int index)
    {
        if (_tipCall is not { } call || index >= call.Arguments.Count || _passPending)
            return;
        var a = call.Arguments[index];
        var text = _editor.Text;
        var start = a.Start;
        while (start < a.End && char.IsWhiteSpace(text[start]))
            start++;
        _editor.Select(start, Math.Max(0, a.End - start));
        Keyboard.Focus(_editor.TextArea);
    }

    private void PlacePopups()
    {
        var tip = _tipCall is not null;
        var list = _spot is not null;
        if (!tip && !list)
            return;
        var message = _overlay.MessageRect;
        if (_surface.Place(tip ? _tip.Panel : null, _tipCall?.NameStart ?? 0, list ? _list.Panel : null, _spot?.Start ?? 0, message))
            return;
        // No room beside the message: closed until the next key. A list that isn't seen mustn't take keys either,
        // except the Tab that is completing the word right now.
        if (_tabCompletes)
            _list.Close();
        else if (list) // with only the hint it would also stop the pause that a quick Tab completes in
            CloseList();
        if (tip && !_surface.Place(_tip.Panel, _tipCall?.NameStart ?? 0, null, 0, message))
        {
            _tip.Close();
            _tipCall = null;
        }
    }

    // ------------------------------------------------------------ grey names and red markers (#3, #12)

    private void UpdateHints(int caret)
    {
        var ghosts = FormulaBarOptions.Get(FormulaBarOptions.Hints) is "ghost" or "both"
            ? ArgumentHints.Ghosts(_scan, caret, _catalog)
            : Array.Empty<InlineHint>();
        IReadOnlyList<InlineHint> problems = Array.Empty<InlineHint>();
        switch (FormulaBarOptions.Get(FormulaBarOptions.Problems))
        {
            case "live":
            case "pause" when _showProblems:
                problems = ArgumentHints.Problems(_scan, caret, _catalog, _checkAll);
                break;
            case "pause":
                _problemTimer.Start();
                break;
        }

        SetHints(ghosts, problems);
    }

    private void SetHints(IReadOnlyList<InlineHint> ghosts, IReadOnlyList<InlineHint> problems)
    {
        var before = _ghosts.Offsets.Concat(_problems.Offsets).ToList();
        var changed = _ghosts.SetHints(ghosts);
        changed |= _problems.SetHints(problems);
        if (!changed)
            return;
        RedrawAt(before.Concat(_ghosts.Offsets).Concat(_problems.Offsets));
        FixCaretAtHint(stepRight: false);
    }

    /// <summary>Redraws only the lines the hints are on.</summary>
    private void RedrawAt(IEnumerable<int> offsets)
    {
        var document = _editor.Document;
        foreach (var line in offsets.Where(o => o <= document.TextLength).Select(o => document.GetLineByOffset(o)).Distinct())
            _editor.TextArea.TextView.Redraw(line.Offset, line.Length);
    }

    private void OnDocumentChanged(DocumentChangeEventArgs e)
    {
        if (!_overlay.IsEditing)
            return;
        // Markers wait for the next pause again.
        _checkAll = false;
        _showProblems = false;
        _afterBracket = -1;
        _problemTimer.Stop();
        _openTimer.Stop();
        try
        {
            int Moved(int offset) => e.GetNewOffset(offset, AnchorMovementType.AfterInsertion);
            var lines = _ghosts.Offsets.Concat(_problems.Offsets).Any();
            _ghosts.Shift(Moved);
            _problems.Shift(Moved);
            if (lines)
                RedrawAt(_ghosts.Offsets.Concat(_problems.Offsets));
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/assist shift hints", ex);
        }
    }

    private void OnCaretMoved()
    {
        if (_fixingCaret)
            return;
        var stepRight = _rightKey;
        _rightKey = false;
        try
        {
            FixCaretAtHint(stepRight);
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/assist caret", ex);
        }

        SchedulePass();
    }

    /// <summary>
    ///     The caret never rests after a hint: the Right key onto a hint's far side steps over the
    ///     next character instead (<paramref name="stepRight"/>), and any other landing there (End, a
    ///     click on the hint) goes to the hint's near side, where the typed text ends.
    /// </summary>
    private void FixCaretAtHint(bool stepRight)
    {
        var caret = _editor.TextArea.Caret;
        var offset = caret.Offset;
        if (!_ghosts.HasHintAt(offset) && !_problems.HasHintAt(offset))
            return;
        var document = _editor.Document;
        if (document.IsInUpdate)
            return;
        var line = document.GetLineByOffset(offset);
        var visual = _editor.TextArea.TextView.GetOrConstructVisualLine(line);
        var natural = visual.GetVisualColumn(offset - line.Offset);
        if (caret.VisualColumn <= natural)
            return;

        _fixingCaret = true;
        try
        {
            if (stepRight && offset < document.TextLength)
                caret.Offset = offset + 1;
            else
                caret.Position = new TextViewPosition(caret.Location);
        }
        finally
        {
            _fixingCaret = false;
        }
    }

    // ------------------------------------------------------------ Enter: close what's open

    /// <summary>
    ///     On Enter, before the overlay reads the text: an unfinished formula gets its closing
    ///     quote and brackets (<c>=SEQUENCE(3</c> → <c>=SEQUENCE(3)</c>), as Excel offers. Shown in
    ///     the editor, so a refusal keeps what was written. If Excel refuses it, every missing argument
    ///     is marked after a moment, also in the call being typed.
    /// </summary>
    private void CloseOpenBrackets()
    {
        try
        {
            CloseList();
            var closers = FormulaScan.Closers(_editor.Text);
            if (closers.Length > 0)
                _editor.Document.Insert(_editor.Document.TextLength, closers);
            _checkAll = true;
            _problemTimer.Start();
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/assist close brackets", ex);
        }
    }

    // ------------------------------------------------------------ keys

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_overlay.IsEditing || !_editor.TextArea.IsKeyboardFocused)
            return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        _rightKey = key == Key.Right && mods == ModifierKeys.None;
        if (key == Key.Back)
            _typed = true;

        if (key == Key.Space && mods == ModifierKeys.Control)
        {
            e.Handled = true;
            _openNow = true;
            Pass();
            return;
        }

        if (key is not (Key.Down or Key.Up or Key.PageDown or Key.PageUp or Key.Tab or Key.Enter or Key.Escape))
            return;
        CatchUp();
        if (mods != ModifierKeys.None)
        {
            if (key is Key.Enter or Key.Tab)
                CloseList(); // a new line, or a commit with a move back: never an insert
            return;
        }

        if (key == Key.Tab && _spot is null && TabOpens())
        {
            _openNow = true;
            _tabCompletes = true;
            try
            {
                Pass();
            }
            finally
            {
                _tabCompletes = false;
            }
        }

        if (_spot is not { } spot || _list.Selected is not { } item)
            return;
        switch (key)
        {
            case Key.Down or Key.Up or Key.PageDown or Key.PageUp:
                _list.Move(key switch { Key.Down => 1, Key.Up => -1, Key.PageDown => FormulaBarTheme.ListRows - 1, _ => 1 - FormulaBarTheme.ListRows });
                _moved = true;
                e.Handled = true;
                break;
            case Key.Tab when !_moved && CompletionSource.IsFinished(spot, item):
                CloseList(); // nothing to add, and spaces straight after the word aren't what was meant
                e.Handled = true;
                break;
            case Key.Tab:
                Accept(item);
                e.Handled = true;
                break;
            case Key.Enter:
                if (CompletionSource.EnterAccepts(FormulaBarOptions.Get(FormulaBarOptions.Accept), spot, _list.Items, item, _moved))
                {
                    Accept(item);
                    e.Handled = true;
                }
                else
                {
                    CloseList(); // what's typed stands, and Enter goes on to write the cell
                }

                break;
            case Key.Escape:
                _closedAt = (spot.Start, Math.Max(1, spot.Typed.Length));
                CloseList();
                e.Handled = true;
                break;
        }
    }

    /// <summary>
    ///     Tab before the list has opened (the pause isn't up, or the word is still short) completes the
    ///     word as if it had: only where the list would open, or inside an unfinished LET or LAMBDA,
    ///     where Tab can't mean anything else.
    /// </summary>
    private bool TabOpens()
    {
        if (FormulaBarOptions.Get(FormulaBarOptions.Autocomplete) is not ("instant" or "pause") || _closedAt is not null
            || _editor.SelectionLength > 0)
            return false;
        if (_openTimer.IsEnabled)
            return true;
        var spot = CompletionSpots.At(_scan, _editor.CaretOffset, _catalog, _source.AnyStartsWith,
            FormulaBarOptions.IsOn(FormulaBarOptions.Chaining));
        return spot is { MaybeNewName: true, InsideWord: false, Typed.Length: > 0 }
               && _source.Match(_scan, spot) is { Count: > 0 } items && !CompletionSource.IsFinished(spot, items[0]);
    }

    // ------------------------------------------------------------ the workbook's names

    private void UseNames(AssistNames names)
    {
        _catalog = NewCatalog(names);
        _source = new CompletionSource(_catalog);
        _libraryCount = LambdaHints.Catalog.Count;
    }

    /// <summary>
    ///     Reads the edited cell's workbook's names on Excel's thread (Excel stays in Ready mode while
    ///     the overlay edits) and posts them back. A result for another cell than the one now being
    ///     edited is dropped.
    /// </summary>
    private void CaptureNames(SourceCell source)
    {
        var wantUsage = _usageFor != source.Workbook || DateTime.UtcNow - _usageUtc > UsageReuse;
        var usage = wantUsage ? null : _catalog.Workbook.Usage;
        WorkbookNames.Read(source.Workbook, parts =>
        {
            AssistNames names;
            try
            {
                names = NamesFrom(source, parts ?? new WorkbookParts());
            }
            catch (Exception ex)
            {
                Logger.Error("FormulaBar/assist names", ex);
                return;
            }

            if (usage is not null)
                names.Usage = usage;
            _dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_overlay.IsEditing || _overlay.Source != source)
                    return;
                _namesFor = source;
                _namesUtc = DateTime.UtcNow;
                UseNames(names);
                SchedulePass();
            }));
            if (wantUsage)
                WorkbookNames.Later(() => ReadFormulas(source.Workbook, new FormulaReading(), formulas => Task.Run(() =>
                {
                    var counts = CountWords(formulas);
                    _dispatcher.BeginInvoke(new Action(() =>
                    {
                        _usageFor = source.Workbook;
                        _usageUtc = DateTime.UtcNow;
                        names.Usage = counts;
                    }));
                })));
        });
    }

    /// <summary>How often each name is used in <paramref name="formulas" />. Any thread.</summary>
    internal static IReadOnlyDictionary<string, int> CountWords(IReadOnlyList<string> formulas)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        // A formula filled down a column counts a few times, not a thousand.
        foreach (var formula in formulas.Distinct())
            foreach (var (word, n) in FormulaScan.Scan(formula).WordCounts)
                if (!CompletionSpots.IsCell(word))
                    counts[word] = counts.TryGetValue(word, out var before) ? before + n : n;
        return counts;
    }

    // What's read of the workbook's formulas to see which functions it uses.
    private const int MostCells = 20000;
    private const int MostSheets = 12;
    private const int FirstBlockCells = 200;
    private const int MostBlockCells = 2000;

    /// <summary>The next block's size: bigger while blocks are quick, smaller after a slow one (long formulas).</summary>
    internal static int NextBlock(int cells, double ms) =>
        ms < 4 ? Math.Min(MostBlockCells, cells * 2) : ms > 8 ? Math.Max(1, cells / 4) : cells;

    private static readonly TimeSpan MostReadTime = TimeSpan.FromMilliseconds(40);

    /// <summary>Macro context: what was read of the workbook, seen from the cell being edited.</summary>
    internal static AssistNames NamesFrom(SourceCell source, WorkbookParts parts)
    {
        var result = AssistNames.From(parts.Names.Select(r => (r.Name, r.RefersTo)), parts.Tables.Select(t => t.Name));
        foreach (var (name, columns) in parts.Tables)
            result.Columns[name] = columns;
        foreach (var row in parts.Names)
            if (row.Comment.Length > 0)
                result.Comments[row.Name.Substring(row.Name.LastIndexOf('!') + 1)] = row.Comment;
        result.Sheets.AddRange(parts.Sheets);
        if (parts.Tables.Count > 0)
            result.CurrentTable = TableAt(source);
        return result;
    }

    /// <summary>How far the read of the formulas is: the next sheet and row (from 1), and the time it has taken.</summary>
    private sealed class FormulaReading
    {
        public readonly List<string> Formulas = new();
        public readonly System.Diagnostics.Stopwatch Busy = new();
        public int Sheet = 1;
        public int Row = 1;
        public int Cells = FirstBlockCells;
        public double Longest;
    }

    /// <summary>Macro context: one turn of the read, so that its code is loaded before the first edit.</summary>
    internal static void ReadFormulasOnce(string workbook)
    {
        var reading = new FormulaReading();
        ReadFormulas(workbook, reading, _ => { }, oneTurn: true);
    }

    /// <summary>
    ///     Macro context: a share of the workbook's formulas, a block of rows in each turn, until the turns
    ///     have taken <see cref="MostReadTime" /> together.
    /// </summary>
    private static void ReadFormulas(string workbook, FormulaReading reading, Action<IReadOnlyList<string>> done, bool oneTurn = false)
    {
        object? books = null;
        object? wb = null;
        object? sheets = null;
        object? sheet = null;
        var more = false;
        var before = reading.Busy.Elapsed;
        reading.Busy.Start();
        try
        {
            books = (object)((dynamic)ExcelDnaUtil.Application).Workbooks;
            wb = (object)((dynamic)books)[workbook];
            sheets = (object)((dynamic)wb).Worksheets;
            var count = Math.Min(MostSheets, Convert.ToInt32(((dynamic)sheets).Count));
            if (reading.Sheet <= count)
            {
                sheet = (object)((dynamic)sheets).Item(reading.Sheet);
                ReadBlock(sheet, reading);
            }

            more = reading.Sheet <= count;
        }
        catch (COMException)
        {
            // The workbook closed or was renamed meanwhile: what's read so far will do.
        }
        finally
        {
            Release(sheet);
            Release(sheets);
            Release(wb);
            Release(books);
            reading.Busy.Stop();
        }

        var took = (reading.Busy.Elapsed - before).TotalMilliseconds;
        reading.Cells = NextBlock(reading.Cells, took);
        reading.Longest = Math.Max(reading.Longest, took);
        if (more && !oneTurn && reading.Busy.Elapsed < MostReadTime)
        {
            WorkbookNames.Later(() => ReadFormulas(workbook, reading, done));
            return;
        }

        if (KeyTrace.IsOn)
            Logger.Info($"FormulaBar/keytrace: {reading.Formulas.Count} formulas read in {reading.Busy.ElapsedMilliseconds} ms, up to sheet {reading.Sheet}, the longest turn {reading.Longest:0} ms");
        done(reading.Formulas);
    }

    private static string? TableAt(SourceCell source)
    {
        object? books = null;
        object? wb = null;
        object? sheets = null;
        object? sheet = null;
        object? cell = null;
        object? table = null;
        try
        {
            books = (object)((dynamic)ExcelDnaUtil.Application).Workbooks;
            wb = (object)((dynamic)books)[source.Workbook];
            sheets = (object)((dynamic)wb).Worksheets;
            sheet = (object)((dynamic)sheets)[source.Sheet];
            cell = (object)((dynamic)sheet).Range[source.Address];
            table = (object?)((dynamic)cell).ListObject;
            return table is null ? null : (string)((dynamic)table).Name;
        }
        catch (COMException)
        {
            return null; // the workbook closed or was renamed meanwhile
        }
        finally
        {
            Release(table);
            Release(cell);
            Release(sheet);
            Release(sheets);
            Release(wb);
            Release(books);
        }
    }

    /// <summary>The next block of rows of the sheet's used range; past the last one, on to the next sheet.</summary>
    private static void ReadBlock(object sheet, FormulaReading reading)
    {
        object? used = null;
        object? rows = null;
        object? columns = null;
        object? block = null;
        try
        {
            used = (object)((dynamic)sheet).UsedRange;
            rows = (object)((dynamic)used).Rows;
            columns = (object)((dynamic)used).Columns;
            var width = Convert.ToInt32(((dynamic)columns).Count);
            if (width > MostBlockCells)
            {
                reading.Sheet++; // one row is too much for a turn; this only orders the list
                reading.Row = 1;
                return;
            }

            var count = Math.Min(Convert.ToInt32(((dynamic)rows).Count), Math.Max(1, MostCells / width));
            var last = Math.Min(count, reading.Row + Math.Max(1, reading.Cells / width) - 1);
            block = (object)((dynamic)rows).Item($"{reading.Row}:{last}");
            object? read = ((dynamic)block).Formula2;
            foreach (var value in read as object[,] ?? new[,] { { read! } })
                if (value is string s && s.StartsWith("=", StringComparison.Ordinal))
                    reading.Formulas.Add(s);
            reading.Row = last + 1;
            if (last >= count)
            {
                reading.Sheet++;
                reading.Row = 1;
            }
        }
        finally
        {
            Release(block);
            Release(columns);
            Release(rows);
            Release(used);
        }
    }

    private static void Release(object? o)
    {
        if (o is not null && Marshal.IsComObject(o))
            Marshal.ReleaseComObject(o);
    }
}
