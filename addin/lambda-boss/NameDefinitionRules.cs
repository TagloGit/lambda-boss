using System.Text.RegularExpressions;

namespace LambdaBoss;

/// <summary>
///     The rules for a defined name the add-in makes (spec 0022): what Excel accepts
///     (<see cref="ExcelNameValidator" />) plus what it accepts but shouldn't be used. Excel
///     silently ignores a rename to a cell-like name and allows a function name (the phase 1
///     probe), so the add-in checks first.
/// </summary>
internal static class NameDefinitionRules
{
    /// <summary>Names Excel's own features use (print settings, the AutoFilter).</summary>
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "Print_Area", "Print_Titles", "_FilterDatabase"
    };

    private static readonly Regex A1Shape = new(@"^([A-Za-z]{1,3})([0-9]{1,7})$", RegexOptions.CultureInvariant);

    // R, C, RC, R5, C5, R5C, RC5, R5C5: R1C1 forms, which Excel refuses as names in either mode.
    private static readonly Regex R1C1Shape = new(@"^(R[0-9]*C?[0-9]*|C[0-9]*)$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>
    ///     True when <paramref name="name" /> is a cell (A1 up to XFD1048576, so <c>sp1</c>,
    ///     <c>mp2</c>, <c>loc2</c>) or an R1C1 reference.
    /// </summary>
    public static bool IsCellLike(string name)
    {
        if (string.IsNullOrEmpty(name))
            return false;
        var m = A1Shape.Match(name);
        if (m.Success)
        {
            var col = A1.ColumnNumber(m.Groups[1].Value);
            if (col is >= 1 and <= CellRect.MaxColumn
                && long.TryParse(m.Groups[2].Value, out var row) && row is >= 1 and <= CellRect.MaxRow)
                return true;
        }

        return R1C1Shape.IsMatch(name);
    }

    /// <summary>
    ///     Whether a new defined name may be <paramref name="name" />. <paramref name="libraryNames" />
    ///     are the library LAMBDAs the add-in knows; <paramref name="tableNames" /> the workbook's
    ///     Tables (names and Tables share one namespace). Taken names are not refused here: the naming
    ///     box offers to re-point them.
    /// </summary>
    public static ValidationResult Validate(string? name, ICollection<string>? libraryNames = null,
        ICollection<string>? tableNames = null)
    {
        var basic = ExcelNameValidator.Validate(name);
        if (!basic.IsValid)
            return basic;
        var n = name!;

        if (string.Equals(n, "t", StringComparison.OrdinalIgnoreCase)
            || string.Equals(n, "n", StringComparison.OrdinalIgnoreCase))
            return ValidationResult.Invalid($"'{n}' is read as {n.ToUpperInvariant()}() when called (lambda-boss#509).");

        if (n.StartsWith("_xl", StringComparison.OrdinalIgnoreCase))
            return ValidationResult.Invalid($"'{n}' starts with _xl, which Excel keeps for itself.");

        if (Reserved.Contains(n))
            return ValidationResult.Invalid($"'{n}' is reserved by Excel.");

        if (IsCellLike(n))
            return ValidationResult.Invalid($"'{n}' is a cell reference.");

        if (ExcelFunctions.IsNative(n))
            return ValidationResult.Invalid($"'{n}' is an Excel function.");

        if (libraryNames is not null && libraryNames.Any(l => string.Equals(l, n, StringComparison.OrdinalIgnoreCase)))
            return ValidationResult.Invalid($"'{n}' is a library LAMBDA.");

        if (tableNames is not null && tableNames.Any(t => string.Equals(t, n, StringComparison.OrdinalIgnoreCase)))
            return ValidationResult.Invalid($"'{n}' is a Table's name.");

        return ValidationResult.Valid();
    }

    /// <summary>
    ///     A name for the selection: the Table column's name; else the label above (a column or a
    ///     single cell) or to the left (a row), the other one next, by Gather's rules (spec 0019:
    ///     the nearest non-empty cell up to three above, text only; a number stops the search) and
    ///     <see cref="LetNameSanitizer" />. A label that makes an unusable name (<c>Q1</c>, <c>Sum</c>)
    ///     gets a trailing <c>_</c>. Null when there's no label.
    /// </summary>
    public static string? Suggest(NameSelection s, Func<string, bool>? isUsable = null)
    {
        isUsable ??= n => Validate(n).IsValid;
        var r = s.Rect;
        string? name = null;

        if (s.Table is { } table && s.Areas.Count == 1 && r.Columns == 1
            && table.Whole is { } whole && whole.Contains(r))
            name = LetNameSanitizer.Sanitize(table.Columns.FirstOrDefault(c => c.Column == r.Column)?.Name);

        if (name is null)
        {
            var rowWise = r.Rows == 1 && r.Columns > 1;
            name = rowWise ? FromLeft(s) ?? FromAbove(s) : FromAbove(s) ?? FromLeft(s);
        }

        if (name is null)
            return null;
        if (isUsable(name))
            return name;
        var patched = name + "_";
        return isUsable(patched) ? patched : null;
    }

    private static string? FromAbove(NameSelection s)
    {
        foreach (var v in s.Above.Take(3))
        {
            if (v is null || v is string { Length: 0 })
                continue;
            return v is string text ? LetNameSanitizer.Sanitize(text) : null;
        }

        return null;
    }

    private static string? FromLeft(NameSelection s) =>
        s.Left is string text ? LetNameSanitizer.Sanitize(text) : null;

    /// <summary>Two RefersTo texts the same for our purposes (Excel's case may differ).</summary>
    public static bool SameRefersTo(string? a, string? b) =>
        a is not null && b is not null
                      && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
}
