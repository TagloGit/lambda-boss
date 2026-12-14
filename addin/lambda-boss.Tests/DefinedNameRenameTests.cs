using Xunit;

namespace LambdaBoss.Tests;

public class DefinedNameRenameTests
{
    // ------------------------------------------------------------ capture

    [Fact]
    public void ProbeCase_LetNameCapturesRenamedDefinedName()
    {
        // Phase 1 probe: renaming map to y turned =LET(y,1,map+y) into =LET(y,1,y+y).
        const string formula = "=LET(y,1,map+y)";
        var captures = DefinedNameRename.Captures(formula, "map", "y");

        var capture = Assert.Single(captures);
        Assert.Equal(formula.IndexOf("map", StringComparison.Ordinal), capture.Position);
        Assert.Equal("y", capture.CapturedBy.Name);
    }

    [Fact]
    public void ProbeCase_LetNameCapturesRenamedLambdaCall()
    {
        // Phase 1 probe: renaming LAMBDA name dbl to twice turned =LET(twice,5,dbl(twice)) into twice(twice).
        const string formula = "=LET(twice,5,dbl(twice))";
        var capture = Assert.Single(DefinedNameRename.Captures(formula, "dbl", "twice"));
        Assert.Equal(formula.IndexOf("dbl", StringComparison.Ordinal), capture.Position);
    }

    [Fact]
    public void LambdaParameterCaptures()
    {
        Assert.Single(DefinedNameRename.Captures("=MAP(a, LAMBDA(r, r * rate))", "rate", "r"));
    }

    [Fact]
    public void UseOutsideTheBindingsScope_NotCaptured()
    {
        Assert.Empty(DefinedNameRename.Captures("=map + LET(y, 1, y)", "map", "y"));
        Assert.Empty(DefinedNameRename.Captures("=LET(y, map, y)", "map", "y"));
    }

    [Fact]
    public void QualifiedUse_NotCaptured()
    {
        Assert.Empty(DefinedNameRename.Captures("=LET(y, 1, Sheet1!map + y)", "map", "y"));
    }

    [Fact]
    public void LetNameSpelledLikeOldName_IsNotAUse()
    {
        // The LET's own mp isn't the defined name, so nothing there is captured.
        Assert.Empty(DefinedNameRename.Captures("=LET(mp, 5, y, 1, mp + y)", "mp", "y"));
    }

    [Fact]
    public void NoBindingOfNewName_NoCaptures()
    {
        Assert.Empty(DefinedNameRename.Captures("=LET(x, 1, map + x)", "map", "y"));
    }

    // ------------------------------------------------------------ reads

    [Theory]
    [InlineData("=mp + 1", true)]
    [InlineData("=SUM(mp#)", true)]
    [InlineData("=INDEX(MP, 1, 1)", true)]
    [InlineData("=Sheet1!mp", true)]
    [InlineData("=LET(mp, 5, mp + 1)", false)]
    [InlineData("=LAMBDA(mp, mp * 2)", false)]
    [InlineData("=\"mp\"", false)]
    [InlineData("=mpx + amp", false)]
    [InlineData("=j[mp]", false)]
    public void Reads(string formula, bool expected)
    {
        Assert.Equal(expected, DefinedNameRename.Reads(formula, "mp"));
    }

    [Fact]
    public void Reads_LambdaCalledByName()
    {
        Assert.True(DefinedNameRename.Reads("=dbl(3)", "dbl"));
        Assert.False(DefinedNameRename.Reads("=LET(dbl, LAMBDA(v, v), dbl(3))", "dbl"));
    }

    [Fact]
    public void Reads_UnparseableFormula_False()
    {
        Assert.False(DefinedNameRename.Reads("=SUM(mp", "mp"));
    }

    [Fact]
    public void FreeUses_CarryQualifier()
    {
        var uses = DefinedNameRename.FreeUses("=mp + Sheet1!mp + 'Q1 data'!mp + LET(mp, 1, mp)", "mp");

        Assert.Equal(new string?[] { null, "Sheet1", "'Q1 data'" }, uses.Select(u => u.Qualifier).ToArray());
    }

    [Theory]
    [InlineData("=INDIRECT(\"mp\")", 1)]
    [InlineData("=INDIRECT(\"Sheet1!mp\") + INDIRECT(\"MP\")", 2)]
    [InlineData("=INDIRECT(\"mpx\")", 0)]
    [InlineData("=mp", 0)]
    [InlineData("=\"a mp b\" & \"mp\" & \"x\"", 2)]
    public void StringMentions(string formula, int expected)
    {
        Assert.Equal(expected, DefinedNameRename.StringMentions(formula, "mp"));
    }

