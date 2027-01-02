using LambdaBoss.Commands;
using LambdaBoss.FormulaBar.Editor;
using LambdaBoss.FormulaBar.Undo;

using Xunit;

namespace LambdaBoss.Tests;

/// <summary>The formula bar POC editor's pure parts (spec 0023, #543).</summary>
public class FormulaBarColoringTests
{
    private static FormulaSpanKind KindOf(string formula, string token, int occurrence = 0)
    {
        var start = -1;
        for (var i = 0; i <= occurrence; i++)
            start = formula.IndexOf(token, start + 1, StringComparison.Ordinal);
        Assert.True(start >= 0, $"'{token}' not in {formula}");
        var span = FormulaColoring.Classify(formula).Single(s => s.Start == start);
        Assert.Equal(token.Length, span.Length);
        return span.Kind;
    }

    [Fact]
    public void Functions_references_strings_numbers_errors()
    {
        const string f = "=SUM(A1:B2,Sheet2!$C$3,\"x\",1.5,#N/A,TRUE,rate)";
        Assert.Equal(FormulaSpanKind.Function, KindOf(f, "SUM"));
        Assert.Equal(FormulaSpanKind.Reference, KindOf(f, "A1"));
        Assert.Equal(FormulaSpanKind.Reference, KindOf(f, "B2"));
        Assert.Equal(FormulaSpanKind.Reference, KindOf(f, "Sheet2!$C$3"));
        Assert.Equal(FormulaSpanKind.String, KindOf(f, "\"x\""));
        Assert.Equal(FormulaSpanKind.Number, KindOf(f, "1.5"));
        Assert.Equal(FormulaSpanKind.Error, KindOf(f, "#N/A"));
        Assert.Equal(FormulaSpanKind.Boolean, KindOf(f, "TRUE"));
        Assert.Equal(FormulaSpanKind.DefinedName, KindOf(f, "rate"));
        Assert.Equal(FormulaSpanKind.Bracket, KindOf(f, "("));
        Assert.Equal(FormulaSpanKind.Operator, KindOf(f, "="));
    }

    [Fact]
    public void Let_and_lambda_names_are_let_names_everywhere()
    {
        const string f = "=LET(x,A1,f,LAMBDA(n,n*x),f(2)+x)";
        Assert.Equal(FormulaSpanKind.LetName, KindOf(f, "x"));
        Assert.Equal(FormulaSpanKind.LetName, KindOf(f, "f"));
        Assert.Equal(FormulaSpanKind.LetName, KindOf(f, "n"));
        Assert.Equal(FormulaSpanKind.LetName, KindOf(f, "n", 1));
        Assert.Equal(FormulaSpanKind.LetName, KindOf(f, "f", 1)); // f(2): a LET-bound LAMBDA called
        Assert.Equal(FormulaSpanKind.Reference, KindOf(f, "A1"));
        Assert.Equal(FormulaSpanKind.Function, KindOf(f, "LAMBDA"));
    }

    [Fact]
    public void Whole_columns_and_structured_references_are_references()
    {
        Assert.Equal(FormulaSpanKind.Reference, KindOf("=SUM(A:.C)", "C"));
        const string f = "=SUM(A:C)+SUM(Table1[Amount])";
        Assert.Equal(FormulaSpanKind.Reference, KindOf(f, "A"));
        Assert.Equal(FormulaSpanKind.Reference, KindOf(f, "C"));
        Assert.Equal(FormulaSpanKind.Reference, KindOf(f, "Table1[Amount]"));
    }

    [Fact]
    public void Unfinished_string_still_colours_what_is_before_it()
    {
        const string f = "=CONCAT(A1,\"abc";
        var spans = FormulaColoring.Classify(f);
        Assert.Contains(spans, s => s.Kind == FormulaSpanKind.Function && s.Start == 1);
        var str = spans.Single(s => s.Kind == FormulaSpanKind.String);
        Assert.Equal(f.Length, str.End); // clipped to the real text
    }

    [Fact]
    public void Multi_line_formula_offsets_are_document_offsets()
    {
        const string f = "=LET(\n  x, 1,\n  x)";
        var spans = FormulaColoring.Classify(f);
        Assert.Contains(spans, s => s.Kind == FormulaSpanKind.Number && s.Start == f.IndexOf('1'));
    }

