using LambdaBoss.FormulaBar.Evaluation;

using Xunit;

namespace LambdaBoss.Tests;

public class SubExpressionBuilderTests
{
    private const string Sheet = "Sheet1";

    /// <summary>Builds for the first occurrence of <paramref name="selected" /> in the formula.</summary>
    private static SubExpression Select(string formula, string selected,
        IReadOnlyDictionary<string, string>? extras = null, string sheet = Sheet, int occurrence = 1)
    {
        var at = -1;
        for (var i = 0; i < occurrence; i++)
            at = formula.IndexOf(selected, at + 1, StringComparison.Ordinal);
        Assert.True(at >= 0, $"'{selected}' isn't in {formula}");
        return SubExpressionBuilder.Build(formula, at, at + selected.Length, sheet, extras);
    }

    /// <summary>Builds for a caret at the <c>|</c> in <paramref name="marked" />.</summary>
    private static SubExpression Caret(string marked, IReadOnlyDictionary<string, string>? extras = null)
    {
        var at = marked.IndexOf('|');
        var formula = marked.Remove(at, 1);
        return SubExpressionBuilder.Build(formula, at, at, Sheet, extras);
    }

    private static string Ok(SubExpression sub)
    {
        Assert.Null(sub.Refusal);
        Assert.NotNull(sub.Formula);
        return sub.Formula!;
    }

    private static Dictionary<string, string> Bind(params (string Name, string Value)[] pairs) =>
        pairs.ToDictionary(p => p.Name, p => p.Value);

    // ------------------------------------------------------------ resolving the selection

    [Fact]
    public void ExactSelection_OfARange_IsQualified()
    {
        var sub = Select("=SUM(A1:A3)*2", "A1:A3");
        Assert.Equal("=Sheet1!A1:A3", Ok(sub));
        Assert.Equal(5, sub.NodeStart);
        Assert.Equal(10, sub.NodeEnd);
    }

    [Fact]
    public void SelectionInFunctionName_MeansThatCall()
    {
        Assert.Equal("=SUM(Sheet1!A1:A3)", Ok(Select("=SUM(A1:A3)*2", "SUM")));
        Assert.Equal("=SUM(Sheet1!A1:A3)", Ok(Select("=SUM(A1:A3)*2", "UM")));
        Assert.Equal("=SUM(Sheet1!A1:A3)", Ok(Select("=SUM(A1:A3)*2", "SUM(")));
    }

    [Fact]
    public void CaretInFunctionName_MeansThatCall()
    {
        Assert.Equal("=SUM(Sheet1!A1:A3)", Ok(Caret("=S|UM(A1:A3)*2")));
        Assert.Equal("=SEQUENCE(3)", Ok(Caret("=SUM(SEQ|UENCE(3))")));
    }

    [Fact]
    public void SurroundingWhitespace_IsTrimmed()
    {
        var formula = "=SUM( A1 , B2 )";
        var sub = SubExpressionBuilder.Build(formula, 5, 9, Sheet);
        Assert.Equal("=Sheet1!A1", Ok(sub));
    }

    [Fact]
    public void WholeFormulaIncludingEquals_IsTheRoot()
    {
        var formula = "=A1+1";
        Assert.Equal("=Sheet1!A1+1", Ok(SubExpressionBuilder.Build(formula, 0, formula.Length, Sheet)));
    }

    [Fact]
    public void CaretInsideALeaf_IsThatLeaf()
    {
        Assert.Equal("=Sheet1!B2", Ok(Caret("=SUM(A1,B|2)")));
    }

    [Fact]
    public void CaretOnACommaBetweenArguments_IsTheCall()
    {
        Assert.Equal("=SUM(Sheet1!A1, Sheet1!B2)", Ok(Caret("=SUM(A1,| B2)")));
    }

    [Fact]
    public void CaretAtTheEndOfALeaf_IsThatLeaf()
    {
        Assert.Equal("=Sheet1!A1", Ok(Caret("=A1|+B1")));
        Assert.Equal("=Sheet1!B1", Ok(Caret("=A1+|B1")));
    }

