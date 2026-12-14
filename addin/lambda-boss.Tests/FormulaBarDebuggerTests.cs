using LambdaBoss.FormulaBar.Debugger;
using LambdaBoss.FormulaBar.Folds;

using Xunit;

namespace LambdaBoss.Tests;

public class FormulaBarDebuggerTests
{
    private const string Nested = "=BYROW(A1:C3,LAMBDA(r,SUM(SCAN(0,r,LAMBDA(a,b,a+b)))))";

    private static StepperState Counted(string formula, params int?[] counts)
    {
        var state = new StepperState();
        state.Update(formula);
        var folds = state.Folds.OrderBy(f => f.Depth).ToList();
        for (var i = 0; i < folds.Count && i < counts.Length; i++)
            state.SetCount(folds[i], counts[i]);
        return state;
    }

    private static Fold Outer(StepperState s) => s.Folds.Single(f => f.Depth == 0);
    private static Fold Inner(StepperState s) => s.Folds.Single(f => f.Depth == 1);

    // ------------------------------------------------------------ clamp and moves

    [Theory]
    [InlineData(0, 3, 1)]
    [InlineData(1, 3, 1)]
    [InlineData(3, 3, 3)]
    [InlineData(4, 3, 3)]
    [InlineData(5, 0, 1)]
    public void Clamp_KeepsKInOneToN(int k, int n, int expected) => Assert.Equal(expected, StepperState.Clamp(k, n));

    [Theory]
    [InlineData(2, "Previous", 1)]
    [InlineData(1, "Previous", 1)]
    [InlineData(2, "Next", 3)]
    [InlineData(5, "Next", 5)]
    [InlineData(3, "First", 1)]
    [InlineData(1, "Last", 5)]
    public void Moved_StaysWithinTheSteps(int k, string move, int expected) =>
        Assert.Equal(expected, StepperState.Moved(k, 5, (StepMove)Enum.Parse(typeof(StepMove), move)));

    [Fact]
    public void Moved_To_IsClamped() => Assert.Equal(5, StepperState.Moved(1, 5, StepMove.To, 99));

    // ------------------------------------------------------------ stepping

    [Fact]
    public void Step_BeforeCounting_DoesNothing()
    {
        var state = new StepperState();
        state.Update("=REDUCE(0,A1:A3,LAMBDA(acc,x,acc+x))");
        var fold = state.Folds.Single();
        Assert.Equal("…", state.Label(fold));
        Assert.Empty(state.Step(fold, StepMove.Next));
        Assert.Equal(1, state.K(fold));
        Assert.False(state.IsSteppable(fold));
    }

    [Fact]
    public void Step_MovesK_AndTheLabelShowsIt()
    {
        var state = Counted("=REDUCE(0,A1:A3,LAMBDA(acc,x,acc+x))", 3);
        var fold = state.Folds.Single();
        Assert.Equal("1 / 3", state.Label(fold));
        state.Step(fold, StepMove.Next);
        state.Step(fold, StepMove.Next);
        state.Step(fold, StepMove.Next);
        Assert.Equal(3, state.K(fold));
        Assert.Equal("3 / 3", state.Label(fold));
        state.Step(fold, StepMove.First);
        Assert.Equal(1, state.K(fold));
    }

    [Fact]
    public void UncountableFold_HasNoStepper_AndSaysWhy()
    {
        var state = new StepperState();
        state.Update("=MAP(A1:A3,B1:B2,LAMBDA(a,b,a*b))");
        var fold = state.Folds.Single();
        state.SetCount(fold, null, FoldStepper.ShapesDiffer);
        Assert.False(state.IsSteppable(fold));
        Assert.Equal("–", state.Label(fold));
        Assert.Equal(FoldStepper.ShapesDiffer, state.Refusal(fold));
    }

    [Fact]
    public void EmptyArray_HasNoSteps()
    {
        var state = Counted("=MAP(A1:A3,LAMBDA(v,v))", 0);
        var fold = state.Folds.Single();
        Assert.False(state.IsSteppable(fold));
        Assert.NotNull(state.Refusal(fold));
    }