    [Fact]
    public void Constants_get_no_colour()
    {
        Assert.Empty(FormulaColoring.Classify("hello world"));
        Assert.Empty(FormulaColoring.Classify("123"));
        Assert.Empty(FormulaColoring.Classify(""));
    }
}

public class FormulaBarBracketTests
{
    [Fact]
    public void Matches_the_bracket_before_the_caret()
    {
        const string f = "=SUM(A1,MAX(B1))";
        // Caret just after MAX's "(".
        var m = BracketMatcher.At(f, f.IndexOf("MAX(", StringComparison.Ordinal) + 4);
        Assert.Equal(new BracketMatch(11, 14), m);
    }

    [Fact]
    public void Matches_the_bracket_after_the_caret_when_none_before()
    {
        const string f = "=SUM(A1)";
        var m = BracketMatcher.At(f, 4); // caret before "("
        Assert.Equal(new BracketMatch(4, 7), m);
    }

    [Fact]
    public void Brackets_in_strings_and_sheet_names_do_not_count()
    {
        const string f = "=LEN(\")\")+'a(b'!A1";
        var m = BracketMatcher.At(f, 5); // after LEN's "("
        Assert.Equal(new BracketMatch(4, 8), m);
    }

    [Fact]
    public void Lone_bracket_has_no_partner()
    {
        var m = BracketMatcher.At("=SUM(A1", 5);
        Assert.Equal(new BracketMatch(4, -1), m);
        Assert.False(m!.Value.IsMatched);
    }

    [Fact]
    public void No_bracket_near_the_caret()
    {
        Assert.Null(BracketMatcher.At("=A1+B1", 3));
    }

    [Fact]
    public void Brackets_HaveTheirDepth_AlsoUnfinished()
    {
        int[] Depths(string f) => FormulaColoring.Classify(f).Where(x => x.Kind == FormulaSpanKind.Bracket).Select(x => x.Depth).ToArray();
        Assert.Equal(new[] { 0, 1, 1, 1, 2, 2, 1, 0 }, Depths("=IF(AND(1),SUM((2)),3)"));
        Assert.Equal(new[] { 0, 1 }, Depths("=IF(SUM(2"));
        Assert.Equal(new[] { 0, 0, -1 }, Depths("=SUM(2))"));
    }
}

public class FormulaBarPointingTests
{
    [Theory]
    [InlineData("A1", "Book1.xlsx", "Sheet1", "A1")]
    [InlineData("A1:B3", "Book1.xlsx", "Sheet1", "A1:B3")]
    [InlineData("A1", "Book1.xlsx", "Data", "Data!A1")]
    [InlineData("A1", "Book1.xlsx", "My Sheet", "'My Sheet'!A1")]
    [InlineData("A1", "Book1.xlsx", "Tim's", "'Tim''s'!A1")]
    [InlineData("A1", "Book1.xlsx", "Q1", "'Q1'!A1")]
    [InlineData("A1", "Book1.xlsx", "2024", "'2024'!A1")]
    [InlineData("A1,C3", "Book1.xlsx", "Data", "Data!A1,Data!C3")]
    [InlineData("A1", "Book2.xlsx", "Sheet1", "[Book2.xlsx]Sheet1!A1")]
    [InlineData("A1", "Book 2.xlsx", "Sheet1", "'[Book 2.xlsx]Sheet1'!A1")]
    public void Formats_the_reference_relative_to_the_source(string address, string book, string sheet, string expected)
    {
        Assert.Equal(expected, PointingText.FormatReference(address, book, sheet, "Book1.xlsx", "Sheet1"));
    }

    [Fact]
    public void Inserts_at_the_caret()
    {
        var r = PointingText.Insert("=SUM()", 5, 5, 0, null, "A1");
        Assert.Equal("=SUM(A1)", r.Text);
        Assert.Equal(7, r.Caret);
        Assert.Equal(new PointedReference(5, "A1"), r.Inserted);
    }

    [Fact]
    public void Clicking_again_replaces_the_pointed_reference()
    {
        var first = PointingText.Insert("=SUM()", 5, 5, 0, null, "A1");
        var second = PointingText.Insert(first.Text, first.Caret, first.Caret, 0, first.Inserted, "A1:B4");
        Assert.Equal("=SUM(A1:B4)", second.Text);
        Assert.Equal(10, second.Caret);
    }

