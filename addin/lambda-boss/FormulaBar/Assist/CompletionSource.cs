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
        var items = new List<CompletionItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(CompletionItem item)
        {
            if (seen.Add(item.Text))
                items.Add(item);
        }

        foreach (var s in ScopeNames.At(scan, caret))
        {
            var args = s.LambdaParameters is { } lp ? string.Join(", ", lp.Select(p => p.Display)) : "";
            Add(new CompletionItem(s.Name, s.Kind == ScopeKind.LetName ? CompletionKind.LetName : CompletionKind.LambdaParameter,
                args, s.LambdaParameters is not null));
        }

        foreach (var name in ExcelFunctions.All.Where(n => !n.StartsWith("_", StringComparison.Ordinal))
                     .OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            var sig = AssistCatalog.Native(name);
            Add(new CompletionItem(name.ToUpperInvariant(), CompletionKind.Native, sig?.ArgumentList ?? "", !NoBrackets.Contains(name)));
        }

        foreach (var (name, ps) in catalog.Workbook.Lambdas.OrderBy(l => l.Key, StringComparer.OrdinalIgnoreCase))
            Add(new CompletionItem(name, CompletionKind.WorkbookLambda, string.Join(", ", ps.Select(p => p.Display)), true));
        foreach (var name in catalog.Workbook.DefinedNames.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            Add(new CompletionItem(name, CompletionKind.WorkbookName, "", false));
        foreach (var name in catalog.Workbook.Tables.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            Add(new CompletionItem(name, CompletionKind.Table, "", false));

        foreach (var name in catalog.LibraryNames.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            var doc = catalog.LibraryDoc(name);
            var args = doc is null ? "" : string.Join(", ", doc.Parameters.Select(p => p.Required ? p.Name : $"[{p.Name}]"));
            Add(new CompletionItem(name, CompletionKind.LibraryLambda, args, true));
        }

        return items;
    }

    /// <summary>The items starting with <paramref name="prefix"/> (any case), in list order.</summary>
    public static IReadOnlyList<CompletionItem> Filter(IReadOnlyList<CompletionItem> items, string prefix) =>
        prefix.Length == 0
            ? items
            : items.Where(i => i.Text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();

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
