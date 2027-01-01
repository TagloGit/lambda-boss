using System.Collections;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Threading;

using ExcelDna.Integration;

using ICSharpCode.AvalonEdit;

using LambdaBoss.Common;
using LambdaBoss.FormulaBar.Editor;

namespace LambdaBoss.FormulaBar.Assist;

/// <summary>
///     Editor assistance on the formula bar overlay (spec 0023, #543): ghost arguments at any depth
///     (#3), missing / too-many argument markers by name (#12), autocomplete with LET names first
///     (#24), and closing open brackets on Enter. Runs on the overlay's WPF thread; the workbook's
///     names are read on Excel's thread when editing starts and posted back.
///     <para>
///         <b>Typing always wins.</b> The list is a non-activating popup: keystrokes go into the editor
///         and the list only filters on the word at the caret. It opens by itself only once typing
///         pauses (<see cref="OpenDelay"/>); Ctrl+Space opens it at once. With it open: Up/Down move,
///         Tab inserts (a function as <c>NAME(</c>); Enter inserts only an item picked with the arrows
///         that the typed word is a strict prefix of, otherwise it closes the list and commits; typing
///         <c>(</c> inserts the selected name then the bracket; Esc closes; any other non-name
///         character, or a modified Enter, just closes it. Without it, Tab straight after a name
///         completes the best match. Hints refresh once typing settles (<see cref="RefreshDelay"/>).
///     </para>
/// </summary>
internal sealed class FormulaBarAssist
{
    private static readonly TimeSpan OpenDelay = TimeSpan.FromMilliseconds(250);

    /// <summary>Hints are worked out once typing settles this long, not on every key (a 3k-character LET).</summary>
    private static readonly TimeSpan RefreshDelay = TimeSpan.FromMilliseconds(30);

    private readonly FormulaBarOverlay _overlay;
    private readonly TextEditor _editor;
    private readonly HintGenerator _ghosts = new(HintStyle.Ghost);
    private readonly HintGenerator _problems = new(HintStyle.Problem);
    private readonly Dispatcher _dispatcher;
    private readonly CompletionPopup _popup;
    private readonly DispatcherTimer _openTimer;
    private readonly DispatcherTimer _refreshTimer;

    private AssistNames _names = AssistNames.Empty;
    private IReadOnlyList<CompletionItem>? _all;
    private bool _explicitList;
    private bool _checkAll;
    private bool _fixingCaret;
    private bool _accepting;
    private bool _selectionMoved;
    private bool _rightKey;
    private bool _closingBrackets;

    private FormulaBarAssist(FormulaBarOverlay overlay)
    {
        _overlay = overlay;
        _editor = overlay.Editor;
        _dispatcher = overlay.Dispatcher;
        _popup = new CompletionPopup(_editor.TextArea);
        _popup.Clicked += item =>
        {
            Accept(item, byParen: false, _popup.WordStart);
            Keyboard.Focus(_editor.TextArea);
        };
        _openTimer = new DispatcherTimer(DispatcherPriority.Input, _dispatcher) { Interval = OpenDelay };
        _openTimer.Tick += (_, _) =>
        {
            _openTimer.Stop();
            OpenList(explicitly: false);
        };
        _refreshTimer = new DispatcherTimer(DispatcherPriority.Input, _dispatcher) { Interval = RefreshDelay };
        _refreshTimer.Tick += (_, _) =>
        {
            _refreshTimer.Stop();
            Refresh();
        };

        var view = _editor.TextArea.TextView;
        view.ElementGenerators.Add(_ghosts);
        view.ElementGenerators.Add(_problems);

        // Typing faster than the refresh delay restarts it on every key, so the hints on screen are
        // older than the text: ghosts are hidden until the refresh (they'd sit before what was typed
        // since, and may belong to another argument now), and the markers move with the text.
        _editor.Document.Changed += (_, e) => OnDocumentChanged(e);
        _editor.TextChanged += (_, _) =>
        {
            // Closing brackets on Enter is part of the commit: the show-all-markers mode stays on.
            if (!_closingBrackets)
                _checkAll = false;
            _selectionMoved = false;
            ScheduleRefresh();
            UpdateList();
        };
        _editor.TextArea.Caret.PositionChanged += (_, _) => OnCaretMoved();
        // On the editor, so it runs before the overlay's own keys (on the text area): Enter in the list
        // must insert, not commit.
        _editor.PreviewKeyDown += OnPreviewKeyDown;
        _editor.TextArea.TextEntering += OnTextEntering;
        _editor.TextArea.TextEntered += OnTextEntered;
        overlay.EditStarted += (_, _) =>
        {
            _checkAll = false;
            // The last edit's names may be another workbook's: none until this one's arrive.
            _names = AssistNames.Empty;
            if (overlay.Source is { } source)
                CaptureNames(source.Workbook);
            Refresh();
        };
        overlay.EditEnded += (_, _) =>
        {
            CloseList();
            Refresh();
        };
        overlay.CommitStarting += (_, _) => CloseOpenBrackets();
        overlay.Deactivated += (_, _) => CloseList();
        overlay.Closed += (_, _) => CloseList();
    }

