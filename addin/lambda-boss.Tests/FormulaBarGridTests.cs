using LambdaBoss.FormulaBar.Editor;
using LambdaBoss.FormulaBar.OnSheet;

using Xunit;

namespace LambdaBoss.Tests;

/// <summary>Expected values are what real Excel gave for the same keys (#543, VM, 1 Jan 2027).</summary>
public class DollarCycleTests
{
    /// <summary><c>|</c> is the caret; two of them are the selection.</summary>
    private static string Press(string marked, int times = 1)
    {
        var start = marked.IndexOf('|');
        var end = marked.LastIndexOf('|');
        var text = marked.Replace("|", "");
        var length = end > start ? end - start - 1 : 0;
        for (var i = 0; i < times; i++)
        {
            if (DollarCycle.Cycle(text, start + length, start, length) is not { } e)
                break;
            text = text.Substring(0, e.Start) + e.Text + text.Substring(e.Start + e.Length);
            (start, length) = (e.SelectionStart, e.SelectionLength);
        }

        text = text.Insert(start + length, "|");
        return length > 0 ? text.Insert(start, "|") : text;
    }

    [Theory]
    [InlineData("=A1|", 1, "=$A$1|")]
    [InlineData("=A1|", 2, "=A$1|")]
    [InlineData("=A1|", 3, "=$A1|")]
    [InlineData("=A1|", 4, "=A1|")]
    [InlineData("=B2:B5|", 1, "=B2:$B$5|")]
    [InlineData("=SUM(B2:C|5)", 1, "=SUM(B2:|$C$5|)")]
    [InlineData("=SUM(B|2:C5)", 1, "=SUM(|$B$2|:C5)")]
    [InlineData("=B2+|B3", 1, "=B2+|$B$3|")]
    [InlineData("=B2|+B3", 1, "=|$B$2|+B3")]
    [InlineData("=SUM(Sheet2!B2:C5|)", 1, "=SUM(Sheet2!B2:|$C$5|)")]
    [InlineData("='My Sheet'!B2|", 1, "='My Sheet'!$B$2|")]
    [InlineData("=SUM(2:3|)", 1, "=SUM(|$2:$3|)")]
    [InlineData("=SUM(B:C|)", 1, "=SUM(|$B:$C|)")]
    [InlineData("=K2#|", 1, "=$K$2#|")]
    [InlineData("|=B2+Sheet2!C3*$D$4|", 1, "|=$B$2+Sheet2!$C$3*$D$4|")]
    [InlineData("|=B2+$C$3|", 2, "|=B$2+C$3|")]
    [InlineData("|=$C$3+B2|", 1, "|=C$3+B$2|")]
    [InlineData("=\"B2|\"&B3", 1, "=\"B2|\"&B3")]
    [InlineData("=SUM(Tbl[Qty]|)", 1, "=SUM(Tbl[Qty]|)")]
    [InlineData("=LOG10|(B2)", 1, "=LOG10|(B2)")]
    public void Cycles_as_excel_does(string text, int times, string expected)
    {
        Assert.Equal(expected, Press(text, times));
    }

    [Theory]
    [InlineData("B2:C5", "$B$2:$C$5")]
    [InlineData("C3,D4", "$C$3,$D$4")]
    [InlineData("Sheet2!B2", "Sheet2!$B$2")]
    [InlineData("[@Qty]", "[@Qty]")]
    public void A_pointed_reference_changes_as_a_whole(string pointed, string expected) =>
        Assert.Equal(expected, DollarCycle.CycleAll(pointed));
}

