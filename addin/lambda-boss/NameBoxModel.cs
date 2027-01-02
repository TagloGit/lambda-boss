namespace LambdaBoss;

/// <summary>One row of the box's list: its text, dimmed for a hidden name.</summary>
internal sealed record NameBoxListItem(string Text, bool Dim = false)
{
    public override string ToString() => Text;
}

/// <summary>
///     What the naming box shows for the text typed so far. Null lines are hidden.
///     <see cref="ListItems" /> is the filterable list below the box (null hides it) and
///     <see cref="ListIndex" /> its selected row.
/// </summary>
internal sealed record NameBoxView(
    string? Reference,
    string? Warning,
    string? Error,
    string? Note,
    bool CanCommit,
    string Footer,
    IReadOnlyList<NameBoxListItem>? ListItems = null,
    int ListIndex = -1,
    bool Replaces = false);

/// <summary>What the box does after Enter: stay open, close, or take a new seed (a name was picked from the list).</summary>
internal enum NameBoxOutcome
{
    Stay,
    Close,
    Reseed
}

/// <summary>
///     The brain of the small naming box (spec 0022), kept free of WPF and Excel so it can be
///     tested. Ctrl+Shift+N uses <see cref="DefineNameModel" />; Ctrl+Shift+R and Ctrl+F3 use
///     <see cref="RenameModel" />, with a list to pick from and a preview line.
/// </summary>
internal interface INameBoxModel
{
    string Header { get; }
    string Seed { get; }
    NameBoxView View(string text);

    /// <summary>Tab (+1) or Shift+Tab (−1). False when there's nothing to cycle.</summary>
    bool Cycle(int step);

    /// <summary>Enter (<paramref name="alternate" /> false) or Ctrl+Enter.</summary>
    NameBoxOutcome Commit(string text, bool alternate);

    /// <summary>Up (−1) or Down (+1) in the list. False when there's no list.</summary>
    bool MoveList(int step);

    /// <summary>Alt+<paramref name="key" />. True closes the box.</summary>
    bool Alt(string key);

    /// <summary>Raised (on the window thread) when the view changed without a key: a count arrived.</summary>
    event Action? Changed;
}

/// <summary>What Ctrl+Shift+N writes: a new name, or (when <see cref="ReplacingRefersTo" /> is set) a re-point.</summary>
internal sealed record NameCommit(string Name, string RefersTo, bool SheetScope, string Sheet, string? ReplacingRefersTo);

/// <summary>
///     Ctrl+Shift+N's box: the name (pre-filled), the reference it will get and its kind, a warning,
///     the live check, and when the name is taken, what it refers to and that Enter replaces it.
///     Enter defines at workbook scope, Ctrl+Enter on the active sheet, Tab cycles the references.
/// </summary>
internal sealed class DefineNameModel : INameBoxModel
{
    private readonly IReadOnlyList<NameReferenceOption> _options;
    private readonly Dictionary<(string Sheet, string Local), string> _existing;
    private readonly ICollection<string> _libraryNames;
    private readonly ICollection<string> _tableNames;
    private readonly string _sheet;
    private readonly Action<NameCommit> _commit;
    private int _index;

    /// <param name="existing">The workbook's names as <c>Name.Name</c> gives them, with their RefersTo.</param>
    public DefineNameModel(string sheet, IReadOnlyList<NameReferenceOption> options,
        IReadOnlyDictionary<string, string> existing, ICollection<string> libraryNames, ICollection<string> tableNames,
        string? seed, Action<NameCommit> commit)
    {
        if (options.Count == 0)
            throw new ArgumentException("At least one reference option.", nameof(options));
        _sheet = sheet;
        _options = options;
        _libraryNames = libraryNames;
        _tableNames = tableNames;
        _commit = commit;
        Seed = seed ?? "";
        _existing = new Dictionary<(string, string), string>(ScopeKeyComparer.Instance);
        foreach (var kv in existing)
        {
            var (sh, local) = A1.SplitNameKey(kv.Key);
            _existing[(sh ?? "", local)] = kv.Value;
        }
    }

