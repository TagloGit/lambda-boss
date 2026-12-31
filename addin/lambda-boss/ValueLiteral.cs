using System.Globalization;
using System.Text;

namespace LambdaBoss;

/// <summary>
///     The values under a gathered row, read once from the sheet: <see cref="Values" /> as
///     <c>Range.Value2</c> gives them (double, string, bool, null for a blank, int for an error),
///     or <see cref="Problem" />, why they can't be read as plain values.
/// </summary>
public sealed record CellValues(object?[,]? Values, string? Problem = null);

/// <summary>What <see cref="ValueLiteral.Write" /> made: the formula text, or why it can't be written.</summary>
/// <param name="Text">The literal, e.g. <c>"\d+"</c>, <c>4.5</c>, <c>{1,2;3,4}</c>.</param>
/// <param name="Problem">The reason, worded for the dialog.</param>
/// <param name="IsArray">More than one value.</param>
/// <param name="HasTextOrLogical">Some value is text, TRUE or FALSE: SUM and the like skip those in a cell but not when written out.</param>
public sealed record WrittenValue(string? Text, string? Problem, bool IsArray = false, bool HasTextOrLogical = false);

/// <summary>
///     Writes a cell's value, or a small range's, as formula text that gives back exactly that value
///     (#579), in the en-US form <c>Range.Formula2</c> takes whatever the locale. What Excel can't
///     hold in a formula is refused with the reason, never approximated.
/// </summary>
public static class ValueLiteral
{
    /// <summary>Excel's limit on one text literal.</summary>
    public const int MaxTextLiteral = 255;

    /// <summary>Excel's limit on a formula.</summary>
    public const int MaxFormula = 8192;

    /// <summary>More cells than this aren't read: they would never fit a formula worth having.</summary>
    public const int MaxCells = 1000;

    // The errors Excel accepts in a formula, by the code Value2 gives. It refuses to
    // take #SPILL!, #CALC! and the other newer ones as text.
    private static readonly Dictionary<int, string> Errors = new()
    {
        [2000] = "#NULL!", [2007] = "#DIV/0!", [2015] = "#VALUE!", [2023] = "#REF!",
        [2029] = "#NAME?", [2036] = "#NUM!", [2042] = "#N/A", [2043] = "#GETTING_DATA",
    };

    public static WrittenValue Write(CellValues cells)
    {
        if (cells.Problem != null) return Refuse(cells.Problem);
        var values = cells.Values;
        if (values == null || values.Length == 0) return Refuse("Its value can't be read.");

        int r0 = values.GetLowerBound(0), c0 = values.GetLowerBound(1);
        int rows = values.GetLength(0), cols = values.GetLength(1);
        var flat = new object?[rows * cols];
        for (var r = 0; r < rows; r++)
            for (var c = 0; c < cols; c++)
                flat[r * cols + c] = values[r0 + r, c0 + c];

        var isArray = flat.Length > 1;
        if (flat.Any(v => v == null))
            return Refuse(isArray
                ? "It has a blank cell, and a formula can't hold a blank: it would turn into 0 or \"\"."
                : "It is blank, and a formula can't hold a blank: it would turn into 0 or \"\".");
        var textOrLogical = flat.Any(v => v is string or bool);
        return isArray ? WriteArray(flat, rows, cols, textOrLogical) : WriteScalar(flat[0]!, textOrLogical);
    }

    private static WrittenValue Refuse(string problem) => new(null, problem);

    private static WrittenValue WriteScalar(object value, bool textOrLogical)
    {
        switch (value)
        {
            case string s:
                return new WrittenValue(Text(s), null, HasTextOrLogical: textOrLogical);
            case double d:
                var number = Number(d);
                if (number == null) return Refuse("The number is outside what a formula can hold.");
                var (main, rest) = number.Value;
                return new WrittenValue(rest == null ? main : Sum(main, rest), null);
            default:
                var simple = Simple(value, out var problem);
                return simple == null
                    ? Refuse(problem!)
                    : new WrittenValue(simple, null, HasTextOrLogical: textOrLogical);
        }
    }

