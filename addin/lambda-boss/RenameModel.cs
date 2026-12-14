namespace LambdaBoss;

internal enum RenameTargetKind
{
    DefinedName,
    LetName
}

/// <summary>
///     A name Ctrl+Shift+R or Ctrl+F3 can rename (spec 0022, job 3): a defined name (with its scope,
///     <see cref="Sheet" /> null for the workbook) or a LET name / LAMBDA parameter of the active
///     cell's formula (written at <see cref="NameStart" />).
/// </summary>
internal sealed record RenameTarget(
    RenameTargetKind Kind,
    string Name,
    string? Sheet = null,
    string RefersTo = "",
    bool Hidden = false,
    bool IsLibrary = false,
    int NameStart = -1,
    string? Where = null,
    int Uses = 0)
{
    /// <summary>As <c>Name.Name</c> gives it: <c>mp</c> or <c>Case!mp</c>.</summary>
    public string FullName => Sheet is null ? Name : A1.SheetPrefix(Sheet) + Name;

    public bool IsDefined => Kind == RenameTargetKind.DefinedName;

    public string ScopeLabel => IsDefined ? Sheet is null ? "workbook" : $"on {Sheet}" : "LET";

    /// <summary>The list row: name, what it is, scope.</summary>
    public string ListLabel
    {
        get
        {
            var what = IsDefined ? Shorten(RefersTo, 36) : Where ?? "LET name";
            var scope = IsDefined ? Sheet ?? "wb" : "LET";
            return $"{Name,-14} {what,-36} {scope}";
        }
    }

    private static string Shorten(string text, int max)
    {
        var flat = text.Replace("\r", "").Replace('\n', ' ');
        return flat.Length <= max ? flat : flat[..(max - 1)] + "…";
    }

    public static RenameTarget Defined(string fullName, string refersTo, bool hidden = false, bool isLibrary = false)
    {
        var (sheet, local) = A1.SplitNameKey(fullName);
        return new RenameTarget(RenameTargetKind.DefinedName, local, sheet, refersTo, hidden, isLibrary);
    }

    public static RenameTarget Let(LetBindingItem b) =>
        new(RenameTargetKind.LetName, b.Name, NameStart: b.NameStart, Where: b.Where, Uses: b.Uses);
}

/// <summary>A formula somewhere in the workbook: a cell's (<see cref="IsName" /> false) or a name's RefersTo.</summary>
/// <param name="Where">For the user: <c>Case!H3</c>, or the name.</param>
/// <param name="Sheet">The sheet an unqualified name in it resolves on: the cell's sheet, a sheet name's sheet, null for a workbook name.</param>
internal sealed record NameSite(string Where, string? Sheet, string Formula, bool IsName);

/// <summary>What renaming a defined name touches: counts for the preview and the formulas that read it.</summary>
internal sealed record RenameImpact(
    int Formulas,
    int Sheets,
    int Names,
    int StringMentions,
    IReadOnlyList<NameSite> Reading)
{
    public static readonly RenameImpact None = new(0, 0, 0, 0, Array.Empty<NameSite>());

    /// <summary>"14 formulas on 3 sheets, 2 names".</summary>
    public string Describe()
    {
        var parts = new List<string>
        {
            $"{Formulas} formula{(Formulas == 1 ? "" : "s")}" + (Formulas > 0 ? $" on {Sheets} sheet{(Sheets == 1 ? "" : "s")}" : "")
        };
        if (Names > 0)
            parts.Add($"{Names} name{(Names == 1 ? "" : "s")}");
        return string.Join(", ", parts);
    }
}