    [Fact]
    public void Typing_after_a_pointed_reference_makes_the_next_one_append()
    {
        var first = PointingText.Insert("=", 1, 1, 0, null, "A1");
        var typed = first.Text + "+"; // the user typed "+"
        var second = PointingText.Insert(typed, typed.Length, typed.Length, 0, first.Inserted, "B1");
        Assert.Equal("=A1+B1", second.Text);
    }

    [Fact]
    public void Replaces_a_selection()
    {
        var r = PointingText.Insert("=SUM(X9)", 7, 5, 2, null, "A1");
        Assert.Equal("=SUM(A1)", r.Text);
    }
}

public class FormulaBarNoticeTests
{
    [Theory]
    [InlineData(-5000, 500, true)]
    [InlineData(900, 2000, true)] // the rest of what the user was doing
    [InlineData(1000, 1000, false)]
    [InlineData(-5000, 9999, true)]
    [InlineData(-5000, 10000, false)]
    public void StaysUntilTheNextAct_OrTenSeconds(int acted, int now, bool due)
    {
        foreach (var shown in new[] { 0, int.MaxValue - 50 }) // the clock turns over
            Assert.Equal(due, Notice.IsDue(shown, unchecked(shown + acted), unchecked(shown + now)));
    }

    [Fact]
    public void ItsTimeStarts_WhenExcelIsInFront()
    {
        int? from = 0;
        for (var now = 0; now <= 30000; now += 100) // in another program
            from = Notice.CountsFrom(from, isExcelInFront: false, now);
        Assert.Equal(30000, from);
        from = Notice.CountsFrom(from, isExcelInFront: true, 39900);
        Assert.True(Notice.IsDue(from!.Value, actedAt: 30100, 39900)); // the click that brought Excel back doesn't end it
        Assert.False(Notice.IsDue(from.Value, actedAt: 30100, 40000));
        Assert.Null(Notice.CountsFrom(null, isExcelInFront: false, 5));
    }
}

public class FormulaBarGeometryTests
{
    private static readonly PixelRect Bar = new(220, 179, 1382, 41);

    [Fact]
    public void Not_growing_covers_the_bar_exactly()
    {
        Assert.Equal(Bar, OverlayGeometry.Docked(Bar, 500, 1.5, grow: false, screenBottom: 2000));
    }

    [Fact]
    public void Growing_converts_dips_to_pixels_and_keeps_the_top()
    {
        // 10 lines of 16 DIPs + 4 at 150 %: 246 px.
        var content = OverlayGeometry.ContentHeight(10, 16, 4);
        var r = OverlayGeometry.Docked(Bar, content, 1.5, grow: true, screenBottom: 2000);
        Assert.Equal(new PixelRect(220, 179, 1382, 246), r);
    }

    [Fact]
    public void Growing_never_goes_below_the_bar_height()
    {
        var r = OverlayGeometry.Docked(Bar, 10, 1.0, grow: true, screenBottom: 2000);
        Assert.Equal(41, r.Height);
    }

    [Fact]
    public void Growing_stops_at_the_screen_bottom()
    {
        var r = OverlayGeometry.Docked(Bar, 2000, 1.0, grow: true, screenBottom: 600);
        Assert.Equal(600 - 179, r.Height);
    }

    private static readonly PixelRect Main = new(0, 0, 2560, 1440);

    // The list and the tip wait out of sight, and take the scaling of the screen they're nearest to.
    [Theory]
    [InlineData(2560, 0, 3840, 2160)] // right, and taller
    [InlineData(-3840, -400, 3840, 2160)] // left: where the old waiting place was
    [InlineData(0, 1440, 1920, 1080)] // below
    [InlineData(0, -2160, 3840, 2160)] // above
    public void Panels_wait_out_of_sight_by_their_own_screen(int left, int top, int width, int height)
    {
        var other = new PixelRect(left, top, width, height);
        var screens = new[] { Main, other };
        foreach (var screen in screens)
        {
            var (x, y) = OverlayGeometry.Waiting(screen, screens, 1600, 1200)!.Value;
            var panel = new PixelRect(x, y, 500, 300);
            Assert.All(screens, s => Assert.True(Gap(s, panel) > 0, $"in sight on {s}"));
            Assert.All(screens.Where(s => s != screen), s => Assert.True(Gap(screen, panel) < Gap(s, panel), $"nearer to {s}"));
        }
    }