    // ------------------------------------------------------------ nesting (#10)

    [Fact]
    public void SteppingTheOuter_UncountsTheInner()
    {
        var state = Counted(Nested, 3, 3);
        var outer = Outer(state);
        var inner = Inner(state);
        Assert.True(state.IsSteppable(inner));

        var stale = state.Step(outer, StepMove.Next);

        Assert.Same(inner, Assert.Single(stale));
        Assert.False(state.IsCounted(inner));
        Assert.False(state.IsSteppable(inner));
        Assert.True(state.IsSteppable(outer));
    }

    [Fact]
    public void SteppingTheInner_LeavesTheOuterCounted()
    {
        var state = Counted(Nested, 3, 3);
        Assert.Empty(state.Step(Inner(state), StepMove.Last));
        Assert.True(state.IsCounted(Outer(state)));
        Assert.Equal(3, state.K(Inner(state)));
    }

    [Fact]
    public void Recounting_ClampsTheInnersK()
    {
        var state = Counted(Nested, 3, 6);
        var inner = Inner(state);
        state.Step(inner, StepMove.Last);
        Assert.Equal(6, state.K(inner));

        state.Step(Outer(state), StepMove.Next); // the next row has fewer elements
        state.SetCount(inner, 2);

        Assert.Equal(2, state.K(inner));
        Assert.Equal("2 / 2", state.Label(inner));
    }

    [Fact]
    public void Inner_NeedsItsOuterSteppable()
    {
        var state = new StepperState();
        state.Update(Nested);
        state.SetCount(Inner(state), 3);
        Assert.False(state.IsSteppable(Inner(state))); // the outer isn't counted
    }

    // ------------------------------------------------------------ contexts

    [Fact]
    public void ContextFor_HasTheChainAtTheChosenSteps()
    {
        var state = Counted(Nested, 3, 3);
        state.Step(Outer(state), StepMove.Next);
        state.SetCount(Inner(state), 3);
        state.Step(Inner(state), StepMove.Last);

        var ctx = state.ContextFor(Inner(state), "Sheet1", "D1", "Book1");

        Assert.Equal(Nested, ctx.Formula);
        Assert.Equal("Sheet1", ctx.SheetName);
        Assert.Equal("D1", ctx.SourceAddress);
        Assert.Equal("Book1", ctx.WorkbookName);
        Assert.Equal(new[] { 2, 3 }, ctx.Steps.Select(s => s.K));
        Assert.Same(Outer(state), ctx.Steps[0].Fold);
        Assert.Same(Inner(state), ctx.Innermost);
    }

    [Fact]
    public void ContextForSpan_InTheInnerBody_IsTheInnersChain()
    {
        var state = Counted(Nested, 3, 3);
        var at = Nested.IndexOf("a+b", StringComparison.Ordinal);
        var ctx = state.ContextForSpan(Nested, at, at + 3, "Sheet1", null, null);
        Assert.NotNull(ctx);
        Assert.Same(Inner(state), ctx!.Innermost);
        Assert.Equal(2, ctx.Steps.Count);
    }

    [Fact]
    public void ContextForSpan_InTheOuterBody_IsTheOuterOnly()
    {
        var state = Counted(Nested, 3, 3);
        var at = Nested.IndexOf("SUM(", StringComparison.Ordinal);
        var ctx = state.ContextForSpan(Nested, at, at, "Sheet1", null, null);
        Assert.Same(Outer(state), Assert.Single(ctx!.Steps).Fold);
    }

    [Fact]
    public void ContextForSpan_InnerNotCounted_FallsBackToTheOuter()
    {
        var state = Counted(Nested, 3);
        var at = Nested.IndexOf("a+b", StringComparison.Ordinal);
        var ctx = state.ContextForSpan(Nested, at, at + 3, "Sheet1", null, null);
        Assert.Same(Outer(state), ctx!.Innermost);
    }

