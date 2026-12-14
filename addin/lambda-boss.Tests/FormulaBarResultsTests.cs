using LambdaBoss.FormulaBar.Evaluation;
using LambdaBoss.FormulaBar.Results;

using Xunit;

namespace LambdaBoss.Tests;

/// <summary>The formula bar POC's results: what a gesture evaluates (spec 0023, #4, #5, #25).</summary>
public class ResultTargetsTests
{
    [Theory]
    [InlineData("=SUM(SEQUENCE(3,3))*2", "SEQ", "SEQUENCE(3,3)")]
    [InlineData("=SUM(SEQUENCE(3,3))*2", "3,3", "SEQUENCE(3,3)")]
    [InlineData("=SUM(SEQUENCE(3,3))*2", "SUM", "SUM(SEQUENCE(3,3))")]
    [InlineData("=LET(x,A1,ROUND(x,2))", ",2", "ROUND(x,2)")]
    public void InnermostCall_IsTheCallAroundTheCaret(string formula, string at, string expected)
    {
        var caret = formula.IndexOf(at, StringComparison.Ordinal) + 1;
        var target = ResultTargets.InnermostCall(formula, caret);
        Assert.NotNull(target);
        Assert.Equal(expected, formula.Substring(target!.Start, target.End - target.Start));
        Assert.Equal(formula, target.Formula);
    }

    [Fact]
    public void InnermostCall_NoneOutsideCallsOrWhenUnparsed()
    {
        Assert.Null(ResultTargets.InnermostCall("=A1+B1", 2));
        Assert.Null(ResultTargets.InnermostCall("=SUM(A1", 3));
    }

    [Fact]
    public void ClosedCall_InAFinishedFormula_UsesTheText()
    {
        const string f = "=SUM(SEQUENCE(3,3))*2";
        var caret = f.IndexOf("))", StringComparison.Ordinal) + 1;
        var target = ResultTargets.ClosedCall(f, caret);
        Assert.NotNull(target);
        Assert.Equal(f, target!.Formula);
        Assert.Equal("SEQUENCE(3,3)", f.Substring(target.Start, target.End - target.Start));
    }

    [Fact]
    public void ClosedCall_WhileTyping_ClosesWhatsStillOpen()
    {
        const string f = "=LET(x,SEQUENCE(3,3)";
        var target = ResultTargets.ClosedCall(f, f.Length);
        Assert.NotNull(target);
        Assert.Equal("=LET(x,SEQUENCE(3,3))", target!.Formula);
        Assert.Equal("SEQUENCE(3,3)", f.Substring(target.Start, target.End - target.Start));
    }

    [Fact]
    public void ClosedCall_KeepsTheTextAfterTheCaretOutOfTheClosedFormula()
    {
        // Typing ) in the middle of an unfinished formula: what follows the caret isn't evaluated.
        const string f = "=SUM(ABS(-2) + (";
        var caret = f.IndexOf(") ", StringComparison.Ordinal) + 1;
        var target = ResultTargets.ClosedCall(f, caret);
        Assert.NotNull(target);
        Assert.Equal("=SUM(ABS(-2))", target!.Formula);
    }

    [Theory]
    [InlineData("=(1+2)")] // a group, not a call
    [InlineData("=SUM(1")] // no ) before the caret
    [InlineData("=\"a)\"")] // a bracket in a string
    [InlineData("=1)")] // a lone close
    [InlineData("=IF(A1>,SUM(2)")] // doesn't parse up to there
    public void ClosedCall_NothingToEvaluate(string text)
    {
        var caret = text.EndsWith("\"", StringComparison.Ordinal) ? text.Length - 1 : text.Length;
        Assert.Null(ResultTargets.ClosedCall(text, caret));
    }

    [Theory]
    [InlineData("SUM(x)", 60, "SUM(x)")]
    [InlineData("LET(\n  x,  1,\n  x)", 60, "LET( x, 1, x)")]
    [InlineData("ABCDEFGHIJKLMNOPQRST", 10, "ABCDEF…RST")]
    public void Shorten_OneLineAndCut(string text, int max, string expected)
    {
        Assert.Equal(expected, ResultTargets.Shorten(text, max));
    }
}

/// <summary>Pins finding their expression again after an edit (#6).</summary>
public class PinLocatorTests
{
    [Fact]
    public void TextAddedBefore_MovesThePin()
    {
        const string old = "=SUM(A1:A3)*2";
        const string now = "=1+SUM(A1:A3)*2";
        Assert.Equal(3, PinLocator.Relocate(now, "SUM(A1:A3)", old.IndexOf("SUM", StringComparison.Ordinal), old.Length));
    }