/// <summary>
///     The pure parts of a defined-name rename (spec 0022, job 3): which defined name a use reads,
///     the candidates for "the name at hand", and what a rename touches.
/// </summary>
internal static class NameRenaming
{
    /// <summary>
    ///     True when <paramref name="use" />, in a formula resolved on <paramref name="contextSheet" />,
    ///     reads <paramref name="target" />. Unqualified: a name on the context sheet wins over the
    ///     workbook's. Qualified (<c>Other!mp</c>): Other's own name, else the workbook's.
    ///     <paramref name="sheetLevel" /> says whether a sheet has its own name of that spelling.
    /// </summary>
    public static bool Reads(NameUse use, string? contextSheet, RenameTarget target, Func<string, string, bool> sheetLevel)
    {
        if (!FormulaScopes.NameEquals(use.Name, target.Name))
            return false;
        var sheet = contextSheet;
        if (use.Qualifier is { } q)
        {
            if (q.Contains('[')) return false; // another workbook
            sheet = A1.SplitNameKey(q + "!x").Sheet;
        }

        if (sheet is not null && sheetLevel(sheet, use.Name))
            return target.Sheet is not null && string.Equals(target.Sheet, sheet, StringComparison.OrdinalIgnoreCase);
        return target.Sheet is null;
    }

    /// <summary>
    ///     The candidates for Ctrl+Shift+R in Ready mode, in order: the names whose range covers the
    ///     active cell (so a spill anchor named <c>mp</c> offers <c>mp</c> first), then the cell's LET
    ///     names and LAMBDA parameters, then the defined names its formula reads. A defined name
    ///     appears once.
    /// </summary>
    public static IReadOnlyList<RenameTarget> Candidates(IEnumerable<RenameTarget> covering,
        IEnumerable<LetBindingItem> lets, IEnumerable<RenameTarget> read)
    {
        var list = new List<RenameTarget>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in covering)
            if (seen.Add(c.FullName))
                list.Add(c);
        list.AddRange(lets.Select(RenameTarget.Let));
        foreach (var r in read)
            if (seen.Add(r.FullName))
                list.Add(r);
        return list;
    }

    /// <summary>
    ///     What renaming <paramref name="target" /> touches across <paramref name="sites" />: the
    ///     formulas and names that read it (its own RefersTo left out), the sheets they're on, and the
    ///     string literals that mention it, which a rename doesn't follow. Formulas that don't
    ///     contain the spelling aren't parsed, so this is cheap on a case workbook.
    /// </summary>
    public static RenameImpact Measure(RenameTarget target, IEnumerable<NameSite> sites, Func<string, string, bool> sheetLevel)
    {
        var reading = new List<NameSite>();
        int formulas = 0, names = 0, mentions = 0;
        var sheets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var site in sites)
        {
            if (site.Formula.IndexOf(target.Name, StringComparison.OrdinalIgnoreCase) < 0)
                continue;
            if (site.IsName && string.Equals(site.Where, target.FullName, StringComparison.OrdinalIgnoreCase))
                continue;
            mentions += DefinedNameRename.StringMentions(site.Formula, target.Name);
            IReadOnlyList<NameUse> uses;
            try
            {
                uses = DefinedNameRename.FreeUses(site.Formula, target.Name);
            }
            catch (FormatException)
            {
                continue;
            }

            if (!uses.Any(u => Reads(u, site.Sheet, target, sheetLevel)))
                continue;
            reading.Add(site);
            if (site.IsName)
                names++;
            else
            {
                formulas++;
                if (site.Sheet is not null)
                    sheets.Add(site.Sheet);
            }
        }

        return new RenameImpact(formulas, sheets.Count, names, mentions, reading);
    }

    /// <summary>
    ///     The places where renaming to <paramref name="newName" /> would hand a use of the name to a
    ///     LET name or LAMBDA parameter: up to <paramref name="max" /> of the reading sites.
    /// </summary>
    public static IReadOnlyList<string> Captures(RenameTarget target, RenameImpact impact, string newName, int max = 5)
    {
        var found = new List<string>();
        foreach (var site in impact.Reading)
        {
            try
            {
                if (DefinedNameRename.Captures(site.Formula, target.Name, newName).Count > 0)
                    found.Add(site.Where);
            }
            catch (FormatException)
            {
                // Unreadable: nothing to say about it.
            }

            if (found.Count >= max)
                break;
        }

        return found;
    }
}

/// <summary>What Enter on a rename writes: the target and its new name (and, for a LET name, the new formula).</summary>
internal sealed record RenameCommit(RenameTarget Target, string NewName, string? NewFormula);

