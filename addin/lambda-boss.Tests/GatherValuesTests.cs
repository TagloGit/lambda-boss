using Xunit;

namespace LambdaBoss.Tests;

public class GatherValuesTests
{
    private static string? Describe(FormulaRef cells, object?[,]? values, List<(int, int)>? asked = null) =>
        GatherValues.Describe(cells, new StubCellSource("Sheet1"), (_, rows, columns) =>
        {
            asked?.Add((rows, columns));
            return values == null ? new CellValues(null, "no") : new CellValues(values);
        });

    private static CellRef At(int column, int row) => new("Sheet1", column, row);

    [Theory]
    [InlineData(4.0, "4")]
    [InlineData("Mon", "\"Mon\"")]
    [InlineData(true, "TRUE")]
    [InlineData(null, "blank")]
    [InlineData("a text that goes on for quite a while", "\"a text that goes o…\"")]
    public void OneCell(object? value, string expected) =>
        Assert.Equal(expected, Describe(new FormulaRef(At(2, 5)), new[,] { { value } }));

    [Fact]
    public void ARangeSaysItsSizeAndStart_AndReadsOnlyThat()
    {
        var asked = new List<(int, int)>();
        Assert.Equal("40 × 1: 4, 7, 9 …",
            Describe(new FormulaRef(At(2, 5), At(2, 44)), new object?[,] { { 4.0 }, { 7.0 }, { 9.0 } }, asked));
        Assert.Equal((3, 1), Assert.Single(asked));
        Assert.Equal("1 × 2: 1, 2", Describe(new FormulaRef(At(2, 5), At(3, 5)), new object?[,] { { 1.0, 2.0 } }));
    }

    [Fact]
    public void NothingWhenItCantBeRead() => Assert.Null(Describe(new FormulaRef(At(2, 5)), null));
}
