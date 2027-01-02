namespace LambdaBoss.FormulaBar.OnSheet;

/// <summary>The edit F4 makes: replace <see cref="Length" /> characters at <see cref="Start" />, then select.</summary>
internal sealed record DollarEdit(int Start, int Length, string Text, int SelectionStart, int SelectionLength);

/// <summary>
///     F4 as Excel does it (measured, #543): A1, $A$1, A$1, $A1 and round again. Without a selection
///     it changes the cell at the caret, one end of a range only; with one, every reference it
///     touches, all taking the state after the first one's. Pure.
/// </summary>
internal static class DollarCycle
{
    private readonly record struct Atom(int Start, int End, SheetRefKind Kind);

    /// <summary>The edit for F4, or null when there is no reference there.</summary>
    public static DollarEdit? Cycle(string text, int caret, int selectionStart, int selectionLength)
    {
        var selectionEnd = selectionStart + selectionLength;
        var atoms = Atoms(text)
            .Where(a => selectionLength > 0 ? a.Start < selectionEnd && a.End > selectionStart : a.Start <= caret && caret <= a.End)
            .ToList();
        if (atoms.Count == 0)
            return null;

        var (column, row) = NextState(text, atoms[0]);
        var start = atoms[0].Start;
        var end = atoms[atoms.Count - 1].End;
        var result = "";
        var at = start;
        foreach (var a in atoms)
        {
            result += text.Substring(at, a.Start - at) + Write(text.Substring(a.Start, a.End - a.Start), a.Kind, column, row);
            at = a.End;
        }

        var change = result.Length - (end - start);
        if (selectionLength > 0)
        {
            var from = Math.Min(selectionStart, start);
            return new DollarEdit(start, end - start, result, from, Math.Max(selectionEnd, end) + change - from);
        }

        // Excel selects the reference it changed, except at the very end of the text, where you type on.
        return end == text.Length && caret == end
            ? new DollarEdit(start, end - start, result, start + result.Length, 0)
            : new DollarEdit(start, end - start, result, start, result.Length);
    }

    /// <summary>F4 on a reference just pointed at: all of it changes.</summary>
    public static string CycleAll(string reference) =>
        Cycle(reference, 0, 0, reference.Length) is { } e
            ? reference.Substring(0, e.Start) + e.Text + reference.Substring(e.Start + e.Length)
            : reference;

    private static IEnumerable<Atom> Atoms(string text)
    {
        foreach (var r in ReferenceScan.Find(text))
        {
            if (r.Kind != SheetRefKind.Cells)
            {
                yield return new Atom(r.AddressStart, r.End, r.Kind);
                continue;
            }

            var end = r.Address.IndexOfAny(new[] { '.', ':' });
            if (end < 0)
            {
                yield return new Atom(r.AddressStart, r.End, r.Kind); // with its #
                continue;
            }

            yield return new Atom(r.AddressStart, r.AddressStart + end, r.Kind);
            yield return new Atom(r.AddressStart + end + ReferenceScan.RangeAt(r.Address, end), r.End, r.Kind);
        }
    }

    private static (bool Column, bool Row) NextState(string text, Atom atom)
    {
        var s = text.Substring(atom.Start, atom.End - atom.Start);
        if (atom.Kind != SheetRefKind.Cells)
            return s[0] == '$' ? (false, false) : (true, true);
        return (s[0] == '$', s.LastIndexOf('$') > 0) switch
        {
            (false, false) => (true, true),
            (true, true) => (false, true),
            (false, true) => (true, false),
            _ => (false, false)
        };
    }

    private static string Write(string reference, SheetRefKind kind, bool column, bool row)
    {
        var plain = reference.Replace("$", "");
        if (kind != SheetRefKind.Cells)
        {
            var fix = kind == SheetRefKind.Columns ? column : row;
            if (!fix)
                return plain;
            var second = plain.IndexOfAny(new[] { '.', ':' });
            second += ReferenceScan.RangeAt(plain, second);
            return "$" + plain.Substring(0, second) + "$" + plain.Substring(second);
        }

        var digits = plain.IndexOfAny("0123456789".ToCharArray());
        return (column ? "$" : "") + plain.Substring(0, digits) + (row ? "$" : "") + plain.Substring(digits);
    }
}
