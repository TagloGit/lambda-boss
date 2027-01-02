using System.Globalization;
using System.Text;

namespace LambdaBoss.FormulaBar.Evaluation;

/// <summary>An Excel error value in a result grid (<c>#DIV/0!</c>), kept apart from a string that reads the same.</summary>
internal sealed record EvalError(string Text)
{
    public override string ToString() => Text;
}

/// <summary>
///     The outcome of evaluating a sub-expression (spec 0023): a value grid, an error, a function,
///     or a refusal. Exactly one of <see cref="Refusal" />, <see cref="IsFunction" /> and a grid
///     describes it.
/// </summary>
internal sealed record EvalResult
{
    /// <summary>Most rows copied out of a spill; <see cref="Rows" /> still gives the true size.</summary>
    public const int MaxRows = 1000;

    /// <summary>Most columns copied out of a spill; <see cref="Cols" /> still gives the true size.</summary>
    public const int MaxCols = 100;

    // Value2 gives an error as an Int32: 0x800A0000 + the XlCVError number (xlErrDiv0 = 2007, ...).
    private const int ErrorBase = unchecked((int)0x800A0000);

    private static readonly Dictionary<int, string> ErrorCodes = new Dictionary<int, string>
    {
        [ErrorBase + 2000] = "#NULL!", // -2146826288
        [ErrorBase + 2007] = "#DIV/0!", // -2146826281
        [ErrorBase + 2015] = "#VALUE!", // -2146826273
        [ErrorBase + 2023] = "#REF!", // -2146826265
        [ErrorBase + 2029] = "#NAME?", // -2146826259
        [ErrorBase + 2036] = "#NUM!", // -2146826252
        [ErrorBase + 2042] = "#N/A", // -2146826246
        [ErrorBase + 2043] = "#GETTING_DATA", // -2146826245
        [ErrorBase + 2045] = "#SPILL!", // -2146826243
        [ErrorBase + 2046] = "#CONNECT!",
        [ErrorBase + 2047] = "#BLOCKED!",
        [ErrorBase + 2048] = "#UNKNOWN!",
        [ErrorBase + 2049] = "#FIELD!",
        [ErrorBase + 2050] = "#CALC!", // -2146826238, seen in the VM probe
    };

    /// <summary>True size of the result in rows (0 for a refusal or a function).</summary>
    public int Rows { get; init; }

    /// <summary>True size of the result in columns (0 for a refusal or a function).</summary>
    public int Cols { get; init; }

    /// <summary>
    ///     The values, 0-based, at most <see cref="MaxRows" /> × <see cref="MaxCols" />: <c>double</c>,
    ///     <c>string</c>, <c>bool</c>, <see cref="EvalError" />, or null for an empty cell.
    /// </summary>
    public object?[,] Values { get; init; } = new object?[0, 0];

    /// <summary>Why nothing was evaluated, for the user; null when something was.</summary>
    public string? Refusal { get; init; }

    /// <summary>The expression is a function (a LAMBDA): Excel would show <c>#CALC!</c>.</summary>
    public bool IsFunction { get; init; }

    /// <summary>Time spent writing and reading the hidden cell.</summary>
    public double ElapsedMs { get; init; }

    /// <summary>The formula that was (or would have been) evaluated, for the UI to show.</summary>
    public string? Formula { get; init; }

    /// <summary>The span of the source formula that was evaluated, or -1.</summary>
    public int NodeStart { get; init; } = -1;

    /// <summary>End (exclusive) of the evaluated span, or -1.</summary>
    public int NodeEnd { get; init; } = -1;

    public bool IsRefused => Refusal is not null;

    /// <summary>
    ///     A refusal that is a question (option <c>eval-undo</c> = <c>ask</c>): the value would clear
    ///     Excel's undo list, and <see cref="Refusal" /> is the sentence to show. F9 then
    ///     goes ahead.
    /// </summary>
    public bool NeedsConfirm { get; init; }

    /// <summary>
    ///     Functions of other add-ins or VBA that the value came from, or null. They may look at where
    ///     the formula is, which nothing here can tell, so the value is shown with a hint.
    /// </summary>
    public string? FromAddIn { get; init; }

    /// <summary>The result is a single error value.</summary>
    public bool IsError => Rows == 1 && Cols == 1 && Values.Length > 0 && Values[0, 0] is EvalError;

    /// <summary>The error's text (<c>#DIV/0!</c>) when <see cref="IsError" />.</summary>
    public string? ErrorText => IsError ? ((EvalError)Values[0, 0]!).Text : null;

    /// <summary>Less was copied than the result holds.</summary>
    public bool IsTruncated => Values.GetLength(0) < Rows || Values.GetLength(1) < Cols;

    public static EvalResult Refused(string why, string? formula = null, int nodeStart = -1, int nodeEnd = -1) =>
        new() { Refusal = why, Formula = formula, NodeStart = nodeStart, NodeEnd = nodeEnd };

    public static EvalResult Confirm(string question, string? formula) =>
        new() { Refusal = question, NeedsConfirm = true, Formula = formula };