    [Fact]
    public void TextRemovedBefore_StillFindsIt()
    {
        const string old = "=100+SUM(A1:A3)";
        const string now = "=1+SUM(A1:A3)";
        Assert.Equal(3, PinLocator.Relocate(now, "SUM(A1:A3)", old.IndexOf("SUM", StringComparison.Ordinal), old.Length));
    }

    [Fact]
    public void TheMatchFromTheOldStart_WinsOverAnEarlierOne()
    {
        const string text = "=SUM(x)+SUM(x)";
        Assert.Equal(8, PinLocator.Relocate(text, "SUM(x)", 8, text.Length));
        Assert.Equal(1, PinLocator.Relocate(text, "SUM(x)", 1, text.Length));
    }

    [Fact]
    public void AWholeExpression_WinsOverText()
    {
        // A1 first appears inside A10, which isn't the pinned A1.
        const string text = "=A10+A1";
        Assert.Equal(5, PinLocator.Relocate(text, "A1", 0, text.Length));
    }

    [Fact]
    public void OnlyInsideALongerToken_IsGone()
    {
        // The formula parses and A1 is no whole expression in it: not the text inside A10.
        Assert.Equal(-1, PinLocator.Relocate("=A10+B1", "A1", 5, 7));
        Assert.Equal(-1, PinLocator.Relocate("=xy+1", "x", 1, 4));
    }

    [Fact]
    public void Unparsed_FallsBackToTheText()
    {
        Assert.Equal(5, PinLocator.Relocate("=SUM(SUM(x)", "SUM(x)", 5, 11));
    }

    [Fact]
    public void Gone_IsMinusOne()
    {
        Assert.Equal(-1, PinLocator.Relocate("=SUM(A1:A4)", "SUM(A1:A3)", 1, 11));
        Assert.Equal(-1, PinLocator.Relocate("", "x", 0, 3));
    }
}

/// <summary>Error origin over a formula, with a fake evaluator (#17).</summary>
public class ErrorOriginFinderTests
{
    private static EvalResult Value(object? v)
    {
        var values = new object?[1, 1];
        values[0, 0] = v;
        return new EvalResult { Rows = 1, Cols = 1, Values = values };
    }

    private static EvalResult Err(string e) => Value(new EvalError(e));

    private static EvalResult Grid(params object?[] column)
    {
        var values = new object?[column.Length, 1];
        for (var i = 0; i < column.Length; i++)
            values[i, 0] = column[i];
        return new EvalResult { Rows = column.Length, Cols = 1, Values = values };
    }

    /// <summary>An evaluator from expression text to value; anything else is 1.</summary>
    private static (Func<int, int, Task<EvalResult>> Eval, List<string> Seen) Fake(string formula,
        Dictionary<string, EvalResult> values)
    {
        var seen = new List<string>();
        Func<int, int, Task<EvalResult>> eval = (s, e) =>
        {
            var text = formula.Substring(s, e - s);
            seen.Add(text);
            return Task.FromResult(values.TryGetValue(text, out var v) ? v : Value(1.0));
        };
        return (eval, seen);
    }

    [Fact]
    public async Task FindsTheInnermostDivision()
    {
        const string f = "=ROUND(SUM(cost/qty)*2,1)";
        var div = Err("#DIV/0!");
        var (eval, _) = Fake(f, new Dictionary<string, EvalResult>
        {
            ["ROUND(SUM(cost/qty)*2,1)"] = div,
            ["SUM(cost/qty)*2"] = div,
            ["SUM(cost/qty)"] = div,
            ["cost/qty"] = Grid(1.0, new EvalError("#DIV/0!"), 3.0),
            ["qty"] = Grid(1.0, 0.0, 2.0)
        });
        var report = await ErrorOriginFinder.FindAsync(f, eval);
        Assert.Equal("#DIV/0!", report.Error);
        Assert.Equal(new[] { "cost/qty" }, report.Origins.Select(o => o.Expression));
        Assert.Equal(f.IndexOf("cost/qty", StringComparison.Ordinal), report.Origins[0].Start);
        Assert.False(report.Capped);
    }

    [Fact]
    public async Task ALetName_IsNeverTheOrigin_ItsValueIs()
    {
        const string f = "=LET(r,cost/qty,t,SUM(r),t)";
        var div = Err("#DIV/0!");
        var (eval, _) = Fake(f, new Dictionary<string, EvalResult>
        {
            ["LET(r,cost/qty,t,SUM(r),t)"] = div,
            ["cost/qty"] = div,
            ["SUM(r)"] = div,
            ["r"] = div,
            ["t"] = div
        });
        var report = await ErrorOriginFinder.FindAsync(f, eval);
        Assert.Equal(new[] { "cost/qty" }, report.Origins.Select(o => o.Expression));
    }

