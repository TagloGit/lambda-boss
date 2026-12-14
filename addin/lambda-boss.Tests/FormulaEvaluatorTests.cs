using LambdaBoss.FormulaBar.Evaluation;

using Xunit;

namespace LambdaBoss.Tests;

/// <summary>The facade's paths that never reach Excel: refusals and functions come back at once.</summary>
public class FormulaEvaluatorTests
{
    [Fact]
    public async Task Refusals_ReturnAtOnce_WithoutExcel()
    {
        var task = FormulaEvaluator.EvaluateAsync("=TEXT(\"a\",\"b\"", 1, 5, "Sheet1");
        Assert.True(task.IsCompleted);
        Assert.True((await task).IsRefused);
    }

    [Fact]
    public async Task UnboundParameter_IsRefusedWithItsSpan()
    {
        const string formula = "=MAP(A1:A3,LAMBDA(r,r*2))";
        var at = formula.IndexOf("r*2", StringComparison.Ordinal);
        var task = FormulaEvaluator.EvaluateAsync(formula, at, at + 3, "Sheet1");
        Assert.True(task.IsCompleted);
        var result = await task;
        Assert.Contains("LAMBDA parameter", result.Refusal ?? "");
        Assert.Equal(at, result.NodeStart);
        Assert.Equal(at + 3, result.NodeEnd);
    }

    [Fact]
    public async Task LambdaValued_IsAFunction_WithoutExcel()
    {
        const string formula = "=MAP(A1:A3,LAMBDA(r,r*2))";
        var at = formula.IndexOf("LAMBDA", StringComparison.Ordinal);
        var task = FormulaEvaluator.EvaluateAsync(formula, at, formula.Length - 1, "Sheet1");
        Assert.True(task.IsCompleted);
        var result = await task;
        Assert.True(result.IsFunction);
        Assert.Equal("=LAMBDA(r,r*2)", result.Formula);
    }

    [Fact]
    public async Task NullFormula_IsRefused_NotThrown()
    {
        var task = FormulaEvaluator.EvaluateAsync(null!, 0, 0, "Sheet1");
        Assert.True(task.IsCompleted);
        Assert.True((await task).IsRefused);
    }

    [Fact]
    public async Task EmptyFormula_IsRefused()
    {
        var task = FormulaEvaluator.EvaluateFormulaAsync("  ");
        Assert.True(task.IsCompleted);
        Assert.True((await task).IsRefused);
    }
}

public class HiddenSheetEvaluatorTests
{
    [Theory]
    [InlineData(null, "A1")]
    [InlineData("", "A1")]
    [InlineData("C5", "C5")]
    [InlineData("$C$5", "C5")]
    [InlineData("c5", "C5")]
    [InlineData("Sheet1!$C$5", "C5")]
    [InlineData("'My Sheet'!D7", "D7")]
    [InlineData("C5:D6", "C5")]
    [InlineData("$XFD$1048576", "XFD1048576")]
    [InlineData("XFE1", "A1")]
    [InlineData("myName", "A1")]
    public void CellAddress_IsTheSourceCellOnTheGrid(string? address, string expected)
    {
        Assert.Equal(expected, HiddenSheetEvaluator.CellAddress(address));
    }
}
