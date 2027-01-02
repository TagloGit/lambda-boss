using System.Text;

namespace LambdaBoss;

/// <summary>A name that would mean something else in the formula being written.</summary>
/// <param name="Name">The name.</param>
/// <param name="PutBackBy">The row whose text brought it there, when its text was put back in place of its name.</param>
/// <param name="Called">The row is a LAMBDA that is called by name, so its text can't go there at all.</param>
/// <param name="Unread">Nothing is known: the formula can't be read, so its names can't be checked.</param>
internal sealed record TakenName(string Name, string? PutBackBy, bool Called = false, bool Unread = false);

/// <summary>
///     Checks that the names in a rewritten formula still mean what they meant (#621): in
///     <c>LET(x, B1, a, x+1, MAP(r, LAMBDA(x, a*x)))</c> the text of <c>a</c> can't go inside the
///     LAMBDA, where <c>x</c> is the parameter. Each name is marked with one character in front
///     while the formula is built; then the whole formula is read by scope.
/// </summary>
internal sealed class NameMarks
{
    // Unicode's private characters or, when the formula holds one (an icon font in a string), Korean ones.
    private static readonly (char First, char Last)[] Ranges = { ('\uE000', '\uF8FF'), ('\uAC00', '\uD7A3') };

    private readonly char _first, _last;
    private readonly List<(bool IsRow, string? PutBackBy)> _marks = new();
    private bool _off;

    public NameMarks(string formula)
    {
        foreach (var (first, last) in Ranges)
        {
            (_first, _last) = (first, last);
            _off = formula.Any(IsMark);
            if (!_off) return;
        }
    }

    public bool IsMark(char c) => c >= _first && c <= _last;

    /// <summary>
    ///     The name with its mark. <paramref name="isRow" /> is true for one of the LET's own names,
    ///     false for a name or reference from outside the LET.
    /// </summary>
    public string Add(string name, bool isRow, string? putBackBy = null)
    {
        // More names than marks is a formula near or past Excel's length limit.
        if (_marks.Count > _last - _first) _off = true;
        if (_off) return name;
        _marks.Add((isRow, putBackBy));
        return (char)(_first + _marks.Count - 1) + name;
    }

    public string Clean(string text)
    {
        if (_marks.Count == 0) return text;
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
            if (!IsMark(c)) sb.Append(c);
        return sb.ToString();
    }

    /// <summary>The text with a space for each mark, so places in one are places in the other.</summary>
    public string Blank(string text) => _marks.Count == 0 ? text : string.Concat(text.Select(c => IsMark(c) ? ' ' : c));

    /// <summary>The first name in <paramref name="formula" /> that means something else there, or null.</summary>
    /// <param name="formula">The finished formula, marks included.</param>
    /// <param name="mayRead">Whether a name without a mark may read the LET's own name of that spelling.</param>
    public TakenName? FirstTaken(string formula, Func<string, bool>? mayRead = null)
    {
        var scopes = _off ? null : FormulaScopes.TryAnalyze(Blank(formula));
        if (scopes == null) return new TakenName("", null, Unread: true);

        // The LET being written opens the formula; any other one came with the text.
        bool IsOwn(ScopeBinding? b) => b is { Kind: BindingKind.LetName } && b.Binder.NameToken.Start == 1;

        var uses = scopes.Uses.ToDictionary(u => u.Token.Start);
        for (var i = 0; i < formula.Length; i++)
        {
            if (!IsMark(formula[i])) continue;
            uses.TryGetValue(i + 1, out var use);
            var (isRow, putBackBy) = _marks[formula[i] - _first];
            if (isRow ? !IsOwn(use?.Binding) : use?.Binding != null)
                return new TakenName(use?.Name ?? NameAt(formula, i + 1), putBackBy);
        }

        if (mayRead == null) return null;
        var stray = scopes.Uses.FirstOrDefault(u =>
            IsOwn(u.Binding) && !IsMark(formula[u.Token.Start - 1]) && !mayRead(u.Name));
        return stray == null ? null : new TakenName(stray.Name, null);
    }

    private static string NameAt(string text, int start)
    {
        var end = start;
        while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] is '_' or '.' or '?' or '\\')) end++;
        return text[start..end];
    }

    /// <summary>Every word in a formula that could be a name, so a new name can keep clear of them.</summary>
    public static IEnumerable<string> Words(string formula)
    {
        try
        {
            return FormulaParser.Tokenize(formula)
                .Where(t => t.Type == FormulaTokenType.Name)
                .Select(t => t.Text.Trim('[', ']'))
                .ToList();
        }
        catch (FormatException)
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>Why a row stays, for the dialog's status line.</summary>
    public static string KeptReason(string row, TakenName taken) => taken.Called
        ? $"'{row}' stays: the formula calls it"
        : $"'{row}' stays: '{taken.Name}' means something else where it would go";

    /// <summary>The first reason, and how many more there are.</summary>
    public static string KeptSummary(IReadOnlyDictionary<string, string> kept) =>
        kept.Values.First() + (kept.Count > 1 ? $" (+{kept.Count - 1} more)" : "");

    /// <summary>Why no change can be made.</summary>
    public const string UnreadReason = "Part of this formula can't be read, so steps can't be renamed or turned off";

    /// <summary>Why a new name can't be used.</summary>
    public static string ClashReason(string name) => $"'{name}' already means something else in this formula";
}