public class PointSpotTests
{
    [Theory]
    [InlineData("=|", nameof(PointSpot.Open))]
    [InlineData("=SUM(|", nameof(PointSpot.Open))]
    [InlineData("=SUM(B2,|B3)", nameof(PointSpot.Open))]
    [InlineData("=SUM(B2) |", nameof(PointSpot.Open))]
    [InlineData("=1 |", nameof(PointSpot.Open))]
    [InlineData("={1,|", nameof(PointSpot.Open))]
    [InlineData("=@|", nameof(PointSpot.Open))]
    [InlineData("='My Sheet'!|", nameof(PointSpot.Open))]
    [InlineData("=LET(a,1,\n|", nameof(PointSpot.Open))]
    [InlineData("=A1|", nameof(PointSpot.Finished))]
    [InlineData("=SUM(B2:B5)|", nameof(PointSpot.Finished))]
    [InlineData("=1|", nameof(PointSpot.Finished))]
    [InlineData("=B2%|", nameof(PointSpot.Finished))]
    [InlineData("=K2#|", nameof(PointSpot.Finished))]
    [InlineData("=\"a\"|", nameof(PointSpot.Finished))]
    [InlineData("=Tbl[Qty]|", nameof(PointSpot.Finished))]
    [InlineData("=\"a,|", nameof(PointSpot.Inside))]
    [InlineData("=\"a,|b\"&A1", nameof(PointSpot.Inside))]
    [InlineData("=Tbl[[#All],|", nameof(PointSpot.Inside))]
    [InlineData("|=A1", nameof(PointSpot.Inside))]
    [InlineData("hello|", nameof(PointSpot.Finished))]
    public void Knows_where_a_reference_can_go(string marked, string expected) =>
        Assert.Equal(expected, PointSpots.At(marked.Replace("|", ""), marked.IndexOf('|')).ToString());
}

public class OpenNameTests
{
    [Theory]
    [InlineData("=SUM|", true)]
    [InlineData("=A|", true)]
    [InlineData("=LET(total,1,tot|", true)]
    [InlineData("=A1|", false)]
    [InlineData("=12|", false)]
    [InlineData("=SUM(A1)|", false)]
    public void Knows_a_name_being_typed(string marked, bool expected) =>
        Assert.Equal(expected, PointSpots.NameIsOpen(marked.Replace("|", ""), marked.IndexOf('|')));
}

public class ReferenceScanTests
{
    [Theory]
    [InlineData("=A1+$B$2:C5", "A1;$B$2:C5")]
    [InlineData("=Sheet2!B2:C5*'My Sheet'!A1", "Sheet2!B2:C5;'My Sheet'!A1")]
    [InlineData("=[Book2.xlsx]Sheet1!$D$4", "[Book2.xlsx]Sheet1!$D$4")]
    [InlineData("=SUM(B:C,2:$5)", "B:C;2:$5")]
    [InlineData("=K2#", "K2#")]
    [InlineData("=LOG10(A1)&\"B2\"", "A1")]
    [InlineData("=Tbl1[A1]+A1B2+x.A1+XFE1+A1048577", "")]
    [InlineData("=LET(a1_,B2,a1_", "B2")]
    [InlineData("=A1:", "A1")]
    [InlineData("=\"open B2", "")]
    public void Finds_references(string text, string expected) =>
        Assert.Equal(expected, string.Join(";", ReferenceScan.Find(text).Select(r => text.Substring(r.Start, r.End - r.Start))));
}

public class NamedReferenceScanTests
{
    [Theory]
    [InlineData("=SUM(Tbl[Qty],rate)*B2", "Tbl[Qty];rate;B2")]
    [InlineData("=[@Qty]*Tbl[@[Unit Price]]", "[@Qty];Tbl[@[Unit Price]]")]
    [InlineData("=Sheet2!total+1.5E3", "Sheet2!total")]
    [InlineData("=[Book2.xlsx]Sheet1!A1", "[Book2.xlsx]Sheet1!A1")]
    public void Finds_tables_and_names_too(string text, string expected) =>
        Assert.Equal(expected, string.Join(";", ReferenceScan.FindNamed(text).Select(r => text.Substring(r.Start, r.End - r.Start))));
}