    /// <summary>Adds the assistance to an overlay. Window thread.</summary>
    public static FormulaBarAssist Attach(FormulaBarOverlay overlay) => new(overlay);

    private static bool ProblemsOn => !Options.FormulaBarOptions.Is(Options.FormulaBarOptions.Problems, "off");

    private static bool GhostsOn => Options.FormulaBarOptions.Get(Options.FormulaBarOptions.Hints) is "ghost" or "both";

    private static bool AutocompleteOn => Options.FormulaBarOptions.Get(Options.FormulaBarOptions.Autocomplete) is "instant" or "pause";

    private AssistCatalog Catalog() =>
        new(_names, LambdaHints.Catalog.TryGetDoc, () => LambdaHints.Catalog.Names());

    // ------------------------------------------------------------ hints (#3, #12)

    private void ScheduleRefresh()
    {
        _refreshTimer.Stop();
        _refreshTimer.Start();
    }

    private void Refresh()
    {
        _refreshTimer.Stop();
        try
        {
            IReadOnlyList<InlineHint> ghosts = Array.Empty<InlineHint>();
            IReadOnlyList<InlineHint> problems = Array.Empty<InlineHint>();
            if (_overlay.IsEditing && (GhostsOn || ProblemsOn))
            {
                var scan = FormulaScan.Scan(_editor.Text);
                var catalog = Catalog();
                var caret = _editor.CaretOffset;
                if (GhostsOn)
                    ghosts = ArgumentHints.Ghosts(scan, caret, catalog);
                if (ProblemsOn)
                    problems = ArgumentHints.Problems(scan, caret, catalog, _checkAll);
            }

            var changed = _ghosts.SetHints(ghosts);
            changed |= _problems.SetHints(problems);
            if (changed)
            {
                _editor.TextArea.TextView.Redraw();
                FixCaretAtHint(stepRight: false);
            }
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/assist hints", ex);
        }
    }

    private void OnDocumentChanged(ICSharpCode.AvalonEdit.Document.DocumentChangeEventArgs e)
    {
        try
        {
            var changed = _ghosts.SetHints(Array.Empty<InlineHint>());
            changed |= _problems.Shift(offset =>
                e.GetNewOffset(offset, ICSharpCode.AvalonEdit.Document.AnchorMovementType.AfterInsertion));
            if (changed)
                _editor.TextArea.TextView.Redraw();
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
            // Against the hints on screen now; the refresh that follows fixes it again if they move.
            FixCaretAtHint(stepRight);
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/assist caret", ex);
        }

        ScheduleRefresh();
        UpdateList();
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
    ///     the editor, so a refusal keeps what was written.
    /// </summary>
    private void CloseOpenBrackets()
    {
        try
        {
            CloseList();
            var closers = FormulaScan.Closers(_editor.Text);
            if (closers.Length > 0)
            {
                _closingBrackets = true;
                _editor.Document.Insert(_editor.Document.TextLength, closers);
            }
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/assist close brackets", ex);
        }
        finally
        {
            _closingBrackets = false;
        }

        // The markers for the closed text at once: if Excel refuses, they say why.
        if (_checkAll)
            Refresh();
    }

    // ------------------------------------------------------------ keys

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_overlay.IsEditing)
            return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        _rightKey = key == Key.Right && mods == ModifierKeys.None;

        if (_popup.IsOpen && key == Key.Enter && mods != ModifierKeys.None)
            CloseList(); // Ctrl/Alt+Enter (a line break) or Shift+Enter (commit, move up): never an insert

