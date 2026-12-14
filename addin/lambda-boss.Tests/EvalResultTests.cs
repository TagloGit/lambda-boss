using LambdaBoss.FormulaBar.Evaluation;

using Xunit;

namespace LambdaBoss.Tests;

public class EvalResultTests
{
    /// <summary>A 1-based 2-D array, as Excel's Value2 returns for a range.</summary>
    private static object?[,] OneBased(object?[,] values)
    {
        var rows = values.GetLength(0);
        var cols = values.GetLength(1);
        var array = (object?[,])Array.CreateInstance(typeof(object), new[] { rows, cols }, new[] { 1, 1 });
        for (var r = 0; r < rows; r++)
            for (var c = 0; c < cols; c++)
                array[r + 1, c + 1] = values[r, c];
        return array;
    }

    [Fact]
    public void Scalar_IsAOneByOneGrid()
    {
        var result = EvalResult.FromValue2(90.0, "=SUM(1)", 3.5);
        Assert.Equal(1, result.Rows);
        Assert.Equal(1, result.Cols);
        Assert.Equal(90.0, result.Values[0, 0]);
        Assert.False(result.IsError);
        Assert.False(result.IsRefused);
        Assert.Equal("=SUM(1)", result.Formula);
        Assert.Equal(3.5, result.ElapsedMs);
        Assert.Equal("90", result.Format());
    }

    [Theory]
    [InlineData(-2146826281, "#DIV/0!")]
    [InlineData(-2146826246, "#N/A")]
    [InlineData(-2146826259, "#NAME?")]
    [InlineData(-2146826288, "#NULL!")]
    [InlineData(-2146826252, "#NUM!")]
    [InlineData(-2146826265, "#REF!")]
    [InlineData(-2146826273, "#VALUE!")]
    [InlineData(-2146826238, "#CALC!")]
    [InlineData(-2146826245, "#GETTING_DATA")]
    [InlineData(-2146826243, "#SPILL!")]
    [InlineData(-123, "#ERR(-123)")]
    public void ErrorCodes_MapToTheirText(int code, string text)
    {
        var result = EvalResult.FromValue2(code, "=x", 0);
        Assert.True(result.IsError);
        Assert.Equal(text, result.ErrorText);
        Assert.Equal(text, result.Format());
        Assert.IsType<EvalError>(result.Values[0, 0]);
    }

    [Fact]
    public void ErrorTextInAString_IsNotAnError()
    {
        var result = EvalResult.FromValue2("#DIV/0!", "=\"#DIV/0!\"", 0);
        Assert.False(result.IsError);
        Assert.Null(result.ErrorText);
    }

    [Fact]
    public void OneBasedArray_IsCopiedZeroBased()
    {
        var value2 = OneBased(new object?[,] { { 1.0, "a" }, { true, -2146826281 } });
        var result = EvalResult.FromValue2(value2, "=x", 0);
        Assert.Equal(2, result.Rows);
        Assert.Equal(2, result.Cols);
        Assert.Equal(1.0, result.Values[0, 0]);
        Assert.Equal("a", result.Values[0, 1]);
        Assert.Equal(true, result.Values[1, 0]);
        Assert.Equal(new EvalError("#DIV/0!"), result.Values[1, 1]);
        Assert.False(result.IsError); // an error inside a grid isn't a 1x1 error
        Assert.False(result.IsTruncated);
    }

    [Fact]
    public void TrueSize_IsKeptWhenTheCopyWasCapped()
    {
        var value2 = OneBased(new object?[,] { { 1.0, 2.0 }, { 3.0, 4.0 } });
        var result = EvalResult.FromValue2(value2, "=x", 0, rows: 5000, cols: 2);
        Assert.Equal(5000, result.Rows);
        Assert.Equal(2, result.Values.GetLength(0));
        Assert.True(result.IsTruncated);
    }

    [Fact]
    public void BigArrays_AreCappedOnCopy()
    {
        var big = new object?[EvalResult.MaxRows + 5, 2];
        var result = EvalResult.FromValue2(big, "=x", 0);
        Assert.Equal(EvalResult.MaxRows + 5, result.Rows);
        Assert.Equal(EvalResult.MaxRows, result.Values.GetLength(0));
        Assert.True(result.IsTruncated);
    }

    [Fact]
    public void Nulls_AreEmptyCells()
    {
        var result = EvalResult.FromValue2(null, "=x", 0);
        Assert.Null(result.Values[0, 0]);
        Assert.Equal("", result.Format());
    }

    [Fact]
    public void Format_AlignsColumns_NumbersRight()
    {
        var value2 = OneBased(new object?[,] { { 1.0, 2.0 }, { "a", true } });
        var result = EvalResult.FromValue2(value2, "=x", 0);
        Assert.Equal("1     2\na  TRUE", result.Format());
    }

    [Fact]
    public void Format_CutsAndSaysTheTrueSize()
    {
        var values = new object?[3, 3];
        for (var r = 0; r < 3; r++)
            for (var c = 0; c < 3; c++)
                values[r, c] = (double)(r * 3 + c);
        var result = EvalResult.FromValue2(values, "=x", 0);
        Assert.Equal("0  1  …\n3  4  …\n…\n3 × 3", result.Format(2, 2));
    }

    [Fact]
    public void Format_ShowsNumbersRoundTrip()
    {
        Assert.Equal("0.1", EvalResult.FromValue2(0.1, "=x", 0).Format());
        Assert.Equal("1E+20", EvalResult.FromValue2(1e20, "=x", 0).Format());
        Assert.Equal("FALSE", EvalResult.FromValue2(false, "=x", 0).Format());
    }

    [Fact]
    public void RefusalAndFunction_FormatAsWords()
    {
        Assert.Equal("nope", EvalResult.Refused("nope").Format());
        var fn = EvalResult.Function("=LAMBDA(x,x)", 1, 13);
        Assert.True(fn.IsFunction);
        Assert.Equal(1, fn.NodeStart);
        Assert.Equal(13, fn.NodeEnd);
        Assert.Contains("function", fn.Format());
    }
}