public class RangeColoursTests
{
    // Read off Excel's screen: =B2+C3+D4:E5+B2+... with $B$2 again in B2's colour, and Sheet2!A1 in none.
    [Theory]
    [InlineData("=B2+C3+D4:E5+B2+$B$2+Sheet2!A1+A1", "B2 0;C3 1;D4:E5 2;B2 0;$B$2 0;A1 3")]
    [InlineData("=A1+A2+A3+A4+A5+A6+A7+A8", "A1 0;A2 1;A3 2;A4 3;A5 4;A6 5;A7 6;A8 0")]
    [InlineData("A1 is text", "")]
    public void Gives_colours_in_excels_order(string text, string expected) =>
        Assert.Equal(expected, string.Join(";", RangeColours.Assign(text, r => r.Prefix == "", 7)
            .Select(c => $"{c.Reference.Address} {c.Colour}")));
}

public class HeaderStripTests
{
    // Measured: the first cell at 41 px without groups and 84 with rows grouped; 35 and 78 down.
    [Theory]
    [InlineData(41, 5, 39, 1, false)]
    [InlineData(84, 12, 39, 1, true)]
    [InlineData(84, 46, 39, 1, false)]
    [InlineData(34, 3, 50, 0.75, false)]
    [InlineData(62, 3, 27, 1.5, false)]
    [InlineData(35, 3, 0, 1, false)]
    [InlineData(78, 30, 0, 1, true)]
    [InlineData(78, 60, 0, 1, false)]
    public void Tells_the_group_buttons_from_the_headers(int before, int from, int lastRow, double unit, bool outline) =>
        Assert.Equal(outline, HeaderStrip.IsOutline(before, from, lastRow, unit));
}

public class SelectionEdgeTests
{
    // Cells of 64 by 20; the selection is from (100,200) to (292,260). The cell under the point is at (left,top).
    [Theory]
    [InlineData(292, 260, 292, 260, 1, true)] // the handle
    [InlineData(297, 265, 292, 260, 1, true)]
    [InlineData(300, 265, 292, 260, 1, false)]
    [InlineData(299, 265, 292, 260, 1.5, true)]
    [InlineData(196, 261, 164, 260, 1, true)] // the border
    [InlineData(99, 230, 36, 220, 1, true)]
    [InlineData(196, 230, 164, 220, 1, false)]
    [InlineData(196, 265, 164, 260, 1, false)]
    [InlineData(324, 270, 292, 260, 1, false)]
    public void Tells_the_handle_and_the_border_from_a_cell(int x, int y, int left, int top, double scale, bool edge) =>
        Assert.Equal(edge, SelectionEdge.IsOn(new PixelRect(100, 200, 192, 60), new PixelRect(left, top, 64, 20), x, y, scale));

    [Theory]
    [InlineData(292, 260, 1, true)]
    [InlineData(295, 257, 1, true)]
    [InlineData(296, 260, 1, false)] // perhaps the handle: lost, not played
    [InlineData(296, 264, 1.5, true)]
    [InlineData(196, 260, 1, false)] // the border
    public void Is_sure_of_the_handle_only_close_to_the_corner(int x, int y, double scale, bool handle) =>
        Assert.Equal(handle, SelectionEdge.IsOnHandle(new PixelRect(100, 200, 192, 60), new PixelRect(292, 260, 64, 20), x, y, scale));

    // A map of small squares, or a sheet zoomed far out.
    [Theory]
    [InlineData(12)]
    [InlineData(6)]
    [InlineData(4)]
    public void The_middle_of_a_small_cell_is_the_cell(int size)
    {
        var selection = new PixelRect(100, 100, size, size);
        foreach (var (column, row) in new[] { (0, 0), (1, 1), (1, 0), (0, 1), (-1, 0), (0, -1) })
        {
            var cell = new PixelRect(100 + column * size, 100 + row * size, size, size);
            Assert.False(SelectionEdge.IsOn(selection, cell, cell.Left + size / 2, cell.Top + size / 2, 1));
        }
    }

    [Theory]
    [InlineData(1, 3, 1048576, 4, "9,3,41,4")] // whole columns, scrolled down
    [InlineData(12, 3, 14, 4, "12,3,14,4")]
    [InlineData(5, 3, 9, 4, null)] // scrolled away
    public void Cuts_the_selection_to_what_a_pane_shows(int top, int left, int bottom, int right, string? shown) =>
        Assert.Equal(shown, SelectionEdge.Shown(new CellBox(10, 1, 40, 20), new CellBox(top, left, bottom, right)) is { } b
            ? $"{b.Top},{b.Left},{b.Bottom},{b.Right}" : null);
}

