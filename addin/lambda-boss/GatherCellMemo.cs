namespace LambdaBoss;

/// <summary>
///     Remembers what Excel said about each cell for as long as the Gather window is open. Every
///     change in the window gathers again, and reading the cells again took a second or two (#584).
///     Excel is waiting for the window meanwhile, so no cell can change.
/// </summary>
internal sealed class GatherCellMemo : ICellSource
{
    private readonly ICellSource _inner;
    private readonly Dictionary<CellRef, string?> _formulas = new();
    private readonly Dictionary<CellRef, string?> _above = new();
    private readonly Dictionary<CellRef, string?> _left = new();
    private readonly Dictionary<CellRef, SpillInfo?> _spills = new();
    private readonly Dictionary<CellRef, CellContent> _cells = new();
    private readonly Dictionary<string, bool> _lambdas = new(StringComparer.OrdinalIgnoreCase);

    public GatherCellMemo(ICellSource inner) => _inner = inner;

    public string SinkSheet => _inner.SinkSheet;
    public string? GetFormula(CellRef cell) => Once(_formulas, cell, _inner.GetFormula);
    public string? GetCellAboveText(CellRef cell) => Once(_above, cell, _inner.GetCellAboveText);
    public string? GetCellLeftText(CellRef cell) => Once(_left, cell, _inner.GetCellLeftText);
    public SpillInfo? GetSpill(CellRef cell) => Once(_spills, cell, _inner.GetSpill);
    public CellContent ReadCell(CellRef cell) => Once(_cells, cell, _inner.ReadCell);
    public bool IsLambdaName(string name) => Once(_lambdas, name, _inner.IsLambdaName);

    private static TValue Once<TKey, TValue>(Dictionary<TKey, TValue> known, TKey key, Func<TKey, TValue> read)
        where TKey : notnull
    {
        if (!known.TryGetValue(key, out var value))
            known[key] = value = read(key);
        return value;
    }
}
