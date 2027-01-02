using LambdaBoss.FormulaBar.Evaluation;
using LambdaBoss.FormulaBar.Folds;

using Xunit;

namespace LambdaBoss.Tests;

/// <summary>
///     The fold stepper's formula text. Expected values in comments assume A1:C2 = {1,2,3;4,5,6}
///     and A1:A3 = 1, 2, 3, B1:B3 = 10, 20, 30; the lead proves them in real Excel.
/// </summary>
public class FoldStepperTests
{
    private const string Sheet = "Sheet1";

    private static Fold Only(string formula) => Assert.Single(FoldFinder.Find(formula));

    private static FoldContext Ctx(string formula, params (Fold Fold, int K)[] steps) =>
        new(formula, Sheet, steps.Select(s => new FoldStep(s.Fold, s.K)).ToList());

    private static string AtStep(string formula, string selected, params (Fold Fold, int K)[] steps)
    {
        var start = formula.IndexOf(selected, StringComparison.Ordinal);
        Assert.True(start >= 0);
        var sub = FoldStepper.BuildAtStep(formula, start, start + selected.Length, Ctx(formula, steps));
        Assert.Null(sub.Refusal);
        return sub.Formula!;
    }

    private static string Ok(SubExpression sub)
    {
        Assert.Null(sub.Refusal);
        return sub.Formula!;
    }

    /// <summary>Element k of <paramref name="arr" />, row-major, by INDEX on the argument (a reference for a range).</summary>
    private static string E(string arr, int k) =>
        $"LET(_fbA,{arr},INDEX(_fbA,INT({k - 1}/COLUMNS(_fbA))+1,MOD({k - 1},COLUMNS(_fbA))+1))";

    /// <summary>The accumulator going into step k: the fold replayed over elements 1..k-1.</summary>
    private static string Acc(string init, string arr, string fn, int k) =>
        $"LET(_fbA,{arr},_fbC,COLUMNS(_fbA),_fbFn,{fn},REDUCE({init},SEQUENCE({k - 1}),LAMBDA(_fbAcc,_fbI,"
        + "_fbFn(_fbAcc,INDEX(_fbA,INT((_fbI-1)/_fbC)+1,MOD(_fbI-1,_fbC)+1)))))";

    // ------------------------------------------------------------ bindings per kind

    [Fact]
    public void Reduce_StepOne_BindsTheInitialValue()
    {
        var fold = Only("=REDUCE(0,A1:A3,LAMBDA(acc,x,acc+x))");
        var b = FoldStepper.BindingsAt(fold, 1);
        Assert.Equal(new[] { "0", "LET(_fbA,A1:A3,INDEX(_fbA,INT(0/COLUMNS(_fbA))+1,MOD(0,COLUMNS(_fbA))+1))" },
            b.Select(p => p.Text));
        Assert.Equal(new[] { "acc", "x" }, b.Select(p => p.Parameter.Name));
    }

    [Fact]
    public void Reduce_StepK_FoldsTheFirstKMinusOne()
    {
        var fold = Only("=REDUCE(0,A1:A3,LAMBDA(acc,x,acc+x))");
        Assert.Equal(
            new[]
            {
                "LET(_fbA,A1:A3,_fbC,COLUMNS(_fbA),_fbFn,LAMBDA(acc,x,acc+x),REDUCE(0,SEQUENCE(2),"
                + "LAMBDA(_fbAcc,_fbI,_fbFn(_fbAcc,INDEX(_fbA,INT((_fbI-1)/_fbC)+1,MOD(_fbI-1,_fbC)+1)))))",
                "LET(_fbA,A1:A3,INDEX(_fbA,INT(2/COLUMNS(_fbA))+1,MOD(2,COLUMNS(_fbA))+1))"
            },
            FoldStepper.BindingsAt(fold, 3).Select(p => p.Text));
    }

    [Fact]
    public void Scan_BindsLikeReduce()
    {
        var fold = Only("=SCAN(\"\",A1:A3,LAMBDA(s,c,s&c))");
        Assert.Equal(new[] { Acc("\"\"", "A1:A3", "LAMBDA(s,c,s&c)", 2), E("A1:A3", 2) },
            FoldStepper.BindingsAt(fold, 2).Select(p => p.Text));
    }

