using LambdaBoss.FormulaBar.Folds;

using Xunit;

namespace LambdaBoss.Tests;

public class FoldFinderTests
{
    private static string Text(string formula, TextSpan span) => formula.Substring(span.Start, span.Length);

    [Fact]
    public void InlineReduce_IsFoundWithItsParts()
    {
        const string formula = "=REDUCE(0,A1:A3,LAMBDA(acc,x,acc+x))";
        var fold = Assert.Single(FoldFinder.Find(formula));

        Assert.Equal(FoldKind.Reduce, fold.Kind);
        Assert.Equal("REDUCE", fold.Name);
        Assert.Equal(formula.Substring(1), Text(formula, fold.Call));
        Assert.Equal("LAMBDA(acc,x,acc+x)", Text(formula, fold.Lambda));
        Assert.Equal("LAMBDA(acc,x,acc+x)", fold.LambdaText);
        Assert.Equal(new[] { "acc", "x" }, fold.Parameters.Select(p => p.Name));
        Assert.Equal("acc", Text(formula, fold.Parameters[0].Span));
        Assert.Equal("acc+x", Text(formula, fold.Body));
        Assert.Equal("0", fold.Initial!.Text);
        Assert.Equal("A1:A3", Assert.Single(fold.Arrays).Text);
        Assert.Null(fold.Parent);
        Assert.Null(fold.LambdaName);
        Assert.Null(fold.StepRefusal);
    }

    [Theory]
    [InlineData("=SCAN(0,A1:A3,LAMBDA(a,b,a+b))", "Scan")]
    [InlineData("=MAP(A1:A3,LAMBDA(v,v*2))", "Map")]
    [InlineData("=BYROW(A1:C3,LAMBDA(r,SUM(r)))", "ByRow")]
    [InlineData("=BYCOL(A1:C3,LAMBDA(c,SUM(c)))", "ByCol")]
    [InlineData("=MAKEARRAY(2,3,LAMBDA(r,c,r*c))", "MakeArray")]
    [InlineData("=_xlfn.MAP(A1:A3,_xlfn.LAMBDA(v,v*2))", "Map")]
    [InlineData("=reduce(0,A1:A3,lambda(a,b,a+b))", "Reduce")]
    public void EachNativeKind_IsFound(string formula, string kind)
    {
        Assert.Equal(Enum.Parse(typeof(FoldKind), kind), Assert.Single(FoldFinder.Find(formula)).Kind);
    }

    [Fact]
    public void MapWithSeveralArrays_HasOneArrayPerParameter()
    {
        var fold = Assert.Single(FoldFinder.Find("=MAP(A1:A3,B1:B3,LAMBDA(a,b,a*b))"));
        Assert.Equal(new[] { "A1:A3", "B1:B3" }, fold.Arrays.Select(a => a.Text));
        Assert.Equal(new[] { "a", "b" }, fold.Parameters.Select(p => p.Name));
    }

    [Fact]
    public void MakeArray_HasRowsAndColumns()
    {
        const string formula = "=MAKEARRAY(2, 3+1, LAMBDA(r, c, r*c))";
        var fold = Assert.Single(FoldFinder.Find(formula));
        Assert.Equal("2", fold.RowsArgument!.Text);
        Assert.Equal("3+1", fold.ColumnsArgument!.Text);
        Assert.Empty(fold.Arrays);
        Assert.Equal("r*c", Text(formula, fold.Body));
    }

    [Fact]
    public void OmittedInitial_IsAnEmptyArgument()
    {
        var fold = Assert.Single(FoldFinder.Find("=REDUCE(,A1:A3,LAMBDA(a,x,VSTACK(a,x)))"));
        Assert.True(fold.Initial!.IsEmpty);
    }

    [Theory]
    [InlineData("=REDUCE(0,A1:A3,myStep)")] // a defined name: its body isn't in the formula
    [InlineData("=lb.MAP(A1:A3,LAMBDA(v,v))")] // a library function, not the native
    [InlineData("=REDUCEUNTIL(0,A1:A3,LAMBDA(a,x,a+x),LAMBDA(a,a>5))")]
    [InlineData("=MAP(A1:A3,LAMBDA(f,REDUCE(0,f,f)))")] // only MAP: REDUCE is passed a parameter
    [InlineData("=SUM(A1:A3")]
    [InlineData("")]
    public void NothingSteppable_FindsNoFold(string formula)
    {
        var folds = FoldFinder.Find(formula);
        Assert.DoesNotContain(folds, f => f.Kind == FoldKind.Reduce);
        Assert.DoesNotContain(folds, f => f.Name.StartsWith("lb.", StringComparison.Ordinal));
    }

