using System.Globalization;
using System.Text;

using LambdaBoss.FormulaBar.Evaluation;

namespace LambdaBoss.FormulaBar.Results;

/// <summary>
///     A result's values as text (spec 0023, results on demand): as a cell with the General format
///     shows them, as literals Excel reads back (F9 = replace, the status line), and as tab-separated
///     text for the clipboard. An empty value is 0, as in a cell. Pure.
/// </summary>
internal static class ValueText
{
    /// <summary>Longest text Excel takes as a literal in a formula.</summary>
    public const int MaxTextLiteral = 255;

    /// <summary>Excel's longest formula.</summary>
    public const int MaxFormula = 8192;

    /// <summary>
    ///     A number as General shows it in a wide cell: at most 11 characters with the decimal point
    ///     (not counting the sign), scientific from 1E+11 up and for small numbers that don't fit.
    /// </summary>
    public static string General(double d)
    {
        if (d == 0 || double.IsNaN(d) || double.IsInfinity(d))
            return "0";
        var a = Math.Abs(d);
        var sign = d < 0 ? "-" : "";
        if (a < 1e11 && a >= 1e-10)
        {
            // decimal from the 15-digit text: what Excel shows is rounded from that.
            var m = decimal.Parse(a.ToString("G15", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);
            var whole = a < 1 ? 1 : (int)Math.Floor(Math.Log10(a)) + 1;
            var rounded = Math.Round(m, Math.Max(0, Math.Min(9, 10 - whole)), MidpointRounding.AwayFromZero);
            if (rounded < 100000000000m && (a >= 1e-4 || rounded == m))
                return sign + rounded.ToString("0.#########", CultureInfo.InvariantCulture);
        }

        return sign + a.ToString("0.#####E+00", CultureInfo.InvariantCulture);
    }

    /// <summary>A value as its cell shows it; <paramref name="format" /> is the date format of its column, if any.</summary>
    public static string Show(object? value, DateKind format = DateKind.None) => value switch
    {
        null => "0",
        bool b => b ? "TRUE" : "FALSE",
        double d => Date(d, format) ?? General(d),
        _ => value.ToString() ?? ""
    };

    /// <summary>The value in full: 15 digits for a number, else as <see cref="Show" />.</summary>
    public static string Full(object? value) =>
        value is double d ? Number(d) : Show(value);

    private static string Number(double d) => d == 0 ? "0" : d.ToString("G15", CultureInfo.InvariantCulture);

    /// <summary>A serial number as a date, or null when it isn't one.</summary>
    public static string? Date(double d, DateKind format)
    {
        if (format == DateKind.None || d < 0 || d >= 2958466)
            return null;
        // Excel's day 60 is 29 Feb 1900, which .NET doesn't have: days before March 1900 stay numbers.
        if (format != DateKind.Time && d < 61)
            return null;
        var t = DateTime.FromOADate(d);
        return format == DateKind.Time
            ? t.ToString(d >= 1 ? "d MMM yyyy HH:mm:ss" : "HH:mm:ss", CultureInfo.InvariantCulture)
            : t.ToString(d == Math.Floor(d) ? "d MMM yyyy" : "d MMM yyyy HH:mm", CultureInfo.InvariantCulture);
    }

    // The others (#CALC!, #SPILL!, #FIELD! …) Excel refuses in a formula, alone or in an array (VM, 1 Jan 2027).
    private static readonly HashSet<string> TypedErrors = new()
    {
        "#NULL!", "#DIV/0!", "#VALUE!", "#REF!", "#NAME?", "#NUM!", "#N/A"
    };

    /// <summary>One value as Excel would read it in a formula.</summary>
    public static string Literal(object? value) => value switch
    {
        null => "0",
        bool b => b ? "TRUE" : "FALSE",
        double d => Number(d),
        EvalError e => e.Text,
        _ => "\"" + (value.ToString() ?? "").Replace("\"", "\"\"") + "\""
    };

    /// <summary>The whole result as a literal (<c>{1,2;3,4}</c>), or null with the reason it can't be one.</summary>
    public static string? Literal(EvalResult result, out string? refusal)
    {
        refusal = null;
        if (result.Refusal is { } why)
            refusal = why;
        else if (result.IsFunction)
            refusal = "It is a function, which has no value to put in the text.";
        else if (result.IsTruncated || result.Values.Length == 0)
            refusal = $"{Size(result)} is too big to put in the formula.";
        else
            foreach (var v in result.Values)
                if (v is string { Length: > MaxTextLiteral })
                    refusal = $"A text in it is longer than the {MaxTextLiteral} characters Excel allows in a formula.";
                else if (v is EvalError e && !TypedErrors.Contains(e.Text))
                    refusal = $"Excel doesn't take {e.Text} in a formula.";
        if (refusal is not null)
            return null;
        if (result.Rows == 1 && result.Cols == 1)
            return Literal(result.Values[0, 0]);

        var sb = new StringBuilder("{");
        for (var r = 0; r < result.Rows; r++)
        {
            if (r > 0) sb.Append(';');
            for (var c = 0; c < result.Cols; c++)
            {
                if (c > 0) sb.Append(',');
                sb.Append(Literal(result.Values[r, c]));
            }

            if (sb.Length > MaxFormula)
            {
                refusal = $"{Size(result)} is too big to put in the formula.";
                return null;
            }
        }

        return sb.Append('}').ToString();
    }

    /// <summary><c>3×1</c>.</summary>
    public static string Size(EvalResult result) =>
        result.Rows.ToString(CultureInfo.InvariantCulture) + "×" + result.Cols.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    ///     The status line: the value, or the size and the first values (<c>3×1  {2;4;6}</c>), cut with
    ///     <c>…</c> at about <paramref name="max" /> characters. Texts are quoted, so "12" isn't 12.
    /// </summary>
    public static string Line(EvalResult result, IReadOnlyList<DateKind>? dates = null, int max = 160)
    {
        if (result.Refusal is { } why)
            return why;
        if (result.IsFunction)
            return "function";
        var rows = result.Values.GetLength(0);
        var cols = result.Values.GetLength(1);
        if (rows == 0 || cols == 0)
            return "";
        if (result.Rows == 1 && result.Cols == 1)
            return Cut(One(0, 0), max);

        var sb = new StringBuilder(Size(result)).Append("  {");
        for (var r = 0; r < rows; r++)
            for (var c = 0; c < cols; c++)
            {
                if (c > 0) sb.Append(',');
                else if (r > 0) sb.Append(';');
                var one = One(r, c);
                if (sb.Length + one.Length > max && (r > 0 || c > 0))
                    return sb.Append('…').ToString();
                sb.Append(Cut(one, max));
            }

        return sb.Append(result.IsTruncated ? "…" : "}").ToString();

        string One(int r, int c)
        {
            var v = result.Values[r, c];
            return v is double d ? Date(d, KindAt(dates, c)) ?? General(d) : Literal(v);
        }
    }

    /// <summary>The copied values, tab-separated, one line per row; a text with a tab, line break or quote is quoted.</summary>
    public static string Tabbed(EvalResult result)
    {
        var sb = new StringBuilder();
        for (var r = 0; r < result.Values.GetLength(0); r++)
        {
            if (r > 0) sb.Append("\r\n");
            for (var c = 0; c < result.Values.GetLength(1); c++)
            {
                if (c > 0) sb.Append('\t');
                var text = Full(result.Values[r, c]);
                sb.Append(text.IndexOfAny(new[] { '\t', '\n', '\r', '"' }) >= 0 ? "\"" + text.Replace("\"", "\"\"") + "\"" : text);
            }
        }

        return sb.ToString();
    }

    /// <summary>A text that reads as a number (<c>"12"</c>): worth marking, since a grid shows it as 12.</summary>
    public static bool HoldsNumberText(EvalResult result)
    {
        foreach (var v in result.Values)
            if (v is string s && double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out _))
                return true;
        return false;
    }

    public static DateKind KindAt(IReadOnlyList<DateKind>? dates, int column) =>
        dates is null || dates.Count == 0 ? DateKind.None
        : dates.Count == 1 ? dates[0]
        : column < dates.Count ? dates[column] : DateKind.None;

    private static string Cut(string s, int max) => s.Length <= max ? s : s.Substring(0, max - 1) + "…";
}
