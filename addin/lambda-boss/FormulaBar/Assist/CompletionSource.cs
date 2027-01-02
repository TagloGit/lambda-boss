using LambdaBoss.FormulaBar.Text;

namespace LambdaBoss.FormulaBar.Assist;

/// <summary>What a completion item is.</summary>
internal enum CompletionKind
{
    LetName,
    LambdaParameter,
    Value,
    Native,
    WorkbookLambda,
    WorkbookName,
    Table,
    Sheet,
    LibraryLambda,
    TableColumn,
    TablePart
}

/// <summary>
///     One autocomplete entry (#24). <see cref="InsertsCall"/> items insert <c>NAME(</c> and leave the
///     caret inside. <see cref="Insert"/> is what goes in when it isn't the text shown.
/// </summary>
internal sealed record CompletionItem(string Text, CompletionKind Kind, string Arguments, bool InsertsCall)
{
    public string? Insert { get; init; }

    /// <summary>One line about it: a function's arguments, what a name refers to, what a value means.</summary>
    public string Detail { get; init; } = Arguments;

    /// <summary>What the list calls its kind.</summary>
    public string KindName => Kind switch
    {
        CompletionKind.LetName => "LET name",
        CompletionKind.LambdaParameter => "parameter",
        CompletionKind.Value => "value",
        CompletionKind.Native => "function",
        CompletionKind.WorkbookLambda => "LAMBDA",
        CompletionKind.WorkbookName => "name",
        CompletionKind.Table => "table",
        CompletionKind.Sheet => "sheet",
        CompletionKind.LibraryLambda => "library, not loaded",
        CompletionKind.TableColumn => "column",
        _ => "table part"
    };
}

/// <summary>
///     Accepting a completion: replace <see cref="Length"/> characters at <see cref="Start"/> with
///     <see cref="Insert"/> and put the caret at <see cref="Caret"/>. <see cref="ClosesTable"/>: it wrote
///     the table's own <c>]</c>, just before the caret.
/// </summary>
internal readonly record struct CompletionEdit(int Start, int Length, string Insert, int Caret, bool ClosesTable = false);

/// <summary>The autocomplete list (#24): what it offers, in what order, and what accepting does. Pure.</summary>
internal sealed class CompletionSource
{
    /// <summary>Letters typed before the list opens by itself where a new LET name may be being typed.</summary>
    internal const int MaybeNewNameLetters = 3;

    // Natives that read as values, not calls.
    private static readonly HashSet<string> NoBrackets = new(StringComparer.OrdinalIgnoreCase) { "TRUE", "FALSE" };

    // Excel's own names for @ and # in a file, and ones it no longer offers.
    private static readonly HashSet<string> NotOffered = new(StringComparer.OrdinalIgnoreCase)
    {
        "ANCHORARRAY", "SINGLE", "CALL", "REGISTER.ID", "ECMA.CEILING", "ISO.CEILING"
    };

    /// <summary>The functions competitive and everyday formulas use most, offered before rarer ones.</summary>
    private static readonly HashSet<string> Common = new(
        ("SUM IF FILTER XLOOKUP LET LAMBDA INDEX SEQUENCE REDUCE SCAN MAP BYROW BYCOL MAKEARRAY TEXTSPLIT TEXTJOIN TEXTBEFORE TEXTAFTER "
         + "TAKE DROP VSTACK HSTACK UNIQUE SORT SORTBY SUMIFS COUNTIFS SUMPRODUCT COUNT COUNTA COUNTIF SUMIF MAX MIN AVERAGE MOD ROUND INT "
         + "MID LEFT RIGHT LEN XMATCH MATCH TOCOL TOROW WRAPROWS WRAPCOLS CHOOSECOLS CHOOSEROWS CHOOSE IFERROR IFNA IFS SWITCH AND OR NOT XOR "
         + "TEXT VALUE FIND SEARCH SUBSTITUTE REPLACE TRIM CONCAT CODE CHAR GROUPBY PIVOTBY ROW ROWS COLUMN COLUMNS ABS REGEXEXTRACT REGEXREPLACE "
         + "REGEXTEST EXPAND LARGE SMALL RAND RANK.EQ ISNUMBER ISERROR DATE TODAY REPT TRANSPOSE VLOOKUP OFFSET INDIRECT").Split(' '),
        StringComparer.OrdinalIgnoreCase);

