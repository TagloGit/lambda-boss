using System.Windows.Input;
using System.Windows.Threading;

using ExcelDna.Integration;

using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Editing;

using LambdaBoss.Commands;
using LambdaBoss.Common;
using LambdaBoss.FormulaBar.Editor;

namespace LambdaBoss.FormulaBar.Assist;

/// <summary>
///     Editor assistance on the formula bar overlay (spec 0023, #543): ghost arguments at any depth
///     (#3), missing / too-many argument markers by name (#12), and autocomplete with LET names first
///     (#24). Runs on the overlay's WPF thread; the workbook's names are read on Excel's thread when
///     editing starts and posted back.
///     <para>
///         Keys while the completion list is open: Tab or Enter inserts the selected item (a function
///         as <c>NAME(</c>, caret inside), Esc closes the list; none of them reach the overlay, so Enter
///         doesn't also commit the formula. Ctrl+Space opens the list at any time.
///     </para>
/// </summary>
internal sealed class FormulaBarAssist
{
    private readonly FormulaBarOverlay _overlay;
    private readonly TextEditor _editor;
    private readonly HintGenerator _ghosts = new(HintStyle.Ghost);
    private readonly HintGenerator _problems = new(HintStyle.Problem);
    private readonly Dispatcher _dispatcher;

    private AssistNames _names = AssistNames.Empty;
    private CompletionWindow? _completion;
    private bool _checkAll;
    private bool _fixingCaret;
    private int _lastCaretOffset;

    private FormulaBarAssist(FormulaBarOverlay overlay)
    {
        _overlay = overlay;
        _editor = overlay.Editor;
        _dispatcher = overlay.Dispatcher;

        var view = _editor.TextArea.TextView;
        view.ElementGenerators.Add(_ghosts);
        view.ElementGenerators.Add(_problems);

        _editor.TextChanged += (_, _) =>
        {
            _checkAll = false;
            Refresh();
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
            CaptureNames();
            Refresh();
        };
        overlay.EditEnded += (_, _) =>
        {
            CloseCompletion();
            Refresh();
        };
    }

    /// <summary>Adds the assistance to an overlay. Window thread.</summary>
    public static FormulaBarAssist Attach(FormulaBarOverlay overlay) => new(overlay);

    private static bool GhostsOn => Settings.Current.FormulaBarGhostArguments;

    private static bool AutocompleteOn => Settings.Current.FormulaBarAutocomplete;

    private AssistCatalog Catalog() =>
        new(_names, LambdaHints.Catalog.TryGetDoc, () => LambdaHints.Catalog.Names());

    // ------------------------------------------------------------ hints (#3, #12)

    private void Refresh()
    {
        try
        {
            IReadOnlyList<InlineHint> ghosts = Array.Empty<InlineHint>();
            IReadOnlyList<InlineHint> problems = Array.Empty<InlineHint>();
            if (_overlay.IsEditing && GhostsOn)
            {
                var scan = FormulaScan.Scan(_editor.Text);
                var catalog = Catalog();
                var caret = _editor.CaretOffset;
                ghosts = ArgumentHints.Ghosts(scan, caret, catalog);
                problems = ArgumentHints.Problems(scan, caret, catalog, _checkAll);
            }

            var changed = _ghosts.SetHints(ghosts);
            changed |= _problems.SetHints(problems);
            if (changed)
                _editor.TextArea.TextView.Redraw();
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/assist hints", ex);
        }
    }

    private void OnCaretMoved()
    {
        if (_fixingCaret)
            return;
        Refresh();
        try
        {
            FixCaretAtHint();
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/assist caret", ex);
        }

        _lastCaretOffset = _editor.CaretOffset;
    }

    /// <summary>
    ///     The caret never rests after a hint: arrowing right onto a hint's far side steps over the
    ///     next character instead, and any other landing there (End, a click on the hint) goes to
    ///     the hint's near side, where the typed text ends.
    /// </summary>
    private void FixCaretAtHint()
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
        if (caret.VisualColumn == natural)
            return;

        _fixingCaret = true;
        try
        {
            if (offset == _lastCaretOffset && caret.VisualColumn > natural && offset < document.TextLength)
                caret.Offset = offset + 1;
            else
                caret.Position = new TextViewPosition(caret.Location);
        }
        finally
        {
            _fixingCaret = false;
        }