    public string Header => "Name";
    public string Seed { get; }

#pragma warning disable CS0067 // Ctrl+Shift+N's view changes only with a key.
    public event Action? Changed;
#pragma warning restore CS0067

    public NameBoxOutcome Commit(string text, bool alternate) =>
        TryCommit(text, alternate) ? NameBoxOutcome.Close : NameBoxOutcome.Stay;

    public bool MoveList(int step) => false;

    public bool Alt(string key) => false;
    public NameReferenceOption Current => _options[_index];
    public IReadOnlyList<NameReferenceOption> Options => _options;

    public bool Cycle(int step)
    {
        if (_options.Count < 2)
            return false;
        _index = ((_index + step) % _options.Count + _options.Count) % _options.Count;
        return true;
    }

    /// <summary>The RefersTo of <paramref name="name" /> at workbook scope (or on the sheet), or null when free.</summary>
    public string? Taken(string name, bool sheetScope) =>
        _existing.TryGetValue((sheetScope ? _sheet : "", name.Trim()), out var r) ? r : null;

    public NameBoxView View(string text)
    {
        var name = text.Trim();
        var opt = Current;
        var reference = $"= {opt.RefersTo.TrimStart('=')}   ({opt.KindLabel})";
        var check = NameDefinitionRules.Validate(name, _libraryNames, _tableNames);

        string? note = null;
        var replacing = false;
        var taken = false;
        if (check.IsValid)
        {
            var wb = Taken(name, false);
            var sh = Taken(name, true);
            var parts = new List<string>();
            if (wb is not null)
            {
                replacing = true;
                taken = !NameDefinitionRules.SameRefersTo(wb, opt.RefersTo);
                parts.Add(NameDefinitionRules.SameRefersTo(wb, opt.RefersTo)
                    ? $"{name} already refers to {wb}."
                    : $"{name} is taken: {wb}. Enter replaces.");
            }

            if (sh is not null)
            {
                taken = true;
                parts.Add($"{A1.SheetPrefix(_sheet)}{name} is taken: {sh}. Ctrl+Enter replaces.");
            }

            if (parts.Count > 0)
                note = string.Join(" ", parts);
        }

        var footer = (replacing ? "Enter: replace" : "Enter: define")
                     + (_options.Count > 1 ? $" · Tab: {NextLabel()}" : "")
                     + " · Ctrl+Enter: sheet";
        return new NameBoxView(reference, opt.Warning, check.IsValid ? null : check.Error, note, check.IsValid, footer,
            Replaces: taken);
    }

    private string NextLabel() => _options[(_index + 1) % _options.Count].KindLabel;

    public bool TryCommit(string text, bool alternate)
    {
        var commit = CommitFor(text, alternate);
        if (commit is null)
            return false;
        _commit(commit);
        return true;
    }

    /// <summary>What Enter (or Ctrl+Enter, <paramref name="sheetScope" />) would write, or null when the name isn't valid.</summary>
    public NameCommit? CommitFor(string text, bool sheetScope)
    {
        var name = text.Trim();
        if (!NameDefinitionRules.Validate(name, _libraryNames, _tableNames).IsValid)
            return null;
        return new NameCommit(name, Current.RefersTo, sheetScope, _sheet, Taken(name, sheetScope));
    }

    private sealed class ScopeKeyComparer : IEqualityComparer<(string Sheet, string Local)>
    {
        public static readonly ScopeKeyComparer Instance = new();

        public bool Equals((string Sheet, string Local) x, (string Sheet, string Local) y) =>
            string.Equals(x.Sheet, y.Sheet, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.Local, y.Local, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Sheet, string Local) k) =>
            StringComparer.OrdinalIgnoreCase.GetHashCode(k.Sheet ?? "") * 31
            + StringComparer.OrdinalIgnoreCase.GetHashCode(k.Local ?? "");
    }
}
