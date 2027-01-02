using Xunit;

#pragma warning disable CA1707

namespace LambdaBoss.Tests;

/// <summary>Spec 0022 (lambda-boss#536), phase 1: the pure rules behind Ctrl+Shift+N and the Name Box guard.</summary>
public class NameReferenceRulesTests
{
    // A spill at E2:E251 on Case.
    private static readonly SelectionSpill Spill = new(new CellRect(2, 5, 250, 1));

    // Table j at C1:E400: header row 1, body 2..400, columns Day (C), Team (D), Down (E).
    private static readonly TableInfo Table = new("j",
        new CellRect(1, 3, 1, 3), new CellRect(2, 3, 399, 3), null,
        new[] { new TableColumnInfo("Day", 3), new TableColumnInfo("Team", 4), new TableColumnInfo("Down", 5) });

    private static NameSelection Sel(params CellRect[] areas) => new("Case", areas);

    [Fact]
    public void SpillAnchorAlone_IsTheSpillReference_ThenFixed()
    {
        var opts = NameReferenceRules.Options(Sel(new CellRect(2, 5, 1, 1)) with { Spill = Spill });

        Assert.Equal(2, opts.Count);
        Assert.Equal("=Case!$E$2#", opts[0].RefersTo);
        Assert.Equal(NameReferenceKind.Spill, opts[0].Kind);
        Assert.Equal("=Case!$E$2", opts[1].RefersTo);
        Assert.Equal(NameReferenceKind.Fixed, opts[1].Kind);
        Assert.Null(opts[1].Warning);
    }

    [Fact]
    public void ExactSpillRectangle_IsTheSpillReference()
    {
        var opts = NameReferenceRules.Options(Sel(new CellRect(2, 5, 250, 1)) with { Spill = Spill });

        Assert.Equal("=Case!$E$2#", opts[0].RefersTo);
        Assert.Equal("=Case!$E$2:$E$251", opts[^1].RefersTo);
    }

    [Fact]
    public void PartOfASpill_IsFixedWithAWarning()
    {
        var opts = NameReferenceRules.Options(Sel(new CellRect(2, 5, 100, 1)) with { Spill = Spill });

        var only = Assert.Single(opts);
        Assert.Equal("=Case!$E$2:$E$101", only.RefersTo);
        Assert.Contains("part of the spill E2# (E2:E251)", only.Warning);
    }

    [Fact]
    public void WholeTableColumnBody_IsTheColumnReference()
    {
        var opts = NameReferenceRules.Options(Sel(new CellRect(2, 5, 399, 1)) with { Table = Table });

        Assert.Equal("=j[Down]", opts[0].RefersTo);
        Assert.Equal(NameReferenceKind.TableColumn, opts[0].Kind);
        Assert.Equal("=Case!$E$2:$E$400", opts[1].RefersTo);
        Assert.Null(opts[1].Warning);
    }

    [Fact]
    public void WholeTableColumnWithHeader_IsTheAllReference()
    {
        var opts = NameReferenceRules.Options(Sel(new CellRect(1, 4, 400, 1)) with { Table = Table });

        Assert.Equal("=j[[#All],[Team]]", opts[0].RefersTo);
        Assert.Equal(NameReferenceKind.TableColumnWithHeader, opts[0].Kind);
    }

    [Fact]
    public void ColumnWithHeader_WhenTheTableHasTotals_IsHeadersAndData()
    {
        var withTotals = Table with { Totals = new CellRect(401, 3, 1, 3) };

        var headerAndBody = NameReferenceRules.Options(Sel(new CellRect(1, 4, 400, 1)) with { Table = withTotals });
        var all = NameReferenceRules.Options(Sel(new CellRect(1, 4, 401, 1)) with { Table = withTotals });

        Assert.Equal("=j[[#Headers],[#Data],[Team]]", headerAndBody[0].RefersTo);
        Assert.Equal("=j[[#All],[Team]]", all[0].RefersTo);
    }

