namespace LambdaBoss;

/// <summary>
///     A name the workbook already has: a defined name with its scope (<paramref name="Sheet" /> null
///     for the workbook), or a Table (<paramref name="IsTable" />, workbook scope). Tables share the
///     defined-name namespace, and Excel silently ignores a rename onto one, so the caller passes
///     every ListObject name here too.
/// </summary>
internal sealed record ExistingName(string Name, string? Sheet, bool IsTable = false);

/// <summary>A free use of a defined name in a formula that a rename would hand to a LET name or LAMBDA parameter.</summary>
/// <param name="Position">Index of the use's name in the formula.</param>
/// <param name="CapturedBy">The binding that would capture it.</param>
internal sealed record NameCapture(int Position, ScopeBinding CapturedBy);

/// <summary>
///     The pure checks behind renaming a defined name (spec 0022, job 3). Excel's own rename
///     (<c>Name.Name</c>) is scope-aware but doesn't guard capture, silently ignores a taken or
///     cell-like new name, and allows a function name (phase 1 probe), so the caller runs these
///     first.
/// </summary>
internal static class DefinedNameRename
{
    /// <summary>
    ///     Why renaming <paramref name="oldName" /> to <paramref name="newName" /> at
    ///     <paramref name="sheet" /> (null for workbook scope) is refused, or null: the new name is
    ///     invalid, cell-like, <c>t</c>/<c>n</c> or starts <c>_xl</c>; a name or Table of that spelling
    ///     already exists at <em>any</em> scope; or it is a native function or a library LAMBDA. A
    ///     change of case only is checked for validity alone.
    ///     Any scope, because sheet and workbook names of one spelling shadow each other: renaming
    ///     <c>Other!loc</c> to a workbook name's spelling would switch Other's formulas that read the
    ///     workbook name, and renaming a workbook name to a spelling a sheet has locally would hand
    ///     that sheet's uses to its own name.
    /// </summary>
    public static string? Refusal(string oldName, string newName, string? sheet,
        IEnumerable<ExistingName> existing, IEnumerable<string>? libraryNames = null)
    {
        var invalid = NameRules.InvalidReason(newName);
        if (invalid != null) return invalid;
        if (FormulaScopes.NameEquals(oldName, newName)) return null;

        var taken = existing.FirstOrDefault(e => FormulaScopes.NameEquals(e.Name, newName));
        if (taken != null)
        {
            if (taken.IsTable) return $"'{newName}' is already a Table name.";
            var where = taken.Sheet == null ? "a workbook name" : $"a name on {taken.Sheet}";
            var sameScope = taken.Sheet == null
                ? sheet == null
                : sheet != null && string.Equals(taken.Sheet, sheet, StringComparison.OrdinalIgnoreCase);
            return sameScope
                ? $"'{newName}' is already {where}."
                : $"'{newName}' is already {where}; the two would shadow each other and formulas would change what they read.";
        }

        return NameRules.FunctionReason(newName, libraryNames);
    }

    /// <summary>
    ///     The places in <paramref name="formula" /> where renaming the defined name
    ///     <paramref name="oldName" /> to <paramref name="newName" /> would change its meaning: an
    ///     unqualified free use of the old name where a LET name or LAMBDA parameter called
    ///     <paramref name="newName" /> is in scope. Empty when there are none.
    /// </summary>
    /// <exception cref="FormatException">The formula can't be parsed.</exception>
    public static IReadOnlyList<NameCapture> Captures(string formula, string oldName, string newName) =>
        Captures(FormulaScopes.Analyze(formula), oldName, newName);

    /// <summary>As <see cref="Captures(string, string, string)" />, on a formula already analysed (the rename box caches them).</summary>
    public static IReadOnlyList<NameCapture> Captures(FormulaScopes scopes, string oldName, string newName)
    {
        var captures = new List<NameCapture>();
        foreach (var use in scopes.FreeUses)
        {
            if (use.Qualifier != null || !FormulaScopes.NameEquals(use.Name, oldName)) continue;
            var binder = use.Visible.FirstOrDefault(b => FormulaScopes.NameEquals(b.Name, newName));
            if (binder != null) captures.Add(new NameCapture(use.NameStart, binder));
        }

        return captures;
    }

    /// <summary>
    ///     The uses of the defined name <paramref name="name" /> in <paramref name="formula" />: free
    ///     uses only, so a LET name or LAMBDA parameter of the same spelling doesn't count. Qualified
    ///     uses (<c>Sheet1!mp</c>) are included with their <see cref="NameUse.Qualifier" />, for the
    ///     caller to match against the name's scope.
    /// </summary>
    /// <exception cref="FormatException">The formula can't be parsed.</exception>
    public static IReadOnlyList<NameUse> FreeUses(string formula, string name) =>
        FormulaScopes.Analyze(formula).FreeUses.Where(u => FormulaScopes.NameEquals(u.Name, name)).ToList();

    /// <summary>True when <paramref name="formula" /> reads the defined name <paramref name="name" />; false when it can't be parsed.</summary>
    public static bool Reads(string formula, string name)
    {
        var scopes = FormulaScopes.TryAnalyze(formula);
        return scopes != null && scopes.FreeUses.Any(u => FormulaScopes.NameEquals(u.Name, name));
    }

    /// <summary>
    ///     How many string literals in <paramref name="formula" /> mention <paramref name="name" /> as
    ///     a whole word (case-insensitive), e.g. <c>INDIRECT("mp")</c>. A rename doesn't follow these;
    ///     the caller reports them. Zero when the formula can't be tokenised.
    /// </summary>
    public static int StringMentions(string formula, string name)
    {
        if (string.IsNullOrEmpty(name)) return 0;
        IReadOnlyList<FormulaToken> tokens;
        try
        {
            tokens = FormulaParser.Tokenize(formula);
        }
        catch (FormatException)
        {
            return 0;
        }

        return tokens.Count(t => t.Type == FormulaTokenType.String && MentionsWord(t.Text, name));
    }

    private static bool MentionsWord(string text, string word)
    {
        var at = 0;
        while ((at = text.IndexOf(word, at, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            var end = at + word.Length;
            if ((at == 0 || !IsWordChar(text[at - 1])) && (end >= text.Length || !IsWordChar(text[end])))
                return true;
            at++;
        }

        return false;
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '.' or '?' or '\\';
}