    [Fact]
    public void Panels_have_nowhere_by_a_screen_with_others_all_round()
    {
        var screens = new[] { Main, new(-2560, 0, 2560, 1440), new(2560, 0, 2560, 1440), new(0, -1440, 2560, 1440), new(0, 1440, 2560, 1440) };
        Assert.Null(OverlayGeometry.Waiting(Main, screens, 1600, 1200));
    }

    // The list opens where the word starts, but never over the edge of the overlay's screen.
    [Theory]
    [InlineData(500, 120, 500, 120)] // room enough: where it was asked for
    [InlineData(2400, 120, 2060, 120)] // near the right edge
    [InlineData(2900, 120, 2060, 120)] // the window across both screens, the word on the other one
    [InlineData(-300, 120, 0, 120)] // the same, with the other screen to the left
    [InlineData(500, 1300, 500, 1140)] // near the bottom
    public void An_open_panel_stays_on_the_overlays_screen(int left, int top, int expectedLeft, int expectedTop)
    {
        var at = OverlayGeometry.Inside(new PixelRect(left, top, 500, 300), Main);
        Assert.Equal(new PixelRect(expectedLeft, expectedTop, 500, 300), at);
    }

    // The line is at 100 to 120 on a screen of 1000, the gap is 2, and the message, when there is one, 20 high.
    [Theory]
    [InlineData(20, 0, 0, 122, null)] // no message: right under the line
    [InlineData(20, 100, 0, 122, 144)]
    [InlineData(20, 0, 120, 142, null)] // one line: the tip would cover it
    [InlineData(0, 100, 120, null, 142)] // the list alone too
    [InlineData(20, 100, 120, 142, 164)]
    [InlineData(20, 100, 180, 122, 202)] // several lines: the tip is clear of it, only the list goes under it
    [InlineData(20, 30, 180, 122, 144)] // both are clear
    public void The_tip_and_the_list_dont_cover_the_message(int tip, int list, int message, int? expectedTip, int? expectedList)
    {
        var at = OverlayGeometry.ByLine(100, 120, tip, list, 2, message == 0 ? null : new PixelRect(0, message, 800, 20), new PixelRect(0, 0, 1600, 1000));
        Assert.NotNull(at);
        if (expectedTip is { } t)
            Assert.Equal(t, at.Value.Tip);
        if (expectedList is { } l)
            Assert.Equal(l, at.Value.List);
    }

    [Fact]
    public void Near_the_bottom_they_go_above_the_line_or_stay_closed_beside_a_message()
    {
        var message = new PixelRect(0, 920, 800, 20);
        Assert.Equal((878, 776), OverlayGeometry.ByLine(900, 920, 20, 100, 2, message, new PixelRect(0, 0, 1600, 1000)));
        Assert.Null(OverlayGeometry.ByLine(900, 920, 20, 100, 2, message, new PixelRect(0, 800, 1600, 200)));
        Assert.NotNull(OverlayGeometry.ByLine(900, 920, 20, 100, 2, null, new PixelRect(0, 800, 1600, 200)));
    }

    [Theory]
    [InlineData(-200, -500)] // near its right edge, where the main screen begins
    [InlineData(100, -500)] // across both, the word on the main screen
    [InlineData(-4000, -3840)] // out at its left
    public void An_open_panel_stays_on_a_screen_to_the_left(int left, int expectedLeft)
    {
        var at = OverlayGeometry.Inside(new PixelRect(left, 0, 500, 300), new PixelRect(-3840, -400, 3840, 2160));
        Assert.Equal(new PixelRect(expectedLeft, 0, 500, 300), at);
    }

    /// <summary>The squared distance between two rects; 0 when they touch or overlap.</summary>
    private static long Gap(PixelRect a, PixelRect b)
    {
        long dx = Math.Max(0, Math.Max(a.Left - b.Right, b.Left - a.Right));
        long dy = Math.Max(0, Math.Max(a.Top - b.Bottom, b.Top - a.Bottom));
        return dx * dx + dy * dy;
    }

