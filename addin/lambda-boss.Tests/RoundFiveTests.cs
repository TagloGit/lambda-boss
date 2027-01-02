using LambdaBoss.Commands;
using LambdaBoss.Common;
using LambdaBoss.UI;

using Xunit;

namespace LambdaBoss.Tests;

public class RoundFiveTests
{
    private const string Old = "=LAMBDA(from, rights, [cap], LET(cap, IF(ISOMITTED(cap), $B$2, cap), slots, 31, MIN(cap, MOD(from + rights, slots))))";

    private static EditedLambda Edit(string lambda, string call) =>
        EditLambdaCommand.TryParseLambdaCall(call) is { } c && LambdaSignatureParser.Parse(lambda) is { } s
            ? LambdaEdits.Of(c.Name, s, c.Arguments.Count, EditLambdaCommand.BuildExpandedLet(s, c.Arguments))
            : throw new ArgumentException(call);

    [Fact]
    public void An_edited_lambda_keeps_its_inputs_and_what_an_optional_one_falls_back_to() =>
        Assert.Equal(new[] { new EditedInput("from", null), new EditedInput("rights", null), new EditedInput("cap", "$B$2", "$B$2") },
            Edit(Old, "=tst_go(A1, B1)").Inputs);

    [Theory]
    [InlineData("=LAMBDA(x, [y], IF(ISOMITTED(y), x, x + y))")]
    [InlineData("=LAMBDA(x, [y], LET(y, IF(ISOMITTED(y), 2, y), z, NOT(ISOMITTED(y)), x + y + z))")]
    [InlineData("=LAMBDA(x, [y], [w], LET(w, IF(ISOMITTED(w), 2, w), y, IF(ISOMITTED(y), w, y), x + y + w))")]
    [InlineData("=LAMBDA(x, [y], LET(z, x * 2, y, IF(ISOMITTED(y), z, y), y + z))")]
    public void An_optional_input_that_would_be_written_back_otherwise_is_not_kept_optional(string lambda)
    {
        var edited = Edit(lambda, "=F(A1, B1)");
        Assert.Null(edited.Inputs[1].Default);
        Assert.NotNull(LambdaEdits.BreaksCalls(LambdaSignatureParser.Parse(lambda), new[] { new NewInput("x", "x", false), new NewInput("y", "y", false) }));
    }

    [Theory]
    [InlineData("=LET(from, A1, rights, B1, cap, $B$2, slots, 31, MOD(from + rights, slots))", true)]
    [InlineData("=LET(from, A1, rights, B1, cap, $B$3, slots, 31, more, 2, MOD(from + rights, slots) * more)", true)]
    [InlineData("=LET(from, A1, rights, B1, MOD(from + rights, 31))", false)]
    [InlineData("=LET(from, A1, rights, B1, cap, 4, other, 2, from + rights + other)", false)]
    public void It_is_offered_for_the_let_it_became_and_not_for_another_in_that_cell(string formula, bool offered)
    {
        const string cell = "[tst]Sheet1!$A$1";
        LambdaEdits.Remember(cell, Edit(Old, "=tst_go(A1, B1)"));
        var let = LetParser.Parse(formula);
        Assert.Equal(offered ? "tst_go" : null, LambdaEdits.For(cell, let, _ => Old)?.Name);
        Assert.Null(LambdaEdits.For("[tst]Sheet1!$A$2", let, _ => Old));
        Assert.Null(LambdaEdits.For(cell, let, _ => null));
    }

