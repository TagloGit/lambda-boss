using LambdaBoss.FormulaBar.Text;

namespace LambdaBoss.FormulaBar.Assist;

/// <summary>A value an argument takes from a fixed list, and what it means.</summary>
internal sealed record ArgumentValue(string Text, string Meaning);

/// <summary>
///     The fixed values of native functions' arguments (XLOOKUP's match_mode, SORT's order…), offered
///     by the completion list with their meanings, as Excel's own list does. Pure.
///     <para>
///         Table format: <c>FUNCTION[,FUNCTION] parameter[,parameter]: value=meaning | …</c>. A
///         repeating parameter is written without its number (<c>sort_order</c> for sort_order1, 2…).
///     </para>
/// </summary>
internal static class ArgumentValues
{
    private const string Table = @"
XLOOKUP,XMATCH match_mode: 0=Exact match | -1=Exact match or next smaller | 1=Exact match or next larger | 2=Wildcard match (* ? ~) | 3=Regex match
XLOOKUP,XMATCH search_mode: 1=Search first to last | -1=Search last to first | 2=Binary search, sorted ascending | -2=Binary search, sorted descending
MATCH match_type: 0=Exact match | 1=Less than: largest value <= lookup_value, sorted ascending | -1=Greater than: smallest value >= lookup_value, sorted descending
VLOOKUP,HLOOKUP range_lookup: FALSE=Exact match | TRUE=Approximate match, sorted ascending
SORT,SORTBY sort_order: 1=Ascending | -1=Descending
SORT by_col: FALSE=Sort by row | TRUE=Sort by column
UNIQUE by_col: FALSE=Unique rows | TRUE=Unique columns
UNIQUE exactly_once: FALSE=Every distinct item | TRUE=Items that appear exactly once
TEXTSPLIT ignore_empty: FALSE=Keep empty cells | TRUE=Ignore empty cells
TEXTJOIN ignore_empty: TRUE=Ignore empty cells | FALSE=Include empty cells
TEXTSPLIT,TEXTBEFORE,TEXTAFTER match_mode: 0=Case sensitive | 1=Case insensitive
TEXTBEFORE,TEXTAFTER match_end: 0=The end of the text isn't a delimiter | 1=The end of the text counts as a delimiter
TOCOL,TOROW ignore: 0=Keep all values | 1=Ignore blanks | 2=Ignore errors | 3=Ignore blanks and errors
TOCOL,TOROW scan_by_column: FALSE=Scan by row | TRUE=Scan by column
GROUPBY,PIVOTBY field_headers: 0=No headers | 1=Has headers, don't show them | 2=No headers, generate them | 3=Has headers, show them
GROUPBY total_depth: 0=No totals | 1=Grand totals | 2=Grand totals and subtotals | -1=Grand totals at the top | -2=Grand totals and subtotals at the top
PIVOTBY row_total_depth: 0=No totals | 1=Grand totals | 2=Grand totals and subtotals | -1=Grand totals at the top | -2=Grand totals and subtotals at the top
PIVOTBY col_total_depth: 0=No totals | 1=Grand totals | 2=Grand totals and subtotals | -1=Grand totals at the left | -2=Grand totals and subtotals at the left
GROUPBY field_relationship: 0=Hierarchy | 1=Table
PIVOTBY relative_to: 0=Column totals | 1=Row totals | 2=Grand total | 3=Parent column total | 4=Parent row total
GROUPBY,PIVOTBY,BYROW,BYCOL function,lambda: SUM=Add up | PERCENTOF=Share of the total | AVERAGE=Mean | MEDIAN=Middle value | COUNT=Count numbers | COUNTA=Count filled cells | MAX=Largest | MIN=Smallest | PRODUCT=Multiply | ARRAYTOTEXT=List as text | CONCAT=Join as text | STDEV.S=Standard deviation, sample | STDEV.P=Standard deviation, population | VAR.S=Variance, sample | VAR.P=Variance, population | MODE.SNGL=Most common | LAMBDA=Your own function
REGEXTEST,REGEXEXTRACT,REGEXREPLACE case_sensitivity: 0=Case sensitive | 1=Case insensitive
REGEXEXTRACT return_mode: 0=First match | 1=All matches, as an array | 2=First match's capture groups, as an array
RANDARRAY integer: TRUE=Whole numbers | FALSE=Decimal numbers
INDIRECT,ADDRESS a1: TRUE=A1 style | FALSE=R1C1 style
ADDRESS abs_num: 1=Absolute ($A$1) | 2=Absolute row (A$1) | 3=Absolute column ($A1) | 4=Relative (A1)
ARRAYTOTEXT,VALUETOTEXT format: 0=Concise | 1=Strict: quoted text, {} and separators
WEEKDAY return_type: 1=1 (Sunday) to 7 (Saturday) | 2=1 (Monday) to 7 (Sunday) | 3=0 (Monday) to 6 (Sunday) | 11=1 (Monday) to 7 (Sunday) | 12=1 (Tuesday) to 7 (Monday) | 13=1 (Wednesday) to 7 (Tuesday) | 14=1 (Thursday) to 7 (Wednesday) | 15=1 (Friday) to 7 (Thursday) | 16=1 (Saturday) to 7 (Friday) | 17=1 (Sunday) to 7 (Saturday)
WEEKNUM return_type: 1=Week begins on Sunday | 2=Week begins on Monday | 11=Monday | 12=Tuesday | 13=Wednesday | 14=Thursday | 15=Friday | 16=Saturday | 17=Sunday | 21=ISO week (Monday)
NETWORKDAYS.INTL,WORKDAY.INTL weekend: 1=Saturday, Sunday | 2=Sunday, Monday | 3=Monday, Tuesday | 4=Tuesday, Wednesday | 5=Wednesday, Thursday | 6=Thursday, Friday | 7=Friday, Saturday | 11=Sunday only | 12=Monday only | 13=Tuesday only | 14=Wednesday only | 15=Thursday only | 16=Friday only | 17=Saturday only
RANK,RANK.EQ,RANK.AVG order: 0=Descending: largest is 1 | 1=Ascending: smallest is 1
SUBTOTAL function_num: 1=AVERAGE | 2=COUNT | 3=COUNTA | 4=MAX | 5=MIN | 6=PRODUCT | 7=STDEV.S | 8=STDEV.P | 9=SUM | 10=VAR.S | 11=VAR.P | 101=AVERAGE, skip hidden rows | 102=COUNT, skip hidden rows | 103=COUNTA, skip hidden rows | 104=MAX, skip hidden rows | 105=MIN, skip hidden rows | 106=PRODUCT, skip hidden rows | 107=STDEV.S, skip hidden rows | 108=STDEV.P, skip hidden rows | 109=SUM, skip hidden rows | 110=VAR.S, skip hidden rows | 111=VAR.P, skip hidden rows
AGGREGATE function_num: 1=AVERAGE | 2=COUNT | 3=COUNTA | 4=MAX | 5=MIN | 6=PRODUCT | 7=STDEV.S | 8=STDEV.P | 9=SUM | 10=VAR.S | 11=VAR.P | 12=MEDIAN | 13=MODE.SNGL | 14=LARGE | 15=SMALL | 16=PERCENTILE.INC | 17=QUARTILE.INC | 18=PERCENTILE.EXC | 19=QUARTILE.EXC
AGGREGATE options: 0=Ignore nested SUBTOTAL and AGGREGATE | 1=Ignore hidden rows, nested | 2=Ignore errors, nested | 3=Ignore hidden rows, errors, nested | 4=Ignore nothing | 5=Ignore hidden rows | 6=Ignore errors | 7=Ignore hidden rows and errors
TRIMRANGE trim_rows: 3=Trim leading and trailing blank rows | 2=Trim trailing blank rows | 1=Trim leading blank rows | 0=No trimming
TRIMRANGE trim_cols: 3=Trim leading and trailing blank columns | 2=Trim trailing blank columns | 1=Trim leading blank columns | 0=No trimming
YEARFRAC basis: 0=US 30/360 | 1=Actual/actual | 2=Actual/360 | 3=Actual/365 | 4=European 30/360
DAYS360 method: FALSE=US method | TRUE=European method
NORM.DIST,NORM.S.DIST,BINOM.DIST,POISSON.DIST,EXPON.DIST,T.DIST,LOGNORM.DIST,WEIBULL.DIST cumulative: TRUE=Cumulative distribution | FALSE=Probability density
PMT,PV,FV,NPER,RATE,IPMT,PPMT,CUMIPMT,CUMPRINC type: 0=Payments at the end of the period | 1=Payments at the start of the period
";

