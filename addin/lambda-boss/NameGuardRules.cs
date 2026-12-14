namespace LambdaBoss;

internal enum GuardAction
{
    None,
    Rewrite,
    Warn
}

/// <summary>What the Name Box guard does with one new name: nothing, rewrite it, or warn.</summary>
internal sealed record GuardDecision(GuardAction Action, string? NewRefersTo = null, string? Note = null)
{
    public static readonly GuardDecision None = new(GuardAction.None);
}

/// <summary>
///     The Name Box guard's decisions (spec 0022, job 2), with no Excel in them. The guard acts
///     only on the Name Box's signature: a <em>new</em> name whose RefersTo is exactly the
///     selection made before it. Names from VBA, the library loader or this add-in don't match.
///     Formulas &gt; Define Name and Name Manager &gt; New pre-fill Refers To with the selection, so a
///     name made there with that default on a spill's exact rectangle does match and is rewritten,
///     as a Name Box name would be (the same intent); one whose range was typed or changed isn't.
/// </summary>
internal static class NameGuardRules
{
    /// <summary>
    ///     Names Excel or features make for themselves, which the guard never looks at:
    ///     <c>_xl…</c> (hidden, e.g. <c>_xlfn</c>, <c>_xlpm</c>), the AutoFilter's
    ///     <c>_FilterDatabase</c> and the print names (Excel sets <c>Print_Area</c> to the selection).
    /// </summary>
    public static bool IsSystemName(string fullName)
    {
        var (_, local) = A1.SplitNameKey(fullName);
        return local.StartsWith("_xl", StringComparison.OrdinalIgnoreCase)
               || string.Equals(local, "_FilterDatabase", StringComparison.OrdinalIgnoreCase)
               || string.Equals(local, "Print_Area", StringComparison.OrdinalIgnoreCase)
               || string.Equals(local, "Print_Titles", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The names in <paramref name="after" /> that aren't in <paramref name="before" />, system names left out.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> NewNames(
        IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> after) =>
        after.Where(kv => !before.ContainsKey(kv.Key) && !IsSystemName(kv.Key)).ToList();

    /// <summary>True when <paramref name="refersTo" /> is exactly the one-area range <paramref name="previous" /> on <paramref name="sheet" />.</summary>
    public static bool IsNameBoxSignature(string refersTo, string sheet, CellRect previous) =>
        A1.TryParseRefersTo(refersTo, out var sh, out var areas)
        && areas.Count == 1
        && areas[0] == previous
        && string.Equals(sh, sheet, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    ///     What to do with the new name <paramref name="name" /> (RefersTo <paramref name="refersTo" />),
    ///     given the selection made before it. Exactly a spill's rectangle (anchor top-left, more than
    ///     one cell): rewrite to <c>=Sheet!$A$1#</c>. Part of a spill (the anchor alone included), or a
    ///     column of two or more rows that stops short of its data: warn only. The Name Box already
    ///     writes a Table column as <c>=j[Down]</c>, so there's no Table rule.
    /// </summary>
    public static GuardDecision Decide(string name, string refersTo, NameSelection previous)
    {
        if (previous.Areas.Count != 1 || !IsNameBoxSignature(refersTo, previous.Sheet, previous.Rect))
            return GuardDecision.None;

        var r = previous.Rect;
        var (_, local) = A1.SplitNameKey(name);
        if (previous.Spill is { } spill)
        {
            if (r == spill.Rect && !spill.Rect.IsCell)
            {
                var dynamicRef = $"={A1.SheetPrefix(previous.Sheet)}{spill.Anchor.Address()}#";
                return new GuardDecision(GuardAction.Rewrite, dynamicRef, $"{local} → {dynamicRef} (was {r.Address()})");
            }

            if (r.Intersects(spill.Rect))
                return new GuardDecision(GuardAction.Warn, null,
                    $"{local} = {r.Address(false)} is part of the spill {spill.Anchor.Address(false)}# ({spill.Rect.Address(false)})");
        }

        if (r.Rows >= 2 && previous.DataBelow is { } below)
            return new GuardDecision(GuardAction.Warn, null,
                $"{local} stops at row {r.LastRow}: {below.Address(false)} below isn't in it");

        return GuardDecision.None;
    }
}
