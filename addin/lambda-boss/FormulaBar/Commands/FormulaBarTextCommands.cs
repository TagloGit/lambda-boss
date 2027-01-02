using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

using ExcelDna.Integration;

using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Folding;

using LambdaBoss.Common;
using LambdaBoss.FormulaBar.Editor;
using LambdaBoss.FormulaBar.Results;
using LambdaBoss.FormulaBar.Text;

namespace LambdaBoss.FormulaBar.Commands;

/// <summary>
///     Text features in the formula bar overlay (spec 0023, #543). Keys while editing:
///     <list type="bullet">
///         <item>Ctrl+Shift+F format, Ctrl+Shift+M minify (#2); option <c>format-on-edit</c>
///         lays out a long one-line formula when editing starts</item>
///         <item>Ctrl+Shift+R rename the LET name or LAMBDA parameter at the caret in its scope (#13)</item>
///         <item>Ctrl+D select the token, then its next occurrences; typing or pointing changes them all (#14)</item>
///         <item>Ctrl+Shift+[ / ] fold / unfold the call at the caret; the margin folds too (#20)</item>
///         <item>a minimap at the right when the text has more than 8 lines (#18)</item>
///         <item>Ctrl+Shift+Up chain the call at the caret, Ctrl+Shift+Down expand the chain (#28);
///         F9 or Ctrl+Click on a link shows the chain's value up to it (#25); Enter writes chained
///         text as the nested formula (#23, #27; option <c>chaining</c>)</item>
///     </list>
///     Window thread; the workbook's names are read on Excel's thread when editing starts.
/// </summary>
internal sealed class FormulaBarTextCommands
{
    /// <summary>Excel's longest formula.</summary>
    internal const int MaxFormulaLength = 8192;

    /// <summary>Format on edit starts with a one-line formula longer than this.</summary>
    internal const int FormatOnEditMinLength = 60;

    /// <summary>How long Enter waits for this edit's names before writing the text as typed.</summary>
    internal static readonly TimeSpan NamesWait = TimeSpan.FromMilliseconds(300);

    /// <summary>A names read of the same workbook younger than this is reused, not read again.</summary>
    private static readonly TimeSpan NamesReuse = TimeSpan.FromSeconds(5);

    // The last read (Excel's thread only): the workbook, when, and what.
    private static string? _readBook;
    private static DateTime _readUtc;
    private static ChainNames? _readNames;

    // This edit's names (window thread): the generation they were read for, null if the read failed.
    private int _generation;
    private int _namesGeneration = -1;
    private ChainNames? _names;

    // The last names that arrived for any edit: Chain / Expand / F9 use them meanwhile.
    private ChainNames? _lastNames;

    // Enter while this edit's names are still being read: committed again when they arrive, or
    // written as typed after NamesWait.
    private readonly DispatcherTimer _namesTimer;

    // Folds are found again once typing pauses: it parses the whole formula.
    private readonly DispatcherTimer _foldTimer;
    private bool _commitPending;
    private bool _namesGivenUp;

    private readonly FormulaBarOverlay _overlay;
    private readonly FormulaBarResults? _results;
    private readonly TextEditor _editor;
    private readonly FoldingManager _folding;
    private readonly FormulaMinimap _minimap;
    private readonly OccurrenceEditing _occurrences;
    private RenameBox? _rename;

    // Format on edit: the cell's text and the layout shown for it, until the edit ends.
    private string? _formattedFrom;
    private string? _formatted;