    private static readonly Dictionary<string, IReadOnlyList<ArgumentValue>> Values = Parse();

    /// <summary>The values of <paramref name="parameter" /> (a repeat's number is ignored), or null when it isn't a fixed list.</summary>
    public static IReadOnlyList<ArgumentValue>? For(string function, string parameter)
    {
        var key = Key(PipeSlots.StripPrefix(function), parameter);
        return Values.TryGetValue(key, out var values) ? values : null;
    }

    internal static IEnumerable<string> Keys => Values.Keys;

    private static string Key(string function, string parameter) =>
        function.ToUpperInvariant() + " " + (parameter == "a1" ? parameter : parameter.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9'));

    private static Dictionary<string, IReadOnlyList<ArgumentValue>> Parse()
    {
        var result = new Dictionary<string, IReadOnlyList<ArgumentValue>>(StringComparer.Ordinal);
        foreach (var raw in Table.Split('\n'))
        {
            var line = raw.Trim();
            var colon = line.IndexOf(": ", StringComparison.Ordinal);
            if (colon < 0)
                continue;
            var head = line.Substring(0, colon).Split(' ');
            var values = line.Substring(colon + 2).Split('|').Select(v =>
            {
                var eq = v.IndexOf('=');
                return new ArgumentValue(v.Substring(0, eq).Trim(), v.Substring(eq + 1).Trim());
            }).ToList();
            foreach (var f in head[0].Split(','))
                foreach (var p in head[1].Split(','))
                    result[Key(f, p)] = values;
        }

        return result;
    }
}
