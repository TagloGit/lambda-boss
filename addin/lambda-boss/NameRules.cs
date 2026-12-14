using System.Text.RegularExpressions;

namespace LambdaBoss;

/// <summary>
///     The name checks shared by LET and defined-name renames (spec 0022): <see cref="ExcelNameValidator" />,
///     plus the names that read as something else. Kept apart from <see cref="ExcelNameValidator" />,
///     which other dialogs use as it is.
/// </summary>
internal static class NameRules
{
    // R1C1 references Excel would read the name as: RC, R1C, RC1, R2C3 (R1C1 itself the validator has).
    private static readonly Regex R1C1Like = new(@"^R[0-9]*C[0-9]*$", RegexOptions.IgnoreCase);

    /// <summary>
    ///     Why <paramref name="name" /> can't be a name, or null when it can: invalid characters,
    ///     reserved, starting <c>_xl</c>, cell-like (<c>sp1</c>, <c>loc2</c>, <c>rc</c>), or <c>t</c>/<c>n</c>, which Excel
    ///     calls as <c>T()</c> and <c>N()</c> (lambda-boss#509).
    /// </summary>
    public static string? InvalidReason(string? name)
    {
        var result = ExcelNameValidator.Validate(name);
        if (!result.IsValid) return result.Error;

        var n = name!;
        // _xlfn., _xlpm., _xlnm. … are Excel's own prefixes; a name starting _xl reads as one.
        if (n.StartsWith("_xl", StringComparison.OrdinalIgnoreCase))
            return $"'{n}' starts with _xl, which Excel keeps for its own names.";
        if (R1C1Like.IsMatch(n)) return $"'{n}' looks like a cell reference.";
        if (FormulaScopes.NameEquals(n, "t") || FormulaScopes.NameEquals(n, "n"))
            return $"'{n}' is read as the {n.ToUpperInvariant()}() function when called.";
        return null;
    }

    /// <summary>Why <paramref name="name" /> is a function's name, or null when it isn't.</summary>
    public static string? FunctionReason(string name, IEnumerable<string>? libraryNames)
    {
        if (ExcelFunctions.IsNative(name)) return $"'{name}' is an Excel function.";
        if (libraryNames != null && libraryNames.Contains(name, StringComparer.OrdinalIgnoreCase))
            return $"'{name}' is a library LAMBDA.";
        return null;
    }
}
