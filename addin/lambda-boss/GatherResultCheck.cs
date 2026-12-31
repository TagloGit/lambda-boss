namespace LambdaBoss;

/// <summary>
///     Compares a cell's result before and after a gather that hardcodes a value (#579). Values are
///     what <c>Value2</c> gives: a scalar, or a two-dimensional array for a spill.
/// </summary>
public static class GatherResultCheck
{
    public static bool Same(object? before, object? after)
    {
        if (before is not Array a || after is not Array b)
            return before is not Array && after is not Array && SameValue(before, after);
        if (a.Rank != 2 || b.Rank != 2 || a.GetLength(0) != b.GetLength(0) || a.GetLength(1) != b.GetLength(1))
            return false;
        for (var r = 0; r < a.GetLength(0); r++)
            for (var c = 0; c < a.GetLength(1); c++)
                if (!SameValue(
                        a.GetValue(a.GetLowerBound(0) + r, a.GetLowerBound(1) + c),
                        b.GetValue(b.GetLowerBound(0) + r, b.GetLowerBound(1) + c)))
                    return false;
        return true;
    }

    private static bool SameValue(object? a, object? b)
    {
        // The last bits may differ when the same sum is worked out in another order.
        if (a is double x && b is double y)
            return x.Equals(y) || Math.Abs(x - y) <= 1e-13 * Math.Max(Math.Abs(x), Math.Abs(y));
        return Equals(a, b);
    }
}