    [Fact]
    public void ScanInsideByRowsLambda_HasByRowAsParent()
    {
        const string formula = "=BYROW(A1:C2,LAMBDA(r,SUM(SCAN(0,r,LAMBDA(a,x,a+x)))))";
        var folds = FoldFinder.Find(formula);
        Assert.Equal(2, folds.Count);
        var (outer, inner) = (folds[0], folds[1]);
        Assert.Equal(FoldKind.ByRow, outer.Kind);
        Assert.Equal(FoldKind.Scan, inner.Kind);
        Assert.Same(outer, inner.Parent);
        Assert.Equal(1, inner.Depth);
        Assert.Equal(new[] { outer, inner }, inner.Chain());
        Assert.Equal("r", inner.Arrays[0].Text);
    }

    [Fact]
    public void FoldInAnotherFoldsArguments_IsNotNested()
    {
        var folds = FoldFinder.Find("=REDUCE(0,MAP(A1:A3,LAMBDA(v,v*2)),LAMBDA(a,x,a+x))");
        Assert.Equal(2, folds.Count);
        Assert.All(folds, f => Assert.Null(f.Parent));
    }

    [Fact]
    public void FoldInsideAPlainLambda_HasNoParent()
    {
        var folds = FoldFinder.Find("=LET(g,LAMBDA(z,MAP(z,LAMBDA(v,v+1))),g(A1:A3))");
        var fold = Assert.Single(folds);
        Assert.Null(fold.Parent);
    }

    [Fact]
    public void LetBoundLambda_IsFound()
    {
        const string formula = "=LET(d,A1:A3,f,LAMBDA(a,x,a+x),REDUCE(0,d,f))";
        var fold = Assert.Single(FoldFinder.Find(formula));
        Assert.Equal("f", fold.LambdaName);
        Assert.Equal("LAMBDA(a,x,a+x)", Text(formula, fold.Lambda));
        Assert.Equal("a+x", Text(formula, fold.Body));
        Assert.Equal("d", fold.Arrays[0].Text);
    }

    [Fact]
    public void LetBoundLambda_WhoseArgumentsReadALaterName_IsSkipped()
    {
        // d isn't bound yet where f is: the arguments couldn't be evaluated in f's scope.
        Assert.Empty(FoldFinder.Find("=LET(f,LAMBDA(a,x,a+x),d,A1:A3,REDUCE(0,d,f))"));
    }

    [Fact]
    public void ArgumentReadingAnEarlierParameterName_RefusesToStep()
    {
        var fold = Assert.Single(FoldFinder.Find("=LET(acc,A1:A3,REDUCE(0,acc,LAMBDA(acc,x,acc+x)))"));
        Assert.NotNull(fold.StepRefusal);
    }

    [Fact]
    public void ArgumentReadingTheLastParameterName_Steps()
    {
        // x's own binding is the first of the inner LET group's repeats: it still sees the outer x.
        var folds = FoldFinder.Find("=BYROW(A1:C2,LAMBDA(x,SUM(SCAN(0,x,LAMBDA(a,x,a+x)))))");
        Assert.All(folds, f => Assert.Null(f.StepRefusal));
    }

    [Fact]
    public void InnermostAt_And_ByParameterAt()
    {
        const string formula = "=BYROW(A1:C2,LAMBDA(r,SUM(SCAN(0,r,LAMBDA(a,x,a+x)))))";
        var folds = FoldFinder.Find(formula);
        Assert.Same(folds[1], FoldFinder.InnermostAt(folds, formula.IndexOf("a+x", StringComparison.Ordinal)));
        Assert.Same(folds[0], FoldFinder.InnermostAt(folds, formula.IndexOf("SUM", StringComparison.Ordinal)));
        Assert.Same(folds[1], FoldFinder.ByParameterAt(folds, formula.IndexOf("a,x", StringComparison.Ordinal)));
        Assert.Null(FoldFinder.InnermostAt(folds, 2));
    }
}