    [Fact]
    public void WholeTableBody_IsTheTable()
    {
        var opts = NameReferenceRules.Options(Sel(new CellRect(2, 3, 399, 3)) with { Table = Table });

        Assert.Equal("=j", opts[0].RefersTo);
        Assert.Equal(NameReferenceKind.Table, opts[0].Kind);
        Assert.Equal("=Case!$C$2:$E$400", opts[1].RefersTo);
    }

    [Fact]
    public void TheDownsCase_ShortColumnInATable_WarnsOfTheDataBelow()
    {
        // downs = E2:E251, the column goes to E400.
        var sel = Sel(new CellRect(2, 5, 250, 1)) with { Table = Table, DataBelow = new CellRect(252, 5, 149, 1) };

        var only = Assert.Single(NameReferenceRules.Options(sel));

        Assert.Equal("=Case!$E$2:$E$251", only.RefersTo);
        Assert.Contains("Covers part of Table j.", only.Warning);
        Assert.Contains("E252:E400 below isn't in the name.", only.Warning);
    }

    [Fact]
    public void PlainRangeWithDataBelow_Warns()
    {
        var sel = Sel(new CellRect(2, 5, 250, 1)) with { DataBelow = new CellRect(252, 5, 149, 1) };

        var only = Assert.Single(NameReferenceRules.Options(sel));

        Assert.Equal("E252:E400 below isn't in the name.", only.Warning);
    }

    [Fact]
    public void SingleCellWithDataBelow_DoesNotWarn()
    {
        var sel = Sel(new CellRect(2, 5, 1, 1)) with { DataBelow = new CellRect(3, 5, 10, 1) };

        Assert.Null(Assert.Single(NameReferenceRules.Options(sel)).Warning);
    }

    [Fact]
    public void ExactSpillWithDataBelow_DoesNotWarn()
    {
        var sel = Sel(new CellRect(2, 5, 250, 1)) with { Spill = Spill, DataBelow = new CellRect(252, 5, 3, 1) };

        Assert.All(NameReferenceRules.Options(sel), o => Assert.Null(o.Warning));
    }

    [Fact]
    public void PlainRange_IsTheFixedRangeAsTheNameBoxWritesIt()
    {
        var only = Assert.Single(NameReferenceRules.Options(Sel(new CellRect(1, 1, 9, 2))));

        Assert.Equal("=Case!$A$1:$B$9", only.RefersTo);
        Assert.Null(only.Warning);
    }

    [Fact]
    public void SeveralAreas_AreFixedOnly()
    {
        var sel = Sel(new CellRect(2, 5, 1, 1), new CellRect(5, 7, 3, 1)) with { Spill = Spill };

        var only = Assert.Single(NameReferenceRules.Options(sel));

        Assert.Equal("=Case!$E$2,Case!$G$5:$G$7", only.RefersTo);
        Assert.Equal(NameReferenceKind.Fixed, only.Kind);
    }

    [Theory]
    [InlineData("My Sheet", "='My Sheet'!$A$1#")]
    [InlineData("Tim's", "='Tim''s'!$A$1#")]
    [InlineData("2024", "='2024'!$A$1#")]
    [InlineData("AB12", "='AB12'!$A$1#")]
    [InlineData("R1C1", "='R1C1'!$A$1#")]
    [InlineData("Sheet1", "=Sheet1!$A$1#")]
    [InlineData("Data_v2.1", "=Data_v2.1!$A$1#")]
    public void SheetNames_AreQuotedWhenTheyNeedIt(string sheet, string expected)
    {
        var sel = new NameSelection(sheet, new CellRect(1, 1, 1, 1)) { Spill = new SelectionSpill(new CellRect(1, 1, 5, 1)) };

        Assert.Equal(expected, NameReferenceRules.Options(sel)[0].RefersTo);
    }

    [Fact]
    public void WholeColumn_IsWrittenAsTheNameBoxDoes()
    {
        var only = Assert.Single(NameReferenceRules.Options(Sel(new CellRect(1, 2, CellRect.MaxRow, 1))));

        Assert.Equal("=Case!$B:$B", only.RefersTo);
    }

