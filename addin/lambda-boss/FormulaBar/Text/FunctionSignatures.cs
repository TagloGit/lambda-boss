using System.Text.RegularExpressions;

namespace LambdaBoss.FormulaBar.Text;

/// <summary>One parameter of a native function, named as Excel's tooltip names it.</summary>
internal sealed record FunctionParameter(string Name, bool Optional)
{
    /// <summary>As Excel shows it: optional ones in brackets (<c>[if_empty]</c>).</summary>
    public string Display => Optional ? "[" + Name + "]" : Name;
}

/// <summary>
///     A native function's parameters. The last <see cref="RepeatingTail" /> parameters repeat
///     (<c>SUM(number1, [number2], …)</c> has a tail of 1, <c>IFS</c> a tail of 2);
///     <see cref="ParameterAt" /> names the repeats (<c>number3</c>, <c>number4</c>…).
/// </summary>
internal sealed record FunctionSignature(string Name, IReadOnlyList<FunctionParameter> Parameters, int RepeatingTail)
{
    private static readonly Regex TrailingNumber = new(@"^(.*?)(\d+)$", RegexOptions.CultureInvariant);

    /// <summary>
    ///     The parameter at 0-based <paramref name="index" />, including repeats past the listed
    ///     ones; <c>null</c> past the end of a function that doesn't repeat.
    /// </summary>
    public FunctionParameter? ParameterAt(int index)
    {
        if (index < 0)
            return null;
        if (index < Parameters.Count)
            return Parameters[index];
        if (RepeatingTail <= 0 || RepeatingTail > Parameters.Count)
            return null;

        var firstRepeat = Parameters.Count - RepeatingTail;
        var k = index - firstRepeat;
        var round = k / RepeatingTail;
        var model = Parameters[firstRepeat + k % RepeatingTail];
        var m = TrailingNumber.Match(model.Name);
        if (!m.Success)
            return new FunctionParameter(model.Name, true);
        var n = int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) + round;
        return new FunctionParameter(m.Groups[1].Value + n.ToString(System.Globalization.CultureInfo.InvariantCulture), true);
    }
}