    [Fact]
    public async Task TwoPlaces_BothReported_AndAnErrorCellIsAnOrigin()
    {
        const string f = "=A1/B1+XLOOKUP(C1,D:D,E:E)/B1";
        var (eval, _) = Fake(f, new Dictionary<string, EvalResult>
        {
            ["A1/B1+XLOOKUP(C1,D:D,E:E)/B1"] = Err("#DIV/0!"),
            ["A1/B1"] = Err("#DIV/0!"),
            ["XLOOKUP(C1,D:D,E:E)/B1"] = Err("#DIV/0!"),
            ["XLOOKUP(C1,D:D,E:E)"] = Value(4.0),
            ["B1"] = Value(0.0)
        });
        var report = await ErrorOriginFinder.FindAsync(f, eval);
        Assert.Equal(new[] { "A1/B1", "XLOOKUP(C1,D:D,E:E)/B1" }, report.Origins.Select(o => o.Expression));
    }

    [Fact]
    public async Task AnInputCellHoldingTheError_IsTheOrigin()
    {
        const string f = "=SUM(A1,B1)";
        var (eval, _) = Fake(f, new Dictionary<string, EvalResult>
        {
            ["SUM(A1,B1)"] = Err("#N/A"),
            ["B1"] = Err("#N/A")
        });
        var report = await ErrorOriginFinder.FindAsync(f, eval);
        Assert.Equal(new[] { "B1" }, report.Origins.Select(o => o.Expression));
    }

    [Fact]
    public async Task AnErrorLiteral_IsKnownWithoutEvaluating()
    {
        const string f = "=IF(A1>1,#N/A,2)";
        var (eval, seen) = Fake(f, new Dictionary<string, EvalResult>
        {
            ["IF(A1>1,#N/A,2)"] = Err("#N/A")
        });
        var report = await ErrorOriginFinder.FindAsync(f, eval);
        Assert.Equal(new[] { "#N/A" }, report.Origins.Select(o => o.Expression));
        Assert.DoesNotContain("#N/A", seen);
    }

    [Fact]
    public async Task ALambdaIsNotEntered_AndIsNoted()
    {
        const string f = "=MAP(A1:A3,LAMBDA(r,1/r))";
        var (eval, seen) = Fake(f, new Dictionary<string, EvalResult>
        {
            ["MAP(A1:A3,LAMBDA(r,1/r))"] = Grid(1.0, new EvalError("#DIV/0!"), 0.5),
            ["LAMBDA(r,1/r)"] = new EvalResult { IsFunction = true }
        });
        var report = await ErrorOriginFinder.FindAsync(f, eval);
        Assert.Equal(new[] { "MAP(A1:A3,LAMBDA(r,1/r))" }, report.Origins.Select(o => o.Expression));
        Assert.True(report.InsideLambda);
        Assert.DoesNotContain("1/r", seen);
    }

    [Theory]
    [InlineData(1.0, "x/B1")]
    [InlineData(0.0, "x/C1")]
    public async Task If_FollowsOnlyTheBranchTaken(double condition, string expected)
    {
        const string f = "=IF(A1>0,x/B1,x/C1)";
        var div = Err("#DIV/0!");
        var (eval, _) = Fake(f, new Dictionary<string, EvalResult>
        {
            ["IF(A1>0,x/B1,x/C1)"] = div,
            ["A1>0"] = Value(condition == 1.0),
            ["x/B1"] = div,
            ["x/C1"] = div
        });
        var report = await ErrorOriginFinder.FindAsync(f, eval);
        Assert.Equal(new[] { expected }, report.Origins.Select(o => o.Expression));
        Assert.False(report.MayIncludeUntaken);
    }

    [Fact]
    public async Task If_WithAnArrayCondition_FollowsBoth_AndSaysSo()
    {
        const string f = "=IF(A1:A2>0,x/B1,x/C1)";
        var div = Err("#DIV/0!");
        var (eval, _) = Fake(f, new Dictionary<string, EvalResult>
        {
            ["IF(A1:A2>0,x/B1,x/C1)"] = Grid(div.Values[0, 0], 1.0),
            ["A1:A2>0"] = Grid(true, false),
            ["x/B1"] = div,
            ["x/C1"] = div
        });
        var report = await ErrorOriginFinder.FindAsync(f, eval);
        Assert.Equal(2, report.Origins.Count);
        Assert.True(report.MayIncludeUntaken);
    }

    [Fact]
    public async Task Choose_FollowsTheChosenOne()
    {
        const string f = "=CHOOSE(2,x/B1,x/C1,x/D1)";
        var div = Err("#DIV/0!");
        var (eval, _) = Fake(f, new Dictionary<string, EvalResult>
        {
            ["CHOOSE(2,x/B1,x/C1,x/D1)"] = div,
            ["x/B1"] = div,
            ["x/C1"] = div,
            ["x/D1"] = div
        });
        var report = await ErrorOriginFinder.FindAsync(f, eval);
        Assert.Equal(new[] { "x/C1" }, report.Origins.Select(o => o.Expression));
    }

