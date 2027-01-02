using LambdaBoss.Commands;
using LambdaBoss.Common;
using LambdaBoss.UI;

using Xunit;

namespace LambdaBoss.Tests;

public class RoundFiveTests
{
    private const string Old = "=LAMBDA(from, rights, [cap], LET(cap, IF(ISOMITTED(cap), $B$2, cap), slots, 31, MIN(cap, MOD(from + rights, slots))))";

    private static EditedLambda Edited => LambdaEdits.Of("tst_go", LambdaSignatureParser.Parse(Old));

    [Fact]
    public void An_edited_lambda_keeps_its_inputs_and_what_an_optional_one_falls_back_to() =>
        Assert.Equal(new[] { new EditedInput("from", null), new EditedInput("rights", null), new EditedInput("cap", "$B$2") }, Edited.Inputs);

    [Fact]
    public void It_is_offered_for_the_let_in_its_own_cell_while_the_name_is_a_lambda()
    {
        const string cell = "[tst]Sheet1!$A$1";
        LambdaEdits.Remember(cell, Edited);
        var let = LetParser.Parse("=LET(from, A1, rights, B1, slots, 31, MOD(from + rights, slots))");
        Assert.Equal("tst_go", LambdaEdits.For(cell, let, _ => Old)?.Name);
        Assert.Null(LambdaEdits.For("[tst]Sheet1!$A$2", let, _ => Old));
        Assert.Null(LambdaEdits.For(cell, let, _ => null));
        Assert.Null(LambdaEdits.For(cell, LetParser.Parse("=LET(other, A1, other + 1)"), _ => Old));
    }

    [Theory]
    [InlineData("from,rights,[cap]", null)]
    [InlineData("start,rights,[cap]", null)]
    [InlineData("from,rights,[cap],[slots]", null)]
    [InlineData("from,rights,[cap],slots", "2 to 3 inputs now and would take 3 to 4")]
    [InlineData("from,rights", "2 to 3 inputs now and would take 2 inputs")]
    [InlineData("rights,from,[cap]", "another order")]
    public void Saving_over_it_says_when_the_cells_that_call_it_would_break(string now, string? says)
    {
        var inputs = now.Split(',').Select(n => (n.Trim('[', ']'), n[0] == '[')).ToList();
        var said = LambdaEdits.BreaksCalls(LambdaSignatureParser.Parse(Old), inputs);
        if (says == null)
            Assert.Null(said);
        else
            Assert.Contains(says, said);
    }

    [Fact]
    public void An_input_the_cell_gave_as_a_calculation_can_be_an_input_again()
    {
        var made = LetToLambdaBuilder.Build(new LambdaGenerationRequest("F",
            LambdaEdits.WithInputs(LetParser.Parse("=LET(a, A1, b, B1+2, c, 3*2, a*b*c)"),
                new EditedLambda("F", new[] { new EditedInput("a", null), new EditedInput("b", null) })),
            new[] { new InputChoice("a", "a", true), new InputChoice("b", "b", true) }));
        Assert.Equal("=LAMBDA(a,b,LET(c,3*2,a*b*c))", string.Concat(made.Where(c => !char.IsWhiteSpace(c))));
    }

    private static NativeMethods.Rect Box(int left, int top, int right, int bottom) =>
        new() { Left = left, Top = top, Right = right, Bottom = bottom };

    private static readonly NativeMethods.Rect Screen = Box(0, 0, 1602, 940);

    [Fact]
    public void The_example_check_goes_beside_the_filled_cells_when_there_is_room()
    {
        var written = Box(400, 220, 560, 500);
        Assert.Equal((572, 220), ToastPlace.Choose(660, 220, written, Box(200, 220, 360, 256), Screen, Screen));
    }

    [Fact]
    public void With_no_room_beside_them_it_keeps_clear_of_the_cell_it_names()
    {
        // As the critic had it: S188 at the left edge, the fill in Y down past the bottom, at 150%.
        var source = Box(52, 220, 217, 256);
        var written = Box(1031, 220, 1201, 1010);
        var (left, top) = ToastPlace.Choose(660, 222, written, source, Screen, Screen);
        Assert.True(top >= source.Bottom);
        Assert.True(left + 660 <= written.Left || left >= written.Right);
        Assert.True(top + 222 <= Screen.Bottom);
    }
}
