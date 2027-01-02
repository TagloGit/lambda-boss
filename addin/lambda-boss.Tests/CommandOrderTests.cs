using LambdaBoss.UI;

using Xunit;

namespace LambdaBoss.Tests;

public class CommandOrderTests
{
    private static readonly IReadOnlyList<SlashCommand> Commands =
        new[] { "Import", "State", "Gather", "Name" }.Select(n => new SlashCommand(n, "", () => { })).ToList();

    private static string Order(string order, string pinned = "", string use = "") =>
        string.Join(" ", CommandOrder.Arrange(Commands, order, pinned, use).Select(c => c.Name + (c.IsPinned ? "*" : "")));

    [Theory]
    [InlineData("listed", "", "Gather=3;Name=9", "Import State Gather Name")]
    [InlineData("recent", "", "Gather=3;Name=9", "Gather Name Import State")]
    [InlineData("used", "", "Gather=3;Name=9", "Name Gather Import State")]
    [InlineData("listed", "Name;State", "", "Name* State* Import Gather")]
    [InlineData("used", "State", "Gather=3;Name=9", "State* Name Gather Import")]
    [InlineData("listed", "Gone;Gather", "", "Gather* Import State Name")]
    [InlineData("recent", ";;", "Gather;Name=x;=;State=2", "State Import Gather Name")]
    public void PutsPinsFirstThenTheChosenOrder(string order, string pinned, string use, string expected) =>
        Assert.Equal(expected, Order(order, pinned, use));

    [Fact]
    public void ACommandKeepsItsNumberWhereverItIsPut()
    {
        static string Keys(string order, string pinned) => string.Join(" ", CommandOrder.Arrange(Commands, order, pinned, "Name=4")
            .OrderBy(c => c.Name, StringComparer.Ordinal).Select(c => c.Name + c.AltKey));
        Assert.Equal("GatherAlt+3 ImportAlt+1 NameAlt+4 StateAlt+2", Keys("listed", ""));
        Assert.Equal(Keys("listed", ""), Keys("used", "State"));
    }

    [Fact]
    public void CountsEachRunAndPutsItFirst() =>
        Assert.Equal("Gather=2;State=1", CommandOrder.Used(CommandOrder.Used(CommandOrder.Used("", "Gather"), "State"), "Gather"));

    [Fact]
    public void PinsAndUnpins()
    {
        Assert.Equal("State;Gather", CommandOrder.TogglePin("State", "Gather"));
        Assert.Equal("Gather", CommandOrder.TogglePin("State;Gather", "State"));
    }
}
