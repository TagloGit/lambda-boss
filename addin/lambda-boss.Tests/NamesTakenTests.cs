using Xunit;

namespace LambdaBoss.Tests;

/// <summary>Turning a row off, or renaming it, where a name already means something else (#621).</summary>
public class NamesTakenTests
{
    private static string Flat(string s) => new(s.Where(c => !char.IsWhiteSpace(c)).ToArray());

    private static UnnestResult Unnest(string formula, string[] off, string rename = "", string to = "") =>
        UnnestEngine.Recompute(formula, UnnestEngine.Unnest(formula).Steps
            .Select(s => new UnnestRowState(s.Key, s.Name == rename ? to : s.Name, !off.Contains(s.Name))).ToList());

    private static RefactorResult Refactor(string formula, string[] off, string rename = "", string to = "") =>
        RefactorEngine.Recompute(formula, "Sheet1", RefactorEngine.Refactor(formula, "Sheet1").Inputs
            .Select(i => new RefactorRowState(i.Key, i.Name == rename ? to : i.Name, !off.Contains(i.Name))).ToList());

    [Theory]
    [InlineData("=LET(x, B1, a, x+1, MAP(C1:C3, LAMBDA(x, a*x)))", "'x'")]
    [InlineData("=LET(a, rate*2, MAP(C1:C3, LAMBDA(rate, a*rate)))", "'rate'")]
    [InlineData("=LET(a, SUM(B:B), MAP(C1:C3, LAMBDA(b, a*b)))", "'B'")]
    [InlineData("=LET(x, B1, a, x+1, LET(x, 5, a*x))", "'x'")]
    [InlineData("=LET(a, rate*2, rate, 5, a+rate)", "'rate'")]
    [InlineData("=LET(x, B1, a, x+1, t, SUM(D1:.D9), MAP(C1:C3, LAMBDA(x, a*x+t)))", "'x'")]
    [InlineData("=LET(x, B1, a, x+1, MAP(C1:C3, LAMBDA(x, a*x)))+SUM(D1.:.D9)+SUM(B1:@INDEX(B:B, 2))", "'x'")]
    [InlineData("=LET(a, myfn(2), MAP(C1:C3, LAMBDA(myfn, a*myfn)))", "'myfn'")]
    public void Unnest_StepWhoseNamesAreTakenWhereItWouldGo_Stays(string formula, string name)
    {
        var result = Unnest(formula, new[] { "a" });

        Assert.Equal(formula, result.SynthesisedLet);
        Assert.True(result.Steps.Single(s => s.Name == "a").Include);
        Assert.Equal($"'a' stays: {name} means something else where it would go", Assert.Single(result.Kept).Value);
    }

    // x itself can go: a doesn't use the parameter.
    [Fact]
    public void Unnest_OnlyTheStepThatCantMoveStays()
    {
        var result = Unnest("=LET(x, B1, a, x+1, b, a*2, MAP(C1:C3, LAMBDA(x, b*x)))", new[] { "x", "a", "b" });

        Assert.Empty(result.Kept);
        Assert.Equal("=MAP(C1:C3,LAMBDA(x,(B1+1)*2*x))", Flat(result.SynthesisedLet));
    }

    [Theory]
    [InlineData("=LET(a, B1, MAP(C1:C3, LAMBDA(a, a*2)))", "=MAP(C1:C3,LAMBDA(a,a*2))")]
    [InlineData("=LET(a, B1, LET(a, 2, a*3)+a)", "=LET(a,2,a*3)+B1")]
    [InlineData("=LET(a, a*2, a+1)", "=a*2+1")]
    public void Unnest_AnInnerNameOfTheSameSpelling_IsLeftAlone(string formula, string expected) =>
        Assert.Equal(expected, Flat(Unnest(formula, new[] { "a" }).SynthesisedLet));

    [Fact]
    public void Unnest_StepThatIsCalled_StaysAndCanBeRenamed()
    {
        const string formula = "=LET(f, LAMBDA(x, x+1), f(3))";

        var off = Unnest(formula, new[] { "f" });
        Assert.Equal(formula, off.SynthesisedLet);
        Assert.Equal("'f' stays: the formula calls it", Assert.Single(off.Kept).Value);

        Assert.Equal("=LET(g,LAMBDA(x,x+1),g(3))",
            Flat(Unnest(formula, Array.Empty<string>(), "f", "g").SynthesisedLet));
    }

    [Theory]
    [InlineData("=LET(a, B1, MAP(C1:C3, LAMBDA(x, a*x)))", "a", "x", "=LET(a,B1,MAP(C1:C3,LAMBDA(x,a*x)))")]
    [InlineData("=MAX(rate, SUM(rate*2, 3))", "calc1", "rate", "=LET(calc1,rate*2,sum_1,SUM(calc1,3),MAX(rate,sum_1))")]
    public void Unnest_NewNameThatIsTaken_KeepsTheOldOneAndSaysSo(string formula, string row, string to, string expected)
    {
        var result = Unnest(formula, Array.Empty<string>(), row, to);

        Assert.Equal(expected, Flat(result.SynthesisedLet));
        Assert.Equal($"'{to}' already means something else in this formula", Assert.Single(result.NameClashes).Value);
    }