    public static EvalResult Function(string? formula, int nodeStart = -1, int nodeEnd = -1) =>
        new() { IsFunction = true, Formula = formula, NodeStart = nodeStart, NodeEnd = nodeEnd };

    /// <summary>
    ///     Builds a result from what <c>Range.Value2</c> returned: a scalar, or a 2-D array (any
    ///     lower bound; Excel's are 1-based). <paramref name="rows" />/<paramref name="cols" /> give
    ///     the true size when the array was read from a capped range; otherwise the array's size is used.
    /// </summary>
    public static EvalResult FromValue2(object? value2, string? formula, double elapsedMs,
        int? rows = null, int? cols = null)
    {
        object?[,] values;
        if (value2 is Array { Rank: 2 } array)
        {
            var r0 = array.GetLowerBound(0);
            var c0 = array.GetLowerBound(1);
            var n = Math.Min(array.GetLength(0), MaxRows);
            var m = Math.Min(array.GetLength(1), MaxCols);
            values = new object?[n, m];
            for (var r = 0; r < n; r++)
                for (var c = 0; c < m; c++)
                    values[r, c] = MapValue(array.GetValue(r0 + r, c0 + c));
            rows ??= array.GetLength(0);
            cols ??= array.GetLength(1);
        }
        else
        {
            values = new object?[1, 1];
            values[0, 0] = MapValue(value2);
            rows ??= 1;
            cols ??= 1;
        }

        return new EvalResult
        {
            Rows = rows.Value,
            Cols = cols.Value,
            Values = values,
            ElapsedMs = elapsedMs,
            Formula = formula
        };
    }

    /// <summary>One <c>Value2</c> cell as a result value: errors (Int32 codes) become <see cref="EvalError" />.</summary>
    internal static object? MapValue(object? v) => v switch
    {
        null => null,
        double or string or bool => v,
        int code => new EvalError(ErrorTextFor(code)),
        EvalError => v,
        // ExcelDna's ExcelEmpty / ExcelMissing and anything COM hands back that isn't a value.
        _ when v.GetType().Name is "ExcelEmpty" or "ExcelMissing" or "DBNull" => null,
        decimal d => (double)d,
        DateTime t => t.ToOADate(),
        IConvertible c => c.ToDouble(CultureInfo.InvariantCulture),
        _ => v.ToString()
    };

    /// <summary>The error text for a COM error code (<c>#DIV/0!</c>), or <c>#ERR(code)</c> for one we don't know.</summary>
    internal static string ErrorTextFor(int code) =>
        ErrorCodes.TryGetValue(code, out var text) ? text : $"#ERR({code.ToString(CultureInfo.InvariantCulture)})";

    /// <summary>A value as Excel would show it in a cell, roughly: <c>TRUE</c>, <c>3.5</c>, text as is.</summary>
    internal static string Display(object? v) => v switch
    {
        null => "",
        bool b => b ? "TRUE" : "FALSE",
        double d => d.ToString("G15", CultureInfo.InvariantCulture),
        _ => v.ToString() ?? ""
    };

    /// <summary>
    ///     A compact text view: the refusal, "a function", or the grid with columns aligned, cut to
    ///     <paramref name="maxRows" /> × <paramref name="maxCols" /> with <c>…</c> marking what's left
    ///     out and the true size on a last line when it was cut.
    /// </summary>
    public string Format(int maxRows = 20, int maxCols = 10)
    {
        if (Refusal is not null)
            return Refusal;
        if (IsFunction)
            return "a function (LAMBDA)";

        maxRows = Math.Max(1, maxRows);
        maxCols = Math.Max(1, maxCols);
        var n = Math.Min(Values.GetLength(0), maxRows);
        var m = Math.Min(Values.GetLength(1), maxCols);
        if (n == 0 || m == 0)
            return "";
        if (Rows == 1 && Cols == 1)
            return Display(Values[0, 0]);

        var cells = new string[n, m];
        var widths = new int[m];
        for (var r = 0; r < n; r++)
            for (var c = 0; c < m; c++)
            {
                cells[r, c] = Display(Values[r, c]);
                widths[c] = Math.Max(widths[c], cells[r, c].Length);
            }

        var moreCols = Cols > m;
        var moreRows = Rows > n;
        var sb = new StringBuilder();
        for (var r = 0; r < n; r++)
        {
            for (var c = 0; c < m; c++)
            {
                if (c > 0) sb.Append("  ");
                var cell = cells[r, c];
                // Numbers right-aligned, everything else left, as in a cell.
                sb.Append(Values[r, c] is double ? cell.PadLeft(widths[c]) : cell.PadRight(widths[c]));
            }

            if (moreCols) sb.Append("  …");
            sb.Append('\n');
        }

        if (moreRows) sb.Append("…\n");
        if (moreRows || moreCols)
            sb.Append(Rows.ToString(CultureInfo.InvariantCulture)).Append(" × ")
                .Append(Cols.ToString(CultureInfo.InvariantCulture));
        return sb.ToString().TrimEnd('\n', ' ');
    }
}