    private FormulaBarTextCommands(FormulaBarOverlay overlay, FormulaBarResults? results, Assist.FormulaBarAssist assist)
    {
        _overlay = overlay;
        _results = results;
        _editor = overlay.Editor;

        _folding = FoldingManager.Install(_editor.TextArea);
        foreach (var margin in _editor.TextArea.LeftMargins.OfType<FoldingMargin>())
            margin.MouseLeftButtonUp += (_, _) => AfterFoldChange();

        _minimap = new FormulaMinimap(_editor);
        System.Windows.Controls.DockPanel.SetDock(_minimap, System.Windows.Controls.Dock.Right);
        overlay.SidePanel.Children.Add(_minimap);

        _occurrences = new OccurrenceEditing(_editor, overlay.SetStatus);
        _ = new TextKeys(overlay, () => assist.Catalog, () => _occurrences.IsActive, () => results?.ClosingBracketTyped());
        assist.AcceptLinked = _occurrences.Accept;

        _foldTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        _foldTimer.Tick += (_, _) => UpdateFoldings();

        _namesTimer = new DispatcherTimer { Interval = NamesWait };
        _namesTimer.Tick += (_, _) =>
        {
            _namesTimer.Stop();
            if (!_commitPending)
                return;
            Logger.Info("FormulaBar: names not read within 300 ms: Enter writes the text as typed");
            _namesGivenUp = true;
            RetryCommit();
        };

        _editor.TextChanged += (_, _) => OnTextChanged();
        _editor.PreviewKeyDown += OnPreviewKeyDown;
        overlay.PreviewMouseLeftButtonDown += OnWindowMouseDown;
        overlay.EditStarted += (_, _) => OnEditStarted();
        overlay.EditEnded += (_, _) => OnEditEnded();
        overlay.SourceChanged += (_, _) => UpdateFoldings();
        overlay.OptionsApplied += (_, _) => UpdateMinimap();
        overlay.CommitFilter = FilterCommit;
        overlay.PointingOverride = reference => _occurrences.ReplaceAll(reference);
        UpdateFoldings();
    }

    /// <summary>Adds the text features to the overlay. Window thread.</summary>
    public static FormulaBarTextCommands Attach(FormulaBarOverlay overlay, FormulaBarResults? results,
        Assist.FormulaBarAssist assist) => new(overlay, results, assist);

    // ------------------------------------------------------------ the overlay's events

    private void OnEditStarted()
    {
        _formatted = null;
        _formattedFrom = null;
        _commitPending = false;
        _namesGivenUp = false;
        _namesTimer.Stop();
        _generation++;
        CaptureNames(_generation, _overlay.Source?.Workbook);
        UpdateMinimap();

        // After BeginEdit has set the text (a typed "=") and placed the caret.
        var startText = _editor.Text;
        _editor.Dispatcher.BeginInvoke(new Action(() => FormatOnEdit(startText)), DispatcherPriority.Background);
    }

    private void OnEditEnded()
    {
        _occurrences.End();
        _rename?.Close();
        _formatted = null;
        _formattedFrom = null;
        if (_commitPending)
            LambdaBoss.FormulaBar.Undo.KeyGate.Drop();
        _commitPending = false;
        _namesTimer.Stop();
        UpdateMinimap();
    }

    private void OnTextChanged()
    {
        if (_commitPending)
        {
            // Typing after Enter: the pending commit is off.
            _commitPending = false;
            LambdaBoss.FormulaBar.Undo.KeyGate.Drop();
            _namesTimer.Stop();
            _overlay.SetStatus(null);
        }

        _foldTimer.Stop();
        _foldTimer.Start();
        UpdateMinimap();
    }

