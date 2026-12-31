using System.Text;

namespace LambdaBoss;

/// <summary>A binding for a rename pick list.</summary>
/// <param name="Name">The name as written.</param>
/// <param name="Kind">LET name or LAMBDA parameter.</param>
/// <param name="Where">A short description, e.g. <c>LAMBDA parameter in MAP</c>.</param>
/// <param name="NameStart">Where the name is written; pass it to <see cref="LetRenamer.Rename(string, int, string, IEnumerable{string}?)" />.</param>
/// <param name="Uses">How many places read it.</param>
internal sealed record LetBindingItem(string Name, BindingKind Kind, string Where, int NameStart, int Uses);

/// <summary>The outcome of a LET rename: the new formula, or why it was refused.</summary>
internal sealed record LetRenameResult(string? Formula, string? Refusal)
{
    public bool Succeeded => Formula != null;

    public static LetRenameResult Done(string formula) => new(formula, null);

    public static LetRenameResult Refused(string reason) => new(null, reason);
}

/// <summary>
///     Renames one LET name or LAMBDA parameter in a formula (spec 0022, job 3): the name where it
///     is written and exactly the uses it binds, using <see cref="FormulaScopes" />. A shadowing inner
///     binding, a same-spelled defined name outside the scope and names inside strings are left
///     alone, and every other character of the formula, whitespace and line breaks included, stays.
/// </summary>
internal static class LetRenamer
{
    /// <summary>The formula's LET names and LAMBDA parameters, in source order.</summary>
    /// <exception cref="FormatException">The formula can't be parsed.</exception>
    public static IReadOnlyList<LetBindingItem> Bindings(string formula)
    {
        var scopes = FormulaScopes.Analyze(formula);
        return scopes.Bindings
            .Select(b => new LetBindingItem(b.Name, b.Kind, b.Where, b.NameStart, scopes.UsesOf(b).Count()))
            .ToList();
    }

    /// <summary>Renames the binding whose name is written at <paramref name="nameStart" />.</summary>
    /// <param name="formula">The formula, as <c>Formula2</c> reads it.</param>
    /// <param name="nameStart">The binding's <see cref="ScopeBinding.NameStart" />.</param>
    /// <param name="newName">The new name.</param>
    /// <param name="libraryNames">The loaded library LAMBDAs' names, refused as new names.</param>
    public static LetRenameResult Rename(string formula, int nameStart, string newName,
        IEnumerable<string>? libraryNames = null)
    {
        var scopes = FormulaScopes.TryAnalyze(formula);
        if (scopes == null) return LetRenameResult.Refused("The formula can't be read.");
        var binding = scopes.BindingAt(nameStart);
        return binding == null
            ? LetRenameResult.Refused("There is no LET name or LAMBDA parameter there.")
            : Rename(scopes, binding, newName, libraryNames);
    }

    /// <summary>
    ///     Renames the binding named <paramref name="oldName" /> that <paramref name="position" />
    ///     points at: where it's written, a use of it, or anywhere in its scope (innermost wins).
    /// </summary>
    public static LetRenameResult Rename(string formula, string oldName, int position, string newName,
        IEnumerable<string>? libraryNames = null)
    {
        var scopes = FormulaScopes.TryAnalyze(formula);
        if (scopes == null) return LetRenameResult.Refused("The formula can't be read.");
        var binding = scopes.Find(oldName, position);
        return binding == null
            ? LetRenameResult.Refused($"There is no LET name or LAMBDA parameter '{oldName}' there.")
            : Rename(scopes, binding, newName, libraryNames);
    }

    /// <summary>Renames <paramref name="binding" /> in the formula <paramref name="scopes" /> analysed.</summary>
    public static LetRenameResult Rename(FormulaScopes scopes, ScopeBinding binding, string newName,
        IEnumerable<string>? libraryNames = null)
    {
        newName = (newName ?? "").Trim();
        if (string.Equals(binding.Name, newName, StringComparison.Ordinal))
            return LetRenameResult.Done(scopes.Formula);

        var refusal = Collision(scopes, binding, newName, libraryNames);
        if (refusal != null) return LetRenameResult.Refused(refusal);

        var starts = new List<int> { binding.NameStart };
        starts.AddRange(scopes.UsesOf(binding).Select(u => u.NameStart));
        var length = binding.Name.Length;

        var source = scopes.Formula;
        var sb = new StringBuilder(source.Length + (newName.Length - length) * starts.Count);
        var copied = 0;
        foreach (var start in starts.OrderBy(s => s))
        {
            sb.Append(source, copied, start - copied);
            sb.Append(newName);
            copied = start + length;
        }

        return LetRenameResult.Done(sb.Append(source, copied, source.Length - copied).ToString());
    }

