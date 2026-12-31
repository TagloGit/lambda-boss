namespace LambdaBoss;

/// <summary>
///     The names a workbook already has: defined names at workbook and sheet scope, LAMBDAs
///     included, and Table names. A LET variable or LAMBDA parameter of the same name hides
///     them, so Gather and Unnest avoid them (#578). Plain data: <see cref="Read" /> fills it
///     from the live workbook once, when the dialog opens. Names compare without case.
/// </summary>
public sealed class TakenNames
{
    private readonly HashSet<string> _all = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _workbookScope = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _bySheet = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="book">The workbook's name, <c>Book1.xlsx</c>: how a workbook-scoped name is written where a sheet's own hides it.</param>
    public TakenNames(string book = "")
    {
        Book = book;
    }

    public string Book { get; }

    /// <summary>Every name, whatever its scope.</summary>
    public IReadOnlyCollection<string> All => _all;

    public bool Contains(string name) => _all.Contains(name);

    /// <summary>
    ///     Adds a defined name as <c>Name.Name</c> gives it: <c>price</c>, or <c>Data!price</c> /
    ///     <c>'My Sheet'!price</c> for a sheet's own. Excel's internal <c>_xl…</c> names are skipped.
    /// </summary>
    public TakenNames AddDefined(string qualified)
    {
        if (string.IsNullOrEmpty(qualified)) return this;
        var bang = qualified.LastIndexOf('!');
        var name = qualified[(bang + 1)..];
        if (name.Length == 0 || name.StartsWith("_xl", StringComparison.OrdinalIgnoreCase)) return this;

        _all.Add(name);
        if (bang < 0)
        {
            _workbookScope.Add(name);
            return this;
        }

        var sheet = qualified[..bang];
        if (sheet.Length >= 2 && sheet[0] == '\'' && sheet[^1] == '\'')
            sheet = sheet[1..^1].Replace("''", "'");
        if (!_bySheet.TryGetValue(sheet, out var own))
            _bySheet[sheet] = own = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        own.Add(name);
        return this;
    }

    public TakenNames AddTable(string name)
    {
        if (!string.IsNullOrEmpty(name)) _all.Add(name);
        return this;
    }

    /// <summary>
    ///     <paramref name="formula" />, which sits on <paramref name="fromSheet" />, with each name that
    ///     would read differently on <paramref name="toSheet" /> qualified: a name of its own sheet as
    ///     <c>Data!rate</c>, and a workbook name that <paramref name="toSheet" /> has its own version of
    ///     as <c>Book1.xlsx!rate</c>. Everything else, and a formula that can't be parsed, is unchanged.
    /// </summary>
    public string QualifyFor(string formula, string fromSheet, string toSheet)
    {
        if (string.Equals(fromSheet, toSheet, StringComparison.OrdinalIgnoreCase)) return formula;
        _bySheet.TryGetValue(fromSheet, out var fromOwn);
        _bySheet.TryGetValue(toSheet, out var toOwn);
        if (fromOwn == null && toOwn == null) return formula;
        var scopes = FormulaScopes.TryAnalyze(formula);
        if (scopes == null) return formula;

        var result = formula;
        foreach (var use in scopes.FreeUses.Where(u => u.Qualifier == null).OrderByDescending(u => u.NameStart))
        {
            string? qualifier = null;
            if (fromOwn != null && fromOwn.Contains(use.Name))
                qualifier = fromSheet;
            else if (toOwn != null && toOwn.Contains(use.Name) && _workbookScope.Contains(use.Name) && Book.Length > 0)
                qualifier = Book;
            if (qualifier != null)
                result = result.Insert(use.NameStart, CellRef.QuoteQualifier(qualifier) + "!");
        }

        return result;
    }

    /// <summary>
    ///     Reads the live workbook. A name or Table that can't be read is skipped and logged: the
    ///     names a gathered formula itself uses are avoided anyway.
    /// </summary>
    internal static TakenNames Read(dynamic workbook)
    {
        string book = "";
        Try("Book", () => book = (string)workbook.Name);
        var names = new TakenNames(book);

        // Workbook.Names holds every sheet's own names too, as Sheet!name.
        Try("Names", () =>
        {
            dynamic defined = workbook.Names;
            var count = (int)defined.Count;
            for (var i = 1; i <= count; i++)
            {
                var index = i;
                Try($"Names#{index}", () => names.AddDefined((string)defined.Item(index).Name));
            }
        });

        Try("Sheets", () =>
        {
            dynamic sheets = workbook.Worksheets;
            var count = (int)sheets.Count;
            for (var i = 1; i <= count; i++)
            {
                var index = i;
                Try($"Sheet#{index}", () =>
                {
                    dynamic tables = sheets.Item(index).ListObjects;
                    var tableCount = (int)tables.Count;
                    for (var t = 1; t <= tableCount; t++)
                    {
                        var table = t;
                        Try($"Sheet#{index}/Table#{table}", () => names.AddTable((string)tables.Item(table).Name));
                    }
                });
            }
        });

        return names;
    }

    private static void Try(string what, Action read)
    {
        try
        {
            read();
        }
        catch (Exception ex)
        {
            Common.Logger.Error($"TakenNames/{what}", ex);
        }
    }
}
