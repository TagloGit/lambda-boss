using Xunit;

namespace LambdaBoss.Tests;

/// <summary>
///     #578: a LET variable or LAMBDA parameter hides a workbook name of the same spelling, so
///     Gather never makes one that does. Each case gave a wrong answer in real Excel before the fix.
/// </summary>
public class GatherNameClashTests
{
    private static GatherResult Gather(
        StubCellSource source, string sink, bool next, WorkbookNames? names = null, params RowState[] rows)
    {
        var options = new GatherOptions(next, names ?? new WorkbookNames("Book1.xlsx"));
        var at = source.Ref(sink);
        return rows.Length == 0
            ? GatherEngine.Gather(at, new[] { at }, source, options)!
            : GatherEngine.Recompute(at, new[] { at }, source, rows, options)!;
    }

    private static string[] Names(GatherResult r) => r.Bindings.Select(b => b.Name).ToArray();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LabelLikeANamedRangeTheFormulaReads_IsSuffixed(bool next)
    {
        var source = new StubCellSource().WithLabel("A1", "Price").WithFormula("B2", "=A2*2+price");
        var names = new WorkbookNames().AddDefined("price");

        var r = Gather(source, "B2", next, names);

        Assert.Equal(new[] { "price_2" }, Names(r));
        Assert.Equal("price_2*2+price", r.Body);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnyWorkbookName_IsAvoided_WhateverItsScopeOrCase(bool next)
    {
        var source = new StubCellSource()
            .WithLabel("A1", "rate").WithLabel("B1", "Sales").WithLabel("C1", "nth").WithLabel("D1", "free")
            .WithFormula("F2", "=A2+B2+C2+D2");
        var names = new WorkbookNames()
            .AddDefined("'My Sheet'!RATE").AddTable("Sales").AddDefined("NTH").AddDefined("_xlfn.FREE");

        Assert.Equal(new[] { "rate_2", "sales_2", "nth_2", "free" }, Names(Gather(source, "F2", next, names)).OrderBy(n => n == "free" ? 3 : n == "nth_2" ? 2 : n == "sales_2" ? 1 : 0));
    }

    [Fact]
    public void SuffixedNameThatIsAlsoTaken_MovesOn()
    {
        var source = new StubCellSource().WithLabel("A1", "Price").WithFormula("B2", "=A2*2");
        var names = new WorkbookNames().AddDefined("price").AddDefined("price_2");

        Assert.Equal(new[] { "price_3" }, Names(Gather(source, "B2", true, names)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FallbackNames_SkipWorkbookNames(bool next)
    {
        var source = new StubCellSource().WithLiteral("A2").WithFormula("B2", "=A2*2").WithFormula("C2", "=B2+A2");
        var names = new WorkbookNames().AddDefined("step_1").AddDefined("input_1");

        var r = Gather(source, "C2", next, names);

        Assert.DoesNotContain("step_1", Names(r));
        Assert.DoesNotContain("input_1", Names(r));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void VariableFromAnInnerLet_IsRenamedOffAWorkbookName(bool next)
    {
        var source = new StubCellSource()
            .WithLabel("A1", "qty").WithLabel("C1", "total")
            .WithFormula("C2", "=LET(price, A2*2, price+SUM(t[price])+1)")
            .WithFormula("D2", "=C2+price");
        var names = new WorkbookNames().AddDefined("price");

        var r = Gather(source, "D2", next, names);

        Assert.Equal(new[] { "qty", "price_2", "total" }, Names(r));
        // The table column of the same name isn't the variable.
        Assert.Equal("price_2+SUM(t[price])+1", r.Bindings[2].Rhs);
        Assert.Equal("total+price", r.Body);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void VariableFromAnInnerLetInTheSink_IsRenamed(bool next)
    {
        var source = new StubCellSource().WithLabel("A1", "qty").WithFormula("D2", "=LET(price, price+A2, price*2)");
        var names = new WorkbookNames().AddDefined("price");

        var r = Gather(source, "D2", next, names);

        Assert.Equal("price+qty", r.Bindings[1].Rhs);
        Assert.Equal("price_2*2", r.Body);
    }

    [Fact]
    public void BareWorkbookName_IsNotTakenForABinding()
    {
        // `p, price` must stay a row: `price` is the workbook's, not an existing binding.
        var source = new StubCellSource().WithFormula("D2", "=LET(p, price, q, p*A2, q+p)");
        var names = new WorkbookNames().AddDefined("price");

        var r = Gather(source, "D2", true, names);

        Assert.Contains(r.Bindings, b => b.Name == "p" && b.Rhs == "price");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NameTheFormulasRead_IsAvoided_EvenWhenTheWorkbookDoesNotListIt(bool next)
    {
        // An add-in's function is called like a LAMBDA but isn't in the workbook's names.
        var source = new StubCellSource().WithLabel("A1", "Lookup id").WithFormula("B2", "=LOOKUPID(A2)+1");

        Assert.Equal(new[] { "lookupId_2" }, Names(Gather(source, "B2", next)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LabelLikeALambdaParameterInTheFormula_IsNotCaptured(bool next)
    {
        var source = new StubCellSource().WithLabel("A1", "v").WithFormula("B2", "=SUM(MAP({1;2},LAMBDA(v,v*A2)))");

        var r = Gather(source, "B2", next);

        Assert.Equal("SUM(MAP({1;2},LAMBDA(v,v*v_2)))", r.Body);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NativeFunctionName_StaysAsItIs(bool next)
    {
        // Real Excel: LET(max, 4, MAX(max, 1)) calls the built-in, so there is nothing to hide.
        var source = new StubCellSource().WithLabel("A1", "Max").WithFormula("B2", "=MAX(A2,1)+A2");

        Assert.Equal(new[] { "max" }, Names(Gather(source, "B2", next)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StepOnAnotherSheet_KeepsReadingItsOwnSheetsName(bool next)
    {
        var source = new StubCellSource()
            .WithFormula("'My Data'!B2", "=both*B1")
            .WithFormula("B8", "='My Data'!B2+1");
        var names = new WorkbookNames("Book1.xlsx").AddDefined("both").AddDefined("'My Data'!both");

        var step = Gather(source, "B8", next, names).Bindings.Single(b => b.Role == BindingRole.Step);

        Assert.StartsWith("'My Data'!both*", step.Rhs);
    }

    [Fact]
    public void StepOnAnotherSheet_KeepsReadingTheWorkbookNameTheStartSheetAlsoHas()
    {
        var source = new StubCellSource().WithFormula("Data!B2", "=both*B1").WithFormula("B8", "=Data!B2+1");
        var names = new WorkbookNames("My book.xlsx").AddDefined("both").AddDefined("Sheet1!both");

        var step = Gather(source, "B8", true, names).Bindings.Single(b => b.Role == BindingRole.Step);

        Assert.StartsWith("'My book.xlsx'!both*", step.Rhs);
    }

    [Fact]
    public void Qualify_LeavesBoundNamesAndOtherNamesAlone()
    {
        var names = new WorkbookNames("B.xlsx").AddDefined("Data!rate").AddDefined("Data!fn").AddDefined("price");

        Assert.Equal(
            "=LET(rate,1,rate*price)+Data!rate+Data!fn(2)+Data!rate",
            names.QualifyFor("=LET(rate,1,rate*price)+rate+fn(2)+Data!rate", "Data", "Main"));
        Assert.Equal("=rate", names.QualifyFor("=rate", "Main", "Data2"));
        Assert.Equal("=rate", names.QualifyFor("=rate", "data", "DATA"));
    }

    [Fact]
    public void SavedLambda_ParametersAvoidWorkbookNames()
    {
        var source = new StubCellSource().WithLabel("A1", "Price").WithFormula("B2", "=A2*2+price");
        var r = Gather(source, "B2", true, new WorkbookNames().AddDefined("price"));

        var lambda = GatherLambdaBuilder.Build("calc", r.Bindings, r.Body!)!;

        Assert.Equal("=LAMBDA(\n    price_2,\n    price_2*2+price\n)", lambda.Formula);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TypedNameThatClashes_NeverReachesTheFormulaAsTyped(bool next)
    {
        var source = new StubCellSource().WithLabel("A1", "qty").WithFormula("B2", "=A2*2+price");
        var row = new RowState(new FormulaRef(source.Ref("A2")), NameOverride: "Price");

        var r = Gather(source, "B2", next, new WorkbookNames().AddDefined("price"), row);

        Assert.Equal(new[] { "Price_2" }, Names(r));
    }

    [Fact]
    public void Dialog_RefusesATypedNameThatClashes_AndSaysWhy()
    {
        var source = new StubCellSource().WithLabel("A1", "qty").WithFormula("B2", "=A2*2+price");
        var reserved = Gather(source, "B2", true, new WorkbookNames().AddDefined("Nth")).ReservedNames;

        Assert.Contains("'nth'", GatherNameValidator.Problem("nth", reserved));
        Assert.Contains("'price'", GatherNameValidator.Problem("price", reserved));
        Assert.Null(GatherNameValidator.Problem("qty", reserved));
        Assert.NotNull(GatherNameValidator.Problem("not a name", reserved));
    }
}