    /// <summary>
    ///     Renames the uses in <paramref name="text" />, one value or the body of a LET, of names that
    ///     LET binds. An inner LET or LAMBDA that binds the same name keeps its own, and a built-in
    ///     function is never a use. Text that can't be parsed gets the token rename instead.
    /// </summary>
    internal static string RenameUses(string text, IReadOnlyDictionary<string, string> renames)
    {
        if (renames.Count == 0) return text;
        var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, newName) in renames) byName[name] = newName;

        // In a LET that binds the names, so a cell-like one (x1) resolves too.
        var head = "LET(" + string.Concat(byName.Keys.Select(k => k + ",0,"));
        var scopes = FormulaScopes.TryAnalyze(head + text + ")");
        if (scopes == null) return LetToLambdaBuilder.ApplyRenames(text, renames);

        var result = text;
        foreach (var use in scopes.Uses.OrderByDescending(u => u.NameStart))
        {
            if (use.Binding == null || use.Binding.Binder != scopes.Ast.Root) continue;
            if (use.IsCall && ExcelFunctions.IsNative(use.Name)) continue;
            var start = use.NameStart - head.Length;
            result = result.Remove(start, use.Name.Length).Insert(start, byName[use.Name]);
        }

        return result;
    }

    /// <summary>
    ///     Why renaming <paramref name="binding" /> to <paramref name="newName" /> is refused, or null:
    ///     the name is invalid or cell-like or holds a <c>.</c>; it is a native function or a library LAMBDA; another
    ///     LET name or LAMBDA parameter of that name is in scope at the binding or at any of its uses
    ///     (or bound by the same LET or LAMBDA); or the formula reads a defined name of that spelling
    ///     inside the binding's scope, which the rename would capture; or the new name is column- or
    ///     cell-like and a use ends a qualified range (<c>Sheet1!A1:foo</c>). A change of case only is
    ///     checked for validity alone.
    /// </summary>
    public static string? Collision(FormulaScopes scopes, ScopeBinding binding, string newName,
        IEnumerable<string>? libraryNames = null)
    {
        var invalid = NameRules.InvalidReason(newName);
        if (invalid != null) return invalid;
        if (FormulaScopes.NameEquals(binding.Name, newName)) return null;
        // Defined names may hold a dot; whether a LET name may is unproven, so it's refused.
        if (newName.Contains('.')) return $"'{newName}' has a '.', which a LET name can't safely use.";

        var function = NameRules.FunctionReason(newName, libraryNames);
        if (function != null) return function;

        bool Named(ScopeBinding b) => b != binding && FormulaScopes.NameEquals(b.Name, newName);

        var clash = binding.Outer.FirstOrDefault(Named)
            ?? binding.Siblings.FirstOrDefault(Named)
            ?? scopes.UsesOf(binding).SelectMany(u => u.Visible).FirstOrDefault(Named);
        if (clash != null)
            return $"'{newName}' is already a {clash.Where} in scope.";

        // The end of a qualified range (Sheet1!A1:foo) is read as the sheet's when it's a column or
        // a cell, so a use there can't take such a spelling.
        if ((FormulaScopes.IsColumn(newName) || LetToLambdaBuilder.IsGridCell(newName))
            && scopes.UsesOf(binding).Any(u => scopes.IsQualifiedRangeEnd(u.NameStart)))
            return $"'{newName}' would read as a cell or column where '{binding.Name}' ends a sheet range.";

        var captured = scopes.FreeUses.FirstOrDefault(u =>
            u.Qualifier == null && FormulaScopes.NameEquals(u.Name, newName) && binding.InScope(u.NameStart));
        if (captured != null)
            return $"The formula reads the name '{captured.Name}' where '{binding.Name}' is in scope; the rename would capture it.";

        return null;
    }
}
