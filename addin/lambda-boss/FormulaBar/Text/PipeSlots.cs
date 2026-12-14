namespace LambdaBoss.FormulaBar.Text;

/// <summary>
///     Which argument the piped value fills in a dot chain (feature #29): <c>x.F(a, b)</c> becomes
///     <c>F(x, a, b)</c> for slot 1, <c>F(a, x, b)</c> for slot 2, and so on. Every function not in
///     the table takes the piped value as argument 1, which covers almost everything (FILTER, SORT,
///     UNIQUE, XLOOKUP's lookup value, INDEX's array, IF's test, SWITCH's expression, CONCAT…).
///     <para>The table's choices, so they can be argued with:</para>
///     <list type="bullet">
///         <item>TEXTJOIN 3: <c>x.TEXTJOIN(",", TRUE)</c> asks only for delimiter and ignore_empty
///         (seen in the competitor's add-in).</item>
///         <item>REDUCE 2, SCAN 2: the piped value is the array, not the initial value:
///         <c>x.REDUCE(0, LAMBDA(a, b, a + b))</c> → <c>REDUCE(0,x, LAMBDA(…))</c>.</item>
///         <item>FIND 2, SEARCH 2 (and the B forms): the piped value is the text searched,
///         <c>A1.FIND("-")</c> → <c>FIND("-",A1)</c>, as <c>indexOf</c> reads in other
///         languages.</item>
///         <item>CHOOSE stays at 1: the piped value is the index (<c>k.CHOOSE("a", "b")</c>).</item>
///         <item>LET, LAMBDA and MAKEARRAY can't be piped into (0): they have no "subject"
///         argument. Neither can a native function that takes no arguments (PI, NOW, TRUE…).</item>
///     </list>
/// </summary>
internal static class PipeSlots
{
    /// <summary>Function → 1-based slot; 0 = can't be piped into.</summary>
    private static readonly Dictionary<string, int> Table = new(StringComparer.OrdinalIgnoreCase)
    {
        ["TEXTJOIN"] = 3,
        ["REDUCE"] = 2,
        ["SCAN"] = 2,
        ["FIND"] = 2,
        ["FINDB"] = 2,
        ["SEARCH"] = 2,
        ["SEARCHB"] = 2,
        ["LET"] = 0,
        ["LAMBDA"] = 0,
        ["MAKEARRAY"] = 0,
    };

    /// <summary>
    ///     The 1-based argument the piped value fills for <paramref name="functionName" />, or
    ///     <c>null</c> when the function can't be piped into. Unknown functions (library LAMBDAs)
    ///     take it as argument 1.
    /// </summary>
    public static int? Slot(string functionName)
    {
        var name = StripPrefix(functionName);
        if (Table.TryGetValue(name, out var slot))
            return slot == 0 ? null : slot;
        if (ExcelFunctionArity.TryGet(name, out var arity) && arity.Max == 0)
            return null;
        return 1;
    }

    internal static string StripPrefix(string name)
    {
        foreach (var p in new[] { "_xlfn._xlws.", "_xlfn.", "_xlws.", "_xludf." })
            if (name.StartsWith(p, StringComparison.OrdinalIgnoreCase))
                return name.Substring(p.Length);
        return name;
    }
}