public class PlayedDoubleClickTests
{
    private const int Down = PlayedDoubleClick.WmLButtonDown, Up = PlayedDoubleClick.WmLButtonUp, Second = PlayedDoubleClick.WmLButtonDblClk;
    private static readonly IntPtr Grid = new(7);
    private static readonly SourceCell Cell = new("Book1", "Sheet1", "B1");

    private static (PlayedDoubleClick Played, string ToExcel) Play(params (int Message, int X)[] came)
    {
        var played = new PlayedDoubleClick(Grid, 100, 50, Cell);
        return (played, string.Concat(came.Select(c => played.Passes(c.Message, Grid, c.X, 50) ? c.Message == Up ? 'u' : 'd' : '-')));
    }

    [Fact]
    public void Excel_gets_all_four_at_the_handle()
    {
        var (played, toExcel) = Play((Down, 100), (Up, 100), (Second, 101), (Up, 101));
        Assert.Equal("dudu", toExcel);
        Assert.True(played.IsDone);
        Assert.False(played.Passes(Down, Grid, 100, 50)); // nothing after that
    }

    [Theory]
    [InlineData(103, 103, "----", false)] // the mouse had moved
    [InlineData(100, 103, "du--", true)]
    public void Away_from_the_handle_Excel_gets_no_press(int first, int second, string expected, bool began)
    {
        var (played, toExcel) = Play((Down, first), (Up, first), (Second, second), (Up, second));
        Assert.Equal(expected, toExcel);
        Assert.Equal(began, played.HasBegun);
        Assert.True(played.IsThrough);
        Assert.False(played.IsDone);
    }

    [Fact]
    public void A_second_press_that_is_no_double_click_isnt_done()
    {
        var (played, toExcel) = Play((Down, 100), (Up, 100), (Down, 100), (Up, 100));
        Assert.Equal("du--", toExcel);
        Assert.False(played.IsDone);
    }

    [Fact]
    public void Another_window_gets_nothing() => Assert.False(new PlayedDoubleClick(Grid, 100, 50, Cell).Passes(Down, new IntPtr(8), 100, 50));

    [Fact]
    public void Another_active_cell_or_sheet_after_it_isnt_done()
    {
        var (played, _) = Play((Down, 100), (Up, 100), (Second, 100), (Up, 100));
        Assert.True(played.IsDoneWith(Cell with { }));
        Assert.False(played.IsDoneWith(Cell with { Address = "B3" }));
        Assert.False(played.IsDoneWith(Cell with { Sheet = "Sheet2" }));
        Assert.False(played.IsDoneWith(null));
        Assert.False(Play((Down, 100), (Up, 103), (Second, 103), (Up, 103)).Played.IsDoneWith(Cell));
    }

    [Theory]
    [InlineData(true, 30, false, true, "Excel shows a dialog")] // at once, whether or not Excel has edit mode on in it
    [InlineData(true, 5000, true, true, "Excel shows a dialog")]
    [InlineData(true, 900, true, false, null)]
    [InlineData(true, 1000, true, false, "Excel opened an edit")]
    [InlineData(true, 60000, false, false, null)] // a long fill
    [InlineData(false, 900, false, false, null)]
    [InlineData(false, 1000, false, false, "Excel didn't get it")]
    public void Waits_for_the_fill_but_not_through_a_dialog_or_an_edit(bool began, int age, bool editing, bool dialog, string? why)
    {
        var played = began ? Play((Down, 100), (Up, 100), (Second, 100), (Up, 100)).Played : Play().Played;
        Assert.Equal(why, played.WhyGiveUp(age, editing, dialog));
    }

