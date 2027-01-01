using LambdaBoss.FormulaBar.Text;

namespace LambdaBoss.FormulaBar.Assist;

/// <summary>Where a signature came from (the completion list says so).</summary>
internal enum SignatureSource
{
    Native,
    LetLambda,
    WorkbookLambda,
    LibraryLambda
}

/// <summary>
///     What the editor knows about a callable name: its parameters (possibly none known) and how
///     many arguments it takes. <see cref="MaxArguments"/> is <see cref="int.MaxValue"/> when unknown.
///     <see cref="CountsCertain"/> is false when the counts are only read off the parameter names: no
///     argument is then called missing or extra.
/// </summary>
internal sealed record CallSignature(
    string Name,
    IReadOnlyList<FunctionParameter> Parameters,
    int RepeatingTail,
    int MinArguments,
    int MaxArguments,
    SignatureSource Source,
    bool CountsCertain = true)
{
    /// <summary>The parameter at 0-based <paramref name="index"/>, repeats named (<c>number3</c>), or null.</summary>
    public FunctionParameter? ParameterAt(int index) =>
        new FunctionSignature(Name, Parameters, RepeatingTail).ParameterAt(index);

    /// <summary><c>number, num_digits</c> / <c>array, [by_col], …</c>: the list the completion shows.</summary>
    public string ArgumentList
    {
        get
        {
            var parts = Parameters.Select((p, i) => i < MinArguments ? p.Name : p.Display).ToList();
            if (RepeatingTail > 0)
                parts.Add("…");
            return string.Join(", ", parts);
        }
    }

    /// <summary>The signature with the piped argument taken out (dot chaining, #23/#29), or null when nothing pipes in.</summary>
    public CallSignature? Piped()
    {
        var slot = PipeSlots.Slot(Name);
        if (slot is null)
            return null;
        var index = slot.Value - 1;
        var parameters = Parameters.Where((_, i) => i != index).ToList();
        return this with
        {
            Parameters = parameters,
            MinArguments = Math.Max(0, MinArguments - 1),
            MaxArguments = MaxArguments == int.MaxValue ? int.MaxValue : Math.Max(0, MaxArguments - 1)
        };
    }
}

/// <summary>
///     The workbook's names as the editor needs them, captured on Excel's thread when editing
///     starts (<see cref="FormulaBarAssist"/>): LAMBDAs with their parameters, the other defined
///     names, and the tables.
/// </summary>
internal sealed class AssistNames
{
    public static readonly AssistNames Empty = new();