    [Theory]
    [InlineData("Down", "[Down]")]
    [InlineData("Net Sales", "[Net Sales]")]
    [InlineData("Net $", "[[Net $]]")]
    [InlineData("Q#1", "[[Q'#1]]")]
    [InlineData("a[b]", "[[a'[b']]]")]
    public void TableColumnNames_AreEscaped(string column, string expected)
    {
        Assert.Equal(expected, NameReferenceRules.ColumnRef(column));
    }
}

public class NameDefinitionRulesTests
{
    [Theory]
    [InlineData("sp1")]
    [InlineData("mp2")]
    [InlineData("loc2")]
    [InlineData("A1")]
    [InlineData("xfd1048576")]
    [InlineData("XFD1")]
    [InlineData("R1C1")]
    [InlineData("r5c")]
    [InlineData("RC")]
    [InlineData("rc7")]
    [InlineData("R")]
    [InlineData("c")]
    [InlineData("C12")]
    public void CellLikeNames_AreCellLike(string name)
    {
        Assert.True(NameDefinitionRules.IsCellLike(name));
    }

    [Theory]
    [InlineData("xfe1")] // past the last column
    [InlineData("a1048577")] // past the last row
    [InlineData("loc2a")]
    [InlineData("downs")]
    [InlineData("mp")]
    [InlineData("rcx")]
    public void OtherNames_AreNotCellLike(string name)
    {
        Assert.False(NameDefinitionRules.IsCellLike(name));
    }

    [Theory]
    [InlineData("sp1")]
    [InlineData("mp2")]
    [InlineData("loc2")]
    [InlineData("R5C")]
    [InlineData("RC")]
    [InlineData("t")]
    [InlineData("T")]
    [InlineData("n")]
    [InlineData("SUM")]
    [InlineData("xlookup")]
    [InlineData("TRUE")]
    [InlineData("1abc")]
    [InlineData("my name")]
    [InlineData("")]
    [InlineData("_xlTotal")]
    [InlineData("_XLfoo")]
    [InlineData("Print_Area")]
    [InlineData("print_titles")]
    [InlineData("_FilterDatabase")]
    public void Validate_RefusesUnusableNames(string name)
    {
        Assert.False(NameDefinitionRules.Validate(name).IsValid);
    }

    [Theory]
    [InlineData("downs")]
    [InlineData("mp")]
    [InlineData("drivLU")]
    [InlineData("_30")]
    [InlineData("help?")]
    [InlineData("q1_")]
    public void Validate_AcceptsGoodNames(string name)
    {
        Assert.True(NameDefinitionRules.Validate(name).IsValid);
    }

    [Fact]
    public void Validate_TOrN_CitesTheReason()
    {
        Assert.Contains("#509", NameDefinitionRules.Validate("t").Error);
    }

    [Fact]
    public void Validate_RefusesLibraryLambdasAndTables()
    {
        var library = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "BIROW", "lb.GRIDWHERE" };
        var tables = new[] { "j" };

