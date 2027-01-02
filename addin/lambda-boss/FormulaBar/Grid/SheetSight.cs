using LambdaBoss.FormulaBar.Editor;

namespace LambdaBoss.FormulaBar.OnSheet;

/// <summary>What the editor wants found on the sheet: its formula's references.</summary>
internal sealed record SightRequest(int Edit, SourceCell Source, IReadOnlyList<SheetRef> References);

/// <summary>
///     What the sheet on view shows of a formula. <see cref="Ranges" /> has every reference asked for,
///     by <see cref="RangeColours.KeyOf" />: null when it is no range on this sheet, and no pieces when it is
///     scrolled out of view.
/// </summary>
internal sealed record SheetSight(
    int Edit, IntPtr Window, string Book, string Sheet, PixelRect Area,
    IReadOnlyDictionary<string, IReadOnlyList<RangePiece>?> Ranges);