    [Fact]
    public async Task Ifs_FollowsTheFirstTrueCondition()
    {
        const string f = "=IFS(A1=1,x/B1,A1=2,x/C1,TRUE,x/D1)";
        var div = Err("#DIV/0!");
        var (eval, _) = Fake(f, new Dictionary<string, EvalResult>
        {
            ["IFS(A1=1,x/B1,A1=2,x/C1,TRUE,x/D1)"] = div,
            ["A1=1"] = Value(false),
            ["A1=2"] = Value(true),
            ["x/B1"] = div,
            ["x/C1"] = div,
            ["x/D1"] = div
        });
        var report = await ErrorOriginFinder.FindAsync(f, eval);
        Assert.Equal(new[] { "x/C1" }, report.Origins.Select(o => o.Expression));
    }

    [Fact]
    public async Task Switch_FollowsTheMatchOrTheDefault()
    {
        const string f = "=SWITCH(A1,\"a\",x/B1,\"b\",x/C1,x/D1)";
        var div = Err("#DIV/0!");
        var values = new Dictionary<string, EvalResult>
        {
            ["SWITCH(A1,\"a\",x/B1,\"b\",x/C1,x/D1)"] = div,
            ["A1"] = Value("B"),
            ["x/B1"] = div,
            ["x/C1"] = div,
            ["x/D1"] = div
        };
        var (eval, _) = Fake(f, values);
        Assert.Equal(new[] { "x/C1" }, (await ErrorOriginFinder.FindAsync(f, eval)).Origins.Select(o => o.Expression));

        values["A1"] = Value("z");
        Assert.Equal(new[] { "x/D1" }, (await ErrorOriginFinder.FindAsync(f, eval)).Origins.Select(o => o.Expression));
    }

    [Fact]
    public async Task ACancelledSearch_StopsBeforeTheNextLevel()
    {
        const string f = "=ROUND(SUM(cost/qty)*2,1)";
        using var cancel = new CancellationTokenSource();
        var seen = 0;
        Func<int, int, Task<EvalResult>> eval = (_, _) =>
        {
            seen++;
            cancel.Cancel();
            return Task.FromResult(Err("#DIV/0!"));
        };
        var report = await ErrorOriginFinder.FindAsync(f, eval, cancel: cancel.Token);
        Assert.Equal(ErrorOriginFinder.Cancelled, report.Refusal);
        Assert.Equal(1, seen);
    }

    [Fact]
    public async Task NoError_NoOrigins()
    {
        const string f = "=SUM(A1:A3)";
        var (eval, seen) = Fake(f, new Dictionary<string, EvalResult>());
        var report = await ErrorOriginFinder.FindAsync(f, eval);
        Assert.Null(report.Error);
        Assert.Empty(report.Origins);
        Assert.Single(seen);
    }

    [Fact]
    public async Task ARefusedFormula_SaysWhy()
    {
        var report = await ErrorOriginFinder.FindAsync("=SUM(A1", (_, _) => Task.FromResult(Value(1.0)));
        Assert.NotNull(report.Refusal);
    }

    [Fact]
    public async Task TheCap_StopsAndSaysSo()
    {
        // A chain of 10 additions, every one an error: the cap stops part way.
        var f = "=" + string.Join("+", Enumerable.Range(1, 10).Select(i => $"A{i}"));
        var (eval, seen) = Fake(f, new Dictionary<string, EvalResult>());
        var all = new Func<int, int, Task<EvalResult>>((s, e) =>
        {
            seen.Add(f.Substring(s, e - s));
            return Task.FromResult(Err("#VALUE!"));
        });
        var report = await ErrorOriginFinder.FindAsync(f, all, cap: 5);
        Assert.True(report.Capped);
        Assert.True(seen.Count <= 5);
        Assert.NotEmpty(report.Origins);
    }
}

/// <summary>A bare reference to a workbook LAMBDA shows "function" (#21): which expressions are bare names.</summary>
public class BareNameTests
{
    [Theory]
    [InlineData("MYFN", "MYFN")]
    [InlineData(" lib.Fn ", "lib.Fn")]
    [InlineData("_x", "_x")]
    [InlineData("A1", null)]
    [InlineData("MYFN(A1)", null)]
    [InlineData("Sheet1!A1", null)]
    [InlineData("1", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void BareName_OnlyANameThatIsntACell(string? expression, string? expected)
    {
        Assert.Equal(expected, FormulaEvaluator.BareName(expression));
    }
}