        Refresh();
    }

    // ------------------------------------------------------------ keys

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_overlay.IsEditing)
            return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;

        if (_completion is { } window && mods == ModifierKeys.None)
        {
            switch (key)
            {
                case Key.Enter or Key.Tab when window.CompletionList.SelectedItem is not null:
                    window.CompletionList.RequestInsertion(e);
                    e.Handled = true;
                    return;
                case Key.Enter or Key.Tab:
                    CloseCompletion();
                    break; // nothing selected: Enter commits, Tab indents, as without the list
                case Key.Escape:
                    CloseCompletion();
                    e.Handled = true;
                    return;
            }
        }

        if (key == Key.Space && mods == ModifierKeys.Control)
        {
            e.Handled = true;
            OpenCompletion(explicitly: true);
            return;
        }

        if (key == Key.Enter && mods == ModifierKeys.None)
        {
            // An Enter attempt shows every missing argument, also in the call being typed (#12). The
            // overlay then commits as usual; if Excel refuses, the markers say why.
            _checkAll = true;
            Refresh();
        }
    }

    private void OnTextEntering(object sender, TextCompositionEventArgs e)
    {
        // A bracket, comma or operator ends the name: close the list and type the character.
        if (_completion is not null && e.Text.Length > 0 && !FormulaScan.IsNameChar(e.Text[0]))
            CloseCompletion();
    }

    private void OnTextEntered(object sender, TextCompositionEventArgs e)
    {
        if (_completion is null && e.Text.Length == 1 && FormulaScan.IsNameChar(e.Text[0]))
            OpenCompletion(explicitly: false);
    }

    // ------------------------------------------------------------ autocomplete (#24)

    private void OpenCompletion(bool explicitly)
    {
        try
        {
            if (!_overlay.IsEditing || (!explicitly && !AutocompleteOn))
                return;
            var text = _editor.Text;
            var caret = _editor.CaretOffset;
            if (!explicitly && caret < text.Length && FormulaScan.IsNameChar(text[caret]))
                return; // typing inside a word

            var scan = FormulaScan.Scan(text);
            var all = CompletionSource.Build(scan, caret, Catalog());
            if (CompletionSource.PrefixAt(scan, caret, run => CompletionSource.AnyStartsWith(all, run)) is not { } prefix)
                return;
            if (!explicitly && prefix.Text.Length < 2)
                return;
            var items = CompletionSource.Filter(all, prefix.Text);
            if (items.Count == 0)
                return;
            if (!explicitly && items.Count == 1 && string.Equals(items[0].Text, prefix.Text, StringComparison.OrdinalIgnoreCase))
                return; // already typed in full

            CloseCompletion();
            var window = new CompletionWindow(_editor.TextArea)
            {
                StartOffset = prefix.Start,
                EndOffset = caret,
                Width = AssistCompletionData.RowWidth + 40,
                CloseWhenCaretAtBeginning = !explicitly
            };
            var data = window.CompletionList.CompletionData;
            for (var i = 0; i < items.Count; i++)
                data.Add(new AssistCompletionData(items[i], items.Count - i));
            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(_completion, window))
                    _completion = null;
            };
            _completion = window;
            window.Show();
            if (prefix.Text.Length > 0)
                window.CompletionList.SelectItem(prefix.Text);
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/assist completion", ex);
        }
    }

    private void CloseCompletion()
    {
        var window = _completion;
        _completion = null;
        window?.Close();
    }

    // ------------------------------------------------------------ the workbook's names

    /// <summary>Reads the workbook's names on Excel's thread (Excel stays in Ready mode while the overlay edits) and posts them back.</summary>
    private void CaptureNames()
    {
        ExcelAsyncUtil.QueueAsMacro(() =>
        {
            AssistNames names;
            try
            {
                names = ReadNames();
            }
            catch (Exception ex)
            {
                Logger.Error("FormulaBar/assist names", ex);
                return;
            }

            _dispatcher.BeginInvoke(new Action(() =>
            {
                _names = names;
                Refresh();
            }));
        });
    }

    /// <summary>
    ///     Macro context. Check Formula's <see cref="WorkbookNames"/> snapshot (refreshed by this
    ///     too) gives the tables; each name's <c>RefersTo</c> gives the LAMBDAs' parameters.
    /// </summary>
    private static AssistNames ReadNames()
    {
        dynamic app = ExcelDnaUtil.Application;
        FormulaNameContext context = WorkbookNames.Capture(app);
        var pairs = new List<(string Name, string RefersTo)>();
        var wb = app.ActiveWorkbook;
        if (wb != null)
        {
            foreach (var n in wb.Names)
            {
                try
                {
                    pairs.Add(((string)n.Name, (string)n.RefersTo));
                }
                catch
                {
                    // A broken name: skip it.
                }
            }
        }

        return AssistNames.From(pairs, context.Tables.Keys);
    }
}
