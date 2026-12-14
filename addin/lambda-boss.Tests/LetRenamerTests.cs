using Xunit;

namespace LambdaBoss.Tests;

public class LetRenamerTests
{
    /// <summary>Renames the <paramref name="occurrence" />-th binding written as <paramref name="oldName" />.</summary>
    private static LetRenameResult RenameNth(string formula, string oldName, string newName, int occurrence = 0,
        IEnumerable<string>? library = null)
    {
        var binding = FormulaScopes.Analyze(formula).Bindings
            .Where(b => b.Name == oldName)
            .ElementAt(occurrence);
        return LetRenamer.Rename(formula, binding.NameStart, newName, library);
    }

    private static string Renamed(string formula, string oldName, string newName, int occurrence = 0)
    {
        var result = RenameNth(formula, oldName, newName, occurrence);
        Assert.True(result.Succeeded, result.Refusal);
        return result.Formula!;
    }

    private static string Refusal(string formula, string oldName, string newName, int occurrence = 0,
        IEnumerable<string>? library = null)
    {
        var result = RenameNth(formula, oldName, newName, occurrence, library);
        Assert.False(result.Succeeded, $"expected a refusal, got {result.Formula}");
        return result.Refusal!;
    }

    // ------------------------------------------------------------ renames

    [Fact]
    public void SimpleLet_RenamesBindingAndUses()
    {
        Assert.Equal("=LET(total, 1, total + total)", Renamed("=LET(x, 1, x + x)", "x", "total"));
    }

    [Fact]
    public void LaterValuesSeeTheName()
    {
        Assert.Equal("=LET(a, 1, b, a * 2, a + b)", Renamed("=LET(x, 1, b, x * 2, x + b)", "x", "a"));
    }

    [Fact]
    public void OuterFreeName_LeftAlone_WhenRenamingInnerLet()
    {
        Assert.Equal("=x+LET(y,1,y)", Renamed("=x+LET(x,1,x)", "x", "y"));
    }

    [Fact]
    public void InnerLambdaParameter_LeftAlone_WhenRenamingOuterLet()
    {
        Assert.Equal(
            "=LET(v, 1, v + MAP(a, LAMBDA(x, x * 2)))",
            Renamed("=LET(x, 1, x + MAP(a, LAMBDA(x, x * 2)))", "x", "v"));
    }

    [Fact]
    public void InnerLambdaParameter_RenamedAlone()
    {
        Assert.Equal(
            "=LET(x, 1, x + MAP(a, LAMBDA(e, e * 2)))",
            Renamed("=LET(x, 1, x + MAP(a, LAMBDA(x, x * 2)))", "x", "e", occurrence: 1));
    }

    [Fact]
    public void NestedLet_InnerShadows_OuterRenameStopsAtIt()
    {
        Assert.Equal(
            "=LET(o, 1, o + LET(x, 2, x) + o)",
            Renamed("=LET(x, 1, x + LET(x, 2, x) + x)", "x", "o"));
    }

    [Fact]
    public void NestedLet_InnerRenameLeavesOuter()
    {
        Assert.Equal(
            "=LET(x, 1, x + LET(i, 2, i) + x)",
            Renamed("=LET(x, 1, x + LET(x, 2, x) + x)", "x", "i", occurrence: 1));
    }

    [Fact]
    public void InnerLetValue_ReadsOuterBinding()
    {
        // The inner x's own value reads the outer x: it isn't in scope there yet.
        Assert.Equal(
            "=LET(o, 1, LET(x, o + 1, x))",
            Renamed("=LET(x, 1, LET(x, x + 1, x))", "x", "o"));
    }

    [Fact]
    public void OwnValue_DoesNotSeeTheName()
    {
        // x in its own value is a defined name x, not the binding.
        Assert.Equal("=LET(y, x + 1, y)", Renamed("=LET(x, x + 1, x)", "x", "y"));
    }

    [Fact]
    public void OptionalParameter_RenamedInsideBrackets()
    {
        Assert.Equal(
            "=LAMBDA(a, [step], IF(ISOMITTED(step), a, a + step))",
            Renamed("=LAMBDA(a, [b], IF(ISOMITTED(b), a, a + b))", "b", "step"));
    }

    [Fact]
    public void LetBoundLambda_CalledByName()
    {
        Assert.Equal(
            "=LET(twice, LAMBDA(v, v * 2), twice(3) + twice(4))",
            Renamed("=LET(dbl, LAMBDA(v, v * 2), dbl(3) + dbl(4))", "dbl", "twice"));
    }

    [Fact]
    public void SheetQualifiedName_NeverBound()
    {
        Assert.Equal(
            "=LET(m, 1, m + Sheet1!mp + 'My Sheet'!mp + Book1.xlsx!mp)",
            Renamed("=LET(mp, 1, mp + Sheet1!mp + 'My Sheet'!mp + Book1.xlsx!mp)", "mp", "m"));
    }

