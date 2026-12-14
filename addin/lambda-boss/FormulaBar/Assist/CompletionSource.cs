using LambdaBoss.FormulaBar.Text;

namespace LambdaBoss.FormulaBar.Assist;

/// <summary>What a completion item is, in the order the list offers them.</summary>
internal enum CompletionKind
{
    LetName,
    LambdaParameter,
    Native,
    WorkbookLambda,
    WorkbookName,
    Table,
    LibraryLambda
}

/// <summary>
///     One autocomplete entry (#24). <see cref="Arguments"/> is shown right-aligned;
///     <see cref="InsertsCall"/> items insert <c>NAME(</c> and leave the caret inside.
/// </summary>
internal sealed record CompletionItem(string Text, CompletionKind Kind, string Arguments, bool InsertsCall)
{
    public string Description => Kind switch
    {
        CompletionKind.LetName => "LET name",
        CompletionKind.LambdaParameter => "LAMBDA parameter",
        CompletionKind.Native => "Excel function",
        CompletionKind.WorkbookLambda => "Workbook LAMBDA",
        CompletionKind.WorkbookName => "Defined name",
        CompletionKind.Table => "Table",
        CompletionKind.LibraryLambda => "Library LAMBDA (may not be loaded in this workbook)",
        _ => ""
    } + (Arguments.Length > 0 ? $"\n{Text}({Arguments})" : "");
}

/// <summary>The name being typed at the caret: where it starts and what has been typed.</summary>
internal readonly record struct CompletionPrefix(int Start, string Text);

/// <summary>
///     Accepting a completion: replace <see cref="Length"/> characters at <see cref="Start"/> with
///     <see cref="Insert"/> and put the caret at <see cref="Caret"/>. <see cref="SwallowParen"/>: a
///     typed <c>(</c> that triggered it is already there and must not be typed again.
/// </summary>
internal readonly record struct CompletionEdit(int Start, int Length, string Insert, int Caret, bool SwallowParen);

/// <summary>The autocomplete list (#24): scope names first, then functions and names. Pure.</summary>
internal static class CompletionSource
{
    // Natives that read as values, not calls.
    private static readonly HashSet<string> NoBrackets = new(StringComparer.OrdinalIgnoreCase) { "TRUE", "FALSE" };

    /// <summary>
    ///     The name being typed before the caret, or null where nothing should complete (inside a
    ///     string or other literal, or a run that can't start a name, such as <c>12</c>). A dotted run
    ///     that isn't a name itself completes after its last dot (<c>A1:A9.FI</c> → <c>FI</c>, dot
    ///     chaining); <c>CEILING.M</c> completes whole.
    /// </summary>
    public static CompletionPrefix? PrefixAt(FormulaScan scan, int caret, Func<string, bool> isDottedPrefixKnown)
    {
        var text = scan.Text;
        if (caret < 0 || caret > text.Length || scan.IsInLiteral(caret))
            return null;
        var start = caret;
        while (start > 0 && FormulaScan.IsNameChar(text[start - 1]))
            start--;
        var run = text.Substring(start, caret - start);
        var dot = run.LastIndexOf('.');
        if (dot >= 0 && !isDottedPrefixKnown(run))
        {
            start += dot + 1;
            run = run.Substring(dot + 1);
        }

        if (run.Length == 0)
            return new CompletionPrefix(caret, "");
        if (!(char.IsLetter(run[0]) || run[0] == '_' || run[0] == '\\'))
            return null;
        return new CompletionPrefix(start, run);
    }

    /// <summary>True when some name the list could offer starts with the dotted run (so it isn't a chain).</summary>
    public static bool AnyStartsWith(IEnumerable<CompletionItem> items, string run) =>
        items.Any(i => i.Text.StartsWith(run, StringComparison.OrdinalIgnoreCase));