    [Fact]
    public void ContextForSpan_OutsideEveryBody_OrOtherText_IsNull()
    {
        var state = Counted(Nested, 3, 3);
        var at = Nested.IndexOf("A1:C3", StringComparison.Ordinal);
        Assert.Null(state.ContextForSpan(Nested, at, at + 5, "Sheet1", null, null));
        Assert.Null(state.ContextForSpan(Nested + " ", Nested.IndexOf("a+b", StringComparison.Ordinal), Nested.IndexOf("a+b", StringComparison.Ordinal), "Sheet1", null, null));
    }

    [Fact]
    public void ContextForSpan_ASpanCrossingTheBody_IsNotStepped()
    {
        const string formula = "=REDUCE(0,A1:A3,LAMBDA(acc,x,acc+x))";
        var state = Counted(formula, 3);
        Assert.Null(state.ContextForSpan(formula, formula.IndexOf("x,acc", StringComparison.Ordinal), formula.Length - 2, "S", null, null));
    }

    // ------------------------------------------------------------ the fold at the caret

    [Fact]
    public void FoldAt_InnermostBody_ThenParameters()
    {
        var state = Counted(Nested, 3, 3);
        Assert.Same(Inner(state), state.FoldAt(Nested.IndexOf("a+b", StringComparison.Ordinal)));
        Assert.Same(Outer(state), state.FoldAt(Nested.IndexOf("SUM", StringComparison.Ordinal)));
        Assert.Same(Outer(state), state.FoldAt(Nested.IndexOf("(r,", StringComparison.Ordinal) + 1)); // on r
        Assert.Null(state.FoldAt(Nested.IndexOf("A1", StringComparison.Ordinal)));
    }

    [Fact]
    public void StepperOffset_IsAfterTheLastParameter()
    {
        const string formula = "=REDUCE(0,A1:A3,LAMBDA(acc, x, acc+x))";
        var state = Counted(formula, 3);
        var at = StepperState.StepperOffset(state.Folds.Single());
        Assert.Equal(formula.IndexOf("x, acc", StringComparison.Ordinal) + 1, at);
    }

    // ------------------------------------------------------------ steps across edits

    [Fact]
    public void Update_KeepsStepsOfFoldsStillThere_AndForgetsCounts()
    {
        const string before = "=REDUCE(0,A1:A3,LAMBDA(acc,x,acc+x))";
        var state = Counted(before, 3);
        state.Step(state.Folds.Single(), StepMove.Last);

        Assert.True(state.Update("=REDUCE(0,A1:A3,LAMBDA(acc,x,acc*x))"));

        var fold = state.Folds.Single();
        Assert.Equal(3, state.K(fold));
        Assert.False(state.IsCounted(fold));
        Assert.False(state.Update("=REDUCE(0,A1:A3,LAMBDA(acc,x,acc*x))"));
    }

    [Fact]
    public void Update_TextElsewhere_KeepsTheCountStale_AndSteppable()
    {
        var state = Counted("=LET(t,A1:A3,REDUCE(0,t,LAMBDA(acc,x,acc+x)))", 3);
        state.Step(state.Folds.Single(), StepMove.Next);

        state.Update("=LET(t,A1:A4,REDUCE(0,t,LAMBDA(acc,x,acc+x)))");

        var fold = state.Folds.Single();
        Assert.True(state.IsCounted(fold));
        Assert.True(state.NeedsCount(fold));
        Assert.True(state.IsSteppable(fold));
        Assert.Equal("2 / 3", state.Label(fold));
        state.SetCount(fold, 4);
        Assert.False(state.NeedsCount(fold));
    }

    [Fact]
    public void Update_OuterCallChanged_UncountsTheInner()
    {
        var state = Counted(Nested, 3, 3);
        state.Update(Nested.Replace("A1:C3", "A1:C4"));
        Assert.False(state.IsCounted(Outer(state)));
        Assert.False(state.IsCounted(Inner(state)));
    }

    [Fact]
    public void Update_InnerBodyChanged_UncountsItAndItsOuter()
    {
        var state = Counted(Nested, 3, 3);
        state.Update(Nested.Replace("a+b", "a*b"));
        // The inner's text is inside the outer's call, so both changed.
        Assert.False(state.IsCounted(Inner(state)));
        Assert.False(state.IsCounted(Outer(state)));
    }