    [Fact]
    public void Unnest_AutoNames_KeepClearOfEveryNameInTheFormula() =>
        Assert.Equal("=LET(sum_2,SUM(B1,2),a,sum_2*2,MAP(C1:C3,LAMBDA(sum_1,a*sum_1)))",
            Flat(UnnestEngine.Unnest("=LET(a, SUM(B1,2)*2, MAP(C1:C3, LAMBDA(sum_1, a*sum_1)))").SynthesisedLet));

    // A character like the ones that mark names, in a string, comes back.
    [Fact]
    public void Unnest_PrivateCharactersInAString_ComeBack() =>
        Assert.Contains("\"\uE001\"", Unnest("=LET(a, \"\uE001\"&B1, a&\"x\")", new[] { "a" }).SynthesisedLet);

    // A DDE link can't be read. What is first shown is safe; a change can't be checked.
    [Fact]
    public void AFormulaThatCantBeRead_TakesNoChanges()
    {
        const string formula = "=LET(x, B1, a, x+1, MAP(C1:C3, LAMBDA(x, a*x)))+app|topic!item";

        Assert.Empty(Unnest(formula, Array.Empty<string>()).NameClashes);
        foreach (var result in new[] { Unnest(formula, new[] { "a" }), Unnest(formula, Array.Empty<string>(), "a", "q") })
        {
            Assert.Equal(formula, result.SynthesisedLet);
            Assert.Equal(NameMarks.UnreadReason, Assert.Single(result.NameClashes).Value);
        }

        Assert.Empty(Refactor(formula, Array.Empty<string>()).NameClashes);
        var refactored = Refactor(formula, new[] { "x" });
        Assert.Equal(formula, refactored.SynthesisedLet);
        Assert.Equal(NameMarks.UnreadReason, Assert.Single(refactored.NameClashes).Value);
    }

    [Fact]
    public void Refactor_InputWhoseNameIsTakenWhereItWouldGo_Stays()
    {
        var result = Refactor("=LET(a, rate, m, 1+2, SUM(MAP(D1:D3, LAMBDA(rate, a*rate)))+m)", new[] { "a" });

        Assert.Equal("=LET(a,rate,input1,D1:D3,m,1+2,SUM(MAP(input1,LAMBDA(rate,a*rate)))+m)", Flat(result.SynthesisedLet));
        Assert.Equal("'a' stays: 'rate' means something else where it would go", Assert.Single(result.Kept).Value);
    }

    [Theory]
    [InlineData("", "", "=LET(m,1+2,SUM(MAP(x,LAMBDA(a,a*2)))+5+m)")]
    [InlineData("a", "q", "=LET(q,5,m,1+2,SUM(MAP(x,LAMBDA(a,a*2)))+q+m)")]
    public void Refactor_AParameterOfTheSameSpelling_IsLeftAlone(string rename, string to, string expected) =>
        Assert.Equal(expected, Flat(Refactor("=LET(a, 5, m, 1+2, SUM(MAP(x, LAMBDA(a, a*2)))+a+m)",
            rename == "" ? new[] { "a" } : Array.Empty<string>(), rename, to).SynthesisedLet));

    [Fact]
    public void Refactor_NewNameThatIsTaken_KeepsTheOldOneAndSaysSo()
    {
        var result = Refactor("=LET(a, 5, m, 1+2, SUM(MAP(y, LAMBDA(x, a*x)))+m)", Array.Empty<string>(), "a", "x");

        Assert.Equal("=LET(a,5,m,1+2,SUM(MAP(y,LAMBDA(x,a*x)))+m)", Flat(result.SynthesisedLet));
        Assert.Equal("'x' already means something else in this formula", Assert.Single(result.NameClashes).Value);
    }

    [Fact]
    public void Refactor_AutoNames_KeepClearOfParameters() =>
        Assert.Equal("=LET(input1,C1:C3,input3,D1,SUM(MAP(input1,LAMBDA(input2,input2*input3))))",
            Flat(RefactorEngine.Refactor("=SUM(MAP(C1:C3, LAMBDA(input2, input2*D1)))", "Sheet1").SynthesisedLet));

    // One input's text can be another's name.
    [Theory]
    [InlineData("a", "", "=LET(b,5,c,b*2,c)")]
    [InlineData("b", "", "=LET(a,5,c,a*2,c)")]
    [InlineData("", "a", "=LET(q,5,b,q,c,b*2,c)")]
    public void Refactor_InputThatReadsAnother_FollowsIt(string off, string rename, string expected) =>
        Assert.Equal(expected, Flat(Refactor("=LET(a, 5, b, a, c, b*2, c)", new[] { off }, rename, "q").SynthesisedLet));