    /// <summary>Every name the list offers at the caret, best first, no duplicates.</summary>
    public static IReadOnlyList<CompletionItem> Build(FormulaScan scan, int caret, AssistCatalog catalog)
    {
        // The user's own names (scope, then the workbook's) are never displaced by a native of the
        // same name: a defined name "rate" must not complete as RATE(.
        var own = new List<CompletionItem>();
        foreach (var s in ScopeNames.At(scan, caret))
        {
            var args = s.LambdaParameters is { } lp ? string.Join(", ", lp.Select(p => p.Display)) : "";
            own.Add(new CompletionItem(s.Name, s.Kind == ScopeKind.LetName ? CompletionKind.LetName : CompletionKind.LambdaParameter,
                args, s.LambdaParameters is not null));
        }

        var scopeCount = own.Count;
        foreach (var (name, ps) in catalog.Workbook.Lambdas.OrderBy(l => l.Key, StringComparer.OrdinalIgnoreCase))
            own.Add(new CompletionItem(name, CompletionKind.WorkbookLambda, string.Join(", ", ps.Select(p => p.Display)), true));
        foreach (var name in catalog.Workbook.DefinedNames.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            own.Add(new CompletionItem(name, CompletionKind.WorkbookName, "", false));
        foreach (var name in catalog.Workbook.Tables.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            own.Add(new CompletionItem(name, CompletionKind.Table, "", false));

        var items = new List<CompletionItem>(own.Count + NativeItems.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(CompletionItem item)
        {
            if (seen.Add(item.Text))
                items.Add(item);
        }

        // Order shown: scope names, natives, workbook names, library LAMBDAs.
        foreach (var item in own.Take(scopeCount))
            Add(item);
        var ownNames = new HashSet<string>(own.Select(i => i.Text), StringComparer.OrdinalIgnoreCase);
        foreach (var item in NativeItems)
            if (!ownNames.Contains(item.Text))
                Add(item);
        foreach (var item in own.Skip(scopeCount))
            Add(item);

        foreach (var name in catalog.LibraryNames.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            if (seen.Contains(name))
                continue;
            var doc = catalog.LibraryDoc(name);
            var args = doc is null ? "" : string.Join(", ", doc.Parameters.Select(p => p.Required ? p.Name : $"[{p.Name}]"));
            Add(new CompletionItem(name, CompletionKind.LibraryLambda, args, true));
        }

        return items;
    }

    /// <summary>The native functions as completion items, built once.</summary>
    private static IReadOnlyList<CompletionItem> NativeItems => _nativeItems ??= ExcelFunctions.All
        .Where(n => !n.StartsWith("_", StringComparison.Ordinal))
        .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
        .Select(n => new CompletionItem(n.ToUpperInvariant(), CompletionKind.Native,
            AssistCatalog.Native(n)?.ArgumentList ?? "", !NoBrackets.Contains(n)))
        .ToList();

    private static IReadOnlyList<CompletionItem>? _nativeItems;

    /// <summary>The items starting with <paramref name="prefix"/> (any case), in list order.</summary>
    public static IReadOnlyList<CompletionItem> Filter(IReadOnlyList<CompletionItem> items, string prefix) =>
        prefix.Length == 0
            ? items
            : items.Where(i => i.Text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>
    ///     Accepting <paramref name="item"/> for the word at <paramref name="wordStart"/>: the whole
    ///     word is replaced (also its part after the caret), nothing else. With Tab or Enter a call gets
    ///     its <c>(</c>; when the accept comes from typing <c>(</c> (<paramref name="byParen"/>), only
    ///     the name goes in and the typed bracket follows.
    /// </summary>
    public static CompletionEdit Accept(string text, int wordStart, int caret, CompletionItem item, bool byParen)
    {
        var end = Math.Max(caret, wordStart);
        while (end < text.Length && FormulaScan.IsNameChar(text[end]))
            end++;
        var parenFollows = end < text.Length && text[end] == '(';
        if (byParen)
            return parenFollows
                ? new CompletionEdit(wordStart, end - wordStart, item.Text, wordStart + item.Text.Length + 1, true)
                : new CompletionEdit(wordStart, end - wordStart, item.Text, wordStart + item.Text.Length, false);
        var (insert, caretAfter) = Insertion(item, parenFollows);
        return new CompletionEdit(wordStart, end - wordStart, insert, wordStart + caretAfter, false);
    }

    /// <summary>
    ///     Whether Enter with the list open inserts the selected item (#553 review): only when the user
    ///     chose it with the arrow keys and the word typed is a strict prefix of it. Otherwise the list
    ///     closes and Enter commits, so a name typed in full never costs a second Enter or turns into
    ///     a call. Tab always inserts.
    /// </summary>
    public static bool EnterInserts(string typed, CompletionItem selected, bool selectionMoved) =>
        selectionMoved && typed.Length < selected.Text.Length
                       && selected.Text.StartsWith(typed, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    ///     The item to take for <paramref name="typed"/> without a list (Tab straight after a name):
    ///     the one spelled as typed, else the first that starts with it; null when none does.
    /// </summary>
    public static CompletionItem? Best(IReadOnlyList<CompletionItem> items, string typed)
    {
        if (typed.Length == 0)
            return null;
        var matches = Filter(items, typed);
        return matches.FirstOrDefault(i => string.Equals(i.Text, typed, StringComparison.OrdinalIgnoreCase))
               ?? (matches.Count > 0 ? matches[0] : null);
    }

    /// <summary>
    ///     What inserting <paramref name="item"/> over the typed prefix does: the text to put in and
    ///     where the caret goes after it (relative to the prefix start). A call gets <c>(</c> unless
    ///     one already follows, in which case the caret steps past it.
    /// </summary>
    public static (string Insert, int CaretAfter) Insertion(CompletionItem item, bool parenFollows)
    {
        if (!item.InsertsCall)
            return (item.Text, item.Text.Length);
        return parenFollows ? (item.Text, item.Text.Length + 1) : (item.Text + "(", item.Text.Length + 1);
    }
}