    [Fact]
    public void Content_height_caps_at_fifteen_lines()
    {
        Assert.Equal(15 * 16 + 4, OverlayGeometry.ContentHeight(40, 16, 4));
        Assert.Equal(16 + 4, OverlayGeometry.ContentHeight(0, 16, 4));
    }

    [Theory]
    [InlineData(1, 48, true, 3)]  // one line wrapped over three rows
    [InlineData(1, 48, false, 1)]
    [InlineData(9, 32, true, 2)]  // seven of nine folded away
    [InlineData(9, 32, false, 2)]
    [InlineData(4, 0, true, 4)]   // not laid out yet
    public void Rows_CountsWrappedOnesAndNotFoldedOnes(int lines, double height, bool wrap, int rows) =>
        Assert.Equal(rows, OverlayGeometry.Rows(lines, height, 16, wrap));

    [Theory]
    [InlineData(10.0, 1.0, 10)]
    [InlineData(10.0, 1.25, 13)]
    [InlineData(16.0, 1.5, 24)]
    public void Dips_to_pixels_rounds_up(double dips, double scale, int expected)
    {
        Assert.Equal(expected, OverlayGeometry.ToPixels(dips, scale));
    }
}

public class FormulaBarKeyTests
{
    // VkKeyScan('=') on US/UK: VK_OEM_PLUS (0xBB), no modifiers. On German: VK_0 (0x30) with Shift.
    private const short UsEquals = 0xBB;
    private const short GermanEquals = 0x130;

    [Fact]
    public void F2_alone_opens_the_overlay()
    {
        Assert.Equal(OverlayKey.F2, OverlayKeys.Classify(OverlayKeys.VkF2, false, false, false, UsEquals, true));
        Assert.Equal(OverlayKey.None, OverlayKeys.Classify(OverlayKeys.VkF2, false, true, false, UsEquals, true));
        Assert.Equal(OverlayKey.None, OverlayKeys.Classify(OverlayKeys.VkF2, true, false, false, UsEquals, true));
    }

    [Fact]
    public void Equals_follows_the_keyboard_layout()
    {
        Assert.Equal(OverlayKey.Equals, OverlayKeys.Classify(0xBB, false, false, false, UsEquals, true));
        Assert.Equal(OverlayKey.None, OverlayKeys.Classify(0xBB, false, true, false, UsEquals, true)); // "+"
        Assert.Equal(OverlayKey.Equals, OverlayKeys.Classify(0x30, false, true, false, GermanEquals, true));
        Assert.Equal(OverlayKey.None, OverlayKeys.Classify(0x30, false, false, false, GermanEquals, true)); // "0"
    }

    [Fact]
    public void Equals_off_by_setting()
    {
        Assert.Equal(OverlayKey.None, OverlayKeys.Classify(0xBB, false, false, false, UsEquals, false));
    }
}

public class FormulaBarCommandTests
{
    [Fact]
    public void Rejection_message_names_a_bracket_problem()
    {
        var message = FormulaBarCommand.RejectionMessage("=SUM(A1");
        Assert.StartsWith("Excel didn't accept the formula: ", message);
        Assert.EndsWith("Esc to discard.", message);
    }

    [Fact]
    public void Rejection_message_without_a_found_problem()
    {
        Assert.Equal("Excel didn't accept the formula. Fix it and press Enter, or Esc to discard.",
            FormulaBarCommand.RejectionMessage("=SUM(A1)"));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("=A1", "=A1")]
    [InlineData(1.5, "1.5")]
    public void Formula_text_of_a_cell_value(object? value, string expected)
    {
        Assert.Equal(expected, FormulaBarCommand.FormulaText(value));
    }
}