    private static WrittenValue WriteArray(object?[] flat, int rows, int cols, bool textOrLogical)
    {
        var main = new string[flat.Length];
        var rest = new string[flat.Length];
        var split = false;
        for (var i = 0; i < flat.Length; i++)
        {
            rest[i] = "0";
            switch (flat[i])
            {
                case string s:
                    if (Quote(s).Length - 2 > MaxTextLiteral)
                        return Refuse("It has text over 255 characters, which Excel can't hold inside an array.");
                    main[i] = Quote(s);
                    break;
                case double d:
                    var number = Number(d);
                    if (number == null) return Refuse("It has a number outside what a formula can hold.");
                    main[i] = number.Value.Main;
                    if (number.Value.More == null) break;
                    rest[i] = number.Value.More;
                    split = true;
                    break;
                default:
                    var simple = Simple(flat[i]!, out var problem);
                    if (simple == null) return Refuse(problem!);
                    main[i] = simple;
                    break;
            }
        }

        if (!split) return new WrittenValue(Braces(main, rows, cols), null, true, textOrLogical);
        // Adding would turn text into an error and TRUE into 1.
        if (flat.Any(v => v is not double))
            return Refuse("It mixes text with a number of more than 15 digits, which Excel can't hold inside an array.");
        return new WrittenValue(Braces(main, rows, cols) + "+" + Braces(rest, rows, cols), null, true);
    }

    private static string? Simple(object value, out string? problem)
    {
        problem = null;
        switch (value)
        {
            case bool b:
                return b ? "TRUE" : "FALSE";
            case int code:
                // An error comes over COM as 0x800A0000 + the code.
                if (Errors.TryGetValue(code & 0xFFFF, out var error)) return error;
                problem = "It holds an error that Excel won't accept in a formula.";
                return null;
            default:
                problem = "It isn't a plain number, text, TRUE/FALSE or error.";
                return null;
        }
    }

    private static string Braces(string[] items, int rows, int cols)
    {
        var sb = new StringBuilder("{");
        for (var i = 0; i < rows * cols; i++)
        {
            if (i > 0) sb.Append(i % cols == 0 ? ';' : ',');
            sb.Append(items[i]);
        }

        return sb.Append('}').ToString();
    }

    private static string Quote(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";

    /// <summary>A text literal; past Excel's 255 characters, pieces joined with <c>&amp;</c>.</summary>
    private static string Text(string s)
    {
        if (s.Length == 0) return "\"\"";
        var parts = new List<string>();
        var start = 0;
        while (start < s.Length)
        {
            // Count a quote as the two characters it is written as: safe whichever way Excel counts.
            int end = start, length = 0;
            while (end < s.Length)
            {
                var step = char.IsHighSurrogate(s[end]) && end + 1 < s.Length && char.IsLowSurrogate(s[end + 1]) ? 2 : 1;
                var cost = s[end] == '"' ? 2 : step;
                if (length + cost > MaxTextLiteral) break;
                length += cost;
                end += step;
            }

            parts.Add(Quote(s.Substring(start, end - start)));
            start = end;
        }

        return string.Join("&", parts);
    }

    private static string Sum(string main, string rest) =>
        rest[0] == '-' ? main + rest : main + "+" + rest;

    /// <summary>
    ///     A number as Excel can read it back. Excel keeps 15 significant digits of a literal, so a
    ///     value that needs more (0.1+0.2, 1/3) comes back as two that add up to exactly it. Null
    ///     when there is no such pair.
    /// </summary>
    private static (string Main, string? More)? Number(double d)
    {
        if (double.IsNaN(d) || double.IsInfinity(d)) return null;
        if (d == 0) return ("0", null);
        if (Math.Abs(d) > 9.99999999999999E307 || Math.Abs(d) < 2.2250738585072E-308) return null;

        var main = Digits(d, out var near);
        if (near.Equals(d)) return (main, null);
        var gap = d - near;
        if (Math.Abs(gap) < 2.2250738585072E-308) return null;
        var rest = Digits(gap, out var gapNear);
        return (near + gapNear).Equals(d) ? (main, rest) : null;
    }

    private static string Digits(double d, out double value)
    {
        var text = d.ToString("G15", CultureInfo.InvariantCulture);
        value = double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
        return text;
    }
}