    [Fact]
    public void CaretBeforeTheEquals_IsTheFirstLeaf()
    {
        Assert.Equal("=Sheet1!A1", Ok(Caret("|=A1+B1")));
    }

    [Fact]
    public void ParenthesisedGroup_CanBeSelected()
    {
        Assert.Equal("=(Sheet1!A1+1)", Ok(Select("=(A1+1)*2", "(A1+1)")));
    }

    [Fact]
    public void PartialSelection_IsRefused()
    {
        var sub = Select("=SUM(A1:A3)*2", "M(A1");
        Assert.Equal(SubExpressionBuilder.SelectWholeExpression, sub.Refusal);
        Assert.Null(sub.Formula);
    }

    [Fact]
    public void UnbalancedFormula_IsRefused()
    {
        // Formula2 would quietly close the bracket and evaluate something the user didn't write.
        var sub = Select("=TEXT(\"a\",\"b\"", "TEXT");
        Assert.NotNull(sub.Refusal);
        Assert.Contains("brackets", sub.Refusal);
    }

    [Theory]
    [InlineData("=SUM(1))")]
    [InlineData("=\"abc")]
    [InlineData("=SUM(1,")]
    public void MalformedFormulas_AreRefused(string formula)
    {
        Assert.NotNull(SubExpressionBuilder.Build(formula, 1, 2, Sheet).Refusal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void NoFormula_IsRefused(string formula)
    {
        Assert.NotNull(SubExpressionBuilder.Build(formula, 0, 0, Sheet).Refusal);
    }

    [Fact]
    public void ReversedOrOutOfRangeSpans_AreNormalised()
    {
        var formula = "=SUM(A1:A3)";
        Assert.Equal("=Sheet1!A1:A3", Ok(SubExpressionBuilder.Build(formula, 10, 5, Sheet)));
        Assert.Equal("=SUM(Sheet1!A1:A3)", Ok(SubExpressionBuilder.Build(formula, -3, 99, Sheet)));
    }

    // ------------------------------------------------------------ LET scope

    [Fact]
    public void LetBinding_CarriesTheNamesItReads()
    {
        Assert.Equal("=LET(x,SEQUENCE(3,3),x*2)", Ok(Select("=LET(x,SEQUENCE(3,3),y,x*2,y)", "x*2")));
    }

    [Fact]
    public void LetBody_CarriesOnlyWhatItNeeds_Transitively()
    {
        Assert.Equal("=LET(b,2,c,b*3,c+1)", Ok(Select("=LET(a,1,b,2,c,b*3,c+1)", "c+1")));
    }

    [Fact]
    public void LetValue_NeedingNothing_IsBare()
    {
        Assert.Equal("=SEQUENCE(3,3)", Ok(Select("=LET(x,SEQUENCE(3,3),y,x*2,y)", "SEQUENCE(3,3)")));
    }

    [Fact]
    public void LaterBindings_AreNeverInScope()
    {
        // y is bound after x's value, so x's value can't read it: a y there is something else.
        Assert.Equal("=y+1", Ok(Select("=LET(x,y+1,y,2,x)", "y+1")));
    }

    [Fact]
    public void CaretOnALetName_ShowsItsValue()
    {
        var sub = Caret("=LET(x,5,y|,x+1,y*2)");
        Assert.Equal("=LET(x,5,y,x+1,y)", Ok(sub));
        Assert.Equal("y", sub.Expression);
    }

    [Fact]
    public void SelectedLetNameInBody_CarriesItsBinding()
    {
        Assert.Equal("=LET(x,5,y,x+1,y)", Ok(Select("=LET(x,5,y,x+1,y*2)", "y", occurrence: 2)));
    }

    [Fact]
    public void NestedLet_ReusingAName_NestsRatherThanBindingTwice()
    {
        Assert.Equal("=LET(x,1,LET(x,x+1,x*10))", Ok(Select("=LET(x,1,LET(x,x+1,x*10))", "x*10")));
    }

    [Fact]
    public void NestedLets_FlattenOutermostFirst()
    {
        Assert.Equal("=LET(a,1,b,a+1,a+b)", Ok(Select("=LET(a,1,LET(b,a+1,a+b))", "a+b")));
    }

    [Fact]
    public void LetNamesAreCaseInsensitive()
    {
        Assert.Equal("=LET(Total,5,total*2)", Ok(Select("=LET(Total,5,total*2)", "total*2")));
    }

    [Fact]
    public void MultiLineLet_KeepsItsValueText()
    {
        var formula = "=LET(\n  x, A1 + 1,\n  x * 2\n)";
        Assert.Equal("=LET(x,Sheet1!A1 + 1,x * 2)", Ok(Select(formula, "x * 2")));
    }

    [Fact]
    public void BindingValues_AreQualifiedToo()
    {
        Assert.Equal("=LET(d,Sheet1!A1:B2,SUM(d))", Ok(Select("=LET(d,A1:B2,SUM(d))", "SUM(d)")));
    }

    [Fact]
    public void InnerLetInsideTheNode_BindsItsOwnNames()
    {
        // The node's own LET binds x: the outer x isn't needed.
        Assert.Equal("=LET(x,2,x)", Ok(Select("=LET(x,1,LET(x,2,x)+0)", "LET(x,2,x)")));
    }

    // ------------------------------------------------------------ LAMBDA scope

    [Fact]
    public void LambdaParameter_WithoutABinding_IsRefused()
    {
        var sub = Select("=MAP(A1:A3,LAMBDA(r,r*2))", "r*2");
        Assert.Equal("`r` is a LAMBDA parameter: step the fold to give it a value.", sub.Refusal);
        Assert.True(sub.NodeStart > 0);
    }

    [Fact]
    public void LambdaParameter_WithABinding_IsBoundInALet()
    {
        Assert.Equal("=LET(r,5,r*2)", Ok(Select("=MAP(A1:A3,LAMBDA(r,r*2))", "r*2", Bind(("r", "5")))));
    }

    [Fact]
    public void ExtraBindingsAreCaseInsensitive_AndTakeAnEquals()
    {
        Assert.Equal("=LET(r,5,r*2)", Ok(Select("=MAP(A1:A3,LAMBDA(r,r*2))", "r*2", Bind(("R", "=5")))));
    }

    [Fact]
    public void ExtraBindingValues_AreQualified()
    {
        Assert.Equal("=LET(r,Sheet1!A2,r*2)",
            Ok(Select("=MAP(A1:A3,LAMBDA(r,r*2))", "r*2", Bind(("r", "A2")))));
    }

    [Fact]
    public void LambdaBody_NotReadingItsParameter_NeedsNoBinding()
    {
        Assert.Equal("=SEQUENCE(2)", Ok(Select("=MAP(A1:A3,LAMBDA(r,SEQUENCE(2)))", "SEQUENCE(2)")));
    }

    [Fact]
    public void LambdaBindings_GoBetweenOuterAndInnerLets()
    {
        var formula = "=LET(k,10,MAP(A1:A2,LAMBDA(r,LET(m,r*k,m+1))))";
        Assert.Equal("=LET(k,10,r,3,m,r*k,m+1)", Ok(Select(formula, "m+1", Bind(("r", "3")))));
    }

    [Fact]
    public void ReduceWithTwoParameters_NeedsBoth()
    {
        var formula = "=REDUCE(0,A1:A3,LAMBDA(acc,v,acc+v))";
        Assert.Equal("`acc` is a LAMBDA parameter: step the fold to give it a value.",
            Select(formula, "acc+v", Bind(("v", "1"))).Refusal);
        Assert.Equal("=LET(acc,0,v,1,acc+v)", Ok(Select(formula, "acc+v", Bind(("acc", "0"), ("v", "1")))));
    }

    [Fact]
    public void OptionalParameter_IsBoundByItsBareName()
    {
        Assert.Equal("=LET(n,4,n+1)",
            Ok(Select("=LET(f,LAMBDA(x,[n],n+1+x),f(1))", "n+1", Bind(("n", "4")))));
    }

    [Fact]
    public void CaretOnALambdaParameter_ShowsItsBinding()
    {
        Assert.Equal("=LET(r,7,r)", Ok(Caret("=MAP(A1:A3,LAMBDA(r|,r*2))", Bind(("r", "7")))));
        Assert.NotNull(Caret("=MAP(A1:A3,LAMBDA(r|,r*2))").Refusal);
    }

    [Fact]
    public void BuiltInCall_IsNotAReadOfASameNamedParameter()
    {
        // N(5) is the built-in, even inside LAMBDA(n, …): no binding for n is needed.
        Assert.Equal("=N(5)", Ok(Select("=MAP(A1:A2,LAMBDA(n,N(5)))", "N(5)")));
    }

    [Fact]
    public void CallingAParameterThatHoldsAFunction_ReadsIt()
    {
        // Review on #545: g(1) calls the parameter g, so g must be bound or the fold stepped.
        const string formula = "=LET(f,LAMBDA(g,g(1)),f(LAMBDA(z,z+1)))";
        Assert.Equal("=LET(g,LAMBDA(z,z+1),g(1))", Ok(Select(formula, "g(1)", Bind(("g", "LAMBDA(z,z+1)")))));
        Assert.Equal("`g` is a LAMBDA parameter: step the fold to give it a value.",
            Select(formula, "g(1)").Refusal);
    }

    [Fact]
    public void CallingAFunctionParameter_WithoutABinding_IsRefused()
    {
        Assert.Equal("`fn` is a LAMBDA parameter: step the fold to give it a value.",
            Select("=LET(h,LAMBDA(fn,fn(A1)),h(ABS))", "fn(A1)").Refusal);
    }

    [Fact]
    public void ParameterSpelledLikeABuiltIn_IsCalledInItsOwnCase()
    {
        // n(5) with the parameter's own spelling calls the parameter, not N.
        Assert.Equal("`n` is a LAMBDA parameter: step the fold to give it a value.",
            Select("=MAP(A1:A2,LAMBDA(n,n(5)))", "n(5)").Refusal);
        Assert.Equal("=LET(n,LAMBDA(v,v),n(5))",
            Ok(Select("=MAP(A1:A2,LAMBDA(n,n(5)))", "n(5)", Bind(("n", "LAMBDA(v,v)")))));
    }

    [Fact]
    public void CallOfALetBoundLambda_StillCarriesIt()
    {
        Assert.Equal("=LET(n,LAMBDA(v,v*2),n(5))", Ok(Select("=LET(n,LAMBDA(v,v*2),n(5))", "n(5)")));
    }

    [Fact]
    public void ExtraBindings_ForNamesNotInScope_AreIgnored()
    {
        Assert.Equal("=1+2", Ok(Select("=1+2", "1+2", Bind(("r", "5")))));
    }

    [Fact]
    public void InnerLambdaReusingAnOuterParameterName_DoesNotNeedTheOuterOne()
    {
        var formula = "=MAP(A1:A2,LAMBDA(x,MAP(B1:B2,LAMBDA(x,x*2))))";
        Assert.Equal("=MAP(Sheet1!B1:B2,LAMBDA(x,x*2))", Ok(Select(formula, "MAP(B1:B2,LAMBDA(x,x*2))")));
    }

    // ------------------------------------------------------------ functions

    [Fact]
    public void LambdaCall_IsFunctionValued()
    {
        var sub = Select("=MAP(A1:A3,LAMBDA(r,r*2))", "LAMBDA(r,r*2)");
        Assert.True(sub.IsFunctionValued);
        Assert.Equal("=LAMBDA(r,r*2)", sub.Formula);
    }

    [Fact]
    public void NameBoundToALambda_IsFunctionValued()
    {
        var sub = Caret("=LET(f|,LAMBDA(x,x+1),f(2))");
        Assert.True(sub.IsFunctionValued);
        Assert.Equal("=LET(f,LAMBDA(x,x+1),f)", sub.Formula);
    }

    [Fact]
    public void CallingABoundLambda_IsAValue()
    {
        var sub = Select("=LET(f,LAMBDA(x,x+1),f(2))", "f(2)");
        Assert.False(sub.IsFunctionValued);
        Assert.Equal("=LET(f,LAMBDA(x,x+1),f(2))", sub.Formula);
    }

    [Fact]
    public void ExtraBindingHoldingALambda_IsFunctionValued()
    {
        var sub = Select("=MAP(A1:A3,LAMBDA(g,g))", "g", Bind(("g", "LAMBDA(z,z)")), occurrence: 2);
        Assert.True(sub.IsFunctionValued);
    }

    [Fact]
    public void OrdinaryCall_IsNotFunctionValued()
    {
        Assert.False(Select("=SUM(A1:A3)", "SUM").IsFunctionValued);
    }

    // ------------------------------------------------------------ sheet qualification

    [Fact]
    public void EveryKindOfReference_IsQualified()
    {
        var formula = "=A1+$B$2+C3#+SUM(D:D)+SUM(1:1)+SUM($A:$B)+SUM($2:$3)+B$4";
        Assert.Equal(
            "=Sheet1!A1+Sheet1!$B$2+Sheet1!C3#+SUM(Sheet1!D:D)+SUM(Sheet1!1:1)+SUM(Sheet1!$A:$B)+SUM(Sheet1!$2:$3)+Sheet1!B$4",
            Ok(SubExpressionBuilder.Build(formula, 1, formula.Length, Sheet)));
    }

    [Fact]
    public void AlreadyQualifiedRefs_AreLeftAlone()
    {
        var formula = "=Sheet2!E5+'My Sheet'!F6:G7+SUM(Data!A:A)+[Book.xlsx]Sheet1!A1";
        Assert.Equal(formula, Ok(SubExpressionBuilder.Build(formula, 1, formula.Length, Sheet)));
    }

    [Fact]
    public void NamesTablesFunctionsAndLiterals_AreLeftAlone()
    {
        var formula = "=T[col]+myName+LOG10(100)+\"A1\"+TRUE+#N/A+{1,2}+XFE1+1.5";
        Assert.Equal(formula, Ok(SubExpressionBuilder.Build(formula, 1, formula.Length, Sheet)));
    }

    [Fact]
    public void LetNamesThatLookLikeCells_AreNotQualified()
    {
        Assert.Equal("=LET(x1,5,x1+Sheet1!A1)", Ok(Select("=LET(x1,5,x1+A1)", "x1+A1")));
    }

    [Fact]
    public void ColumnNamedLikeALaterLetName_IsStillTheColumn()
    {
        // Review on #545: in d's own value d isn't bound yet, so D:D is column D, not d:d.
        Assert.Equal("=LET(d,Sheet1!D:D,COUNTA(d))", Ok(Select("=LET(d,D:D,COUNTA(d))", "COUNTA(d)")));
    }

    [Fact]
    public void LetsOfColumnsNamedByTheirLetters_AreQualified()
    {
        Assert.Equal("=LET(a,Sheet1!A:A,b,Sheet1!B:B,SUM(a,b))",
            Ok(Select("=LET(a,A:A,b,B:B,SUM(a,b))", "SUM(a,b)")));
        var formula = "=LET(a,A:A,b,B:B,SUM(a,b))";
        Assert.Equal("=LET(a,Sheet1!A:A,b,Sheet1!B:B,SUM(a,b))",
            Ok(SubExpressionBuilder.Build(formula, 1, formula.Length, Sheet)));
    }

    [Fact]
    public void ANameBoundElsewhere_DoesNotShadowTheColumnHere()
    {
        var formula = "=SUM(X:X)+MAP(B1:B2,LAMBDA(x,x))";
        Assert.Equal("=SUM(Sheet1!X:X)+MAP(Sheet1!B1:B2,LAMBDA(x,x))",
            Ok(SubExpressionBuilder.Build(formula, 1, formula.Length, Sheet)));
        var other = "=LET(a,1,a)+SUM(A:A)";
        Assert.Equal("=LET(a,1,a)+SUM(Sheet1!A:A)",
            Ok(SubExpressionBuilder.Build(other, 1, other.Length, Sheet)));
    }

    [Fact]
    public void ACellNamedLetName_IsACellInItsOwnValue()
    {
        var formula = "=LET(a1,A1*2,a1+1)";
        Assert.Equal("=LET(a1,Sheet1!A1*2,a1+1)", Ok(SubExpressionBuilder.Build(formula, 1, formula.Length, Sheet)));
        Assert.Equal("=LET(a1,Sheet1!A1*2,a1+1)", Ok(Select(formula, "a1+1")));
    }

    [Fact]
    public void ThreeDAndTwoSheetRangesAndQualifiedSpills_AreLeftAlone()
    {
        var formula = "=SUM(Sheet1:Sheet3!A1)+SUM(Sheet1!A1:Sheet1!B2)+SUM(Sheet2!A1#)";
        Assert.Equal(formula, Ok(SubExpressionBuilder.Build(formula, 1, formula.Length, Sheet)));
    }

    [Fact]
    public void RangeEndedByAFunction_QualifiesTheCellEnd()
    {
        Assert.Equal("=Sheet1!A1:INDEX(Sheet1!B:B,3)", Ok(Select("=A1:INDEX(B:B,3)", "A1:INDEX(B:B,3)")));
    }

    [Fact]
    public void SpillOfARange_AndIntersection_AreQualified()
    {
        var formula = "=SUM(A1:B5 B2:C3)";
        Assert.Equal("=SUM(Sheet1!A1:B5 Sheet1!B2:C3)", Ok(Select(formula, "SUM")));
    }

    [Theory]
    [InlineData("Sheet1", "Sheet1!")]
    [InlineData("My Sheet", "'My Sheet'!")]
    [InlineData("O'Brien", "'O''Brien'!")]
    [InlineData("A1", "'A1'!")]
    [InlineData("R1C1", "'R1C1'!")]
    [InlineData("2024", "'2024'!")]
    [InlineData("Data-1", "'Data-1'!")]
    [InlineData("TRUE", "'TRUE'!")]
    [InlineData("Q1.data", "'Q1.data'!")]
    [InlineData("Data_2", "Data_2!")]
    [InlineData("", "")]
    public void SheetPrefix_QuotesWhenNeeded(string sheet, string expected)
    {
        Assert.Equal(expected, SubExpressionBuilder.SheetPrefix(sheet));
    }

    [Fact]
    public void QuotedSheet_IsUsedInTheFormula()
    {
        Assert.Equal("='My Sheet'!A1*2", Ok(Select("=A1*2", "A1*2", sheet: "My Sheet")));
    }

    [Fact]
    public void NoSheet_LeavesReferencesAsWritten()
    {
        Assert.Equal("=A1*2", Ok(Select("=A1*2", "A1*2", sheet: "")));
    }

    // ------------------------------------------------------------ free names

    [Fact]
    public void FreeNames_SkipWhatInnerLetsAndLambdasBind()
    {
        var root = FormulaParser.Parse("=LET(a,b+1,c,LAMBDA(p,p+a+d),c(e)+f(1))").Root;
        var free = SubExpressionBuilder.FreeNames(root);
        Assert.Contains("b", free);
        Assert.Contains("d", free);
        Assert.Contains("e", free);
        Assert.Contains("f", free);
        Assert.DoesNotContain("a", free);
        Assert.DoesNotContain("c", free);
        Assert.DoesNotContain("p", free);
    }
}