public class FormulaBarEditingKeyTests
{
    [Theory]
    [InlineData(0x41, false, false, "a", (int)ForwardedKey.Text)]
    [InlineData(0xBC, false, false, ",", (int)ForwardedKey.Text)]
    [InlineData(0x51, true, true, "@", (int)ForwardedKey.Text)] // AltGr+Q on a German layout
    [InlineData(EditingKeys.VkDelete, false, false, null, (int)ForwardedKey.Delete)]
    [InlineData(EditingKeys.VkBack, false, false, "\b", (int)ForwardedKey.Backspace)]
    [InlineData(EditingKeys.VkReturn, false, false, "\r", (int)ForwardedKey.Enter)]
    [InlineData(EditingKeys.VkEscape, false, false, "\u001b", (int)ForwardedKey.Escape)]
    [InlineData(EditingKeys.VkTab, false, false, "\t", (int)ForwardedKey.Tab)]
    [InlineData(0x25, false, false, null, (int)ForwardedKey.Press)] // Left arrow
    [InlineData(0x43, true, false, "\u0003", (int)ForwardedKey.Press)] // Ctrl+C
    [InlineData(0x10, false, false, null, (int)ForwardedKey.None)] // Shift alone
    [InlineData(0x12, false, true, null, (int)ForwardedKey.None)] // Alt alone: the ribbon's keys
    [InlineData(EditingKeys.VkReturn, false, true, null, (int)ForwardedKey.Press)] // Alt+Enter
    [InlineData(EditingKeys.VkDelete, true, false, null, (int)ForwardedKey.Press)]
    public void Classifies_keys_reaching_the_grid_mid_edit(int vk, bool ctrl, bool alt, string? typed, int expected)
    {
        Assert.Equal((ForwardedKey)expected, EditingKeys.Classify(vk, ctrl, alt, typed));
    }
}

public class FormulaBarCellTextTests
{
    [Theory]
    [InlineData("007", "'", false, "'007")]
    [InlineData("=A1", "'", false, "'=A1")]
    [InlineData("=A1", "", true, "=A1")]
    [InlineData("hello", "", false, "hello")]
    public void Keeps_a_text_constants_apostrophe(string text, string prefix, bool hasFormula, string expected)
    {
        Assert.Equal(expected, FormulaBarCommand.WithPrefix(text, prefix, hasFormula));
    }
}

public class FormulaBarEnterMoveTests
{
    [Theory]
    [InlineData((int)FinishKey.Enter, true, FormulaBarCommand.XlDown, 1, 0)]
    [InlineData((int)FinishKey.ShiftEnter, true, FormulaBarCommand.XlDown, -1, 0)] // Shift+Enter: up
    [InlineData((int)FinishKey.Enter, true, FormulaBarCommand.XlToRight, 0, 1)]
    [InlineData((int)FinishKey.ShiftEnter, true, FormulaBarCommand.XlToRight, 0, -1)]
    [InlineData((int)FinishKey.Enter, true, FormulaBarCommand.XlUp, -1, 0)]
    [InlineData((int)FinishKey.Enter, true, FormulaBarCommand.XlToLeft, 0, -1)]
    [InlineData((int)FinishKey.Enter, false, FormulaBarCommand.XlDown, 0, 0)] // Excel's option off
    [InlineData((int)FinishKey.Tab, false, FormulaBarCommand.XlDown, 0, 1)] // whatever Enter does
    [InlineData((int)FinishKey.ShiftTab, true, FormulaBarCommand.XlDown, 0, -1)]
    [InlineData((int)FinishKey.CtrlEnter, true, FormulaBarCommand.XlDown, 0, 0)]
    public void Enter_moves_as_Excels_own_Enter(int move, bool excelMoves, int direction, int rows, int columns)
    {
        Assert.Equal((rows, columns), FormulaBarCommand.EnterStep((FinishKey)move, excelMoves, direction));
    }
}

public class FormulaBarKeySheetTests
{
    [Fact]
    public void No_key_means_two_things_in_one_place()
    {
        var keys = FormulaBarKeys.All
            .SelectMany(e => e.Keys.Split(new[] { ", " }, StringSplitOptions.None).Select(k => (e.Group, Key: k)))
            .GroupBy(x => x)
            .Where(g => g.Count() > 1)
            .Select(g => $"{g.Key.Group}: {g.Key.Key}");
        Assert.Empty(keys);
    }

    [Theory]
    [InlineData(System.Windows.Input.Key.F1, System.Windows.Input.ModifierKeys.None, true)]
    [InlineData(System.Windows.Input.Key.OemQuestion, System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift, true)]
    [InlineData(System.Windows.Input.Key.OemQuestion, System.Windows.Input.ModifierKeys.None, false)] // typing /
    [InlineData(System.Windows.Input.Key.F1, System.Windows.Input.ModifierKeys.Shift, false)]
    public void Opens_with_F1_or_ctrl_shift_slash(System.Windows.Input.Key key, System.Windows.Input.ModifierKeys mods, bool expected)
    {
        Assert.Equal(expected, FormulaBarKeys.IsSheetKey(key, mods));
    }
}

