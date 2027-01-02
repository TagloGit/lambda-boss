namespace LambdaBoss.FormulaBar.Editor;

/// <summary>How the overlay treats the active cell (option <c>show-for</c>).</summary>
internal enum CellView
{
    /// <summary>Shown, and F2 or a click edits it here.</summary>
    Covered,

    /// <summary>Filled by another cell's spill: that cell's formula in grey, not editable.</summary>
    Spilled,

    /// <summary>Left to Excel's own bar; only <c>=</c> opens the overlay.</summary>
    Excels
}

internal static class CellViews
{
    /// <summary>A legacy array formula stays Excel's: only its whole range can be changed.</summary>
    public static CellView Of(bool hasFormula, bool isSpillChild, bool isLegacyArray, bool allCells) =>
        isLegacyArray ? CellView.Excels
        : isSpillChild ? CellView.Spilled
        : hasFormula || allCells ? CellView.Covered
        : CellView.Excels;
}