    private readonly AssistCatalog _catalog;
    private IReadOnlyList<CompletionItem>? _global;

    public CompletionSource(AssistCatalog catalog) => _catalog = catalog;

    /// <summary>A whole name the list could offer starts with <paramref name="run" />, so its dot isn't a chain's.</summary>
    public bool AnyStartsWith(string run) =>
        Global.Any(i => i.Text.StartsWith(run, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    ///     The items for <paramref name="spot" />, best first. Names starting with what's typed come
    ///     first: the one spelled so, then the formula's own, then the rest with those this formula and
    ///     this workbook use, then everyday functions, ahead. Names with a later word starting so, and
    ///     names containing it, follow.
    /// </summary>
    public IReadOnlyList<CompletionItem> Match(FormulaScan scan, CompletionSpot spot) => spot.Kind switch
    {
        SpotKind.Value => spot.Values!.Where(v => v.Text.StartsWith(spot.Typed, StringComparison.OrdinalIgnoreCase)).Select(Item).ToList(),
        SpotKind.Sheet => Sheets().Where(s => s.Text.StartsWith(spot.Typed, StringComparison.OrdinalIgnoreCase)).ToList(),
        SpotKind.TablePart => TableParts(spot),
        _ => Names(scan, spot)
    };

    /// <summary>A fixed value; LAMBDA, among the functions GROUPBY takes, is the one that's called.</summary>
    private static CompletionItem Item(ArgumentValue v) =>
        new(v.Text, CompletionKind.Value, "", v.Text == "LAMBDA") { Detail = v.Meaning };

    private List<CompletionItem> Names(FormulaScan scan, CompletionSpot spot)
    {
        var typed = spot.Typed;
        var own = new List<CompletionItem>();
        foreach (var s in ScopeNames.At(scan, spot.Start + typed.Length))
        {
            var args = s.LambdaParameters is { } lp ? string.Join(", ", lp.Select(p => p.Display)) : "";
            own.Add(new CompletionItem(s.Name, s.Kind == ScopeKind.LetName ? CompletionKind.LetName : CompletionKind.LambdaParameter,
                args, s.LambdaParameters is not null && !spot.TakesFunction)
            {
                Detail = args.Length > 0 ? args : s.Value
            });
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ranked = new List<(CompletionItem Item, int Tier, int Group, int Score, int Order)>();

        void Add(IEnumerable<CompletionItem> items, int group)
        {
            foreach (var item in items)
            {
                var tier = Tier(item.Text, typed, spot.MaybeNewName || spot.LooksLikeCell);
                if (tier < 0 || !seen.Add(item.Text))
                    continue;
                // One letter is the start of a word sooner than all of T( or N(, unless it's a name of the user's.
                var exact = (typed.Length > 1 || IsOwnWord(item)) && string.Equals(item.Text, typed, StringComparison.OrdinalIgnoreCase);
                ranked.Add((item, tier, exact ? -1 : group, group < 2 ? 0 : Score(item, scan, typed), ranked.Count));
            }
        }

        // A name of the user's own hides a function spelled the same: a defined name "rate" isn't RATE(.
        Add(own, 0);
        Add(spot.Values?.Select(Item) ?? Array.Empty<CompletionItem>(), 1);
        if (!spot.LooksLikeCell)
            Add(Global, 2);

        return ranked.OrderBy(r => r.Tier).ThenBy(r => r.Group).ThenByDescending(r => r.Score)
            .ThenBy(r => r.Group < 2 ? r.Order : 0).ThenBy(r => r.Item.Text, StringComparer.OrdinalIgnoreCase)
            .Select(r => r.Item).ToList();
    }

    private int Score(CompletionItem item, FormulaScan scan, string typed)
    {
        var score = 0;
        scan.WordCounts.TryGetValue(item.Text, out var here);
        if (string.Equals(item.Text, typed, StringComparison.OrdinalIgnoreCase))
            here--; // the word being typed isn't a use of it
        if (here > 0)
            score += 40 + Math.Min(here, 5);
        if (_catalog.Workbook.Usage.TryGetValue(item.Text, out var n) && n > 0)
            score += 20 + Math.Min(n, 10);
        if (item.Kind is CompletionKind.WorkbookLambda or CompletionKind.WorkbookName or CompletionKind.Table)
            score += 12;
        else if (item.Kind == CompletionKind.Native && Common.Contains(item.Text))
            score += 10;
        else if (item.Kind is CompletionKind.LibraryLambda or CompletionKind.Sheet)
            score -= 10;
        return score;
    }

    /// <summary>
    ///     How <paramref name="name" /> matches what's typed: 0 starts with it, 1 a later word of it
    ///     does (<c>unit_cost</c>, <c>array.BIROW</c>, <c>taxRate</c>), 2 contains it (three letters or
    ///     more), -1 not at all.
    /// </summary>
    internal static int Tier(string name, string typed, bool prefixOnly = false)
    {
        if (typed.Length == 0 || name.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
            return 0;
        if (prefixOnly || typed.Length < 2)
            return -1;
        var contained = false;
        for (var i = name.IndexOf(typed, 1, StringComparison.OrdinalIgnoreCase); i > 0;
             i = i + 1 < name.Length ? name.IndexOf(typed, i + 1, StringComparison.OrdinalIgnoreCase) : -1)
        {
            if (name[i - 1] is '_' or '.' or ' ' || (char.IsLower(name[i - 1]) && char.IsUpper(name[i])))
                return 1;
            contained = true;
        }

        return contained && typed.Length >= 3 ? 2 : -1;
    }

    /// <summary>Everything but the formula's own names: the workbook's, the natives, the library's.</summary>
    private IReadOnlyList<CompletionItem> Global => _global ??= BuildGlobal();

    private List<CompletionItem> BuildGlobal()
    {
        var book = _catalog.Workbook;
        var items = new List<CompletionItem>(1200);
        foreach (var (name, ps) in book.Lambdas)
        {
            var args = string.Join(", ", ps.Select(p => p.Display));
            items.Add(new CompletionItem(name, CompletionKind.WorkbookLambda, args, true) { Detail = WithSummary(args, _catalog.Summary(name)) });
        }

        foreach (var name in book.DefinedNames)
            items.Add(new CompletionItem(name, CompletionKind.WorkbookName, "", false)
            {
                Detail = book.Comments.TryGetValue(name, out var c) ? c : book.Targets.TryGetValue(name, out var t) ? t : ""
            });
        foreach (var name in book.Tables)
            items.Add(new CompletionItem(name, CompletionKind.Table, "", false)
            {
                Detail = book.Columns.TryGetValue(name, out var columns) ? string.Join(", ", columns) : ""
            });

        var own = new HashSet<string>(items.Select(i => i.Text), StringComparer.OrdinalIgnoreCase);
        items.AddRange(Natives.Where(n => !own.Contains(n.Text)));
        items.AddRange(Sheets());

        // A library LAMBDA that's loaded, under any prefix, is offered as the workbook's.
        var loaded = new HashSet<string>(book.Lambdas.Keys.Select(LastPart), StringComparer.OrdinalIgnoreCase);
        foreach (var name in _catalog.LibraryNames)
        {
            if (own.Contains(name) || loaded.Contains(LastPart(name)) || ExcelFunctions.IsNative(name))
                continue;
            var doc = _catalog.LibraryDoc(name);
            var args = doc is null ? "" : string.Join(", ", doc.Parameters.Select(p => p.Required ? p.Name : $"[{p.Name}]"));
            items.Add(new CompletionItem(name, CompletionKind.LibraryLambda, args, true) { Detail = WithSummary(args, doc?.Summary) });
        }

        return items;
    }

    private static string WithSummary(string args, string? summary) =>
        string.IsNullOrEmpty(summary) ? args : args.Length == 0 ? summary! : $"{args}: {summary}";

    private static string LastPart(string name) => name.Substring(name.LastIndexOf('.') + 1);

    private IEnumerable<CompletionItem> Sheets() => _catalog.Workbook.Sheets.Select(name =>
        new CompletionItem(name, CompletionKind.Sheet, "", false) { Insert = QuoteSheet(name) + "!" });

    /// <summary>A sheet's name as a formula writes it: quoted unless it's a plain word that isn't an address.</summary>
    internal static string QuoteSheet(string name)
    {
        var plain = FormulaScan.IsIdentifier(name) && name.IndexOf('\\') < 0 && name.IndexOf('?') < 0
                    && !CompletionSpots.IsCell(name) && !IsR1C1(name);
        return plain ? name : "'" + name.Replace("'", "''") + "'";
    }

    private static bool IsR1C1(string name)
    {
        var rest = name.ToUpperInvariant().TrimStart('R');
        rest = new string(rest.SkipWhile(char.IsDigit).ToArray());
        return rest.Length == 0 || (rest[0] == 'C' && rest.Skip(1).All(char.IsDigit));
    }

    /// <summary>The native functions as completion items, built once.</summary>
    private static IReadOnlyList<CompletionItem> Natives => _natives ??= ExcelFunctions.All
        .Where(n => !n.StartsWith("_", StringComparison.Ordinal) && !NotOffered.Contains(n))
        .Select(n => new CompletionItem(n.ToUpperInvariant(), CompletionKind.Native,
            AssistCatalog.Native(n)?.ArgumentList ?? "", !NoBrackets.Contains(n)))
        .ToList();

    private static IReadOnlyList<CompletionItem>? _natives;

    // ------------------------------------------------------------ tables

    private static readonly (string Text, string Detail)[] Parts =
    {
        ("@", "This row"),
        ("#All", "The whole table with headers and totals"),
        ("#Data", "The data rows"),
        ("#Headers", "The header row"),
        ("#Totals", "The totals row"),
        ("#This Row", "This row")
    };

    private List<CompletionItem> TableParts(CompletionSpot spot)
    {
        if (_catalog.Workbook.ColumnsOf(spot.Table) is not { } columns)
            return new List<CompletionItem>();
        var items = columns.Select(c => new CompletionItem(c, CompletionKind.TableColumn, "", false) { Insert = ColumnText(c, spot) })
            .ToList();
        if (!spot.AfterAt)
            items.AddRange(Parts.Where(p => p.Text != "@" || (spot.Depth == 1 && !spot.AfterPart))
                .Select(p => new CompletionItem(p.Text, CompletionKind.TablePart, "", false)
                {
                    Detail = p.Detail,
                    Insert = spot.AfterPart ? $"[{p.Text}]" : p.Text
                }));
        var typed = spot.Typed.Replace("'", "");
        return items.Select((item, order) => (item, order, tier: Tier(item.Text, typed)))
            .Where(x => x.tier >= 0)
            .OrderBy(x => string.Equals(x.item.Text, typed, StringComparison.OrdinalIgnoreCase) ? -1 : x.tier).ThenBy(x => x.order)
            .Select(x => x.item).ToList();
    }

    /// <summary>
    ///     A column as it's written at <paramref name="spot" />: its special characters escaped, in
    ///     brackets of its own where a bare name wouldn't read (after <c>@</c> or another part, or with
    ///     a comma or colon in it).
    /// </summary>
    private static string ColumnText(string column, CompletionSpot spot)
    {
        var sb = new System.Text.StringBuilder(column.Length + 4);
        foreach (var c in column)
        {
            if (c is '[' or ']' or '#' or '\'' or '@')
                sb.Append('\'');
            sb.Append(c);
        }

        var plainWord = column.All(c => char.IsLetterOrDigit(c) || c == '_');
        var plain = column.All(c => char.IsLetterOrDigit(c) || c is '_' or ' ' or '.');
        var wrap = spot.Depth == 1 && (spot.AfterPart || (spot.AfterAt ? !plainWord : !plain));
        return wrap ? $"[{sb}]" : sb.ToString();
    }

    // ------------------------------------------------------------ opening and accepting

    /// <summary>Whether the list opens by itself here, once something is typed.</summary>
    public static bool OpensByItself(CompletionSpot spot, IReadOnlyList<CompletionItem> items)
    {
        if (items.Count == 0 || spot.InsideWord || NothingToAdd(spot, items))
            return false;
        if (spot.Kind != SpotKind.Name)
            return true;
        if (spot.Typed.Length == 0)
            return spot.Values is not null;
        return !spot.MaybeNewName || spot.Typed.Length >= MaybeNewNameLetters
                                  || items.Any(i => i.Kind is CompletionKind.LetName or CompletionKind.LambdaParameter);
    }

    /// <summary>The only item is what's typed already.</summary>
    private static bool NothingToAdd(CompletionSpot spot, IReadOnlyList<CompletionItem> items) =>
        items.Count == 1 && IsFinished(spot, items[0]);

    /// <summary><paramref name="item" /> is what's typed already, and isn't a function that would get its bracket.</summary>
    public static bool IsFinished(CompletionSpot spot, CompletionItem item) =>
        !item.InsertsCall && string.Equals(item.Insert ?? item.Text, spot.Typed, StringComparison.OrdinalIgnoreCase);

    /// <summary>A name of the user's, a fixed value or a table part: it means something as it stands, without a bracket.</summary>
    private static bool IsOwnWord(CompletionItem item) =>
        !item.InsertsCall || item.Kind is CompletionKind.LetName or CompletionKind.LambdaParameter or CompletionKind.WorkbookLambda;

    /// <summary>
    ///     Whether Enter accepts rather than writes the cell (<paramref name="option" />: the value of
    ///     <c>accept</c>; <c>tab-pick</c> is only for what was picked with the arrows): the word
    ///     typed is the unfinished start of the item, or the item was picked with the arrows, which is
    ///     asking for it. Otherwise a word that means something already (a name, a table, a cell
    ///     reference) is never changed.
    /// </summary>
    public static bool EnterAccepts(string option, CompletionSpot spot, IReadOnlyList<CompletionItem> items, CompletionItem selected, bool moved)
    {
        var typed = spot.Typed;
        bool IsTyped(CompletionItem i) => string.Equals(i.Text, typed, StringComparison.OrdinalIgnoreCase);
        if (option == "tab" || IsTyped(selected))
            return false;
        if (moved)
            return true;
        if (option == "tab-pick")
            return false;
        return !spot.LooksLikeCell && !items.Any(i => IsOwnWord(i) && IsTyped(i))
                                   && (typed.Length > 0 && selected.Text.StartsWith(typed, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    ///     Puts <paramref name="item" /> in place of the word at <paramref name="spot" /> (also its part
    ///     after the caret). A function gets its <c>(</c>, or steps past one that's there already; with
    ///     <paramref name="autoBrackets" /> also the closing one, the caret between.
    /// </summary>
    public static CompletionEdit Accept(string text, int caret, CompletionSpot spot, CompletionItem item, bool autoBrackets)
    {
        var start = spot.Start;
        var end = Math.Max(caret, start);
        var insert = item.Insert ?? item.Text;
        switch (spot.Kind)
        {
            case SpotKind.Value when !item.InsertsCall:
                return new CompletionEdit(start, end - start, insert, start + insert.Length);
            case SpotKind.Sheet:
                return new CompletionEdit(start, end - start, insert, start + insert.Length);
            case SpotKind.TablePart:
            {
                // The rest of a part being changed: up to its bracket, when that comes before anything else.
                var rest = end;
                while (rest < text.Length && text[rest] is not (']' or '[' or ',' or '(' or ')' or '"' or '\n'))
                    rest++;
                var closed = rest < text.Length && text[rest] == ']';
                if (closed)
                    end = rest;
                // Inside two brackets a typed ] could mean either, so it's left to the user, as in Excel.
                var close = autoBrackets && !closed && insert != "@" && spot.Depth == 1 ? "]" : "";
                return new CompletionEdit(start, end - start, insert + close, start + insert.Length + close.Length, close.Length > 0);
            }
        }

        end = Math.Max(end, spot.WordEnd);
        if (item.Kind == CompletionKind.Sheet && end < text.Length && text[end] == '!')
            end++;
        if (!item.InsertsCall || (spot.TakesFunction && item.Text != "LAMBDA"))
            return new CompletionEdit(start, end - start, insert, start + insert.Length);
        if (end < text.Length && text[end] == '(')
            return new CompletionEdit(start, end - start, insert, start + insert.Length + 1);
        var pair = autoBrackets && AutoBrackets.CanCloseBefore(text, end);
        return new CompletionEdit(start, end - start, insert + (pair ? "()" : "("), start + insert.Length + 1);
    }
}
