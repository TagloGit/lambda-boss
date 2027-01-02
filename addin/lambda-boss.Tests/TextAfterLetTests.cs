using Xunit;

namespace LambdaBoss.Tests;

/// <summary>
///     #605: a formula that goes on after its LET's closing bracket. Every command that takes a LET
///     apart either puts the rest back or says it can't, and never drops it.
/// </summary>
public class TextAfterLetTests
{
    private const string Plus = "=LET(a, A1, a*2)+1";
    private const string Called = "=LET(a, A1, LAMBDA(x, x+a))(5)";

    private static string Flat(string formula) =>
        System.Text.RegularExpressions.Regex.Replace(formula, @"\s*\n\s*", "");

    // ---------------- the parser ----------------

    [Theory]
    [InlineData(Plus, "+1", "+1")]
    [InlineData(Called, "(5)", "(5)")]
    [InlineData("=LET(a, A1:C1, a) B:B", "B:B", " B:B")]
    [InlineData("=LET(a, A1, \")\"&a) & \"(x\"  ", "& \"(x\"", " & \"(x\"")]
    [InlineData("=LET(a, A1, a*2)", "", "")]
    [InlineData("=LET(a, A1, a*2) \n", "", "")]
    public void Parse_KeepsWhatFollows(string formula, string trailing, string asWritten)
    {
        Assert.Equal(trailing, LetParser.Parse(formula).Trailing);
        Assert.Equal(asWritten, LetParser.TextAfterLet(formula));
    }

    // ---------------- Unnest ----------------

    private static string Unnested(string formula, Func<UnnestStepRow, UnnestRowState> row)
    {
        var rows = UnnestEngine.Unnest(formula).Steps.Select(row).ToList();
        return Flat(UnnestEngine.Recompute(formula, rows).SynthesisedLet);
    }

    [Theory]
    [InlineData(Plus, "=LET(total, A1,total * 2)+1")]
    [InlineData(Called, "=LET(total, A1,LAMBDA(x, x + total))(5)")]
    [InlineData("=LET(a, A1:C1, a) B:B", "=LET(total, A1:C1,total) B:B")]
    public void Unnest_Rename_KeepsTheRest(string formula, string expected) =>
        Assert.Equal(expected, Unnested(formula, s => new UnnestRowState(s.Key, s.Name == "a" ? "total" : s.Name)));

    [Theory]
    [InlineData(Plus, "=(A1 * 2)+1")]
    [InlineData(Called, "=(LAMBDA(x, x + A1))(5)")]
    [InlineData("=LET(a, A1, b, 2, a+b)%", "=(A1 + 2)%")]
    [InlineData("=LET(a, A1:C1, a) B:B", "=(A1:C1) B:B")]
    public void Unnest_EverythingInlined_BracketsWhatTheLetWas(string formula, string expected) =>
        Assert.Equal(expected, Unnested(formula, s => new UnnestRowState(s.Key, s.Name, false)));

    [Theory]
    [InlineData(Plus)]
    [InlineData(Called)]
    public void Unnest_NoChange_IsTheFormulaAsItWas(string formula) =>
        Assert.Equal(formula, UnnestEngine.Unnest(formula).SynthesisedLet);

    [Fact]
    public void Unnest_ExplodedSteps_KeepTheRest() =>
        Assert.Equal("=LET(a, A1,sum1, SUM(a, 1),sum1 * 2)+1", Flat(UnnestEngine.Unnest("=LET(a, A1, SUM(a, 1)*2)+1").SynthesisedLet));

    // A name after the LET is the workbook's, whatever the LET calls its own.
    [Fact]
    public void Unnest_Rename_LeavesTheSameNameAfterTheLet() =>
        Assert.Equal("=LET(total, A1,total * 2)+a",
            Unnested("=LET(a, A1, a*2)+a", s => new UnnestRowState(s.Key, "total")));

    [Theory]
    [InlineData(Plus, "+1")]
    [InlineData(Called, "(5)")]
    public void Unnest_SavedResult_ReadsBack(string formula, string rest)
    {
        var rows = UnnestEngine.Unnest(formula).Steps.Select(s => new UnnestRowState(s.Key, "total")).ToList();
        var saved = UnnestEngine.Recompute(formula, rows).SynthesisedLet;

        Assert.Equal(rest, LetParser.Parse(saved).Trailing);
        Assert.Equal(saved, UnnestEngine.Unnest(saved).SynthesisedLet);
    }

    // ---------------- Refactor ----------------

    [Theory]
    [InlineData(Plus, "=LET(a, A1,a*2)+1")]
    [InlineData(Called, "=LET(a, A1,LAMBDA(x, x+a))(5)")]
    public void Refactor_KeepsTheRest(string formula, string expected)
    {
        var result = RefactorEngine.Refactor(formula, "Sheet1");

        Assert.Null(result.Diagnostic);
        Assert.Equal(expected, Flat(result.SynthesisedLet));
        Assert.Equal(result.SynthesisedLet, RefactorEngine.Refactor(result.SynthesisedLet, "Sheet1").SynthesisedLet);
    }

    [Theory]
    [InlineData(Plus, "=(A1*2)+1")]
    [InlineData(Called, "=(LAMBDA(x, x+A1))(5)")]
    public void Refactor_EverythingUnticked_BracketsWhatTheLetWas(string formula, string expected)
    {
        var rows = RefactorEngine.Refactor(formula, "Sheet1").Inputs
            .Select(r => new RefactorRowState(r.Key, r.Name, false)).ToList();

        Assert.Equal(expected, RefactorEngine.Recompute(formula, "Sheet1", rows).SynthesisedLet);
    }

