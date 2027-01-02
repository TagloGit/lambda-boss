namespace LambdaBoss;

/// <summary>
///     Per-row canonicality check for user-typed binding names in the
///     Gather dialog. A name is <em>canonical</em> when it round-trips
///     through <see cref="LetNameSanitizer" /> unchanged AND
///     <see cref="ExcelNameValidator" /> accepts it. The sanitizer
///     check catches names that would be silently transformed (so what
///     the user types matches what lands in the LET), and the
///     Excel-name check rules out reserved names (<c>TRUE</c>,
///     <c>FALSE</c>, <c>R</c>, <c>C</c>) and cell-ref-shaped names
///     (<c>a1</c>) — both would survive the sanitiser but produce a
///     LET that Excel refuses on write.
///
///     A name the workbook or the gathered formulas already use is refused
///     (<see cref="Problem" />, #578): the variable would hide it and change the
///     result.
///
///     Collisions between rows are <em>not</em> handled here. The
///     engine resolves user-override collisions by suffixing
///     (<c>x</c> → <c>x_2</c>); the dialog reflects the engine's
///     resolved name back into the row's TextBox. Treating collisions
///     as invalid would force the user to pre-resolve a name conflict
///     the engine can fix automatically — and would disable Save on
///     LETs that are perfectly well-formed.
/// </summary>
internal static class GatherNameValidator
{
    public static bool IsCanonical(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return false;
        if (LetNameSanitizer.Sanitize(name) != name)
            return false;
        return ExcelNameValidator.Validate(name).IsValid;
    }

    /// <summary>
    ///     Why a row can't be called <paramref name="name" />, or null when it can.
    ///     <paramref name="reserved" /> is <see cref="GatherResult.ReservedNames" />.
    /// </summary>
    public static string? Problem(string? name, IReadOnlyCollection<string> reserved)
    {
        if (!IsCanonical(name))
        {
            if (string.IsNullOrWhiteSpace(name))
                return "Give every variable a name before saving";
            var why = ExcelNameValidator.Validate(name).Error?.TrimEnd('.') ?? $"'{name}' can't be a variable's name";
            if (name.Length > 60)
                return why.Length < 60 ? why + "." : "One of the names can't be used. Shorten it before saving.";
            if (why.IndexOf(name, StringComparison.Ordinal) < 0)
                why = $"'{name}': {char.ToLowerInvariant(why[0])}{why.Substring(1)}";
            var other = LetNameSanitizer.Usable(name);
            if (name!.Length > 255)
                return "A name is too long. Shorten it before saving.";
            return IsCanonical(other) ? $"{why}. Try {other}." : why + ".";
        }

        return reserved.Contains(name!, StringComparer.OrdinalIgnoreCase)
            ? $"'{name}' is already a name in this workbook or in these formulas. Choose another."
            : null;
    }
}
