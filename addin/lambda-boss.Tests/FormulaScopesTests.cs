using Xunit;

namespace LambdaBoss.Tests;

public class FormulaScopesTests
{
    private static string Describe(FormulaScopes scopes) =>
        string.Join(" ", scopes.Uses.Select(u =>
            u.Binding == null ? $"{u.Name}:free" : $"{u.Name}:{u.Binding.NameStart}"));

    [Fact]
    public void LetBindings_ScopeExcludesOwnValue()
    {
        const string formula = "=LET(a, 1, b, a + 1, a + b)";
        var scopes = FormulaScopes.Analyze(formula);

        var a = scopes.Bindings[0];
        Assert.Equal("a", a.Name);
        Assert.Equal(BindingKind.LetName, a.Kind);
        Assert.Equal(formula.IndexOf("a,", StringComparison.Ordinal), a.NameStart);
        Assert.False(a.InScope(formula.IndexOf("1,", StringComparison.Ordinal)));
        Assert.True(a.InScope(formula.IndexOf("a + 1", StringComparison.Ordinal)));
        Assert.All(scopes.Uses, u => Assert.NotNull(u.Binding));
    }

    [Fact]
    public void FreeAndBoundUses()
    {
        var scopes = FormulaScopes.Analyze("=x+LET(x,1,x)");
        Assert.Equal("x:free x:7", Describe(scopes));
    }

    [Fact]
    public void CellRefs_Booleans_Builtins_Structured_AreNotNames()
    {
        var scopes = FormulaScopes.Analyze("=SUM(A1:B2, $C$3, Sheet1!D4, j[Down], TRUE, A:A, Data!A:B) + mp");
        Assert.Equal("mp:free", Describe(scopes));
    }

    [Fact]
    public void ColumnRangeWithLetName_IsAUse()
    {
        // In Excel a LET name wins over the column: LET(b, A1:A3, b:b).
        var scopes = FormulaScopes.Analyze("=LET(b, A1:A3, ROWS(b:b))");
        Assert.Equal("b:5 b:5", Describe(scopes));
    }

    [Fact]
    public void OptionalParameter_BindsBareName()
    {
        var scopes = FormulaScopes.Analyze("=LAMBDA([x], x)");
        var x = Assert.Single(scopes.Bindings);
        Assert.Equal(BindingKind.OptionalLambdaParameter, x.Kind);
        Assert.Equal("x", x.Name);
        Assert.Equal(9, x.NameStart);
        Assert.Equal("x:9", Describe(scopes));
    }

    [Fact]
    public void LambdaParameters_VisibleOnlyInBody()
    {
        var scopes = FormulaScopes.Analyze("=LAMBDA(p, q, p + q)(p, 1)");
        Assert.Equal("p:8 q:11 p:free", Describe(scopes));
    }

    [Fact]
    public void BuiltinCall_ExactCaseBindingIsUse()
    {
        // A binding written in capitals and called the same way is the binding (as ApplyRenames does).
        Assert.Equal("v:17 MAX:5 MAX:5", Describe(FormulaScopes.Analyze("=LET(MAX, LAMBDA(v, v), MAX(MAX))")));
    }

    [Fact]
    public void BuiltinCall_OtherCaseBindingIsTheFunction()
    {
        Assert.Equal("max:5", Describe(FormulaScopes.Analyze("=LET(max, 5, MAX(max, 1))")));
    }

    [Fact]
    public void UnknownCall_IsAFreeName()
    {
        Assert.Equal("dbl:free", Describe(FormulaScopes.Analyze("=dbl(3) + _xlfn.XLOOKUP(1, 2, 3)")));
    }

    [Fact]
    public void Visible_IsInnermostFirst()
    {
        var scopes = FormulaScopes.Analyze("=LET(a, 1, LET(b, 2, a + b))");
        var use = scopes.Uses.First(u => u.Name == "a");
        Assert.Equal(new[] { "b", "a" }, use.Visible.Select(b => b.Name).ToArray());
    }

    [Fact]
    public void Siblings_AndOuter()
    {
        var scopes = FormulaScopes.Analyze("=LET(a, 1, b, 2, LAMBDA(c, c)(a + b))");
        var c = scopes.Bindings.Single(b => b.Name == "c");
        Assert.Equal(new[] { "b", "a" }, c.Outer.Select(b => b.Name).ToArray());
        var a = scopes.Bindings.Single(b => b.Name == "a");
        Assert.Equal(new[] { "b" }, a.Siblings.Select(b => b.Name).ToArray());
    }

    [Fact]
    public void UnparseableFormula_TryAnalyzeNull()
    {
        Assert.Null(FormulaScopes.TryAnalyze("=LET(x, 1"));
    }

    [Theory]
    [InlineData("sp1")]
    [InlineData("mp2")]
    [InlineData("loc2")]
    [InlineData("xfd1")]
    [InlineData("rc")]
    [InlineData("R1C")]
    [InlineData("t")]
    [InlineData("N")]
    [InlineData("_xl")]
    [InlineData("_xlfn.FOO")]
    [InlineData("_XLnm.Print_Area")]
    public void NameRules_RefuseCellLikeAndTN(string name)
    {
        Assert.NotNull(NameRules.InvalidReason(name));
    }

    [Theory]
    [InlineData("map")]
    [InlineData("rcx")]
    [InlineData("tt")]
    [InlineData("drivLU")]
    [InlineData("_x")]
    [InlineData("_map")]
    public void NameRules_AllowOrdinaryNames(string name)
    {
        Assert.Null(NameRules.InvalidReason(name));
    }
}