        Assert.Contains("library", NameDefinitionRules.Validate("birow", library, tables).Error);
        Assert.Contains("Table", NameDefinitionRules.Validate("J", library, tables).Error);
        Assert.True(NameDefinitionRules.Validate("downs", library, tables).IsValid);
    }

    // ------------------------------------------------------------ suggestion

    private static NameSelection Sel(CellRect r, object?[]? above = null, object? left = null) =>
        new("Case", r) { Above = above ?? Array.Empty<object?>(), Left = left };

    [Fact]
    public void Suggest_Column_TakesTheLabelAbove()
    {
        Assert.Equal("downs", NameDefinitionRules.Suggest(Sel(new CellRect(2, 5, 250, 1), new object?[] { "Downs" }, "Team")));
    }

    [Fact]
    public void Suggest_SkipsBlanksAboveUpToThree()
    {
        Assert.Equal("fareIds", NameDefinitionRules.Suggest(Sel(new CellRect(4, 2, 10, 1), new object?[] { null, "", "Fare IDs" })));
    }

    [Fact]
    public void Suggest_ANumberAboveACell_StopsTheSearch_ThenLeft()
    {
        Assert.Equal("rowLabel", NameDefinitionRules.Suggest(Sel(new CellRect(4, 2, 1, 1), new object?[] { 3.0, "Above" }, "Row label")));
    }

    [Fact]
    public void Suggest_Column_LooksPastAnExampleRow_AndNeverLeft()
    {
        Assert.Equal("pays", NameDefinitionRules.Suggest(Sel(new CellRect(8, 2, 20, 1), new object?[] { null, 3.0, null, "Pays" }, "herb")));
        Assert.Null(NameDefinitionRules.Suggest(Sel(new CellRect(8, 2, 20, 1), new object?[] { null, 3.0 }, "herb")));
        Assert.Equal("pays", NameDefinitionRules.Suggest(Sel(new CellRect(8, 2, 20, 1), new object?[] { "%", "Pays" }, "herb")));
    }

    [Fact]
    public void Suggest_Column_SelectedWithItsHeading_TakesIt()
    {
        var column = Sel(new CellRect(4, 2, 20, 1), new object?[] { "Level 2" }, "herb");
        Assert.Equal("pays", NameDefinitionRules.Suggest(column with { Inside = new object?[] { "Pays", null, 12.0 } }));
        Assert.Equal("level2", NameDefinitionRules.Suggest(column with { Inside = new object?[] { "fern", "moss" } }));
    }

    [Fact]
    public void Suggest_Row_TakesTheLabelLeftFirst()
    {
        Assert.Equal("mpTop", NameDefinitionRules.Suggest(Sel(new CellRect(2, 2, 1, 20), new object?[] { "Header" }, "mp top")));
    }

    [Fact]
    public void Suggest_SingleCell_TakesTheLabelAbove()
    {
        Assert.Equal("board", NameDefinitionRules.Suggest(Sel(new CellRect(3, 2, 1, 1), new object?[] { "Board" }, "Left")));
    }

    [Fact]
    public void Suggest_TableColumn_TakesTheColumnName()
    {
        var table = new TableInfo("j", new CellRect(1, 3, 1, 2), new CellRect(2, 3, 10, 2), null,
            new[] { new TableColumnInfo("Day", 3), new TableColumnInfo("Down", 4) });
        var sel = Sel(new CellRect(2, 4, 10, 1), new object?[] { "Down" }) with { Table = table };

        Assert.Equal("down", NameDefinitionRules.Suggest(sel));
    }

    [Theory]
    [InlineData("Q1", "q1_")]
    [InlineData("Sum", "sum_")]
    [InlineData("T", "t_")]
    [InlineData("Map", "map_")]
    public void Suggest_AnUnusableLabel_GetsAnUnderscore(string label, string expected)
    {
        Assert.Equal(expected, NameDefinitionRules.Suggest(Sel(new CellRect(2, 2, 5, 1), new object?[] { label })));
    }

    [Fact]
    public void Suggest_NoLabel_IsNull()
    {
        Assert.Null(NameDefinitionRules.Suggest(Sel(new CellRect(1, 1, 5, 1))));
    }
}

public class A1Tests
{
    [Theory]
    [InlineData(1, "A")]
    [InlineData(26, "Z")]
    [InlineData(27, "AA")]
    [InlineData(16384, "XFD")]
    public void ColumnLetters_RoundTrip(int column, string letters)
    {
        Assert.Equal(letters, A1.ColumnLetters(column));
        Assert.Equal(column, A1.ColumnNumber(letters));
    }

    [Theory]
    [InlineData("downs", null, "downs")]
    [InlineData("Case!downs", "Case", "downs")]
    [InlineData("'My Sheet'!downs", "My Sheet", "downs")]
    [InlineData("'Tim''s'!x", "Tim's", "x")]
    public void SplitNameKey_SplitsScopeFromName(string full, string? sheet, string local)
    {
        Assert.Equal((sheet, local), A1.SplitNameKey(full));
    }