    // ------------------------------------------------------------ keys

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        try
        {
            if (_rename is not null)
                return; // the rename box has the keyboard
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            var mods = Keyboard.Modifiers;
            var ctrlShift = mods == (ModifierKeys.Control | ModifierKeys.Shift);

            // Folding is a view: also in the floating window, not editing.
            if (ctrlShift && key is Key.OemOpenBrackets or Key.OemCloseBrackets)
            {
                e.Handled = true;
                FoldAtCaret(key == Key.OemOpenBrackets);
                return;
            }

            if (!_overlay.IsEditing)
            {
                if (key == Key.F9 && mods == ModifierKeys.None && !FormulaBarResults.F9Replaces && EvaluateLinkAt(SelectionEndOrCaret()))
                    e.Handled = true;
                return;
            }

            if (_occurrences.IsActive && mods == ModifierKeys.None)
            {
                switch (key)
                {
                    case Key.Escape:
                        e.Handled = true;
                        _occurrences.End();
                        return;
                    case Key.Back or Key.Delete:
                        if (_occurrences.OnDeleteKey(key == Key.Back))
                            e.Handled = true;
                        return;
                }
            }

            switch (key)
            {
                case Key.F when ctrlShift:
                    e.Handled = true;
                    Reformat(minify: false);
                    break;
                case Key.M when ctrlShift:
                    e.Handled = true;
                    Reformat(minify: true);
                    break;
                case Key.R when ctrlShift:
                    e.Handled = true;
                    StartRename();
                    break;
                case Key.D when mods == ModifierKeys.Control:
                    e.Handled = true;
                    _occurrences.SelectNext();
                    break;
                case Key.Up when ctrlShift:
                    e.Handled = true;
                    Chain();
                    break;
                case Key.Down when ctrlShift:
                    e.Handled = true;
                    Expand();
                    break;
                case Key.F9 when mods == ModifierKeys.None && !FormulaBarResults.F9Replaces:
                    if (EvaluateLinkAt(SelectionEndOrCaret()))
                        e.Handled = true; // else the results' F9
                    break;
            }
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/text keys", ex);
        }
    }

    private int SelectionEndOrCaret() =>
        _editor.SelectionLength > 0 ? _editor.SelectionStart + _editor.SelectionLength : _editor.CaretOffset;

    /// <summary>Ctrl+Click on a chain link (#25), before the results' Ctrl+Click (which can't read chained text).</summary>
    private void OnWindowMouseDown(object sender, MouseButtonEventArgs e)
    {
        try
        {
            if (!FormulaBarResults.IsCtrlClick() || _overlay.Source is null)
                return;
            if (_editor.GetPositionFromPoint(e.GetPosition(_editor)) is not { } pos)
                return;
            var offset = _editor.Document.GetOffset(pos.Location);
            if (!EvaluateLinkAt(offset))
                return;
            e.Handled = true;
            if (!_overlay.IsEditing)
                _overlay.ReturnFocusToExcel();
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/chain link click", ex);
        }
    }

    // ------------------------------------------------------------ format (#2)

    private void Reformat(bool minify)
    {
        var text = _editor.Text;
        var result = minify ? FormulaPrettyPrinter.Minify(text) : FormulaPrettyPrinter.Format(text);
        if (result == text)
        {
            if (!ResultTargets.Parses(text))
                _overlay.SetStatus("The formula doesn't parse, so it can't be laid out.");
            return;
        }

        var caret = CaretMap.AfterWhitespaceChange(text, _editor.CaretOffset, result);
        ReplaceText(result, caret);
    }

    private void FormatOnEdit(string startText)
    {
        try
        {
            if (!_overlay.IsEditing || !LambdaBoss.FormulaBar.Options.FormulaBarOptions.IsOn(LambdaBoss.FormulaBar.Options.FormulaBarOptions.FormatOnEdit) || _editor.Text != startText)
                return;
            if (startText.Length <= FormatOnEditMinLength || startText.IndexOf('\n') >= 0 || startText.IndexOf('\r') >= 0)
                return;
            var formatted = FormulaPrettyPrinter.Format(startText);
            if (formatted == startText)
                return;
            var caret = CaretMap.AfterWhitespaceChange(startText, _editor.CaretOffset, formatted);
            ReplaceText(formatted, caret);
            _formattedFrom = startText;
            _formatted = formatted;
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/format on edit", ex);
        }
    }

    // ------------------------------------------------------------ commit (#2, #27)

    /// <summary>The overlay's commit filter: what Enter writes.</summary>
    private string? FilterCommit(string text)
    {
        try
        {
            // Laid out on edit and not changed since: the cell's own text, so nothing is written.
            if (_formatted is not null && _formattedFrom is not null && text == Normalize(_formatted))
                return _formattedFrom;

            var arrived = _namesGivenUp || _namesGeneration == _generation;
            var decision = ChainCommit.Decide(text, LambdaBoss.FormulaBar.Options.FormulaBarOptions.IsOn(LambdaBoss.FormulaBar.Options.FormulaBarOptions.Chaining), arrived,
                _namesGivenUp ? null : _names);
            switch (decision.Kind)
            {
                case ChainCommitKind.WaitForNames:
                    // Never transpile without this edit's names: a dotted defined name would split.
                    _commitPending = true;
                    LambdaBoss.FormulaBar.Undo.KeyGate.Hold(); // typed from here on is for the next cell
                    _namesTimer.Stop();
                    _namesTimer.Start();
                    _overlay.SetStatus("Reading the workbook's names…");
                    return null;
                case ChainCommitKind.Refuse:
                    _overlay.SetStatus(decision.Message);
                    LambdaBoss.FormulaBar.Undo.KeyGate.Drop();
                    return null;
                case ChainCommitKind.Transpiled:
                    Logger.Info("FormulaBar: chained text transpiled on Enter");
                    text = decision.Text;
                    break;
            }

            if (text.Length > MaxFormulaLength)
            {
                var minified = FormulaPrettyPrinter.Minify(text);
                if (minified.Length < text.Length)
                {
                    Logger.Info($"FormulaBar: {text.Length} characters minified to {minified.Length} on Enter");
                    text = minified;
                }
            }

            return text;
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/commit filter", ex);
            return text;
        }
    }

    private static string Normalize(string s) => s.Replace("\r\n", "\n").Replace('\r', '\n');

    // ------------------------------------------------------------ rename (#13)

    /// <summary>
    ///     Ctrl+Shift+R pressed while Excel's grid had the keyboard mid-edit (Names routes it here):
    ///     take the keyboard back and rename at the caret. Overlay thread.
    /// </summary>
    internal void RenameFromExcel()
    {
        if (!_overlay.IsEditing || _rename is not null)
            return;
        _overlay.Activate();
        Keyboard.Focus(_editor.TextArea);
        StartRename();
    }

    private void StartRename()
    {
        var target = RenameScope.Find(_editor.Text, _editor.CaretOffset, out var error);
        if (target is null)
        {
            _overlay.SetStatus($"Rename: {error}");
            return;
        }

        _occurrences.End();
        var text = _editor.Text;
        var at = target.Occurrences.FirstOrDefault(o => o.Touches(_editor.CaretOffset));
        if (at.Length == 0)
            at = target.Occurrences[0];
        _overlay.SetStatus($"Rename {target.Name} ({target.Occurrences.Count} places): Enter to rename, Esc to cancel.");
        _rename = RenameBox.Open(_editor, at.Start, target.Name, newName =>
        {
            if (_editor.Text != text)
                return "The formula changed: press Esc and Ctrl+Shift+R again.";
            var renamed = RenameScope.Apply(text, target, newName, out var why);
            if (renamed is null)
            {
                _overlay.SetStatus($"Rename: {why}");
                return why;
            }

            ApplyRename(target, newName.Trim());
            _overlay.SetStatus(null);
            return null;
        }, () =>
        {
            _rename = null;
            if (_overlay.IsEditing)
                _overlay.SetStatus(null);
        });
        if (_rename is null)
            _overlay.SetStatus("Rename: the editor isn't ready.");
    }

    /// <summary>Renames each occurrence in place, as one undo step, keeping the caret where it was.</summary>
    private void ApplyRename(RenameTarget target, string newName)
    {
        var doc = _editor.Document;
        var caret = doc.CreateAnchor(_editor.CaretOffset);
        using (doc.RunUpdate())
        {
            foreach (var span in target.Occurrences.OrderByDescending(s => s.Start))
            {
                var old = doc.GetText(span.Start, span.Length);
                doc.Replace(span.Start, span.Length, old.StartsWith("[", StringComparison.Ordinal) ? "[" + newName + "]" : newName);
            }

            _editor.CaretOffset = caret.IsDeleted ? Math.Min(_editor.CaretOffset, doc.TextLength) : caret.Offset;
        }
    }

    // ------------------------------------------------------------ folding (#20)

    private void UpdateFoldings()
    {
        _foldTimer.Stop();
        var regions = FoldRegions.Find(_editor.Text);
        if (regions is null)
            return; // mid-typing: keep the last ones (AvalonEdit moves them with the text)
        var foldings = regions.Select(r => new NewFolding(r.Start, r.End) { Name = "…" });
        _folding.UpdateFoldings(foldings, -1);
    }

    private void FoldAtCaret(bool fold)
    {
        UpdateFoldings(); // typing may have moved ahead of them
        var caret = _editor.CaretOffset;
        var around = _folding.AllFoldings.Where(f => f.StartOffset <= caret && caret <= f.EndOffset).ToList();
        // Fold the innermost open one; unfold the outermost folded one (it hides the rest).
        var section = fold
            ? around.Where(f => !f.IsFolded).OrderBy(f => f.Length).FirstOrDefault()
            : around.Where(f => f.IsFolded).OrderByDescending(f => f.Length).FirstOrDefault();
        // Beside the brackets, not between them: the one that starts on the caret's line.
        var line = _editor.Document.GetLineByOffset(caret);
        section ??= _folding.AllFoldings.FirstOrDefault(f => f.IsFolded != fold && f.StartOffset >= line.Offset && f.StartOffset <= line.EndOffset);
        if (section is null)
            return;
        section.IsFolded = fold;
        AfterFoldChange();
    }

    private void AfterFoldChange() =>
        _editor.Dispatcher.BeginInvoke(new Action(_overlay.RequestLayout), DispatcherPriority.Background);

    // ------------------------------------------------------------ minimap (#18)

    private void UpdateMinimap() => _minimap.Update(
        LambdaBoss.FormulaBar.Options.FormulaBarOptions.IsOn(LambdaBoss.FormulaBar.Options.FormulaBarOptions.Minimap)
        && (_overlay.IsEditing || _overlay.IsFloating));

    // ------------------------------------------------------------ dot chaining (#25, #28)

    private ChainOptions Options(string text) =>
        ((_namesGeneration == _generation ? _names : null) ?? _lastNames ?? ChainNames.Empty).OptionsFor(text);

    private void Chain()
    {
        var text = _editor.Text;
        var (start, end) = (_editor.SelectionStart, _editor.SelectionStart + _editor.SelectionLength);
        if (_editor.SelectionLength == 0)
            start = end = _editor.CaretOffset;
        var result = ChainTranspiler.ToChain(text, start, end, Options(text));
        if (result == text)
        {
            _overlay.SetStatus("Chain: no call here can be written as a chain.");
            return;
        }

        ReplaceText(result, CommonPrefix(text, result));
    }

    private void Expand()
    {
        var text = _editor.Text;
        var (start, end) = (_editor.SelectionStart, _editor.SelectionStart + _editor.SelectionLength);
        if (_editor.SelectionLength == 0)
            start = end = _editor.CaretOffset;
        var result = ChainTranspiler.ToNestedPart(text, start, end, Options(text));
        if (result == text)
        {
            _overlay.SetStatus("Expand: no chain here.");
            return;
        }

        ReplaceText(result, CommonPrefix(text, result));
    }

    /// <summary>
    ///     F9 or Ctrl+Click inside a chain link (#25): the chain's value up to that link, evaluated in
    ///     the formula with every chain nested (so LET names around it resolve). False when the offset
    ///     isn't in a link.
    /// </summary>
    private bool EvaluateLinkAt(int offset)
    {
        if (_results is null || _overlay.Source is null)
            return false;
        var text = _editor.Text;
        var options = Options(text);
        var link = ChainLinkTarget.At(ChainTranspiler.ChainLinks(text, options), offset);
        if (link is null || link.ChainStart < 0)
            return false;

        var replaced = text.Substring(0, link.ChainStart) + link.Nested + text.Substring(link.End);
        var full = ChainTranspiler.ToNested(replaced, options) ?? replaced;
        var at = ChainLinkTarget.NearestIndex(full, link.Nested, link.ChainStart);
        if (at < 0)
            return false;
        _results.EvaluateIn(full, at, at + link.Nested.Length);
        return true;
    }

    // ------------------------------------------------------------ the workbook's names

    /// <summary>
    ///     Reads the edited workbook's names on Excel's thread (Ready mode while the overlay edits)
    ///     for edit <paramref name="generation" />. A read of the same workbook under 5 s old is reused.
    /// </summary>
    private void CaptureNames(int generation, string? workbook)
    {
        var dispatcher = _editor.Dispatcher;
        ExcelAsyncUtil.QueueAsMacro(() =>
        {
            if (!ExcelGate.Allows("the chain names read"))
                return;
            ChainNames? names = null;
            try
            {
                names = ReadNames(workbook);
            }
            catch (Exception ex)
            {
                Logger.Error("FormulaBar/chain names", ex);
            }

            dispatcher.BeginInvoke(new Action(() => NamesArrived(generation, names)));
        });
    }

    /// <summary>Window thread: this edit's names (null: the read failed, so nothing is transpiled).</summary>
    private void NamesArrived(int generation, ChainNames? names)
    {
        if (names is not null)
            _lastNames = names;
        if (generation != _generation)
            return; // an earlier edit's
        _names = names;
        _namesGeneration = generation;
        if (_commitPending)
        {
            _namesTimer.Stop();
            RetryCommit();
        }
    }

    /// <summary>Enter again, now the names question is settled.</summary>
    private void RetryCommit()
    {
        _commitPending = false;
        if (!_overlay.IsEditing)
        {
            LambdaBoss.FormulaBar.Undo.KeyGate.Drop();
            return;
        }

        _overlay.SetStatus(null);
        _overlay.RetryCommit();
    }

    /// <summary>
    ///     Macro context: the workbook's defined names (with what they refer to), its tables, and the
    ///     library LAMBDAs. Its own snapshot: Check Formula's is left alone.
    /// </summary>
    private static ChainNames ReadNames(string? workbook)
    {
        // Every COM object fetched here is released before returning: left to the finalizer, an
        // object read late in the session could keep an automation-started Excel alive after Quit.
        dynamic app = ExcelDnaUtil.Application;
        object? books = null;
        object? wb = null;
        try
        {
            if (workbook is not null)
            {
                try
                {
                    books = (object)app.Workbooks;
                    wb = (object)((dynamic)books)[workbook];
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                    wb = null;
                }
            }

            wb ??= (object?)app.ActiveWorkbook;
            if (wb == null)
                return new ChainNames(Array.Empty<(string, string)>(), Array.Empty<string>(), LambdaHints.Catalog.Names());

            dynamic book = wb;
            string fullName = book.FullName;
            if (_readNames is not null && _readBook == fullName && DateTime.UtcNow - _readUtc < NamesReuse)
                return _readNames;

            // By index: a foreach over a COM collection through dynamic can fail to cast to IEnumerable.
            var pairs = new List<(string Name, string RefersTo)>();
            ForEachItem((object)book.Names, n => pairs.Add(((string)((dynamic)n).Name, (string)((dynamic)n).RefersTo)),
                skipBroken: true);
            var tables = new List<string>();
            ForEachItem((object)book.Worksheets, ws =>
                ForEachItem((object)((dynamic)ws).ListObjects, lo => tables.Add((string)((dynamic)lo).Name)));

            var result = new ChainNames(pairs, tables, LambdaHints.Catalog.Names());
            _readBook = fullName;
            _readUtc = DateTime.UtcNow;
            _readNames = result;
            return result;
        }
        finally
        {
            Evaluation.HiddenSheetEvaluator.Release(wb);
            Evaluation.HiddenSheetEvaluator.Release(books);
        }
    }

    /// <summary>Runs <paramref name="each" /> over a COM collection by index, releasing every item and the collection.</summary>
    private static void ForEachItem(object? collection, Action<object> each, bool skipBroken = false)
    {
        if (collection is null)
            return;
        try
        {
            dynamic items = collection;
            int count = items.Count;
            for (var i = 1; i <= count; i++)
            {
                object? item = null;
                try
                {
                    item = (object)items.Item(i);
                    each(item);
                }
                catch when (skipBroken)
                {
                    // A broken name: skip it.
                }
                finally
                {
                    Evaluation.HiddenSheetEvaluator.Release(item);
                }
            }
        }
        finally
        {
            Evaluation.HiddenSheetEvaluator.Release(collection);
        }
    }

    // ------------------------------------------------------------ helpers

    /// <summary>
    ///     Replaces the text as one undo step (only the part that changed), caret at
    ///     <paramref name="caret" />. What was folded stays folded where the same bracket is still there,
    ///     and undoing brings back text, caret and folds together.
    /// </summary>
    private void ReplaceText(string newText, int caret)
    {
        var old = _editor.Text;
        UpdateFoldings();
        var folded = _folding.AllFoldings.Where(f => f.IsFolded).Select(f => f.StartOffset).ToList();
        var prefix = CommonPrefix(old, newText);
        var suffix = 0;
        while (suffix < old.Length - prefix && suffix < newText.Length - prefix
                                            && old[old.Length - 1 - suffix] == newText[newText.Length - 1 - suffix])
            suffix++;
        var document = _editor.Document;
        caret = Math.Min(caret, newText.Length);
        using (document.RunUpdate())
        {
            document.Replace(prefix, old.Length - prefix - suffix, newText.Substring(prefix, newText.Length - prefix - suffix));
            _editor.Select(caret, 0);
            _editor.CaretOffset = caret;
            if (folded.Count > 0)
            {
                var after = folded.Select(f => CaretMap.AfterWhitespaceChange(old, f, newText, afterCharacter: true)).ToList();
                document.UndoStack.Push(new FoldState(this, folded, after));
                RestoreFoldsSoon(after);
            }
        }

        _editor.TextArea.Caret.BringCaretToView();
        _overlay.SetStatus(null);
    }

    /// <summary>Folds the calls whose brackets open at <paramref name="starts" />, once the text has settled.</summary>
    private void RestoreFoldsSoon(IReadOnlyCollection<int> starts) =>
        _editor.Dispatcher.BeginInvoke(new Action(() =>
        {
            UpdateFoldings();
            foreach (var f in _folding.AllFoldings)
                if (starts.Contains(f.StartOffset))
                    f.IsFolded = true;
            AfterFoldChange();
        }), DispatcherPriority.Normal);

    /// <summary>What was folded before and after a rewrite, for undo and redo.</summary>
    private sealed class FoldState : ICSharpCode.AvalonEdit.Document.IUndoableOperation
    {
        private readonly FormulaBarTextCommands _owner;
        private readonly IReadOnlyCollection<int> _before;
        private readonly IReadOnlyCollection<int> _after;

        public FoldState(FormulaBarTextCommands owner, IReadOnlyCollection<int> before, IReadOnlyCollection<int> after)
        {
            _owner = owner;
            _before = before;
            _after = after;
        }

        public void Undo() => _owner.RestoreFoldsSoon(_before);

        public void Redo() => _owner.RestoreFoldsSoon(_after);
    }

    private static int CommonPrefix(string a, string b)
    {
        var n = 0;
        while (n < a.Length && n < b.Length && a[n] == b[n])
            n++;
        return n;
    }
}