/// <summary>
///     Ctrl+Shift+R's and Ctrl+F3's box (spec 0022, job 3). With several candidates (or Ctrl+F3) it
///     opens on a list: typing filters it (<see cref="FuzzyMatcher" />), Up and Down move, Enter
///     picks. A picked name seeds the box, and the box shows what the rename touches
///     ("mp → map: 14 formulas on 3 sheets, 2 names"), what it won't follow, and why it's refused
///     (taken, invalid, a function, a capture). The counts for a defined name arrive from Excel's
///     thread through <see cref="SetImpact" />; until then Enter waits.
/// </summary>
internal sealed class RenameModel : INameBoxModel
{
    private readonly IReadOnlyList<RenameTarget> _candidates;
    private readonly bool _namesWindow;
    private readonly IReadOnlyList<ExistingName> _existing;
    private readonly ICollection<string> _libraryNames;
    private readonly string? _cellFormula;
    private readonly FormulaScopes? _scopes;
    private readonly Action<RenameTarget> _requestImpact;
    private readonly Action<RenameCommit> _commit;
    private readonly Action? _openNameManager;
    private List<RenameTarget> _filtered = new();
    private int _index;
    private RenameImpact? _impact;

    /// <param name="candidates">What can be renamed, in the order to list them.</param>
    /// <param name="namesWindow">Ctrl+F3: always the list, headed "Names".</param>
    /// <param name="existing">Every defined name (all scopes) and Table, for the taken check.</param>
    /// <param name="cellFormula">The active cell's formula, for a LET rename.</param>
    /// <param name="requestImpact">Asks Excel's thread to count a defined name's uses; the answer comes to <see cref="SetImpact" />.</param>
    public RenameModel(IReadOnlyList<RenameTarget> candidates, bool namesWindow, IReadOnlyList<ExistingName> existing,
        ICollection<string> libraryNames, string? cellFormula, Action<RenameTarget> requestImpact,
        Action<RenameCommit> commit, Action? openNameManager = null)
    {
        _candidates = candidates;
        _namesWindow = namesWindow;
        _existing = existing;
        _libraryNames = libraryNames;
        _cellFormula = cellFormula;
        _scopes = cellFormula is null ? null : FormulaScopes.TryAnalyze(cellFormula);
        _requestImpact = requestImpact;
        _commit = commit;
        _openNameManager = openNameManager;
        if (!namesWindow && candidates.Count == 1)
            Pick(candidates[0]);
    }

    public event Action? Changed;

    /// <summary>The name being renamed, or null while the list is up.</summary>
    public RenameTarget? Picked { get; private set; }

    public string Header =>
        Picked is { } p
            ? $"Rename {(p.IsDefined ? p.FullName : p.Name)} ({p.ScopeLabel})"
            : _namesWindow ? "Names" : "Rename which name?";

    public string Seed => Picked?.Name ?? "";

    /// <summary>The counts for the picked defined name, from Excel's thread. Window thread.</summary>
    public void SetImpact(RenameTarget target, RenameImpact impact)
    {
        if (!ReferenceEquals(target, Picked))
            return;
        _impact = impact;
        Changed?.Invoke();
    }

    private void Pick(RenameTarget target)
    {
        Picked = target;
        _impact = null;
        if (target.IsDefined)
            _requestImpact(target);
    }

    public bool Cycle(int step) => false;

    public bool MoveList(int step)
    {
        if (Picked is not null || _filtered.Count == 0)
            return false;
        _index = Math.Max(0, Math.Min(_filtered.Count - 1, _index + step));
        return true;
    }

    public bool Alt(string key)
    {
        if (!string.Equals(key, "N", StringComparison.OrdinalIgnoreCase) || _openNameManager is null)
            return false;
        _openNameManager();
        return true;
    }

    public NameBoxView View(string text) => Picked is null ? ListView(text) : EditView(text);