    [Fact]
    public void TryParseRefersTo_ReadsTheNameBoxForms()
    {
        Assert.True(A1.TryParseRefersTo("=Case!$A$1:$A$10", out var sheet, out var areas));
        Assert.Equal("Case", sheet);
        Assert.Equal(new CellRect(1, 1, 10, 1), Assert.Single(areas));

        Assert.True(A1.TryParseRefersTo("='My Sheet'!$B$2", out sheet, out areas));
        Assert.Equal("My Sheet", sheet);
        Assert.Equal(new CellRect(2, 2, 1, 1), Assert.Single(areas));

        Assert.True(A1.TryParseRefersTo("=Case!$A:$B", out _, out areas));
        Assert.Equal(new CellRect(1, 1, CellRect.MaxRow, 2), Assert.Single(areas));

        Assert.True(A1.TryParseRefersTo("=Case!$3:$4", out _, out areas));
        Assert.Equal(new CellRect(3, 1, 2, CellRect.MaxColumn), Assert.Single(areas));

        Assert.True(A1.TryParseRefersTo("=S!$A$1,S!$C$3:$C$4", out _, out areas));
        Assert.Equal(2, areas.Count);
    }

    [Theory]
    [InlineData("=Case!$A$1#")]
    [InlineData("=j[Down]")]
    [InlineData("=LAMBDA(x,x+1)")]
    [InlineData("=5")]
    [InlineData("=$A$1")]
    [InlineData("=[Book2.xlsx]Case!$A$1")]
    [InlineData("=A!$A$1,B!$A$2")]
    [InlineData("=Case!$A$")]
    [InlineData("")]
    public void TryParseRefersTo_RefusesAnythingElse(string refersTo)
    {
        Assert.False(A1.TryParseRefersTo(refersTo, out _, out _));
    }
}

public class NameGuardRulesTests
{
    private static readonly SelectionSpill Spill = new(new CellRect(1, 1, 10, 1)); // A1:A10

    private static NameSelection Prev(CellRect r, SelectionSpill? spill = null, CellRect? below = null) =>
        new("Case", r) { Spill = spill, DataBelow = below };

    [Fact]
    public void NameBoxNameOnAnExactSpill_IsRewritten()
    {
        var d = NameGuardRules.Decide("spill", "=Case!$A$1:$A$10", Prev(new CellRect(1, 1, 10, 1), Spill));

        Assert.Equal(GuardAction.Rewrite, d.Action);
        Assert.Equal("=Case!$A$1#", d.NewRefersTo);
        Assert.Equal("spill → =Case!$A$1# (was $A$1:$A$10)", d.Note);
    }

    [Fact]
    public void QuotedSheet_IsRewrittenQuoted()
    {
        var prev = new NameSelection("My Sheet", new CellRect(1, 1, 10, 1)) { Spill = Spill };

        var d = NameGuardRules.Decide("mp", "='My Sheet'!$A$1:$A$10", prev);

        Assert.Equal("='My Sheet'!$A$1#", d.NewRefersTo);
    }

    [Fact]
    public void NameNotMatchingThePreviousSelection_IsLeftAlone()
    {
        // Name Manager, VBA or the library loader: a range typed deliberately.
        Assert.Equal(GuardAction.None,
            NameGuardRules.Decide("x", "=Case!$A$1:$A$9", Prev(new CellRect(1, 1, 10, 1), Spill)).Action);
        Assert.Equal(GuardAction.None,
            NameGuardRules.Decide("x", "=Other!$A$1:$A$10", Prev(new CellRect(1, 1, 10, 1), Spill)).Action);
        Assert.Equal(GuardAction.None,
            NameGuardRules.Decide("f", "=LAMBDA(x,x)", Prev(new CellRect(1, 1, 10, 1), Spill)).Action);
        Assert.Equal(GuardAction.None,
            NameGuardRules.Decide("d", "=j[Down]", Prev(new CellRect(1, 1, 10, 1), Spill)).Action);
    }

    [Fact]
    public void PartOfASpill_Warns()
    {
        var d = NameGuardRules.Decide("mp", "=Case!$A$1:$A$5", Prev(new CellRect(1, 1, 5, 1), Spill));

        Assert.Equal(GuardAction.Warn, d.Action);
        Assert.Contains("part of the spill A1# (A1:A10)", d.Note);
    }