public class FormulaBarEnterStepsTests
{
    private static readonly Func<int, bool> None = _ => false;

    private static CellBox Cell(int row, int column) => new(row, column, row, column);

    [Fact]
    public void Down_one_row()
    {
        Assert.Equal((6, 1), EnterSteps.Next(5, 1, 1, 0, Cell(5, 1), None, None));
    }

    [Fact]
    public void Down_skips_filtered_rows()
    {
        // A5, rows 6-9 filtered out: A10, never a hidden cell.
        Assert.Equal((10, 1), EnterSteps.Next(5, 1, 1, 0, Cell(5, 1), r => r is >= 6 and <= 9, None));
    }

    [Fact]
    public void Up_skips_hidden_rows()
    {
        Assert.Equal((2, 3), EnterSteps.Next(5, 3, -1, 0, Cell(5, 3), r => r is 3 or 4, None));
    }

    [Fact]
    public void Right_skips_hidden_columns_not_rows()
    {
        Assert.Equal((5, 4), EnterSteps.Next(5, 2, 0, 1, Cell(5, 2), _ => true, c => c == 3));
    }

    [Fact]
    public void From_a_merged_area_steps_from_its_edge()
    {
        // A1:A3 merged, editing A1: Enter goes to A4 (A2 would select the merge again and stay on A1).
        Assert.Equal((4, 1), EnterSteps.Next(1, 1, 1, 0, new CellBox(1, 1, 3, 1), None, None));
        // A1:C1 merged, direction right: D1.
        Assert.Equal((1, 4), EnterSteps.Next(1, 1, 0, 1, new CellBox(1, 1, 1, 3), None, None));
        // Shift+Enter from A4:A6 merged: A3.
        Assert.Equal((3, 1), EnterSteps.Next(4, 1, -1, 0, new CellBox(4, 1, 6, 1), None, None));
    }

    [Fact]
    public void At_the_sheet_edge_or_only_hidden_ahead_it_stays()
    {
        Assert.Null(EnterSteps.Next(1, 1, -1, 0, Cell(1, 1), None, None));
        Assert.Null(EnterSteps.Next(EnterSteps.SheetRows, 1, 1, 0, Cell(EnterSteps.SheetRows, 1), None, None));
        Assert.Null(EnterSteps.Next(5, 1, 1, 0, Cell(5, 1), r => r > 5, None));
        Assert.Null(EnterSteps.Next(5, 1, 0, 0, Cell(5, 1), None, None));
    }

    [Fact]
    public void In_a_block_moves_down_the_column_then_wraps_to_the_next()
    {
        var block = new CellBox(1, 1, 3, 2); // A1:B3
        var none = new Func<int, int, bool>((_, _) => false);
        Assert.Equal((2, 1), EnterSteps.NextInSelection(1, 1, 1, 0, block, none));
        Assert.Equal((1, 2), EnterSteps.NextInSelection(3, 1, 1, 0, block, none)); // A3 -> B1
        Assert.Equal((1, 1), EnterSteps.NextInSelection(3, 2, 1, 0, block, none)); // B3 -> A1
        Assert.Equal((3, 2), EnterSteps.NextInSelection(1, 1, -1, 0, block, none)); // Shift+Enter: A1 -> B3
    }

    [Fact]
    public void In_a_block_moving_right_goes_across_the_row()
    {
        var block = new CellBox(1, 1, 2, 3); // A1:C2
        var none = new Func<int, int, bool>((_, _) => false);
        Assert.Equal((1, 2), EnterSteps.NextInSelection(1, 1, 0, 1, block, none));
        Assert.Equal((2, 1), EnterSteps.NextInSelection(1, 3, 0, 1, block, none)); // C1 -> A2
    }

    [Fact]
    public void In_a_block_skips_hidden_cells_and_stays_when_none_else_visible()
    {
        var block = new CellBox(1, 1, 4, 1); // A1:A4
        Assert.Equal((4, 1), EnterSteps.NextInSelection(1, 1, 1, 0, block, (r, _) => r is 2 or 3));
        Assert.Null(EnterSteps.NextInSelection(1, 1, 1, 0, block, (r, _) => r != 1));
    }
}