    [Fact]
    public void MarkStale_KeepsCountsButAsksForThemAgain()
    {
        var state = Counted(Nested, 3, 3);
        state.MarkStale();
        Assert.True(state.NeedsCount(Outer(state)));
        Assert.True(state.IsSteppable(Inner(state)));
    }

    [Fact]
    public void SetCount_MadeAtAnOldOuterStep_IsDropped()
    {
        var state = Counted(Nested, 3, 3);
        var inner = Inner(state);
        var at = state.OuterSteps(inner);
        Assert.Equal(new[] { 1 }, at);

        state.Step(Outer(state), StepMove.Next); // the count in flight was made at step 1
        Assert.False(state.SetCount(inner, 6, null, at));
        Assert.False(state.IsCounted(inner));

        Assert.True(state.SetCount(inner, 2, null, state.OuterSteps(inner)));
        Assert.Equal("1 / 2", state.Label(inner));
    }

    [Fact]
    public void Update_AFoldRemovedAndTypedAgain_StartsAtOne()
    {
        const string formula = "=REDUCE(0,A1:A3,LAMBDA(acc,x,acc+x))";
        var state = Counted(formula, 3);
        state.Step(state.Folds.Single(), StepMove.Last);
        state.Update("=SUM(A1:A3)");
        state.Update(formula);
        Assert.Equal(1, state.K(state.Folds.Single()));
    }

    [Fact]
    public void Clear_ForgetsEverything()
    {
        var state = Counted(Nested, 3, 3);
        state.Clear();
        Assert.Empty(state.Folds);
        Assert.Equal("", state.Formula);
    }

    // ------------------------------------------------------------ variables in scope

    [Fact]
    public void Variables_InALambdaBody_AreItsParametersAndTheLetNames()
    {
        const string formula = "=LET(t,A1:A3,REDUCE(0,t,LAMBDA(acc,x,acc+x)))";
        var at = ScopeVariables.At(formula, formula.IndexOf("acc+x", StringComparison.Ordinal) + 1);
        Assert.Equal(new[] { "x", "acc", "t" }, at.Names.Select(n => n.Name));
        Assert.Equal(new[] { true, true, false }, at.Names.Select(n => n.IsParameter));
        Assert.Equal("acc+x", formula.Substring(at.Scope!.Value.Start, at.Scope.Value.Length));
    }

    [Fact]
    public void Variables_InALetValue_SeeOnlyTheNamesBeforeIt()
    {
        const string formula = "=LET(a,1,b,a+1,c,b*2,c)";
        var at = ScopeVariables.At(formula, formula.IndexOf("b*2", StringComparison.Ordinal));
        Assert.Equal(new[] { "b", "a" }, at.Names.Select(n => n.Name));
    }

    [Fact]
    public void Variables_InnerNameHidesOuter()
    {
        const string formula = "=LET(x,1,MAP(A1:A3,LAMBDA(x,x*2)))";
        var at = ScopeVariables.At(formula, formula.IndexOf("x*2", StringComparison.Ordinal));
        var x = Assert.Single(at.Names);
        Assert.True(x.IsParameter);
    }

    [Fact]
    public void Variables_OutsideAnyScope_OrUnparsed_AreNone()
    {
        Assert.Empty(ScopeVariables.At("=SUM(A1:A3)", 3).Names);
        Assert.Null(ScopeVariables.At("=SUM(A1:A3)", 3).Scope);
        Assert.Empty(ScopeVariables.At("=LET(a,1,", 8).Names);
        Assert.Empty(ScopeVariables.At("", 0).Names);
    }

    [Fact]
    public void Variables_AreCapped()
    {
        var bindings = string.Join(",", Enumerable.Range(1, 25).Select(i => $"v{i},{i}"));
        var formula = $"=LET({bindings},v1)";
        var at = ScopeVariables.At(formula, formula.Length - 2);
        Assert.Equal(ScopeVariables.MaxNames, at.Names.Count);
        Assert.Equal("v25", at.Names[0].Name);
    }
}