    [Fact]
    public void SpillAnchorAlone_Warns()
    {
        Assert.Equal(GuardAction.Warn,
            NameGuardRules.Decide("mp", "=Case!$A$1", Prev(new CellRect(1, 1, 1, 1), Spill)).Action);
    }

    [Fact]
    public void ColumnShortOfItsData_Warns()
    {
        var d = NameGuardRules.Decide("downs", "=Case!$E$2:$E$251",
            Prev(new CellRect(2, 5, 250, 1), below: new CellRect(252, 5, 149, 1)));

        Assert.Equal(GuardAction.Warn, d.Action);
        Assert.Equal("downs stops at row 251: E252:E400 below isn't in it", d.Note);
    }

    [Fact]
    public void PlainRange_IsLeftAlone()
    {
        Assert.Equal(GuardAction.None,
            NameGuardRules.Decide("r", "=Case!$B$2:$C$9", Prev(new CellRect(2, 2, 8, 2))).Action);
    }

    [Fact]
    public void SheetScopedName_NoteUsesItsLocalName()
    {
        var d = NameGuardRules.Decide("Case!spill", "=Case!$A$1:$A$10", Prev(new CellRect(1, 1, 10, 1), Spill));

        Assert.StartsWith("spill → ", d.Note);
    }

    [Fact]
    public void NewNames_AreTheAddedOnes_SystemNamesLeftOut()
    {
        var before = new Dictionary<string, string> { ["mp"] = "=Case!$A$1#" };
        var after = new Dictionary<string, string>
        {
            ["mp"] = "=Case!$A$1#",
            ["downs"] = "=Case!$E$2:$E$251",
            ["_xlfn.SINGLE"] = "=#NAME?",
            ["Case!_FilterDatabase"] = "=Case!$A$1:$A$10",
            ["Case!Print_Area"] = "=Case!$A$1:$A$10"
        };

        var added = NameGuardRules.NewNames(before, after);

        Assert.Equal("downs", Assert.Single(added).Key);
    }
}

public class NameUndoLogTests
{
    [Fact]
    public void Define_UndoesByDeleting()
    {
        var log = new NameUndoLog();
        log.Record(new NameOp(NameOpKind.Define, "Book1", "downs", null, "=j[Down]"));

        var step = log.Peek()!;

        Assert.Equal(NameUndoKind.Delete, step.Kind);
        Assert.Equal("downs", step.FullName);
        Assert.Equal("=j[Down]", step.ExpectedRefersTo);
    }

    [Fact]
    public void RepointAndGuardRewrite_UndoByRestoringTheOldRefersTo()
    {
        var log = new NameUndoLog();
        log.Record(new NameOp(NameOpKind.Repoint, "Book1", "downs", "=Case!$E$2:$E$251", "=j[Down]"));
        log.Record(new NameOp(NameOpKind.GuardRewrite, "Book1", "mp", "=Case!$A$1:$A$10", "=Case!$A$1#"));

        var guard = log.Peek()!;
        Assert.Equal(NameUndoKind.SetRefersTo, guard.Kind);
        Assert.Equal("mp", guard.FullName);
        Assert.Equal("=Case!$A$1:$A$10", guard.RefersTo);

        log.Pop();
        var repoint = log.Peek()!;
        Assert.Equal("downs", repoint.FullName);
        Assert.Equal("=Case!$E$2:$E$251", repoint.RefersTo);

        log.Pop();
        Assert.Null(log.Peek());
        log.Pop(); // empty: nothing happens
        Assert.Equal(0, log.Count);
    }

    [Fact]
    public void TheStepCarriesTheWorkbookObject()
    {
        var book = new object();

        var step = NameUndoLog.UndoOf(new NameOp(NameOpKind.Define, "Book1", "downs", null, "=j[Down]", Book: book));

        Assert.Same(book, step.Book);
    }

    [Fact]
    public void Rename_UndoesByRenamingBack()
    {
        var step = NameUndoLog.UndoOf(new NameOp(NameOpKind.Rename, "Book1", "Case!map", "=Case!$B$3#", "=Case!$B$3#", "Case!mp"));

        Assert.Equal(NameUndoKind.Rename, step.Kind);
        Assert.Equal("Case!map", step.FullName);
        Assert.Equal("mp", step.NewName);
    }