    // A reference or name after the LET can't read the LET's names, so it stays as it is.
    [Fact]
    public void Refactor_Rename_LeavesWhatFollowsAlone()
    {
        const string formula = "=LET(a, A1, a*2)+A1+a";
        var rows = RefactorEngine.Refactor(formula, "Sheet1").Inputs
            .Select(r => new RefactorRowState(r.Key, "total")).ToList();

        Assert.Equal("=LET(total, A1,total*2)+A1+a",
            Flat(RefactorEngine.Recompute(formula, "Sheet1", rows).SynthesisedLet));
    }

    // ---------------- LET to LAMBDA ----------------

    [Theory]
    [InlineData(Plus, "+1")]
    [InlineData(Called, "(5)")]
    public void LetToLambda_Refuses(string formula, string rest)
    {
        var parsed = LetParser.Parse(formula);

        Assert.Contains(rest, LetToLambdaBuilder.Refusal(parsed));
        Assert.Throws<InvalidOperationException>(() => LetToLambdaBuilder.Build(
            new LambdaGenerationRequest("Calc", parsed, new[] { new InputChoice("a", "a", true) })));
    }

    [Fact]
    public void LetToLambda_WholeLet_IsNotRefused() =>
        Assert.Null(LetToLambdaBuilder.Refusal(LetParser.Parse("=LET(a, A1, a*2) ")));

    // ---------------- Gather ----------------

    [Theory]
    [InlineData("=LET(a, 1, a*2)+1", "LET(a, 1, a*2)+1")]
    [InlineData("=LET(a, 1, LAMBDA(x, x+a))(5)", "LET(a, 1, LAMBDA(x, x+a))(5)")]
    [InlineData("=LET(a, A1, a*2)+1", "LET(a, step_1, a*2)+1")]
    [InlineData("=LET(a, A1, LAMBDA(x, x+a))(5)", "LET(a, step_1, LAMBDA(x, x+a))(5)")]
    public void Gather_Helper_StaysOneStep(string helper, string expected)
    {
        var source = new StubCellSource()
            .WithFormula("A1", "=Z1+1")
            .WithFormula("B1", helper)
            .WithFormula("C1", "=B1*3+A1");

        var result = GatherEngine.Gather(source.Ref("C1"), source)!;

        Assert.DoesNotContain(result.Bindings, b => b.IsExpansion);
        var step = result.Bindings.Single(b => b.Source.A1Address == "B1");
        var a1 = result.Bindings.Single(b => b.Source.A1Address == "A1").Name;
        Assert.Equal(expected.Replace("step_1", a1), step.Rhs);
    }

    [Theory]
    [InlineData(Plus, "LET(a, {0}, a*2)+1")]
    [InlineData(Called, "LET(a, {0}, LAMBDA(x, x+a))(5)")]
    public void Gather_GatheredCell_KeepsTheRest(string formula, string expected)
    {
        var source = new StubCellSource().WithFormula("A1", "=Z1+1").WithFormula("B1", formula);

        var result = GatherEngine.Gather(source.Ref("B1"), source)!;

        var a1 = result.Bindings.Single(b => b.Source.A1Address == "A1").Name;
        Assert.Equal(string.Format(expected, a1), result.Body);
    }

    // ---------------- State ----------------

    private const string Step =
        "LET(p, GetVar(a, \"p\"), nextP, p + v, SetVars(\"p\", nextP))";

    private static StateEngine? State(string formula, string? definition = null) =>
        StateEngines.Read(formula, n => n == "walk" ? definition : null, Array.Empty<StateFoldKind>()).Engine;

    [Theory]
    [InlineData("&\"\"")]
    [InlineData("(5)")]
    [InlineData("+1")]
    public void State_NamedStepThatGoesOnAfterItsLet_IsNotAStep(string rest)
    {
        const string fold = "=REDUCE(SetVars(\"p\", 0), B1:B9, walk)";

        Assert.NotNull(State(fold, $"=LAMBDA(a, v, {Step})"));
        Assert.Null(State(fold, $"=LAMBDA(a, v, {Step}{rest})"));
    }

    [Theory]
    [InlineData("&\"\"")]
    [InlineData("(5)")]
    [InlineData("+1")]
    public void State_InlineAndUnfoldedStepsThatGoOn_AreNotSteps(string rest)
    {
        Assert.Null(State($"=REDUCE(SetVars(\"p\", 0), B1:B9, LAMBDA(a, v, {Step}{rest}))"));

        var let = "=" + Step.Replace("LET(", "LET(a, SetVars(\"p\", 0), v, B1, ");
        Assert.NotNull(StateEdit.Read(let));
        Assert.Null(StateEdit.Read(let + rest));
        Assert.Null(State(let + rest));
    }

    // The fold sits inside a LET that goes on: everything around it is kept as text.
    [Theory]
    [InlineData("+1")]
    [InlineData("(5)")]
    public void State_FoldInsideALetThatGoesOn_KeepsTheRest(string rest)
    {
        var engine = State($"=LET(r, REDUCE(SetVars(\"p\", 0), B1:B9, LAMBDA(a, v, {Step})), r){rest}");

        Assert.NotNull(engine);
        Assert.Equal(", r)" + rest, engine!.After);
    }
}
