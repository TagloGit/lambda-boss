using LambdaBoss.UI;

using Xunit;

namespace LambdaBoss.Tests;

public class RoundFourTests
{
    private const string Kan = "=LET(day, H171, kan, XLOOKUP(G171, Banzuke!$D$3:$D$51, Banzuke!$E$3:$E$51), kan&day&Case!B2&$A$1)";

    [Fact]
    public void A_cell_a_step_reads_is_found_but_not_a_fixed_one_a_range_or_an_input()
    {
        var found = LetCells.In(LetParser.Parse(Kan));
        Assert.Equal(new[] { new LetCell("G171", "kan"), new LetCell("Case!B2", null) }, found);
    }

    [Theory]
    [InlineData("=LET(a, SUM(B2#), a)")]
    [InlineData("=LET(a, SUM(B2:B9), a)")]
    [InlineData("=LET(a, SUM(B:B)+LOG10(5), a)")]
    [InlineData("=LET(a, \"B2\"&Table1[B2], a)")]
    [InlineData("=LET(a, B2, a+1)")]
    [InlineData("=LET(a, YTD2024+XFE1+A0, a)")]
    [InlineData("=LET(a, SUM('Jan 1:Dec 1'!B2), a)")]
    public void These_hold_no_single_cell_outside_the_inputs(string formula) =>
        Assert.Empty(LetCells.In(LetParser.Parse(formula)));

    [Fact]
    public void Made_an_input_the_cell_is_an_argument_wherever_it_was_read()
    {
        var parsed = LetParser.Parse("=LET(k, 2, t, B2*k+$B$2+SUM(B2:B3), t+b2&\"B2\")");
        var let = LetCells.WithInput(parsed, "input_1", "B2");
        var made = LetToLambdaBuilder.Build(new LambdaGenerationRequest("F", let, new[]
        {
            new InputChoice("input_1", "price", true), new InputChoice("k", "k", true)
        }));
        Assert.Equal("=LAMBDA(price,k,LET(t,price*k+price+SUM($B$2:$B$3),t+price&\"B2\"))", string.Concat(made.Where(c => !char.IsWhiteSpace(c))));
    }

    [Fact]
    public void The_imports_can_stand_last_with_the_rest_in_order()
    {
        var commands = PopupCommands.Order.Select(n => new SlashCommand(n, "", () => { })).ToList();
        var names = CommandOrder.Arrange(commands, CommandOrder.ImportsLast, "", "").Select(c => c.Name).ToList();
        Assert.Equal(PopupCommands.State, names[0]);
        Assert.Equal(new[] { PopupCommands.ImportAllBare, PopupCommands.ImportAllPrefixed }, names.Skip(names.Count - 2));
        Assert.Equal(PopupCommands.ImportAllBare, CommandOrder.Arrange(commands, CommandOrder.AsListed, "", "")[0].Name);
        Assert.Equal(PopupCommands.ImportAllBare,
            CommandOrder.Arrange(commands, CommandOrder.ImportsLast, PopupCommands.ImportAllBare, "")[0].Name);
    }

    [Fact]
    public void Excel_is_asked_about_a_cell_once()
    {
        var source = new Counting();
        var memo = new GatherCellMemo(source);
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal("=B1", memo.GetFormula(new CellRef("S", 1, 1)));
            Assert.Null(memo.GetSpill(new CellRef("S", 1, 1)));
        }

        memo.GetFormula(new CellRef("S", 2, 1));
        Assert.Equal(3, source.Asked);
    }

    private sealed class Counting : ICellSource
    {
        public int Asked { get; private set; }
        public string SinkSheet => "S";
        public string? GetFormula(CellRef cell) => ++Asked > 0 ? "=B1" : null;
        public string? GetCellAboveText(CellRef cell) => null;
        public string? GetCellLeftText(CellRef cell) => null;
        public SpillInfo? GetSpill(CellRef cell) => ++Asked > 0 ? null : null;
        public CellContent ReadCell(CellRef cell) => new(true, null);
        public bool IsLambdaName(string name) => false;
    }
}