    private NameBoxView ListView(string text)
    {
        var query = text.Trim();
        _filtered = query.Length == 0
            ? _candidates.ToList()
            : _candidates
                .Select((c, i) => (C: c, S: FuzzyMatcher.Score(query, c.Name), I: i))
                .Where(x => x.S != FuzzyMatcher.NoMatch)
                .OrderByDescending(x => x.S)
                .ThenBy(x => x.I)
                .Select(x => x.C)
                .ToList();
        _index = Math.Max(0, Math.Min(_index, _filtered.Count - 1));
        var items = _filtered.Select(c => new NameBoxListItem(c.ListLabel, c.Hidden)).ToList();
        var note = _candidates.Count == 0
            ? "The workbook has no names."
            : _filtered.Count == 0 ? $"No name matches '{query}'." : null;
        var footer = "Enter: rename · ↑↓: pick"
                     + (_openNameManager is null ? "" : " · Alt+N: Name Manager")
                     + " · Esc: close";
        return new NameBoxView(null, null, null, note, _filtered.Count > 0, footer, items, _filtered.Count > 0 ? _index : -1);
    }

    private NameBoxView EditView(string text)
    {
        var p = Picked!;
        var newName = text.Trim();
        var same = string.Equals(newName, p.Name, StringComparison.Ordinal);
        var refusal = same ? null : Refusal(p, newName);

        string? preview;
        string? warning = null;
        string? note = null;
        if (p.IsDefined)
        {
            var arrow = same || newName.Length == 0 ? p.Name : $"{p.Name} → {newName}";
            preview = _impact is null ? $"{arrow}: counting uses…" : $"{arrow}: {_impact.Describe()}";
            var warnings = new List<string>();
            if (_impact is { StringMentions: > 0 } im)
                warnings.Add($"+ {im.StringMentions} string{(im.StringMentions == 1 ? "" : "s")} mention {p.Name} (not followed)");
            if (p.IsLibrary)
                warnings.Add($"{p.Name} is a library LAMBDA: renaming breaks library refresh.");
            warning = warnings.Count == 0 ? null : string.Join(" ", warnings);
            note = $"= {p.RefersTo}";
        }
        else
        {
            var arrow = same || newName.Length == 0 ? p.Name : $"{p.Name} → {newName}";
            preview = $"{arrow}: {p.Uses} use{(p.Uses == 1 ? "" : "s")} in this formula ({p.Where})";
        }

        var ready = !same && newName.Length > 0 && refusal is null && (!p.IsDefined || _impact is not null);
        return new NameBoxView(preview, warning, refusal, note, ready, "Enter: rename · Esc: cancel");
    }

    /// <summary>Why renaming the picked name to <paramref name="newName" /> is refused, or null.</summary>
    public string? Refusal(RenameTarget p, string newName)
    {
        if (newName.Length == 0)
            return "Type the new name.";
        if (!p.IsDefined)
        {
            if (_scopes?.BindingAt(p.NameStart) is not { } binding)
                return "The formula can't be read.";
            return LetRenamer.Collision(_scopes, binding, newName, _libraryNames);
        }

        var refusal = DefinedNameRename.Refusal(p.Name, newName, p.Sheet, _existing, _libraryNames);
        if (refusal is not null || _impact is null)
            return refusal;
        var captured = NameRenaming.Captures(p, _impact, newName);
        return captured.Count == 0
            ? null
            : $"'{newName}' would be captured by a LET name or LAMBDA parameter in {string.Join(", ", captured)}.";
    }

    public NameBoxOutcome Commit(string text, bool alternate)
    {
        if (Picked is null)
        {
            View(text);
            if (_filtered.Count == 0)
                return NameBoxOutcome.Stay;
            Pick(_filtered[_index]);
            return NameBoxOutcome.Reseed;
        }

        var view = View(text);
        if (!view.CanCommit)
            return string.Equals(text.Trim(), Picked.Name, StringComparison.Ordinal) ? NameBoxOutcome.Close : NameBoxOutcome.Stay;

        var newName = text.Trim();
        string? formula = null;
        if (!Picked.IsDefined)
        {
            var result = LetRenamer.Rename(_cellFormula ?? "", Picked.NameStart, newName, _libraryNames);
            if (!result.Succeeded)
                return NameBoxOutcome.Stay;
            formula = result.Formula;
        }

        _commit(new RenameCommit(Picked, newName, formula));
        return NameBoxOutcome.Close;
    }
}