    [Fact]
    public void Given_up_halfway_Excel_still_gets_the_release_and_the_turn_ends_once()
    {
        var played = new PlayedDoubleClick(Grid, 100, 50, Cell);
        Assert.True(played.Passes(Down, Grid, 100, 50));
        Assert.True(played.End());
        Assert.False(played.End());
        Assert.True(played.Passes(Up, Grid, 100, 50));
        Assert.False(played.Passes(Second, Grid, 100, 50));
        Assert.False(played.Passes(Up, Grid, 100, 50));
        Assert.False(played.IsDone);
    }
}

public class TableReferenceTests
{
    // Tbl is G2:I8: Item, Qty, Unit Price.
    private static readonly TableShape Table = new("Tbl", new CellBox(2, 7, 8, 9), true, false, new[] { "Item", "Qty", "Unit Price" });

    [Theory]
    // From a cell away from the table.
    [InlineData("H3:H8", "B12", "Tbl[Qty]")]
    [InlineData("I3:I8", "B12", "Tbl[Unit Price]")]
    [InlineData("G3:I8", "B12", "Tbl")]
    [InlineData("G2:I8", "B12", "Tbl[#All]")]
    [InlineData("H2", "B12", "Tbl[[#Headers],[Qty]]")]
    [InlineData("H2:H8", "B12", "Tbl[[#All],[Qty]]")]
    [InlineData("H3:I8", "B12", "Tbl[[Qty]:[Unit Price]]")]
    [InlineData("H3:H5", "B12", null)]
    [InlineData("H5", "B12", null)]
    // On a table row, outside it.
    [InlineData("H4", "N4", "Tbl[@Qty]")]
    [InlineData("I4", "N4", "Tbl[@[Unit Price]]")]
    [InlineData("G4:I4", "N4", "Tbl[@]")]
    [InlineData("H4", "F4", "Tbl[@Qty]")]
    // In the table, or in the column it would grow over.
    [InlineData("H4", "I4", "[@Qty]")]
    [InlineData("H4", "J4", "[@Qty]")]
    [InlineData("I4", "J4", "[@[Unit Price]]")]
    [InlineData("H5", "J4", null)]
    [InlineData("H3:H8", "I4", "[Qty]")]
    [InlineData("I3:I8", "J3", "[Unit Price]")]
    [InlineData("G4:H4", "I4", "Tbl[@[Item]:[Qty]]")]
    [InlineData("G4:I4", "J4", "Tbl[@[Item]:[Unit Price]]")]
    [InlineData("H2", "I4", "Tbl[[#Headers],[Qty]]")]
    [InlineData("G3:I8", "I4", "Tbl")]
    // Just below the table, or beside its headers: outside.
    [InlineData("H3:H8", "G9", "Tbl[Qty]")]
    [InlineData("H3:H8", "J9", "Tbl[Qty]")]
    [InlineData("H2", "J2", "Tbl[[#Headers],[Qty]]")]
    public void Names_tables_as_excel_does(string pointed, string source, string? expected)
    {
        var ends = pointed.Split(':').Select(CellNames.Parse).ToArray();
        var box = new CellBox(ends[0].Row, ends[0].Column, ends[ends.Length - 1].Row, ends[ends.Length - 1].Column);
        var (row, column) = CellNames.Parse(source);
        Assert.Equal(expected, TableReference.For(box, Table, row, column));
    }
}

public class PointMovesTests
{
    /// <summary>The probe sheet: numbers in B2:E5 and B7:E10, row 16 hidden, K8:L9 merged, 39 rows and 25 columns showing.</summary>
    private sealed class Sheet : ISheetView
    {
        public bool RowHidden(int row) => row == 16;
        public bool ColumnHidden(int column) => false;

        public int MergeQuestions { get; private set; }

        public bool AnyMerged(CellBox b)
        {
            MergeQuestions++;
            return b.Top <= 9 && b.Bottom >= 8 && b.Left <= 12 && b.Right >= 11;
        }

        public CellBox MergeOf(int row, int column) =>
            row is 8 or 9 && column is 11 or 12 ? new CellBox(8, 11, 9, 12) : new CellBox(row, column, row, column);