    /// <summary>Defined names that aren't LAMBDAs (bare: <c>Sheet1!x</c> is listed as <c>x</c>).</summary>
    public HashSet<string> DefinedNames { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Workbook LAMBDA name to its parameters.</summary>
    public Dictionary<string, IReadOnlyList<FunctionParameter>> Lambdas { get; } = new(StringComparer.OrdinalIgnoreCase);

    public HashSet<string> Tables { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What each defined name refers to (<c>Sheet1!$A$1:$A$9</c>).</summary>
    public Dictionary<string, string> Targets { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The Name Manager comments of names that have one.</summary>
    public Dictionary<string, string> Comments { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Each table's columns, in order.</summary>
    public Dictionary<string, IReadOnlyList<string>> Columns { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The table the edited cell is in (<c>[@col]</c> reads its row), or null.</summary>
    public string? CurrentTable { get; set; }

    /// <summary>The workbook's sheets, in tab order.</summary>
    public List<string> Sheets { get; } = new();

    /// <summary>How often the workbook's formulas use each name, to offer the usual ones first. Filled in later.</summary>
    public IReadOnlyDictionary<string, int> Usage { get; set; } = new Dictionary<string, int>();

    /// <summary>The columns of <paramref name="table" />, or of the edited cell's table when it's empty; null when there's none.</summary>
    public IReadOnlyList<string>? ColumnsOf(string table)
    {
        var name = table.Length > 0 ? table : CurrentTable;
        return name is not null && Columns.TryGetValue(name, out var columns) ? columns : null;
    }

    /// <summary>
    ///     Builds the snapshot from each name and what it refers to. Excel's own hidden names
    ///     (<c>_xlfn.</c>, <c>_xlpm.</c>, filter databases) are skipped.
    /// </summary>
    public static AssistNames From(IEnumerable<(string Name, string RefersTo)> names, IEnumerable<string> tables)
    {
        var result = new AssistNames();
        foreach (var (full, refersTo) in names)
        {
            var bang = full.LastIndexOf('!');
            var bare = bang >= 0 ? full.Substring(bang + 1) : full;
            if (bare.Length == 0 || bare.StartsWith("_xl", StringComparison.OrdinalIgnoreCase))
                continue;
            if (ScopeNames.LambdaDefinition(refersTo ?? "") is { } parameters)
                result.Lambdas[bare] = parameters;
            else
            {
                result.DefinedNames.Add(bare);
                result.Targets[bare] = (refersTo ?? "").TrimStart('=');
            }
        }

        foreach (var t in tables)
            result.Tables.Add(t);
        return result;
    }
}

/// <summary>
///     Resolves a called name to its <see cref="CallSignature"/>, in Excel's order of precedence
///     as the editor sees it: a LET-bound LAMBDA in scope, a workbook LAMBDA, a native function,
///     a library LAMBDA; then a dot-chained call (<c>x.FILTER(…)</c>) with its piped argument out.
/// </summary>
internal sealed class AssistCatalog
{
    private readonly Func<string, LambdaDoc?> _libraryDoc;
    private readonly Func<IEnumerable<string>> _libraryNames;

    public AssistCatalog(AssistNames workbook, Func<string, LambdaDoc?>? libraryDoc = null,
        Func<IEnumerable<string>>? libraryNames = null)
    {
        Workbook = workbook ?? AssistNames.Empty;
        _libraryDoc = libraryDoc ?? (_ => null);
        _libraryNames = libraryNames ?? (() => Array.Empty<string>());
    }

    public static readonly AssistCatalog Empty = new(AssistNames.Empty);

    public AssistNames Workbook { get; }

    public IEnumerable<string> LibraryNames => _libraryNames();

    public LambdaDoc? LibraryDoc(string name) => _libraryDoc(name);

    /// <summary>
    ///     What a LAMBDA does, in a line: from its library file (also when loaded under another prefix),
    ///     else its Name Manager comment; empty when neither says.
    /// </summary>
    public string Summary(string name) =>
        DocOf(name)?.Summary is { Length: > 0 } summary ? summary : Workbook.Comments.TryGetValue(name, out var c) ? c : "";

    /// <summary>The library's documentation for <paramref name="name" />, whatever prefix it's loaded under.</summary>
    public LambdaDoc? DocOf(string name) => _libraryDoc(name) ?? _libraryDoc(name.Substring(name.LastIndexOf('.') + 1));

    /// <summary>True when the whole dotted name is a name in its own right (<c>CEILING.MATH</c>, <c>lb.WRAP</c>).</summary>
    public bool IsKnownName(string name) =>
        ExcelFunctions.IsNative(name) || Workbook.Lambdas.ContainsKey(name) || Workbook.DefinedNames.Contains(name)
        || _libraryDoc(name) is not null;

    /// <summary>The signature for a call named <paramref name="rawName"/>, with <paramref name="scope"/> the names in scope at the call.</summary>
    public CallSignature? Resolve(string rawName, IReadOnlyList<ScopeName> scope)
    {
        var name = PipeSlots.StripPrefix(rawName);
        if (name.Length == 0)
            return null;
        if (name[0] != '.' && ResolveWhole(name, scope, out var whole))
            return whole;

        // Dot chaining: the part after the last dot, with the piped argument taken out.
        var dot = name.LastIndexOf('.');
        if (dot < 0 || dot == name.Length - 1)
            return null;
        return ResolveWhole(name.Substring(dot + 1), scope, out var link) ? link?.Piped() : null;
    }

    /// <summary>
    ///     False when the name is unknown. True with a null signature for a name known to have
    ///     none to show (LAMBDA itself, a LET name that isn't a LAMBDA).
    /// </summary>
    private bool ResolveWhole(string name, IReadOnlyList<ScopeName> scope, out CallSignature? signature)
    {
        signature = null;
        var local = scope.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
        if (local is not null)
        {
            if (local.LambdaParameters is { } lp)
                signature = FromLambda(name, lp, SignatureSource.LetLambda);
            return true;
        }

        if (Workbook.Lambdas.TryGetValue(name, out var wp))
        {
            signature = FromLambda(name, wp, SignatureSource.WorkbookLambda);
            return true;
        }

        if (string.Equals(name, "LAMBDA", StringComparison.OrdinalIgnoreCase))
            return true;

        if (Native(name) is { } native)
        {
            signature = native;
            return true;
        }

        if (_libraryDoc(name) is { } doc)
        {
            var ps = doc.Parameters.Select(p => new FunctionParameter(p.Name, !p.Required)).ToList();
            signature = ps.Count == 0
                ? new CallSignature(name, ps, 0, 0, int.MaxValue, SignatureSource.LibraryLambda)
                : FromLambda(name, ps, SignatureSource.LibraryLambda);
            return true;
        }

        return ExcelFunctions.IsNative(name);
    }

    /// <summary>A native function's signature: parameter names from <see cref="FunctionSignatures"/>, counts from <see cref="ExcelFunctionArity"/>.</summary>
    public static CallSignature? Native(string name)
    {
        var sig = FunctionSignatures.Signature(name);
        var hasArity = ExcelFunctionArity.TryGet(name, out var arity);
        if (sig is null && !hasArity)
            return null;

        var parameters = sig?.Parameters ?? Array.Empty<FunctionParameter>();
        var tail = sig?.RepeatingTail ?? 0;
        var min = hasArity ? arity.Min : parameters.Count(p => !p.Optional);
        var max = hasArity ? arity.Max : tail > 0 ? 255 : parameters.Count;
        return new CallSignature(sig?.Name ?? name.ToUpperInvariant(), parameters, tail, min, max, SignatureSource.Native, hasArity);
    }

    private static CallSignature FromLambda(string name, IReadOnlyList<FunctionParameter> ps, SignatureSource source) =>
        new(name, ps, 0, ps.Count(p => !p.Optional), ps.Count, source);
}