    [Fact]
    public void StructuredReference_NeverBound()
    {
        Assert.Equal("=LET(k, 1, k + SUM(j[Down]))", Renamed("=LET(j, 1, j + SUM(j[Down]))", "j", "k"));
    }

    [Fact]
    public void NamesInsideStrings_Untouched()
    {
        Assert.Equal(
            "=LET(m, 1, m & \"x\" & INDIRECT(\"x\"))",
            Renamed("=LET(x, 1, x & \"x\" & INDIRECT(\"x\"))", "x", "m"));
    }

    [Fact]
    public void WhitespaceAndLineBreaks_Preserved()
    {
        var formula = "=LET(\r\n    x,   1,\n\ty,  x  *  2,\n    x +\n y\n)";
        Assert.Equal("=LET(\r\n    val,   1,\n\ty,  val  *  2,\n    val +\n y\n)", Renamed(formula, "x", "val"));
    }

    [Fact]
    public void CaseInsensitiveUses()
    {
        Assert.Equal("=LET(Total, 1, Total + Total)", Renamed("=LET(Sum1x, 1, SUM1X + sum1x)", "Sum1x", "Total"));
    }

    [Fact]
    public void CaseOnlyRename_Allowed()
    {
        Assert.Equal("=LET(Rate, 1, Rate * 2)", Renamed("=LET(rate, 1, rate * 2)", "rate", "Rate"));
    }

    [Fact]
    public void SameName_ReturnsFormulaUnchanged()
    {
        Assert.Equal("=LET(x, 1, x)", Renamed("=LET(x, 1, x)", "x", "x"));
    }

    [Fact]
    public void BuiltInCall_NotAUseOfSameSpelledBinding()
    {
        // Excel writes built-ins in capitals: MAX( is the function, max is the LET name.
        Assert.Equal("=LET(top, 5, MAX(top, 1))", Renamed("=LET(max, 5, MAX(max, 1))", "max", "top"));
    }

    [Fact]
    public void LetNameSpelledLikeFunction_UsedAsValue()
    {
        Assert.Equal("=LET(s, 1, s + 1)", Renamed("=LET(sum, 1, sum + 1)", "sum", "s"));
    }

    [Fact]
    public void XlfnPrefixedLetAndLambda_Recognised()
    {
        Assert.Equal(
            "=_xlfn.LET(_xlpm.y, 1, _xlfn.LAMBDA(_xlpm.p, _xlpm.p + _xlpm.y)(2))",
            Renamed("=_xlfn.LET(_xlpm.x, 1, _xlfn.LAMBDA(_xlpm.p, _xlpm.p + _xlpm.x)(2))", "x", "y"));
    }

    [Fact]
    public void SpillAndRangeUses_Renamed()
    {
        Assert.Equal("=LET(rg, A1#, ROWS(rg#) + ROWS(rg))", Renamed("=LET(g, A1#, ROWS(g#) + ROWS(g))", "g", "rg"));
    }

    [Fact]
    public void CellLikeLetName_ShadowsCell()
    {
        // Excel lets LET(x1, 5, x1) shadow the cell.
        Assert.Equal("=LET(first, 5, first + A1)", Renamed("=LET(x1, 5, x1 + A1)", "x1", "first"));
    }

    [Fact]
    public void LambdaInvokedInline_ArgumentOutsideScope()
    {
        Assert.Equal("=LAMBDA(q, q + 1)(x)", Renamed("=LAMBDA(x, x + 1)(x)", "x", "q"));
    }

    [Fact]
    public void RenameByNameAndPosition_UsesInnermostAtCaret()
    {
        const string formula = "=LET(x, 1, x + LET(x, 2, x * 10))";
        var caret = formula.IndexOf("x * 10", StringComparison.Ordinal);
        var result = LetRenamer.Rename(formula, "x", caret, "inner");
        Assert.Equal("=LET(x, 1, x + LET(inner, 2, inner * 10))", result.Formula);
    }

    [Fact]
    public void RenameAtNonBinding_Refused()
    {
        var result = LetRenamer.Rename("=LET(x, 1, x)", 0, "y");
        Assert.False(result.Succeeded);
    }

    // ------------------------------------------------------------ refusals

    [Theory]
    [InlineData("A1")]
    [InlineData("sp1")]
    [InlineData("mp2")]
    [InlineData("loc2")]
    [InlineData("XFD1")]
    [InlineData("R1C1")]
    [InlineData("rc")]
    [InlineData("r2c")]
    [InlineData("t")]
    [InlineData("N")]
    [InlineData("TRUE")]
    [InlineData("1x")]
    [InlineData("has space")]
    [InlineData("")]
    [InlineData("a.b")]
    [InlineData("_xlf")]
    [InlineData("_XLPM.y")]
    public void InvalidNewName_Refused(string newName)
    {
        Refusal("=LET(x, 1, x)", "x", newName);
    }