        public (int Row, int Column) Edge(int row, int column, int dr, int dc) =>
            dr < 0 ? (row > 10 ? 10 : 7, column) : dr > 0 ? (EnterSteps.SheetRows, column) : dc > 0 ? (row, EnterSteps.SheetColumns) : (row, 1);

        public int PageRows(int direction) => 38;
        public int PageColumns(int direction) => 24;
        public (int Row, int Column) FirstFree => (1, 1);
        public (int Row, int Column) LastUsed(bool visible) => (visible ? 15 : 16, 12);
    }

    [Theory]
    [InlineData("B12", "Up", "B11")]
    [InlineData("B12", "Up Up Right", "C10")]
    [InlineData("B12", "Up S+Up S+Up", "B9:B11")]
    [InlineData("B12", "C+Up", "B10")]
    [InlineData("B12", "C+Up CS+Up", "B7:B10")]
    [InlineData("B60", "PageUp", "B22")]
    [InlineData("B12", "PageDown", "B50")]
    [InlineData("B12", "PageDown PageUp", "B12")]
    [InlineData("B12", "Up S+PageDown", "B11:B49")]
    [InlineData("B12", "Up PageRight", "Z11")]
    [InlineData("B12", "Home", "A12")]
    [InlineData("B12", "C+Home", "A1")]
    [InlineData("C12", "Up S+Home", "A11:C11")]
    [InlineData("B12", "Up CS+End", "B11:L16")]
    [InlineData("B12", "C+End", "L15")]
    [InlineData("B12", "CS+Down", "B12:B1048576")]
    [InlineData("B12", "Up S+Up CS+Right", "B10:XFD11")]
    [InlineData("B12", "Left Left Left", "A12")]
    [InlineData("B12", "Up S+Up Left", "A11")]
    [InlineData("B12", "Up S+Right S+Down S+Down", "B11:C13")]
    [InlineData("J8", "Right Right", "M8")]
    [InlineData("B15", "Down", "B17")]
    [InlineData("B12", "Up WholeColumns", "B:B")]
    [InlineData("B12", "Up WholeRows", "11:11")]
    [InlineData("B12", "Up WholeColumns Right", "C11")]
    [InlineData("B12", "Up WholeColumns S+Right", "B:C")]
    public void Moves_as_excel_does(string from, string keys, string expected)
    {
        var sheet = new Sheet();
        var (row, column) = CellNames.Parse(from);
        var at = PointBlock.At(row, column);
        foreach (var press in keys.Split(' '))
        {
            var parts = press.Split('+');
            var mods = parts.Length > 1 ? parts[0] : "";
            var key = (PointKey)Enum.Parse(typeof(PointKey), parts[parts.Length - 1]);
            at = PointMoves.Apply(at, key, mods.Contains("C"), mods.Contains("S"), sheet);
        }

        Assert.Equal(expected, CellNames.Address(at.Box, false));
    }

    [Fact]
    public void Going_into_merged_cells_gives_their_first_cell() =>
        Assert.Equal(new CellBox(8, 11, 8, 11), PointMoves.Apply(PointBlock.At(9, 10), PointKey.Right, false, false, new Sheet()).Box);

    [Fact]
    public void Going_through_merged_cells_keeps_the_row()
    {
        var into = PointMoves.Apply(PointBlock.At(9, 10), PointKey.Right, false, false, new Sheet());
        Assert.Equal(PointBlock.At(9, 13), PointMoves.Apply(into, PointKey.Right, false, false, new Sheet()));
    }

    [Fact]
    public void A_block_without_merged_cells_is_asked_about_once()
    {
        var sheet = new Sheet();
        PointMoves.WithMerges(new CellBox(20, 1, 400, 9), sheet);
        Assert.Equal(1, sheet.MergeQuestions);
    }

    [Fact]
    public void A_block_grows_over_the_merged_cells_it_cuts() =>
        Assert.Equal(new CellBox(8, 10, 9, 12), PointMoves.WithMerges(new CellBox(8, 10, 8, 11), new Sheet()));
}
