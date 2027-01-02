using LambdaBoss.Common;
using LambdaBoss.UI.Theming;

using Xunit;

namespace LambdaBoss.Tests;

/// <summary>Look and feel, round 6 (#584).</summary>
public class RoundSixTests
{
    private static NativeMethods.Rect Box(int left, int top, int right, int bottom) =>
        new() { Left = left, Top = top, Right = right, Bottom = bottom };

    private static readonly NativeMethods.Rect Sheet = Box(0, 155, 1580, 910), Work = Box(0, 0, 1602, 964);

    private static (int, int) Place(int width, int height, NativeMethods.Rect? active, params NativeMethods.Rect[] cells) =>
        ClearPlace.Choose(width, height, ((1602 - width) / 2, (1012 - height) / 2), active, cells, Sheet, Work, 10);

    [Fact]
    public void Clear_of_the_cells_already_it_stays_in_the_middle() =>
        Assert.Equal((441, 206), Place(720, 600, Box(100, 235, 160, 255)));

    [Fact]
    public void Over_the_row_it_reads_it_moves_just_below_it() =>
        Assert.Equal((441, 265), Place(720, 600, Box(680, 235, 744, 255), Box(40, 235, 680, 255)));

    [Fact]
    public void With_no_room_below_or_above_it_goes_beside_them() =>
        Assert.Equal((754, 156), Place(720, 700, Box(680, 400, 744, 420), Box(500, 400, 680, 420)));

    [Fact]
    public void With_no_place_clear_of_them_all_it_keeps_clear_of_the_active_cell() =>
        Assert.Equal((754, 156), Place(720, 700, Box(680, 400, 744, 420), Box(40, 400, 1500, 420)));

    [Fact]
    public void With_no_place_at_all_it_stays_where_the_look_has_it() =>
        Assert.Equal((151, 156), Place(1300, 700, Box(680, 400, 744, 420)));

    [Fact]
    public void A_block_that_fills_the_sheet_or_is_scrolled_away_counts_for_nothing() =>
        Assert.Equal((441, 206), Place(720, 600, null, Box(0, 155, 1580, 900), Box(600, -900, 700, 100)));

    [Fact]
    public void Single_cells_are_asked_for_a_row_at_a_time()
    {
        FormulaRef At(int column, int row, string sheet = "S") => new(new CellRef(sheet, column, row));
        var blocks = ClearPlace.Blocks(new[]
        {
            At(2, 5), At(9, 5), At(4, 7), At(3, 5, "Other"), new FormulaRef(new CellRef("S", 1, 20), new CellRef("S", 3, 40))
        }, "s");
        Assert.Equal(new[] { (5, 2, 5, 9), (7, 4, 7, 4), (20, 1, 40, 3) }, blocks);
    }

    [Fact]
    public void A_place_can_be_the_top_whatever_the_look()
    {
        var s = new Settings { WindowPlace = "top" };
        s.LabsSwitchesOn.Add(Labs.LookAndFeel.Id);
        Assert.Equal(LookPlace.Top, LookOptions.From(s).Place);
    }
}
