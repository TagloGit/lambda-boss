using LambdaBoss.FormulaBar.Evaluation;

using Xunit;

namespace LambdaBoss.Tests;

/// <summary>Free expressions read in a node's scope, and parameter bindings by position (the fold stepper's entry points).</summary>
public class SubExpressionBuilderScopeTests
{
    private const string Sheet = "Sheet1";

    private static SubExpression Free(string formula, string scopeText, string expression,
        IReadOnlyDictionary<int, string>? at = null, IReadOnlyDictionary<string, string>? extras = null)
    {
        var start = formula.IndexOf(scopeText, StringComparison.Ordinal);
        Assert.True(start >= 0);
        return SubExpressionBuilder.BuildExpression(formula, start, start + scopeText.Length, expression, Sheet,
            extras, at);
    }

    private static string Ok(SubExpression sub)
    {
        Assert.Null(sub.Refusal);
        return sub.Formula!;
    }

    [Fact]
    public void FreeExpression_ReadsTheLetNamesInScope()
    {
        var sub = Free("=LET(x,A1,y,x+1,y*2)", "y*2", "x*10+B2");
        Assert.Equal("=LET(x,Sheet1!A1,x*10+Sheet1!B2)", Ok(sub));
        Assert.Equal(-1, sub.NodeStart);
        Assert.Equal("x*10+Sheet1!B2", sub.Expression);
    }

    [Fact]
    public void FreeExpression_InALetValue_SeesOnlyTheNamesBeforeIt()
    {
        // At x+1 (y's value) y isn't bound yet: y is left as a name (a defined name, if any).
        Assert.Equal("=LET(x,Sheet1!A1,x+y)", Ok(Free("=LET(x,A1,y,x+1,y*2)", "x+1", "x+y")));
    }

    [Fact]
    public void FreeExpression_LeadingEqualsAndWhitespace_AreDropped()
    {
        Assert.Equal("=Sheet1!A1+1", Ok(Free("=SUM(A1:A3)", "A1:A3", "  =A1+1 ")));
    }

    [Fact]
    public void FreeExpression_Unparsable_OrEmpty_IsRefused()
    {
        Assert.NotNull(Free("=SUM(A1:A3)", "A1:A3", "SUM(1").Refusal);
        Assert.NotNull(Free("=SUM(A1:A3)", "A1:A3", "  ").Refusal);
        Assert.NotNull(SubExpressionBuilder.BuildExpression("=SUM(A1", 1, 2, "1", Sheet).Refusal);
    }

    [Fact]
    public void FreeExpression_ReadingAnUnboundParameter_IsRefused()
    {
        var sub = Free("=MAP(A1:A3,LAMBDA(r,r*2))", "r*2", "r+1");
        Assert.Contains("LAMBDA parameter", sub.Refusal ?? "");
    }

    [Fact]
    public void FreeExpression_ThatIsALambda_IsAFunction()
    {
        Assert.True(Free("=SUM(A1:A3)", "A1:A3", "LAMBDA(z,z+1)").IsFunctionValued);
    }

    [Fact]
    public void FreeExpression_BindsItsOwnNames()
    {
        // _t is the expression's own: no scope needed, nothing refused.
        Assert.Equal("=LET(_t,Sheet1!A1:A3,SUM(_t))", Ok(Free("=MAP(A1:A3,LAMBDA(r,r*2))", "r*2", "LET(_t,A1:A3,SUM(_t))")));
    }

    [Fact]
    public void BindingsAt_BindAParameterByPosition()
    {
        const string formula = "=MAP(A1:A3,LAMBDA(r,r*2))";
        var at = new Dictionary<int, string> { [formula.IndexOf("r,", StringComparison.Ordinal)] = "5" };
        var start = formula.IndexOf("r*2", StringComparison.Ordinal);
        Assert.Equal("=LET(r,5,r*2)", Ok(SubExpressionBuilder.Build(formula, start, start + 3, Sheet, null, at)));
    }

    [Fact]
    public void BindingsAt_WinOverNames_AndTellShadowedParametersApart()
    {
        // Outer x and inner x: by position each gets its own value.
        const string formula = "=MAP(A1:A2,LAMBDA(x,MAP(B1:B2,LAMBDA(x,x+1))))";
        var outer = formula.IndexOf("x,MAP", StringComparison.Ordinal);
        var inner = formula.IndexOf("x,x+1", StringComparison.Ordinal);
        var at = new Dictionary<int, string> { [outer] = "10", [inner] = "x*2" };
        var names = new Dictionary<string, string> { ["x"] = "99" };
        var start = formula.IndexOf("x+1", StringComparison.Ordinal);
        // The inner x reads the outer one: a new LET, so it sees the outer binding.
        Assert.Equal("=LET(x,10,LET(x,x*2,x+1))",
            Ok(SubExpressionBuilder.Build(formula, start, start + 3, Sheet, names, at)));
    }
}