    [Theory]
    [InlineData("=tst_go(A1, B1)", "$B$2", "10")]
    [InlineData("=tst_go(A1, B1)", "$B$3", "$B$3")]
    [InlineData("=tst_go(A1, B1, 5)", "5", "10")]
    [InlineData("=tst_go(A1, B1, 5)", "6", "10")]
    public void Its_default_is_the_lambdas_own_today_unless_the_let_holds_an_edited_one(string call, string inLet, string expected)
    {
        const string cell = "[tst]Sheet1!$D$1";
        LambdaEdits.Remember(cell, Edit(Old, call));
        var let = LetParser.Parse($"=LET(from, A1, rights, B1, cap, {inLet}, slots, 31, MIN(cap, MOD(from + rights, slots)) + 1)");
        var edited = LambdaEdits.For(cell, let, _ => Old.Replace("$B$2", "10"));
        Assert.Equal(expected, edited!.Inputs[2].DefaultNow(inLet));
    }

    [Fact]
    public void A_default_edited_to_name_a_step_is_not_kept()
    {
        const string cell = "[tst]Sheet1!$E$1";
        LambdaEdits.Remember(cell, Edit(Old, "=tst_go(A1, B1)"));
        var let = LetParser.Parse("=LET(from, A1, rights, B1, slots, 31, cap, slots, MIN(cap, MOD(from + rights, slots)))");
        Assert.Null(LambdaEdits.For(cell, let, _ => Old)!.Inputs[2].Default);
    }

    [Fact]
    public void Once_saved_the_lambdas_own_default_counts_and_not_the_one_the_let_still_holds()
    {
        const string cell = "[tst]Sheet1!$F$1";
        LambdaEdits.Remember(cell, Edit(Old, "=tst_go(A1, B1)"));
        var let = LetParser.Parse("=LET(from, A1, rights, B1, cap, $B$3, slots, 31, MIN(cap, MOD(from + rights, slots)))");
        LambdaEdits.Saved(cell, "tst_go", let, Chosen(let, "tst_go", new("from", "from", true), new("rights", "rights", true), new("cap", "cap", true, true, "$B$3")),
            LambdaEdits.For(cell, let, _ => Old));
        Assert.Equal("10", LambdaEdits.For(cell, let, _ => Old.Replace("$B$2", "10"))!.Inputs[2].DefaultNow("$B$3"));
        Assert.Equal("$B$4", LambdaEdits.For(cell, let, _ => Old.Replace("$B$2", "10"))!.Inputs[2].DefaultNow("$B$4"));
    }

    [Fact]
    public void A_let_saved_once_is_offered_with_the_same_name_and_inputs_again()
    {
        const string cell = "[tst]Sheet1!$G$1", lambda = "=LAMBDA(x, LET(y, $B$1, x + y))";
        var first = LetParser.Parse("=LET(x, A1, y, $B$1, x + y)");
        LambdaEdits.Saved(cell, "tst_new", first, Chosen(first, "tst_new", new InputChoice("x", "x", true), new InputChoice("y", "y", false)), null);
        var again = LambdaEdits.For(cell, LetParser.Parse("=LET(x, A1, y, $B$1, x + y * 2)"), _ => lambda);
        Assert.Equal("tst_new", again?.Name);
        Assert.Equal(new[] { "x" }, again!.Inputs.Select(i => i.Name));
    }

    private static LambdaGenerationRequest Chosen(ParsedLet let, string name, params InputChoice[] inputs) => new(name, let, inputs);

    [Fact]
    public void An_optional_value_edited_in_the_let_after_the_first_save_is_the_new_default()
    {
        const string cell = "[tst]Sheet1!$H$1";
        var let = LetParser.Parse("=LET(x, A1, rate, 0.1, y, x * rate, y)");
        var saved = Chosen(let, "tst_rate", new InputChoice("x", "x", true), new InputChoice("rate", "rate", true, true, "0.1"));
        LambdaEdits.Saved(cell, "tst_rate", let, saved, null);
        var made = LetToLambdaBuilder.Build(saved);
        Assert.Equal("0.1", LambdaEdits.For(cell, let, _ => made)!.Inputs[1].DefaultNow("0.1"));
        var edited = LambdaEdits.For(cell, LetParser.Parse("=LET(x, A1, rate, 0.2, y, x * rate, y)"), _ => made);
        Assert.Equal("0.2", edited!.Inputs[1].DefaultNow("0.2"));
    }