/// <summary>
///     Parameter names for the native functions used most in competitive Excel (dynamic-array,
///     text, lookup, logic, aggregation), as Excel's tooltips show them. For pipe completion (#24,
///     <see cref="ChainTranspiler.PipeArguments(string)" />) and ghost arguments. Not every native
///     function is here; <see cref="Signature" /> is <c>null</c> for the rest.
///     <para>
///         Table format, one function per line: <c>NAME(p1, [optional], …)</c>. A trailing
///         <c>...</c> repeats the last parameter; <c>...N</c> repeats the last N.
///     </para>
/// </summary>
internal static class FunctionSignatures
{
    private const string Table = @"
ABS(number)
AND(logical1, [logical2], ...)
ARRAYTOTEXT(array, [format])
AVERAGE(number1, [number2], ...)
BASE(number, radix, [min_length])
BYCOL(array, lambda)
BYROW(array, lambda)
CHAR(number)
CHOOSE(index_num, value1, [value2], ...)
CHOOSECOLS(array, col_num1, [col_num2], ...)
CHOOSEROWS(array, row_num1, [row_num2], ...)
CODE(text)
COLUMN([reference])
COLUMNS(array)
CONCAT(text1, [text2], ...)
COUNT(value1, [value2], ...)
COUNTA(value1, [value2], ...)
COUNTIF(range, criteria)
COUNTIFS(criteria_range1, criteria1, [criteria_range2], [criteria2], ...2)
DATE(year, month, day)
DAY(serial_number)
DECIMAL(text, radix)
DROP(array, rows, [columns])
EXACT(text1, text2)
EXPAND(array, rows, [columns], [pad_with])
FILTER(array, include, [if_empty])
FIND(find_text, within_text, [start_num])
GROUPBY(row_fields, values, function, [field_headers], [total_depth], [sort_order], [filter_array], [field_relationship])
HLOOKUP(lookup_value, table_array, row_index_num, [range_lookup])
HSTACK(array1, [array2], ...)
IF(logical_test, [value_if_true], [value_if_false])
IFERROR(value, value_if_error)
IFNA(value, value_if_na)
IFS(logical_test1, value_if_true1, [logical_test2], [value_if_true2], ...2)
INDEX(array, row_num, [column_num])
INDIRECT(ref_text, [a1])
INT(number)
ISBLANK(value)
ISERROR(value)
ISNUMBER(value)
ISTEXT(value)
LAMBDA([parameter_or_calculation], ...)
LARGE(array, k)
LEFT(text, [num_chars])
LEN(text)
LET(name1, name_value1, calculation_or_name2, [name_value2], [calculation_or_name3], ...2)
LOOKUP(lookup_value, lookup_vector, [result_vector])
LOWER(text)
MAKEARRAY(rows, columns, lambda)
MAP(array1, lambda_or_array2, ...)
MATCH(lookup_value, lookup_array, [match_type])
MAX(number1, [number2], ...)
MEDIAN(number1, [number2], ...)
MID(text, start_num, num_chars)
MIN(number1, [number2], ...)
MOD(number, divisor)
MONTH(serial_number)
NOT(logical)
OFFSET(reference, rows, cols, [height], [width])
OR(logical1, [logical2], ...)
PIVOTBY(row_fields, col_fields, values, function, [field_headers], [row_total_depth], [row_sort_order], [col_total_depth], [col_sort_order], [filter_array], [relative_to])
PRODUCT(number1, [number2], ...)
PROPER(text)
RANDARRAY([rows], [columns], [min], [max], [integer])
REDUCE([initial_value], array, lambda)
REGEXEXTRACT(text, pattern, [return_mode], [case_sensitivity])
REGEXREPLACE(text, pattern, replacement, [occurrence], [case_sensitivity])
REGEXTEST(text, pattern, [case_sensitivity])
REPLACE(old_text, start_num, num_chars, new_text)
REPT(text, number_times)
RIGHT(text, [num_chars])
ROUND(number, num_digits)
ROUNDDOWN(number, num_digits)
ROUNDUP(number, num_digits)
ROW([reference])
ROWS(array)
SCAN([initial_value], array, lambda)
SEARCH(find_text, within_text, [start_num])
SEQUENCE(rows, [columns], [start], [step])
SMALL(array, k)
SORT(array, [sort_index], [sort_order], [by_col])
SORTBY(array, by_array1, [sort_order1], [by_array2], [sort_order2], ...2)
SUBSTITUTE(text, old_text, new_text, [instance_num])
SUM(number1, [number2], ...)
SUMIF(range, criteria, [sum_range])
SUMIFS(sum_range, criteria_range1, criteria1, [criteria_range2], [criteria2], ...2)
SUMPRODUCT(array1, [array2], ...)
SWITCH(expression, value1, result1, [default_or_value2], [result2], ...2)
TAKE(array, rows, [columns])
TEXT(value, format_text)
TEXTAFTER(text, delimiter, [instance_num], [match_mode], [match_end], [if_not_found])
TEXTBEFORE(text, delimiter, [instance_num], [match_mode], [match_end], [if_not_found])
TEXTJOIN(delimiter, ignore_empty, text1, [text2], ...)
TEXTSPLIT(text, col_delimiter, [row_delimiter], [ignore_empty], [match_mode], [pad_with])
TOCOL(array, [ignore], [scan_by_column])
TOROW(array, [ignore], [scan_by_column])
TRANSPOSE(array)
TRIM(text)
UNICODE(text)
UNIQUE(array, [by_col], [exactly_once])
UPPER(text)
VALUE(text)
VLOOKUP(lookup_value, table_array, col_index_num, [range_lookup])
VSTACK(array1, [array2], ...)
WEEKDAY(serial_number, [return_type])
WRAPCOLS(vector, wrap_count, [pad_with])
WRAPROWS(vector, wrap_count, [pad_with])
XLOOKUP(lookup_value, lookup_array, return_array, [if_not_found], [match_mode], [search_mode])
XMATCH(lookup_value, lookup_array, [match_mode], [search_mode])
XOR(logical1, [logical2], ...)
YEAR(serial_number)
";

    private static readonly Dictionary<string, FunctionSignature> Signatures = Parse();

    /// <summary>The signature of native <paramref name="name" /> (any case, <c>_xlfn.</c> ignored), or null.</summary>
    public static FunctionSignature? Signature(string name)
    {
        if (name is null)
            throw new ArgumentNullException(nameof(name));
        return Signatures.TryGetValue(PipeSlots.StripPrefix(name), out var sig) ? sig : null;
    }

    internal static IEnumerable<string> Names => Signatures.Keys;

    private static Dictionary<string, FunctionSignature> Parse()
    {
        var d = new Dictionary<string, FunctionSignature>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in Table.Split('\n'))
        {
            var line = raw.Trim();
            var open = line.IndexOf('(');
            if (open <= 0 || !line.EndsWith(")"))
                continue;

            var name = line.Substring(0, open);
            var parameters = new List<FunctionParameter>();
            var tail = 0;
            foreach (var part in line.Substring(open + 1, line.Length - open - 2).Split(','))
            {
                var p = part.Trim();
                if (p.StartsWith("...", StringComparison.Ordinal))
                {
                    tail = p.Length > 3 ? int.Parse(p.Substring(3), System.Globalization.CultureInfo.InvariantCulture) : 1;
                    continue;
                }

                var optional = p.StartsWith("[", StringComparison.Ordinal);
                parameters.Add(new FunctionParameter(optional ? p.Trim('[', ']') : p, optional));
            }

            d[name] = new FunctionSignature(name, parameters, tail);
        }

        return d;
    }
}