    [Fact]
    public void StillAsLeft_ChecksTheNameHasntChangedSince()
    {
        var step = NameUndoLog.UndoOf(new NameOp(NameOpKind.Define, "Book1", "downs", null, "=j[Down]"));

        Assert.True(NameUndoLog.StillAsLeft(step, "=J[DOWN]"));
        Assert.False(NameUndoLog.StillAsLeft(step, "=Case!$E$2:$E$400"));
        Assert.False(NameUndoLog.StillAsLeft(step, null));
    }

    [Fact]
    public void TheLogKeepsTheNewest()
    {
        var log = new NameUndoLog();
        for (var i = 0; i < NameUndoLog.Capacity + 5; i++)
            log.Record(new NameOp(NameOpKind.Define, "Book1", $"n{i}x", null, "=1"));

        Assert.Equal(NameUndoLog.Capacity, log.Count);
        Assert.Equal($"n{NameUndoLog.Capacity + 4}x", log.Peek()!.FullName);
    }
}

public class DefineNameModelTests
{
    private static readonly IReadOnlyList<NameReferenceOption> SpillOptions = new[]
    {
        new NameReferenceOption("=Case!$E$2#", NameReferenceKind.Spill),
        new NameReferenceOption("=Case!$E$2:$E$251", NameReferenceKind.Fixed)
    };

    private static DefineNameModel Model(List<NameCommit> commits, IReadOnlyList<NameReferenceOption>? options = null,
        Dictionary<string, string>? existing = null, string? seed = "downs") =>
        new("Case", options ?? SpillOptions, existing ?? new Dictionary<string, string>(),
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "BIROW" }, new[] { "j" }, seed, commits.Add);

    [Fact]
    public void View_ShowsTheReferenceAndItsKind()
    {
        var view = Model(new List<NameCommit>()).View("downs");

        Assert.Equal("= Case!$E$2#   (spill)", view.Reference);
        Assert.True(view.CanCommit);
        Assert.Null(view.Error);
        Assert.Equal("Enter: define · Tab: fixed · Ctrl+Enter: sheet", view.Footer);
        Assert.Null(view.ListItems);
    }

    [Fact]
    public void Tab_CyclesTheReferences()
    {
        var m = Model(new List<NameCommit>());

        Assert.True(m.Cycle(1));
        Assert.Equal(NameReferenceKind.Fixed, m.Current.Kind);
        Assert.Contains("Tab: spill", m.View("downs").Footer);
        Assert.True(m.Cycle(1));
        Assert.Equal(NameReferenceKind.Spill, m.Current.Kind);
        Assert.True(m.Cycle(-1));
        Assert.Equal(NameReferenceKind.Fixed, m.Current.Kind);
    }

    [Fact]
    public void OneOption_TabDoesNothing_AndTheFooterSaysNothingOfIt()
    {
        var m = Model(new List<NameCommit>(), new[] { new NameReferenceOption("=Case!$A$1", NameReferenceKind.Fixed) });

        Assert.False(m.Cycle(1));
        Assert.Equal("Enter: define · Ctrl+Enter: sheet", m.View("x1x").Footer);
    }

    [Fact]
    public void InvalidName_ShowsWhyAndWontCommit()
    {
        var commits = new List<NameCommit>();
        var m = Model(commits);

        var view = m.View("sp1");

        Assert.False(view.CanCommit);
        Assert.NotNull(view.Error);
        Assert.False(m.TryCommit("sp1", false));
        Assert.False(m.TryCommit("birow", false));
        Assert.False(m.TryCommit("j", false));
        Assert.Empty(commits);
    }

    [Fact]
    public void Enter_DefinesAtWorkbookScope_CtrlEnterOnTheSheet()
    {
        var commits = new List<NameCommit>();
        var m = Model(commits);

        Assert.True(m.TryCommit(" downs ", false));
        m.Cycle(1);
        Assert.True(m.TryCommit("downs", true));

        Assert.Equal(new NameCommit("downs", "=Case!$E$2#", false, "Case", null), commits[0]);
        Assert.Equal(new NameCommit("downs", "=Case!$E$2:$E$251", true, "Case", null), commits[1]);
    }

    [Fact]
    public void TakenName_ShowsWhatItRefersTo_AndEnterReplaces()
    {
        var commits = new List<NameCommit>();
        var existing = new Dictionary<string, string> { ["downs"] = "=Case!$E$2:$E$251" };
        var m = Model(commits, existing: existing);

        var view = m.View("DOWNS");

        Assert.True(view.CanCommit);
        Assert.Equal("DOWNS is taken: =Case!$E$2:$E$251. Enter replaces.", view.Note);
        Assert.StartsWith("Enter: replace", view.Footer);
        Assert.True(m.TryCommit("downs", false));
        Assert.Equal("=Case!$E$2:$E$251", commits[0].ReplacingRefersTo);
    }

    [Fact]
    public void TakenOnTheSheetOnly_CtrlEnterReplaces()
    {
        var commits = new List<NameCommit>();
        var existing = new Dictionary<string, string> { ["Case!mp"] = "=Case!$B$3:$U$22" };
        var m = Model(commits, existing: existing);

        var view = m.View("mp");

        Assert.Equal("Case!mp is taken: =Case!$B$3:$U$22. Ctrl+Enter replaces.", view.Note);
        Assert.StartsWith("Enter: define", view.Footer);
        Assert.Null(m.CommitFor("mp", false)!.ReplacingRefersTo);
        Assert.Equal("=Case!$B$3:$U$22", m.CommitFor("mp", true)!.ReplacingRefersTo);
    }

    [Fact]
    public void TakenWithTheSameReference_SaysSo()
    {
        var existing = new Dictionary<string, string> { ["downs"] = "=Case!$E$2#" };

        Assert.Equal("downs already refers to =Case!$E$2#.", Model(new List<NameCommit>(), existing: existing).View("downs").Note);
    }

    [Fact]
    public void TheWarningFollowsTheOption()
    {
        var m = Model(new List<NameCommit>(), new[]
        {
            new NameReferenceOption("=Case!$E$2:$E$251", NameReferenceKind.Fixed, "E252:E400 below isn't in the name.")
        });

        Assert.Equal("E252:E400 below isn't in the name.", m.View("downs").Warning);
    }
}