    [Fact]
    public void An_optional_value_typed_in_the_dialog_stays_when_the_let_tries_another_cell()
    {
        const string cell = "[tst]Sheet1!$J$1";
        var let = LetParser.Parse("=LET(x, A1, rate, B1, y, x * rate, y)");
        var saved = Chosen(let, "tst_typed", new InputChoice("x", "x", true), new InputChoice("rate", "rate", true, true, "0.1"));
        LambdaEdits.Saved(cell, "tst_typed", let, saved, null);
        var made = LetToLambdaBuilder.Build(saved);
        Assert.Equal("0.1", LambdaEdits.For(cell, LetParser.Parse("=LET(x, A1, rate, B2, y, x * rate, y)"), _ => made)!.Inputs[1].DefaultNow("B2"));
    }

    [Fact]
    public void An_input_renamed_in_the_dialog_and_a_cell_made_one_are_offered_again()
    {
        const string cell = "[tst]Sheet1!$I$1";
        var let = LetParser.Parse("=LET(x, A1, y, x * B1, y + 1)");
        var saved = new LambdaGenerationRequest("tst_two", LetCells.WithInput(let, "input_1", "B1"),
            new[] { new InputChoice("x", "amount", true), new InputChoice("input_1", "price", true) });
        LambdaEdits.Saved(cell, "tst_two", let, saved, null);
        var made = LetToLambdaBuilder.Build(saved);
        var again = LambdaEdits.For(cell, let, _ => made);
        Assert.Equal(new[] { ("amount", "x", null), ("price", "input_1", "B1") }, again!.Inputs.Select(i => (i.Name, i.InLet, i.Cell)));
        Assert.Null(LambdaEdits.For(cell, LetParser.Parse("=LET(x, A1, y, x * C1, y + 1)"), _ => made));
    }

    [Fact]
    public void A_short_lambda_is_known_by_having_the_same_names()
    {
        const string cell = "[tst]Sheet1!$C$1", lambda = "=LAMBDA(x, x + 1)";
        LambdaEdits.Remember(cell, Edit(lambda, "=F(A1)"));
        Assert.NotNull(LambdaEdits.For(cell, LetParser.Parse("=LET(x, A1, x + 2)"), _ => lambda));
        Assert.Null(LambdaEdits.For(cell, LetParser.Parse("=LET(x, A1, y, B1, x + y)"), _ => lambda));
    }

    [Theory]
    [InlineData("from,rights,[cap]", null)]
    [InlineData("from>start,rights,[cap]", null)]
    [InlineData("from,rights,[cap],[slots]", null)]
    [InlineData("from,rights,[cap],slots", "2 to 3 inputs now and would take 3 to 4")]
    [InlineData("from,rights", "2 to 3 inputs now and would take 2 inputs")]
    [InlineData("rights,from,[cap]", "input 1 is from now and would be rights")]
    [InlineData("from,slots,[cap]", "input 2 is rights now and would be slots")]
    [InlineData("from,[rights],cap", "cap can be left out now")]
    public void Saving_over_it_says_when_the_cells_that_call_it_would_break(string now, string? says)
    {
        var inputs = now.Split(',').Select(n => (Bare: n.Trim('[', ']').Split('>'), Optional: n[0] == '['))
            .Select(n => new NewInput(n.Bare[0], n.Bare[^1], n.Optional)).ToList();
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
                new EditedLambda("F", new[] { new EditedInput("a", null), new EditedInput("b", null) }, Array.Empty<string>(), "")),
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
    public void Low_on_the_screen_it_still_goes_beside_them() =>
        Assert.Equal((572, 718), ToastPlace.Choose(660, 222, Box(400, 760, 560, 796), null, Screen, Screen));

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