    // ------------------------------------------------------------ validation

    private static readonly ExistingName[] Names =
    {
        new("mp", null),
        new("drivLU", null),
        new("loc", "Other"),
    };

    [Fact]
    public void FreeNewName_Allowed()
    {
        Assert.Null(DefinedNameRename.Refusal("mp", "mpGrid", null, Names));
    }

    [Fact]
    public void CaseOnlyChange_Allowed()
    {
        Assert.Null(DefinedNameRename.Refusal("mp", "MP", null, Names));
    }

    [Fact]
    public void TakenAtSameScope_Refused()
    {
        Assert.Contains("already", DefinedNameRename.Refusal("mp", "DRIVLU", null, Names));
        Assert.Contains("already", DefinedNameRename.Refusal("x", "LOC", "other", Names));
    }

    [Fact]
    public void SheetNameToWorkbookSpelling_Refused()
    {
        // Other's formulas reading the workbook mp would switch to Other!mp.
        var reason = DefinedNameRename.Refusal("loc", "MP", "Other", Names);
        Assert.Contains("workbook name", reason);
        Assert.Contains("shadow", reason);
    }

    [Fact]
    public void WorkbookNameToSheetLocalSpelling_Refused()
    {
        // Other's formulas reading the workbook mp would follow to loc and then read Other!loc.
        var reason = DefinedNameRename.Refusal("mp", "loc", null, Names);
        Assert.Contains("name on Other", reason);
        Assert.Contains("shadow", reason);
    }

    [Fact]
    public void SheetNameToAnotherSheetsSpelling_Refused()
    {
        Assert.Contains("name on Other", DefinedNameRename.Refusal("x", "LOC", "Case", Names));
    }

    [Fact]
    public void TableName_Refused()
    {
        var withTable = Names.Append(new ExistingName("j", null, IsTable: true)).ToList();
        Assert.Contains("Table", DefinedNameRename.Refusal("mp", "J", null, withTable));
        Assert.Contains("Table", DefinedNameRename.Refusal("loc", "j", "Other", withTable));
    }

    [Fact]
    public void XlPrefixedNewName_Refused()
    {
        Assert.Contains("_xl", DefinedNameRename.Refusal("mp", "_xlMap", null, Names));
        Assert.Contains("_xl", DefinedNameRename.Refusal("mp", "_XLPM.y", null, Names));
    }

    [Fact]
    public void DottedNewName_AllowedForDefinedNames()
    {
        Assert.Null(DefinedNameRename.Refusal("mp", "mp.old", null, Names));
    }

    [Theory]
    [InlineData("=BYROW(r, SUM)", "SUM", false)]
    [InlineData("=BYROW(r, LAMBDA(x, SUM(x)))", "SUM", false)]
    [InlineData("=Sheet1!SUM + 1", "SUM", true)]
    [InlineData("=INDEX(t, 1, 1)", "t", true)]
    [InlineData("=GROUPBY(a, b, SUM)", "SUM", false)]
    [InlineData("=MAP(map, LAMBDA(v, v))", "map", true)]
    [InlineData("=INDEX(rate, 1, 1) + map", "rate", true)]
    public void BareBuiltIns_AreNotNameUses(string formula, string name, bool expected)
    {
        Assert.Equal(expected, DefinedNameRename.Reads(formula, name));
    }

    [Theory]
    [InlineData("sp1")]
    [InlineData("mp2")]
    [InlineData("loc2")]
    [InlineData("XFD1048576")]
    [InlineData("RC")]
    [InlineData("t")]
    [InlineData("n")]
    [InlineData("C")]
    [InlineData("a b")]
    public void InvalidOrCellLike_Refused(string newName)
    {
        Assert.NotNull(DefinedNameRename.Refusal("mp", newName, null, Names));
    }

    [Fact]
    public void FunctionNames_Refused()
    {
        Assert.Contains("Excel function", DefinedNameRename.Refusal("mp", "XLOOKUP", null, Names));
        Assert.Contains("Excel function", DefinedNameRename.Refusal("mp", "sum", null, Names));
        Assert.Contains("library", DefinedNameRename.Refusal("mp", "birow", null, Names, new[] { "BIROW" }));
    }
}