public class NamesSettingsTests
{
    [Fact]
    public void Defaults_AreTheSpecsKeys_AndParse()
    {
        var s = new Settings();

        Assert.Equal("^+N", s.NameSelectionShortcut);
        Assert.Equal("^+R", s.RenameShortcut);
        Assert.Equal("^{F3}", s.NamesWindowShortcut);
        Assert.True(s.NameBoxGuard);
        Assert.Equal("Ctrl+Shift+N", ShortcutKey.ParseOr(s.NameSelectionShortcut, Settings.DefaultNameSelectionShortcut).Label);
        Assert.Equal("Ctrl+Shift+R", ShortcutKey.ParseOr(s.RenameShortcut, Settings.DefaultRenameShortcut).Label);
        Assert.Equal("Ctrl+F3", ShortcutKey.ParseOr(s.NamesWindowShortcut, Settings.DefaultNamesWindowShortcut).Label);
    }

    [Fact]
    public void NamesSwitch_IsListed()
    {
        Assert.Contains(Labs.Names, Labs.All);
        Assert.Equal("names", Labs.Names.Id);
    }

    [Fact]
    public void PopupCommands_NameAndUndo_AreInTheOrder()
    {
        var order = UI.PopupCommands.Order.ToList();

        var at = order.IndexOf(UI.PopupCommands.Name);
        Assert.Equal(
            new[] { UI.PopupCommands.Name, UI.PopupCommands.Rename, UI.PopupCommands.Names, UI.PopupCommands.NamesUndo },
            order.Skip(at).Take(4));
        Assert.True(order.IndexOf(UI.PopupCommands.NamesUndo) < order.IndexOf(UI.PopupCommands.Library));
    }
}