    // #628: x1 is the LET's name here, not cell X1.
    [Theory]
    [InlineData("=LET(x1, 5, x1*2)", "", "x1", "rate", "=LET(rate,5,rate*2)")]
    [InlineData("=LET(x1, 5, m, B1+1, X1*2+m)", "x1", "", "", "=LET(input1,B1,m,input1+1,5*2+m)")]
    [InlineData("=LET(x1, 5, m, B1+1, x1*2+m)", "", "", "", "=LET(x1,5,input1,B1,m,input1+1,x1*2+m)")]
    [InlineData("=LET(a, B1, t2, a+1, MAP(C1:C3, LAMBDA(q1, q1*t2)))", "", "a", "b", "=LET(b,B1,input1,C1:C3,t2,b+1,MAP(input1,LAMBDA(q1,q1*t2)))")]
    // Past the grid: never a cell.
    [InlineData("=LET(a, B1, s0, a+1, s0*2)", "", "", "", "=LET(a,B1,s0,a+1,s0*2)")]
    [InlineData("=LET(x0, 5, m, 1+2, x0*2+m)", "", "x0", "q", "=LET(q,5,m,1+2,q*2+m)")]
    [InlineData("=LET(xfe1, 5, m, 1+2, xfe1*2+m)", "xfe1", "", "", "=LET(m,1+2,5*2+m)")]
    // In real Excel the name wins at the end of a range too: this is stored as SUM(b1:'B3').
    [InlineData("=LET(b1, 5, m, 1+2, SUM(B1:B3)*b1+m)", "", "b1", "rate", "=LET(rate,5,m,1+2,SUM(rate:B3)*rate+m)")]
    public void Refactor_ANameLikeACell_IsTheName(string formula, string off, string rename, string to, string expected)
    {
        var result = Refactor(formula, new[] { off }, rename, to);

        Assert.Null(result.Diagnostic);
        Assert.Empty(result.NameClashes);
        Assert.Equal(expected, Flat(result.SynthesisedLet));
    }

    [Fact]
    public void Refactor_ANameLikeACellBesideThatCell_IsRefused() =>
        Assert.Equal("'x1' is both a name and a cell in this formula. Rename it first.",
            RefactorEngine.Refactor("=LET(a, $X$1, x1, 5, a+x1)", "Sheet1").Diagnostic!.Message);

    private static string Lambda(string formula, params InputChoice[] inputs) =>
        Flat(LetToLambdaBuilder.Build(new LambdaGenerationRequest("Calc", LetParser.Parse(formula), inputs)));

    // #629
    [Theory]
    [InlineData("=LET(k, 3, MAP(C1:C3, LAMBDA(x, x*k)))", "x")]
    [InlineData("=LET(k, 3, LET(x, 5, x*k))", "x")]
    [InlineData("=LET(k, 3, k*rate)", "rate")]
    [InlineData("=LET(k, 3, m, rate*2, m*k)", "rate")]
    [InlineData("=LET(k, 3, BYROW(A1:B2, SUM)*k)", "sum")]
    [InlineData("=LET(k, 3, m, BYROW(A1:B2, SUM), m*k)", "Sum")]
    public void LetToLambda_NewNameThatIsTaken_IsRefused(string formula, string to) =>
        Assert.Equal($"'{to}' already means something else in this formula",
            Assert.Throws<InvalidOperationException>(() => Lambda(formula, new InputChoice("k", to, Keep: true))).Message);

    [Theory]
    [InlineData("=LET(k, rate, k*2)", "rate", "=LAMBDA(rate,rate*2)")]
    [InlineData("=LET(k, 3, SUM(A1:B2)*k)", "sum", "=LAMBDA(sum,SUM($A$1:$B$2)*sum)")]
    [InlineData("=LET(k, 3, MAP(D1:D3, LAMBDA(x, x*2))+k)", "x", "=LAMBDA(x,MAP($D$1:$D$3,LAMBDA(x,x*2))+x)")]
    [InlineData("=LET(k, 3, MAP(D1:D3, LAMBDA(k, k*2))+k)", "q", "=LAMBDA(q,MAP($D$1:$D$3,LAMBDA(k,k*2))+q)")]
    public void LetToLambda_NewNameThatIsFree_IsUsed(string formula, string to, string expected) =>
        Assert.Equal(expected, Lambda(formula, new InputChoice("k", to, Keep: true)));

    [Fact]
    public void LetToLambda_TwoNamesCanSwap() =>
        Assert.Equal("=LAMBDA(b,a,b-a)", Lambda("=LET(a, 1, b, 2, a-b)",
            new InputChoice("a", "b", Keep: true), new InputChoice("b", "a", Keep: true)));
}