    [Fact]
    public void Reduce_OmittedInitial_StaysOmitted()
    {
        var fold = Only("=REDUCE(,A1:A3,LAMBDA(a,x,a+x))");
        Assert.Equal("", FoldStepper.BindingsAt(fold, 1)[0].Text);
        Assert.Equal(Acc("", "A1:A3", "LAMBDA(a,x,a+x)", 2), FoldStepper.BindingsAt(fold, 2)[0].Text);
    }

    [Fact]
    public void Reduce_OmittedInitial_BindsAnOmittedLetValue()
    {
        const string formula = "=REDUCE(,{\"a\";\"b\"},LAMBDA(a,x,a&x))";
        // LET(a,,…) is accepted (VM, 14 Dec): a & "a" = "a", as the fold's own step 1
        Assert.Equal("=LET(a,,x," + E("{\"a\";\"b\"}", 1) + ",a&x)", AtStep(formula, "a&x", (Only(formula), 1)));
    }

    [Fact]
    public void Map_BindsEachParameterToItsArraysElement()
    {
        var fold = Only("=MAP(A1:A3,B1:B3,LAMBDA(a,b,a*b))");
        Assert.Equal(new[] { E("A1:A3", 2), E("B1:B3", 2) }, FoldStepper.BindingsAt(fold, 2).Select(p => p.Text));
    }

    [Fact]
    public void ByRow_And_ByCol_BindTheRowOrColumn()
    {
        // INDEX keeps a range's row a reference (CHOOSEROWS would make it values).
        Assert.Equal("INDEX(A1:C2,2,0)", FoldStepper.BindingsAt(Only("=BYROW(A1:C2,LAMBDA(r,SUM(r)))"), 2)[0].Text);
        Assert.Equal("INDEX(A1:C2,0,3)", FoldStepper.BindingsAt(Only("=BYCOL(A1:C2,LAMBDA(c,SUM(c)))"), 3)[0].Text);
    }

    [Fact]
    public void MakeArray_BindsRowAndColumnFromK()
    {
        var fold = Only("=MAKEARRAY(2,3,LAMBDA(r,c,r*10+c))");
        // k = 5 of a 2×3: row 2, column 2.
        Assert.Equal(new[] { "INT(4/(3))+1", "MOD(4,3)+1" }, FoldStepper.BindingsAt(fold, 5).Select(p => p.Text));
    }