        if (_popup.IsOpen && mods == ModifierKeys.None)
        {
            switch (key)
            {
                case Key.Down or Key.Up or Key.PageDown or Key.PageUp:
                    _popup.Move(key switch { Key.Down => 1, Key.Up => -1, Key.PageDown => 8, _ => -8 });
                    _selectionMoved = true;
                    e.Handled = true;
                    return;
                case Key.Tab when _popup.Selected is { } item:
                    Accept(item, byParen: false, _popup.WordStart);
                    e.Handled = true;
                    return;
                case Key.Enter when _popup.Selected is { } item && CompletionSource.EnterInserts(TypedWord(), item, _selectionMoved):
                    Accept(item, byParen: false, _popup.WordStart);
                    e.Handled = true;
                    return;
                case Key.Enter:
                    CloseList(); // the word stands as typed; Enter commits below
                    break;
                case Key.Escape:
                    CloseList();
                    e.Handled = true;
                    return;
            }
        }

        if (key == Key.Space && mods == ModifierKeys.Control)
        {
            e.Handled = true;
            OpenList(explicitly: true);
            return;
        }

        if (key == Key.Tab && mods == ModifierKeys.None && AutocompleteOn && TabCompletes())
        {
            e.Handled = true;
            return;
        }

        if (key == Key.Enter && mods is ModifierKeys.None or ModifierKeys.Shift)
        {
            // An Enter attempt shows every missing argument, also in the call being typed (#12). The
            // overlay then commits as usual (closing open brackets first); if Excel refuses, the
            // markers say why.
            _openTimer.Stop();
            _checkAll = true;
            Refresh();
        }
    }

    /// <summary>The part of the list's word typed so far (from its start to the caret).</summary>
    private string TypedWord()
    {
        var start = _popup.WordStart;
        var caret = _editor.CaretOffset;
        return start >= 0 && caret >= start && caret <= _editor.Document.TextLength
            ? _editor.Document.GetText(start, caret - start)
            : "";
    }

    private void OnTextEntering(object sender, TextCompositionEventArgs e)
    {
        if (e.Text.Length == 0 || FormulaScan.IsNameChar(e.Text[0]))
            return;
        _openTimer.Stop();
        if (!_popup.IsOpen)
            return;
        if (e.Text == "(" && _popup.Selected is { } item)
        {
            // Insert or continue: the selected name, then the bracket being typed.
            if (Accept(item, byParen: true, _popup.WordStart))
                e.Handled = true;
            return;
        }

        CloseList();
    }

    private void OnTextEntered(object sender, TextCompositionEventArgs e)
    {
        if (e.Text.Length != 1 || !FormulaScan.IsNameChar(e.Text[0]) || _popup.IsOpen || !AutocompleteOn)
            return;
        // Wait for a pause: a fast typist finishing a name shouldn't get a list.
        _openTimer.Stop();
        _openTimer.Start();
    }

    // ------------------------------------------------------------ autocomplete (#24)

    /// <summary>The word being typed at the caret (null when nothing completes there), with the item list it was read against.</summary>
    private CompletionPrefix? CurrentWord(out FormulaScan scan, out IReadOnlyList<CompletionItem> all)
    {
        var text = _editor.Text;
        var caret = _editor.CaretOffset;
        scan = FormulaScan.Scan(text);
        var items = _all ?? CompletionSource.Build(scan, caret, Catalog());
        all = items;
        return CompletionSource.PrefixAt(scan, caret, run => CompletionSource.AnyStartsWith(items, run));
    }

    private void OpenList(bool explicitly)
    {
        try
        {
            if (!_overlay.IsEditing || (!explicitly && !AutocompleteOn))
                return;
            var text = _editor.Text;
            var caret = _editor.CaretOffset;
            if (!explicitly && caret < text.Length && FormulaScan.IsNameChar(text[caret]))
                return; // inside a word

            _all = null;
            if (CurrentWord(out _, out var all) is not { } word)
                return;
            if (!explicitly && word.Text.Length < 2)
                return;
            var items = CompletionSource.Filter(all, word.Text);
            if (items.Count == 0)
                return;
            if (!explicitly && items.Count == 1 && string.Equals(items[0].Text, word.Text, StringComparison.OrdinalIgnoreCase))
                return; // typed in full already

            _all = all;
            _explicitList = explicitly;
            _popup.Show(items, word.Start, word.Text);
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/assist completion", ex);
            CloseList();
        }
    }

    /// <summary>After each edit or caret move with the list open: refilter on the word at the caret, or close.</summary>
    private void UpdateList()
    {
        if (!_popup.IsOpen || _accepting)
            return;
        try
        {
            if (!_overlay.IsEditing || CurrentWord(out _, out var all) is not { } word
                                    || word.Start != _popup.WordStart
                                    || (word.Text.Length == 0 && !_explicitList))
            {
                CloseList();
                return;
            }

            var items = CompletionSource.Filter(all, word.Text);
            if (items.Count == 0
                || (items.Count == 1 && string.Equals(items[0].Text, word.Text, StringComparison.OrdinalIgnoreCase)))
            {
                CloseList();
                return;
            }

            _popup.Show(items, word.Start, word.Text);
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/assist completion update", ex);
            CloseList();
        }
    }

    /// <summary>Tab right after a name with no list: take the best match. False when there's nothing to complete.</summary>
    private bool TabCompletes()
    {
        try
        {
            _all = null;
            if (CurrentWord(out _, out var all) is not { } word || word.Text.Length == 0)
                return false;
            var text = _editor.Text;
            var caret = _editor.CaretOffset;
            if (caret < text.Length && FormulaScan.IsNameChar(text[caret]))
                return false;
            if (CompletionSource.Best(all, word.Text) is not { } item)
                return false;
            Accept(item, byParen: false, word.Start);
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/assist tab", ex);
            return false;
        }
    }

    /// <summary>Replaces the word at <paramref name="start"/> with <paramref name="item"/>. True when a typed <c>(</c> must not be typed again.</summary>
    private bool Accept(CompletionItem item, bool byParen, int start)
    {
        CloseList();
        var document = _editor.Document;
        if (start < 0 || start > document.TextLength)
            return false;
        var edit = CompletionSource.Accept(document.Text, start, _editor.CaretOffset, item, byParen);
        _accepting = true;
        try
        {
            document.Replace(edit.Start, edit.Length, edit.Insert);
            _editor.CaretOffset = Math.Min(document.TextLength, edit.Caret);
        }
        finally
        {
            _accepting = false;
        }

        return edit.SwallowParen;
    }

    private void CloseList()
    {
        _openTimer.Stop();
        _all = null;
        _explicitList = false;
        _selectionMoved = false;
        if (_popup.IsOpen)
            _popup.Close();
    }

    // ------------------------------------------------------------ the workbook's names

    /// <summary>
    ///     Reads the edited cell's workbook's names on Excel's thread (Excel stays in Ready mode while
    ///     the overlay edits) and posts them back. A result that lands after the edit ended, or for
    ///     another workbook than the one now being edited, is dropped.
    /// </summary>
    private void CaptureNames(string workbook)
    {
        ExcelAsyncUtil.QueueAsMacro(() =>
        {
            if (!ExcelGate.Allows("the assist's names read"))
                return;
            AssistNames names;
            try
            {
                names = ReadNames(workbook);
            }
            catch (Exception ex)
            {
                Logger.Error("FormulaBar/assist names", ex);
                return;
            }

            _dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_overlay.IsEditing || _overlay.Source?.Workbook != workbook)
                    return;
                _names = names;
                Refresh();
            }));
        });
    }

    /// <summary>
    ///     Macro context. Each name's <c>RefersTo</c> (LAMBDAs' parameters) and the tables of the
    ///     workbook named <paramref name="workbook"/>. Every COM object read here is released at
    ///     once, so none waits for the finalizer when Excel quits.
    /// </summary>
    private static AssistNames ReadNames(string workbook)
    {
        var pairs = new List<(string Name, string RefersTo)>();
        var tables = new List<string>();
        object? books = null;
        object? wb = null;
        try
        {
            books = ((dynamic)ExcelDnaUtil.Application).Workbooks;
            wb = (object?)((dynamic)books!)[workbook];
            if (wb is null)
                return AssistNames.Empty;

            ForEach((object)((dynamic)wb).Names, n =>
            {
                try
                {
                    dynamic d = n;
                    pairs.Add(((string)d.Name, (string)d.RefersTo));
                }
                catch
                {
                    // A broken name: skip it.
                }
            });
            ForEach((object)((dynamic)wb).Worksheets, ws =>
                ForEach((object)((dynamic)ws).ListObjects, lo => tables.Add((string)((dynamic)lo).Name)));
        }
        catch (COMException)
        {
            return AssistNames.Empty; // the workbook closed or was renamed meanwhile
        }
        finally
        {
            Release(wb);
            Release(books);
        }

        return AssistNames.From(pairs, tables);
    }

    /// <summary>Runs <paramref name="each"/> over a COM collection, releasing each item and the collection.</summary>
    private static void ForEach(object? collection, Action<object> each)
    {
        if (collection is null)
            return;
        try
        {
            foreach (var item in (IEnumerable)collection)
            {
                try
                {
                    each(item);
                }
                finally
                {
                    Release(item);
                }
            }
        }
        finally
        {
            Release(collection);
        }
    }

    private static void Release(object? o)
    {
        if (o is not null && Marshal.IsComObject(o))
            Marshal.ReleaseComObject(o);
    }
}