    [Fact]
    public void XlPrefixedName_Refused_SoTheCallKeepsResolving()
    {
        // Accepted, _xlf(1) would read as a built-in and the binding would lose its use.
        Assert.Contains("_xl", Refusal("=LET(f,LAMBDA(a,a),f(1))", "f", "_xlf"));
    }

    [Fact]
    public void DottedNewName_RefusedForLet()
    {
        Assert.Contains("'.'", Refusal("=LET(x, 1, x)", "x", "x.total"));
    }

    [Fact]
    public void QualifiedRangeEndingInLetName_IsAUse()
    {
        // Only a column or cell at the end of Sheet1!A1:… is on the sheet; another name is read.
        Assert.Equal(
            "=LET(endCell, B5, SUM(Sheet1!A1:endCell) + SUM(Sheet1!A:b))",
            Renamed("=LET(total, B5, SUM(Sheet1!A1:total) + SUM(Sheet1!A:b))", "total", "endCell"));
    }

    [Theory]
    [InlineData("SUM")]
    [InlineData("xlookup")]
    public void FunctionName_Refused(string newName)
    {
        Assert.Contains("Excel function", Refusal("=LET(x, 1, x)", "x", newName));
    }

    [Fact]
    public void LibraryLambdaName_Refused()
    {
        Assert.Contains("library", Refusal("=LET(x, 1, x)", "x", "Gridwhere", library: new[] { "GRIDWHERE" }));
    }

    [Fact]
    public void SiblingName_Refused()
    {
        Refusal("=LET(x, 1, y, 2, x + y)", "x", "y");
        Refusal("=LET(x, 1, y, 2, x + y)", "y", "X");
        Refusal("=LAMBDA(a, b, a + b)", "a", "b");
    }

    [Fact]
    public void OuterBindingInScopeAtBinding_Refused()
    {
        Refusal("=LET(y, 1, LET(x, 2, x + y))", "x", "y");
    }

    [Fact]
    public void InnerBindingAtAUse_Refused()
    {
        // Renaming x to y would make the x inside the inner LET read the inner y.
        Refusal("=LET(x, 1, LET(y, 2, x + y))", "x", "y");
        Refusal("=LET(x, 1, MAP(a, LAMBDA(y, x + y)))", "x", "y");
    }

    [Fact]
    public void InnerBindingWithoutUses_Allowed()
    {
        // The inner y holds no use of x, so it just shadows the renamed name there.
        Assert.Equal("=LET(y, 1, y + LET(y, 2, y))", Renamed("=LET(x, 1, x + LET(y, 2, y))", "x", "y"));
    }

    [Fact]
    public void FreeNameInScope_WouldBeCaptured_Refused()
    {
        Assert.Contains("capture", Refusal("=LET(x, 1, x + mp)", "x", "mp"));
        Assert.Contains("capture", Refusal("=LET(x, 1, x + MP(2))", "x", "mp"));
    }

    [Fact]
    public void FreeNameOutsideScope_Allowed()
    {
        // mp before the LET and in x's own value isn't in x's scope.
        Assert.Equal("=mp+LET(mp, 1, mp)", Renamed("=mp+LET(x, 1, x)", "x", "mp"));
        Assert.Equal("=LET(mp, mp + 1, mp)", Renamed("=LET(x, mp + 1, x)", "x", "mp"));
    }

    [Fact]
    public void QualifiedNameInScope_NotCaptured()
    {
        Assert.Equal("=LET(mp, 1, mp + Sheet1!mp)", Renamed("=LET(x, 1, x + Sheet1!mp)", "x", "mp"));
    }

    // ------------------------------------------------------------ pick list

    [Fact]
    public void Bindings_ListsNameKindWhere()
    {
        var items = LetRenamer.Bindings("=LET(f, LAMBDA(v, [w], v + w), x, MAP(a, LAMBDA(e, f(e))), x)");

        Assert.Collection(items,
            i => Assert.Equal(("f", BindingKind.LetName, "LET name", 1), (i.Name, i.Kind, i.Where, i.Uses)),
            i => Assert.Equal(("v", BindingKind.LambdaParameter, "LAMBDA parameter in f", 1),
                (i.Name, i.Kind, i.Where, i.Uses)),
            i => Assert.Equal(("w", BindingKind.OptionalLambdaParameter, "optional LAMBDA parameter in f", 1),
                (i.Name, i.Kind, i.Where, i.Uses)),
            i => Assert.Equal(("x", BindingKind.LetName, "LET name", 1), (i.Name, i.Kind, i.Where, i.Uses)),
            i => Assert.Equal(("e", BindingKind.LambdaParameter, "LAMBDA parameter in MAP", 1),
                (i.Name, i.Kind, i.Where, i.Uses)));
    }

    [Fact]
    public void Bindings_NoLet_Empty()
    {
        Assert.Empty(LetRenamer.Bindings("=SUM(A1:A3)+mp"));
    }
}