    [Fact]
    public void StepZero_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            FoldStepper.BindingsAt(Only("=MAP(A1:A3,LAMBDA(v,v))"), 0));
    }

    [Theory]
    [InlineData("=REDUCE(0,A1:A3,LAMBDA(a,x,a+x))", "ROWS(TOCOL(A1:A3))")]
    [InlineData("=SCAN(0,A1:C2,LAMBDA(a,x,a+x))", "ROWS(TOCOL(A1:C2))")]
    [InlineData("=MAP(A1:A3,LAMBDA(a,a))", "ROWS(TOCOL(A1:A3))")]
    [InlineData("=MAP(A1:A3,B1:B3,LAMBDA(a,b,a*b))",
        "LET(_fbA1,A1:A3,_fbA2,B1:B3,IF(AND(ROWS(_fbA2)=ROWS(_fbA1),COLUMNS(_fbA2)=COLUMNS(_fbA1)),ROWS(_fbA1)*COLUMNS(_fbA1),NA()))")]
    [InlineData("=BYROW(A1:C2,LAMBDA(r,SUM(r)))", "ROWS(A1:C2)")]
    [InlineData("=BYCOL(A1:C2,LAMBDA(c,SUM(c)))", "COLUMNS(A1:C2)")]
    [InlineData("=MAKEARRAY(2,3,LAMBDA(r,c,r*c))", "(2)*(3)")]
    public void CountExpression_PerKind(string formula, string expected)
    {
        Assert.Equal(expected, FoldStepper.CountExpression(Only(formula)));
    }

    // ------------------------------------------------------------ evaluable formulas at a step

    [Fact]
    public void Reduce_BodyAtStep3()
    {
        const string formula = "=REDUCE(0,A1:A3,LAMBDA(acc,x,acc+x))";
        // acc = 1+2 = 3, x = 3: 6
        Assert.Equal(
            "=LET(acc,LET(_fbA,Sheet1!A1:A3,_fbC,COLUMNS(_fbA),_fbFn,LAMBDA(acc,x,acc+x),REDUCE(0,SEQUENCE(2),"
            + "LAMBDA(_fbAcc,_fbI,_fbFn(_fbAcc,INDEX(_fbA,INT((_fbI-1)/_fbC)+1,MOD(_fbI-1,_fbC)+1))))),"
            + "x,LET(_fbA,Sheet1!A1:A3,INDEX(_fbA,INT(2/COLUMNS(_fbA))+1,MOD(2,COLUMNS(_fbA))+1)),acc+x)",
            AtStep(formula, "acc+x", (Only(formula), 3)));
        // Step 1: 0 + 1 = 1
        Assert.Equal("=LET(acc,0,x," + E("Sheet1!A1:A3", 1) + ",acc+x)",
            AtStep(formula, "acc+x", (Only(formula), 1)));
    }

    [Fact]
    public void PartOfTheBody_TakesOnlyTheParametersItReads()
    {
        const string formula = "=REDUCE(0,A1:A3,LAMBDA(acc,x,acc+x*2))";
        // x = 2: 4
        Assert.Equal("=LET(x," + E("Sheet1!A1:A3", 2) + ",x*2)", AtStep(formula, "x*2", (Only(formula), 2)));
    }

    [Fact]
    public void Map_BodyAtStep2()
    {
        const string formula = "=MAP(A1:A3,B1:B3,LAMBDA(a,b,a*b))";
        // 2 * 20 = 40
        Assert.Equal("=LET(a," + E("Sheet1!A1:A3", 2) + ",b," + E("Sheet1!B1:B3", 2) + ",a*b)",
            AtStep(formula, "a*b", (Only(formula), 2)));
    }

    [Fact]
    public void ByCol_BodyAtStep2()
    {
        const string formula = "=BYCOL(A1:C2,LAMBDA(c,SUM(c)))";
        // 2 + 5 = 7
        Assert.Equal("=LET(c,INDEX(Sheet1!A1:C2,0,2),SUM(c))", AtStep(formula, "SUM(c)", (Only(formula), 2)));
    }

    [Fact]
    public void MakeArray_BodyAtStep5()
    {
        const string formula = "=MAKEARRAY(2,3,LAMBDA(r,c,r*10+c))";
        // r = 2, c = 2: 22
        Assert.Equal("=LET(r,INT(4/(3))+1,c,MOD(4,3)+1,r*10+c)", AtStep(formula, "r*10+c", (Only(formula), 5)));
    }

    [Fact]
    public void LetNamesInTheArguments_ResolveThroughTheScope()
    {
        const string formula = "=LET(d,A1:A3,REDUCE(10,d,LAMBDA(a,x,a+x)))";
        // a = 10+1 = 11, x = 2: 13
        Assert.Equal(
            "=LET(d,Sheet1!A1:A3,a," + Acc("10", "d", "LAMBDA(a,x,a+x)", 2) + ",x," + E("d", 2) + ",a+x)",
            AtStep(formula, "a+x", (Only(formula), 2)));
    }

    [Fact]
    public void LetBoundLambda_Steps()
    {
        const string formula = "=LET(d,A1:A3,f,LAMBDA(a,x,a+x),REDUCE(10,d,f))";
        // 13, as inline
        Assert.Equal(
            "=LET(d,Sheet1!A1:A3,a," + Acc("10", "d", "LAMBDA(a,x,a+x)", 2) + ",x," + E("d", 2) + ",a+x)",
            AtStep(formula, "a+x", (Only(formula), 2)));
    }

    [Fact]
    public void NestedFolds_BindTheOuterFirst_AndTheInnerArgumentsReadIt()
    {
        const string formula = "=BYROW(A1:C2,LAMBDA(r,SUM(SCAN(0,r,LAMBDA(a,x,a+x)))))";
        var folds = FoldFinder.Find(formula);
        // Row 2 = 4,5,6; step 3: a = 4+5 = 9, x = 6: 15
        Assert.Equal(
            "=LET(r,INDEX(Sheet1!A1:C2,2,0),a," + Acc("0", "r", "LAMBDA(a,x,a+x)", 3) + ",x," + E("r", 3) + ",a+x)",
            AtStep(formula, "a+x", (folds[0], 2), (folds[1], 3)));
    }

    [Fact]
    public void NestedFolds_InnerReusingTheOuterName_GetsItsOwnValue()
    {
        const string formula = "=BYROW(A1:C2,LAMBDA(x,SUM(SCAN(0,x,LAMBDA(a,x,a+x)))))";
        var folds = FoldFinder.Find(formula);
        // The inner x's LET opens after a, so its INDEX reads the row: 9 + 6 = 15
        Assert.Equal(
            "=LET(x,INDEX(Sheet1!A1:C2,2,0),a," + Acc("0", "x", "LAMBDA(a,x,a+x)", 3) + ",LET(x," + E("x", 3) + ",a+x))",
            AtStep(formula, "a+x", (folds[0], 2), (folds[1], 3)));
    }

    [Fact]
    public void NestedFold_WithoutItsOuterStep_IsRefusedNamingTheParameter()
    {
        const string formula = "=BYROW(A1:C2,LAMBDA(r,SUM(SCAN(0,r,LAMBDA(a,x,a+x)))))";
        var folds = FoldFinder.Find(formula);
        var start = formula.IndexOf("a+x", StringComparison.Ordinal);
        var sub = FoldStepper.BuildAtStep(formula, start, start + 3, Ctx(formula, (folds[1], 3)));
        Assert.Contains("`r`", sub.Refusal ?? "");
    }

    [Fact]
    public void FoldThatCantStep_IsRefused()
    {
        const string formula = "=LET(acc,A1:A3,REDUCE(0,acc,LAMBDA(acc,x,acc+x)))";
        var start = formula.IndexOf("acc+x", StringComparison.Ordinal);
        Assert.NotNull(FoldStepper.BuildAtStep(formula, start, start + 5, Ctx(formula, (Only(formula), 2))).Refusal);
    }

    [Fact]
    public void ExtraBindings_ByName_ForTheEvaluatorsOtherEntryPoint()
    {
        const string formula = "=BYROW(A1:C2,LAMBDA(r,SUM(SCAN(0,r,LAMBDA(a,x,a+x)))))";
        var folds = FoldFinder.Find(formula);
        var map = FoldStepper.ExtraBindings(Ctx(formula, (folds[0], 2), (folds[1], 3)));
        Assert.Equal("INDEX(A1:C2,2,0)", map["r"]);
        Assert.Equal(E("r", 3), map["X"]);
    }

    [Fact]
    public void ContextAt_KeepsAncestorsSteps_AndDropsOthers()
    {
        const string formula = "=BYROW(A1:C2,LAMBDA(r,SUM(SCAN(0,r,LAMBDA(a,x,a+x)))))+MAP(A1:A3,LAMBDA(v,v))";
        var folds = FoldFinder.Find(formula);
        var map = folds.Single(f => f.Kind == FoldKind.Map);
        var ctx = Ctx(formula, (map, 2)).At(folds[1], 4);
        Assert.Equal(new[] { (folds[0], 1), (folds[1], 4) }, ctx.Steps.Select(s => (s.Fold, s.K)));
        Assert.Equal(new[] { (folds[0], 2), (folds[1], 4) },
            ctx.At(folds[0], 2).At(folds[1], 4).Steps.Select(s => (s.Fold, s.K)));
    }

    // ------------------------------------------------------------ count

    [Fact]
    public void BuildCount_IsQualified()
    {
        const string formula = "=REDUCE(0,A1:A3,LAMBDA(a,x,a+x))";
        // 3
        Assert.Equal("=ROWS(TOCOL(Sheet1!A1:A3))", Ok(FoldStepper.BuildCount(Only(formula), Ctx(formula))));
    }

    [Fact]
    public void BuildCount_OfANestedFold_BindsTheOuterStep()
    {
        const string formula = "=BYROW(A1:C2,LAMBDA(r,SUM(SCAN(0,r,LAMBDA(a,x,a+x)))))";
        var folds = FoldFinder.Find(formula);
        // 3
        Assert.Equal("=LET(r,INDEX(Sheet1!A1:C2,2,0),ROWS(TOCOL(r)))",
            Ok(FoldStepper.BuildCount(folds[1], Ctx(formula, (folds[0], 2), (folds[1], 5)))));
    }

    // ------------------------------------------------------------ steps table

    [Fact]
    public void StepsTable_Reduce_ScansTheArgument_WithAReplayFallback()
    {
        var fold = Only("=REDUCE(0,A1:A3,LAMBDA(acc,x,acc+x))");
        var table = FoldStepper.StepsTableExpression(fold);
        // {0,1,1; 1,2,3; 3,3,6}
        Assert.StartsWith("LET(_fbCell," + FoldStepper.CellFn + ",_fbFn,LAMBDA(acc,x,acc+x),_fbArr,A1:A3,", table);
        // SCAN over the argument itself (cells stay references), not over TOCOL of it.
        Assert.Contains("_fbScan,IF(_fbOne,TAKE(TOCOL(SCAN(0,_fbArr,_fbFn)),_fbN),0)", table);
        Assert.Contains("_fbRun,LAMBDA(_fbJ,REDUCE(0,SEQUENCE(_fbJ),LAMBDA(_fbAcc,_fbI,_fbFn(_fbAcc,_fbAt(_fbI)))))", table);
        // Any step's value that's an array or an error sends the table down the replay path (B1).
        Assert.Contains("_fbOne,IF(ROWS(_fbFirst)*COLUMNS(_fbFirst)=1,NOT(ISERROR(REDUCE(0,SEQUENCE(_fbN)", table);
        Assert.Equal(new[] { "acc", "x", "result" }, FoldStepper.StepsHeaders(fold));

        // Shape: the LET ends in IF(fast?, HSTACK(…), MAKEARRAY(…)).
        var root = (FunctionCallNode)FormulaParser.Parse(table).Root;
        var choice = (FunctionCallNode)root.Arguments[root.Arguments.Count - 1];
        Assert.Equal("IF", choice.Name);
        Assert.Equal(3, choice.Arguments.Count);
        Assert.Equal("HSTACK", ((FunctionCallNode)choice.Arguments[1]).Name);
        var slow = (FunctionCallNode)choice.Arguments[2];
        Assert.Equal("MAKEARRAY", slow.Name);
        Assert.Equal("IF(_fbK=1,0,_fbRun(_fbK-1)),_fbAt(_fbK),_fbRun(_fbK)",
            ((FunctionCallNode)((FunctionCallNode)((FunctionCallNode)slow.Arguments[2]).Arguments[2]).Arguments[0])
            .Arguments.Skip(1).Select(a => a.ToFormula()).Aggregate((a, b) => a + "," + b));
    }

    [Fact]
    public void StepsTable_OmittedInitial_ShowsEmptyText_AndScansOmitted()
    {
        var table = FoldStepper.StepsTableExpression(Only("=REDUCE(,A1:A3,LAMBDA(a,x,VSTACK(a,x)))"));
        Assert.Contains("SCAN(,_fbArr,_fbFn)", table);
        Assert.Contains("REDUCE(,SEQUENCE(_fbJ)", table);
        Assert.Contains("_fbFirst,VSTACK(\"\")", table);
    }

    [Fact]
    public void StepsTable_Map()
    {
        var fold = Only("=MAP(A1:A3,LAMBDA(v,v*2))");
        // {1,2; 2,4; 3,6}
        Assert.Equal(
            "LET(_fbCell," + FoldStepper.CellFn + ",_fbFn,LAMBDA(v,v*2),_fbA1,A1:A3,_fbC,COLUMNS(_fbA1),"
            + "_fbN,MIN(ROWS(TOCOL(_fbA1)),1000),"
            + "MAKEARRAY(_fbN,2,LAMBDA(_fbK,_fbCol,_fbCell(CHOOSE(_fbCol,INDEX(_fbA1,INT((_fbK-1)/_fbC)+1,MOD(_fbK-1,_fbC)+1),"
            + "_fbFn(INDEX(_fbA1,INT((_fbK-1)/_fbC)+1,MOD(_fbK-1,_fbC)+1)))))))",
            FoldStepper.StepsTableExpression(fold));
    }

    [Fact]
    public void StepsTable_MapOverSeveralArrays_ChecksTheirShapes()
    {
        var table = FoldStepper.StepsTableExpression(Only("=MAP(A1:A3,B1:B3,LAMBDA(a,b,a*b))"));
        Assert.Contains(
            "_fbN,MIN(IF(AND(ROWS(_fbA2)=ROWS(_fbA1),COLUMNS(_fbA2)=COLUMNS(_fbA1)),ROWS(_fbA1)*COLUMNS(_fbA1),NA()),1000)",
            table);
    }

    [Fact]
    public void StepsTable_ByRow_ShowsTheRowAsText()
    {
        var fold = Only("=BYROW(A1:C2,LAMBDA(r,SUM(r)))");
        // {"1, 2, 3",6; "4, 5, 6",15}
        Assert.Equal(
            "LET(_fbCell," + FoldStepper.CellFn + ",_fbFn,LAMBDA(r,SUM(r)),_fbA1,A1:C2,"
            + "_fbN,MIN(ROWS(_fbA1),1000),"
            + "MAKEARRAY(_fbN,2,LAMBDA(_fbK,_fbCol,_fbCell(CHOOSE(_fbCol,INDEX(_fbA1,_fbK,0),_fbFn(INDEX(_fbA1,_fbK,0)))))))",
            FoldStepper.StepsTableExpression(fold));
    }

    [Fact]
    public void StepsTable_MakeArray()
    {
        var fold = Only("=MAKEARRAY(2,3,LAMBDA(r,c,r*10+c))");
        Assert.Equal(new[] { "r", "c", "result" }, FoldStepper.StepsHeaders(fold));
        Assert.Contains("INT((_fbK-1)/_fbCols)+1,MOD(_fbK-1,_fbCols)+1,_fbFn(INT((_fbK-1)/_fbCols)+1,MOD(_fbK-1,_fbCols)+1)",
            FoldStepper.StepsTableExpression(fold));
    }

    [Theory]
    [InlineData("=REDUCE(0,A1:A3,LAMBDA(acc,x,acc+x))")]
    [InlineData("=REDUCE(,A1:A3,LAMBDA(acc,x,VSTACK(acc,x)))")]
    [InlineData("=SCAN(0,A1:C2,LAMBDA(acc,x,acc+x))")]
    [InlineData("=MAP(A1:A3,B1:B3,LAMBDA(a,b,a*b))")]
    [InlineData("=BYROW(A1:C2,LAMBDA(r,SUM(r)))")]
    [InlineData("=BYCOL(A1:C2,LAMBDA(c,SUM(c)))")]
    [InlineData("=MAKEARRAY(2,3,LAMBDA(r,c,r*10+c))")]
    [InlineData("=LET(d,A1:A3,f,LAMBDA(a,x,a+x),REDUCE(10,d,f))")]
    public void StepsTable_And_Breakpoints_BuildForEveryKind(string formula)
    {
        var fold = Only(formula);
        var ctx = Ctx(formula);
        var steps = Ok(FoldStepper.BuildSteps(fold, ctx));
        Assert.StartsWith("=", steps);
        Assert.DoesNotContain("Sheet1!_fb", steps);
        Ok(FoldStepper.BuildFirstStepWhere(fold, StepCondition.Error, ctx));
        Ok(FoldStepper.BuildFirstStepWhere(fold, StepCondition.Where(FoldStepper.ResultName + ">2"), ctx));
        Ok(FoldStepper.BuildCount(fold, ctx));
    }

    [Fact]
    public void StepsTable_OfANestedFold_IsInTheOuterStep()
    {
        const string formula = "=BYROW(A1:C2,LAMBDA(r,SUM(SCAN(0,r,LAMBDA(a,x,a+x)))))";
        var folds = FoldFinder.Find(formula);
        var steps = Ok(FoldStepper.BuildSteps(folds[1], Ctx(formula, (folds[0], 2))));
        // Row 2's scan: {0,4,4; 4,5,9; 9,6,15}
        Assert.StartsWith("=LET(r,INDEX(Sheet1!A1:C2,2,0),LET(_fbCell,", steps);
        Assert.Contains("_fbArr,r,", steps);
    }

    [Fact]
    public void FirstStepWhere_BindsTheParametersAndResult()
    {
        var fold = Only("=REDUCE(0,A1:A3,LAMBDA(acc,x,acc+x))");
        // acc column is 0, 1, 3: the first step with acc>2 is 3
        Assert.Equal(
            "LET(_fbT," + FoldStepper.StepsTableExpression(fold)
                        + ",XMATCH(TRUE,MAP(SEQUENCE(ROWS(_fbT)),LAMBDA(_fbK,LET(acc,INDEX(_fbT,_fbK,1),x,INDEX(_fbT,_fbK,2),"
                        + "result,INDEX(_fbT,_fbK,3),IFERROR(AND(acc>2),FALSE))))))",
            FoldStepper.FirstStepWhereExpression(fold, StepCondition.Where("acc>2")));
        Assert.Equal("LET(_fbT," + FoldStepper.StepsTableExpression(fold) + ",XMATCH(TRUE,ISERROR(TAKE(_fbT,,-1))))",
            FoldStepper.FirstStepWhereExpression(fold, StepCondition.Error));
    }

    [Theory]
    [InlineData("acc>2", true)]
    [InlineData("AND(x>1,result<10)", true)]
    [InlineData("result>A1", true)]
    [InlineData("x>Sheet2!B1", true)]
    [InlineData("ISERROR(result)=FALSE", true)]
    [InlineData("hp<0", false)] // a body LET name: not in the Steps table
    [InlineData("acc>", false)]
    public void Condition_ReadsOnlyParametersAndResult(string condition, bool usable)
    {
        const string formula = "=REDUCE(0,A1:A3,LAMBDA(acc,x,LET(hp,acc+x,hp)))";
        var sub = FoldStepper.BuildFirstStepWhere(Only(formula), StepCondition.Where(condition), Ctx(formula));
        Assert.Equal(usable, sub.Refusal is null);
    }

    [Fact]
    public void FirstStepWhere_WithoutACondition_IsRefused()
    {
        const string formula = "=MAP(A1:A3,LAMBDA(v,v))";
        Assert.NotNull(FoldStepper.BuildFirstStepWhere(Only(formula), StepCondition.Where(" "), Ctx(formula)).Refusal);
    }

    // ------------------------------------------------------------ watches

    [Fact]
    public void Watch_SeesTheBodysLetNames()
    {
        const string formula = "=MAP(A1:A3,LAMBDA(p,LET(hp,p*2,hp+1)))";
        var ctx = Ctx(formula, (Only(formula), 2));
        // hp = 4: 40
        Assert.Equal("=LET(p," + E("Sheet1!A1:A3", 2) + ",hp,p*2,hp*10)", Ok(FoldStepper.BuildWatch("hp*10", ctx)));
        // 1 + 2 = 3
        Assert.Equal("=LET(p," + E("Sheet1!A1:A3", 2) + ",Sheet1!A1+p)", Ok(FoldStepper.BuildWatch("A1+p", ctx)));
    }

    [Fact]
    public void WatchScope_GoesThroughLetBodies()
    {
        const string formula = "=MAP(A1:A3,LAMBDA(p,(LET(hp,p*2,LET(q,hp+1,q*3)))))";
        var span = FoldStepper.WatchScope(formula, Only(formula));
        Assert.Equal("q*3", formula.Substring(span.Start, span.Length));
    }

    [Fact]
    public void Watch_WithNoFoldStepped_IsRefused()
    {
        Assert.NotNull(FoldStepper.BuildWatch("1", Ctx("=1")).Refusal);
    }

    // ------------------------------------------------------------ evaluation (through a fake evaluator)

    private sealed class FakeExcel
    {
        public List<string> Formulas { get; } = new();
        public Func<string, object?> Answer { get; set; } = _ => 0.0;

        public Task<EvalResult> Evaluate(string formula, string? address, string? workbook, string? sheet)
        {
            Formulas.Add(formula);
            return Task.FromResult(EvalResult.FromValue2(Answer(formula), formula, 1));
        }
    }

    [Fact]
    public async Task CountAsync_ReadsTheNumber()
    {
        const string formula = "=MAP(A1:A3,LAMBDA(v,v))";
        var excel = new FakeExcel { Answer = _ => 3.0 };
        var n = await new FoldStepper(excel.Evaluate).CountAsync(Only(formula), Ctx(formula));
        Assert.Equal(3, n);
        Assert.Equal("=ROWS(TOCOL(Sheet1!A1:A3))", Assert.Single(excel.Formulas));
    }

    [Fact]
    public async Task CountAsync_OnAnError_IsNull()
    {
        const string formula = "=MAP(A1:A3,LAMBDA(v,v))";
        var excel = new FakeExcel { Answer = _ => unchecked((int)0x800A0000) + 2015 };
        Assert.Null(await new FoldStepper(excel.Evaluate).CountAsync(Only(formula), Ctx(formula)));
    }

    [Fact]
    public async Task EvaluateAtStepAsync_SendsTheSteppedFormula_AndKeepsTheSpan()
    {
        const string formula = "=MAP(A1:A3,LAMBDA(v,v*2))";
        var excel = new FakeExcel { Answer = _ => 4.0 };
        var start = formula.IndexOf("v*2", StringComparison.Ordinal);
        var result = await new FoldStepper(excel.Evaluate)
            .EvaluateAtStepAsync(formula, start, start + 3, Ctx(formula, (Only(formula), 2)));
        Assert.Equal(4.0, result.Values[0, 0]);
        Assert.Equal(start, result.NodeStart);
        Assert.Equal("=LET(v," + E("Sheet1!A1:A3", 2) + ",v*2)", Assert.Single(excel.Formulas));
    }

    [Fact]
    public async Task EvaluateAtStepAsync_Refusal_NeverReachesExcel()
    {
        const string formula = "=MAP(A1:A3,LAMBDA(v,v*2))";
        var excel = new FakeExcel();
        var start = formula.IndexOf("v*2", StringComparison.Ordinal);
        var result = await new FoldStepper(excel.Evaluate).EvaluateAtStepAsync(formula, start, start + 3, Ctx(formula));
        Assert.True(result.IsRefused);
        Assert.Empty(excel.Formulas);
    }

    [Fact]
    public async Task StepsAsync_ReturnsHeadersAndRows()
    {
        const string formula = "=MAP(A1:A3,LAMBDA(v,v*2))";
        var excel = new FakeExcel
        {
            Answer = _ => new object[,] { { 1.0, 2.0 }, { 2.0, 4.0 }, { 3.0, 6.0 } }
        };
        var table = await new FoldStepper(excel.Evaluate).StepsAsync(Only(formula), Ctx(formula));
        Assert.Null(table.Refusal);
        Assert.Equal(new[] { "v", "result" }, table.Headers);
        Assert.Equal(3, table.Rows.Count);
        Assert.Equal(new object?[] { 2.0, 4.0 }, table.Rows[1]);
        Assert.False(table.IsCapped);
    }

    [Fact]
    public async Task StepsAsync_MapOverDifferentShapes_IsRefusedSayingWhy()
    {
        const string formula = "=MAP(A1:A3,B1:D1,LAMBDA(a,b,a+b))";
        var excel = new FakeExcel { Answer = _ => unchecked((int)0x800A0000) + 2042 }; // #N/A
        var table = await new FoldStepper(excel.Evaluate).StepsAsync(Only(formula), Ctx(formula));
        Assert.Equal(FoldStepper.ShapesDiffer, table.Refusal);
        Assert.Empty(table.Rows);
    }

    [Fact]
    public async Task FirstStepWhereAsync_NotFound_IsNull()
    {
        const string formula = "=MAP(A1:A3,LAMBDA(v,v*2))";
        var excel = new FakeExcel { Answer = _ => unchecked((int)0x800A0000) + 2042 }; // #N/A
        var stepper = new FoldStepper(excel.Evaluate);
        Assert.Null(await stepper.FirstStepWhereAsync(Only(formula), StepCondition.Where("result>100"), Ctx(formula)));
        excel.Answer = _ => 2.0;
        Assert.Equal(2, await stepper.FirstStepWhereAsync(Only(formula), StepCondition.Error, Ctx(formula)));
    }

    [Fact]
    public async Task WatchAsync_EvaluatesEachExpression()
    {
        const string formula = "=MAP(A1:A3,LAMBDA(p,LET(hp,p*2,hp+1)))";
        var excel = new FakeExcel { Answer = _ => 1.0 };
        var results = await new FoldStepper(excel.Evaluate)
            .WatchAsync(new[] { "hp", "p+", "LAMBDA(z,z)" }, Ctx(formula, (Only(formula), 1)));
        Assert.Equal(3, results.Count);
        Assert.Equal(1.0, results[0].Values[0, 0]);
        Assert.True(results[1].IsRefused);
        Assert.True(results[2].IsFunction);
        Assert.Single(excel.Formulas);
    }
}
