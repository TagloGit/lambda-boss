using Xunit;

#pragma warning disable CA1707

namespace LambdaBoss.Tests;

/// <summary>Spec 0022 job 3 (lambda-boss#536, PR B2): rename's pure parts.</summary>
public class NameRenamingTests
{
    private static readonly Func<string, string, bool> NoSheetNames = (_, _) => false;

    private static NameUse Use(string formula, string name) =>
        Assert.Single(DefinedNameRename.FreeUses(formula, name));

    [Fact]
    public void Reads_Unqualified_IsTheWorkbookName_UnlessTheSheetHasItsOwn()
    {
        var wbMp = RenameTarget.Defined("mp", "=Case!$B$3#");
        var caseMp = RenameTarget.Defined("Case!mp", "=Case!$B$3:$C$4");
        var use = Use("=SUM(mp)", "mp");

        Assert.True(NameRenaming.Reads(use, "Case", wbMp, NoSheetNames));
        Assert.False(NameRenaming.Reads(use, "Case", caseMp, NoSheetNames));

        bool CaseHasMp(string sheet, string local) => sheet == "Case" && local == "mp";
        Assert.False(NameRenaming.Reads(use, "Case", wbMp, CaseHasMp));
        Assert.True(NameRenaming.Reads(use, "Case", caseMp, CaseHasMp));
        Assert.True(NameRenaming.Reads(use, "Other", wbMp, CaseHasMp));
    }

    [Fact]
    public void Reads_Qualified_IsThatSheetsName_ElseTheWorkbooks()
    {
        var wbMp = RenameTarget.Defined("mp", "=Case!$B$3#");
        var otherMp = RenameTarget.Defined("'My Sheet'!mp", "=1");
        var use = Use("=SUM('My Sheet'!mp)", "mp");

        bool MySheetHasMp(string sheet, string local) => sheet == "My Sheet" && local == "mp";
        Assert.True(NameRenaming.Reads(use, "Case", otherMp, MySheetHasMp));
        Assert.False(NameRenaming.Reads(use, "Case", wbMp, MySheetHasMp));
        Assert.True(NameRenaming.Reads(use, "Case", wbMp, NoSheetNames));
    }

    [Fact]
    public void Candidates_CoveringNamesFirst_ThenLetNames_ThenNamesRead_EachOnce()
    {
        var mp = RenameTarget.Defined("mp", "=Case!$B$3#");
        var yd = RenameTarget.Defined("yd", "=Case!$A$1");
        var lets = LetRenamer.Bindings("=LET(x,mp,y,yd,x+y)");

        var list = NameRenaming.Candidates(new[] { mp }, lets, new[] { mp, yd, yd });

        Assert.Equal(new[] { "mp", "x", "y", "yd" }, list.Select(t => t.Name));
        Assert.Equal(RenameTargetKind.DefinedName, list[0].Kind);
        Assert.Equal(RenameTargetKind.LetName, list[1].Kind);
    }

    [Fact]
    public void Measure_CountsFormulasSheetsNamesAndStrings()
    {
        var mp = RenameTarget.Defined("mp", "=Case!$B$3#");
        var sites = new[]
        {
            new NameSite("Case!H3", "Case", "=SUM(mp)", false),
            new NameSite("Case!H4", "Case", "=mp*2", false),
            new NameSite("Other!A1", "Other", "=INDEX(mp,1,1)", false),
            new NameSite("Other!A2", "Other", "=LET(mp,5,mp+1)", false), // a LET name, not the defined name
            new NameSite("Other!A3", "Other", "=INDIRECT(\"mp\")", false),
            new NameSite("Other!A4", "Other", "=B1+1", false),
            new NameSite("mpTop", null, "=TAKE(mp,1)", true),
            new NameSite("mp", null, "=Case!$B$3#", true) // its own RefersTo
        };

        var impact = NameRenaming.Measure(mp, sites, NoSheetNames);

        Assert.Equal(3, impact.Formulas);
        Assert.Equal(2, impact.Sheets);
        Assert.Equal(1, impact.Names);
        Assert.Equal(1, impact.StringMentions);
        Assert.Equal("3 formulas on 2 sheets, 1 name", impact.Describe());
    }

    [Fact]
    public void Measure_CountsUnreadableFormulasThatHoldTheSpelling_AndSkippedSheets()
    {
        var mp = RenameTarget.Defined("mp", "=Case!$B$3#");
        var sites = new[]
        {
            new NameSite("Case!H3", "Case", "=SUM(mp", false), // unbalanced: can't be parsed
            new NameSite("Case!H4", "Case", "=SUM(A1", false) // no mp in it: not looked at
        };

        var impact = NameRenaming.Measure(mp, sites, (_, _) => false, new[] { "Big" });

        Assert.Equal(1, impact.Unreadable);
        Assert.Equal(new[] { "Big" }, impact.Unchecked);
        Assert.True(impact.Incomplete);
        Assert.False(RenameImpact.None.Incomplete);
    }

    [Fact]
    public void Describe_Singular_AndNone()
    {
        Assert.Equal("1 formula on 1 sheet", new RenameImpact(1, 1, 0, 0, Array.Empty<ReadingSite>()).Describe());
        Assert.Equal("0 formulas", RenameImpact.None.Describe());
    }

    [Fact]
    public void Captures_ListsTheCellsWhereALetNameWouldTakeTheUse()
    {
        var mp = RenameTarget.Defined("mp", "=Case!$B$3#");
        var sites = Enumerable.Range(1, 8)
            .Select(i => new NameSite($"Case!H{i}", "Case", "=LET(y,1,mp+y)", false))
            .Append(new NameSite("Case!J1", "Case", "=mp+1", false));
        var impact = NameRenaming.Measure(mp, sites, NoSheetNames);

        var captured = NameRenaming.Captures(mp, impact, "y");

        Assert.Equal(5, captured.Count);
        Assert.Equal("Case!H1", captured[0]);
        Assert.Empty(NameRenaming.Captures(mp, impact, "map"));
    }

    [Fact]
    public void Target_Labels()
    {
        var t = RenameTarget.Defined("'My Sheet'!mp", "=1");

        Assert.Equal("My Sheet", t.Sheet);
        Assert.Equal("'My Sheet'!mp", t.FullName);
        Assert.Equal("on My Sheet", t.ScopeLabel);
        Assert.StartsWith("mp ", t.ListLabel);
        Assert.EndsWith("My Sheet", t.ListLabel);
        Assert.Equal("workbook", RenameTarget.Defined("mp", "=1").ScopeLabel);
    }
}

public class RenameModelTests
{
    private static readonly RenameTarget Mp = RenameTarget.Defined("mp", "=Case!$B$3#");
    private static readonly RenameTarget Yd = RenameTarget.Defined("yd", "=Case!$A$1");
    private static readonly RenameTarget Grid = RenameTarget.Defined("GRID", "=LAMBDA(x,x)", isLibrary: true);

    private static readonly ExistingName[] Existing =
    {
        new("mp", null), new("yd", null), new("GRID", null), new("j", null, IsTable: true)
    };

    private sealed class Harness
    {
        public readonly List<RenameTarget> Requested = new();
        public readonly List<RenameCommit> Commits = new();
        public int NameManagerOpened;

        public RenameModel Model(IReadOnlyList<RenameTarget> candidates, bool namesWindow = false, string? formula = null) =>
            new(candidates, namesWindow, Existing, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "BIROW" },
                formula, Requested.Add, Commits.Add, () => NameManagerOpened++);
    }

    [Fact]
    public void OneCandidate_IsPickedAtOnce_AndItsCountIsAskedFor()
    {
        var h = new Harness();
        var m = h.Model(new[] { Mp });

        Assert.Same(Mp, m.Picked);
        Assert.Equal("mp", m.Seed);
        Assert.Equal(new[] { Mp }, h.Requested);
        Assert.Equal("mp: counting uses…", m.View("mp").Reference);
        Assert.False(m.View("board").CanCommit); // waits for the count
    }

    [Fact]
    public void Preview_ShowsTheCountsOnceTheyArrive()
    {
        var h = new Harness();
        var m = h.Model(new[] { Mp });
        var changed = 0;
        m.Changed += () => changed++;

        m.SetImpact(Mp, new RenameImpact(14, 3, 2, 2, Array.Empty<ReadingSite>()));
        var view = m.View("board");

        Assert.Equal(1, changed);
        Assert.Equal("mp → board: 14 formulas on 3 sheets, 2 names", view.Reference);
        Assert.Equal("+ 2 strings mention mp (not followed)", view.Warning);
        Assert.Equal("Rename mp (workbook)", m.Header);
        Assert.True(view.CanCommit);
        Assert.Equal(NameBoxOutcome.Close, m.Commit("board", false));
        Assert.Equal(new RenameCommit(Mp, "board", null), Assert.Single(h.Commits));
    }

    [Fact]
    public void ALateCountForAnotherName_IsIgnored()
    {
        var h = new Harness();
        var m = h.Model(new[] { Mp });

        m.SetImpact(Yd, RenameImpact.None);

        Assert.Equal("mp → map: counting uses…", m.View("map").Reference);
    }

    [Fact]
    public void LibraryLambda_Warns_ButGoesAhead()
    {
        var h = new Harness();
        var m = h.Model(new[] { Grid });
        m.SetImpact(Grid, RenameImpact.None);

        var view = m.View("board");

        Assert.Contains("renaming breaks library refresh", view.Warning);
        Assert.True(view.CanCommit);
    }

    [Theory]
    [InlineData("yd", "already a workbook name")]
    [InlineData("j", "Table")]
    [InlineData("sp1", "cell")]
    [InlineData("SUM", "Excel function")]
    [InlineData("birow", "library LAMBDA")]
    [InlineData("_xlx", "_xl")]
    [InlineData("Print_Area", "reserved")]
    [InlineData("t", "#509")]
    public void Refusals_AreShownBeforeEnter(string newName, string why)
    {
        var h = new Harness();
        var m = h.Model(new[] { Mp });
        m.SetImpact(Mp, RenameImpact.None);

        var view = m.View(newName);

        Assert.False(view.CanCommit);
        Assert.Contains(why, view.Error);
        Assert.Equal(NameBoxOutcome.Stay, m.Commit(newName, false));
        Assert.Empty(h.Commits);
    }

    [Fact]
    public void Capture_IsRefusedWithTheCells()
    {
        var h = new Harness();
        var m = h.Model(new[] { Mp });
        var impact = NameRenaming.Measure(Mp, new[] { new NameSite("Case!H3", "Case", "=LET(y,1,mp+y)", false) }, (_, _) => false);
        m.SetImpact(Mp, impact);

        var view = m.View("y");

        Assert.False(view.CanCommit);
        Assert.Contains("captured", view.Error);
        Assert.Contains("Case!H3", view.Error);
    }

    [Fact]
    public void UnchangedName_EnterJustCloses()
    {
        var h = new Harness();
        var m = h.Model(new[] { Mp });
        m.SetImpact(Mp, RenameImpact.None);

        Assert.Equal(NameBoxOutcome.Close, m.Commit("mp", false));
        Assert.Empty(h.Commits);
    }

    [Fact]
    public void LetName_IsRenamedInTheFormula()
    {
        const string formula = "=LET(x,1,y,x+1,x*y)";
        var lets = LetRenamer.Bindings(formula);
        var h = new Harness();
        var m = h.Model(new[] { RenameTarget.Let(lets[0]) }, formula: formula);

        Assert.Empty(h.Requested); // no workbook count for a LET name
        Assert.Contains("2 uses in this formula", m.View("x").Reference);
        Assert.Contains("already", m.View("y").Error);
        Assert.Equal(NameBoxOutcome.Close, m.Commit("step", false));
        var commit = Assert.Single(h.Commits);
        Assert.Equal("=LET(step,1,y,step+1,step*y)", commit.NewFormula);
        Assert.Equal(formula, commit.OldFormula); // the write checks the cell still holds it
    }

    [Fact]
    public void SeveralCandidates_ShowTheList_TypeFilters_UpDownMove_EnterPicks()
    {
        var h = new Harness();
        var m = h.Model(new[] { Mp, Yd, Grid });

        var list = m.View("");
        Assert.Null(m.Picked);
        Assert.Equal("Rename which name?", m.Header);
        Assert.Equal(3, list.ListItems!.Count);
        Assert.Equal(0, list.ListIndex);

        Assert.True(m.MoveList(1));
        Assert.Equal(1, m.View("").ListIndex);
        Assert.True(m.MoveList(5)); // clamped
        Assert.Equal(2, m.View("").ListIndex);

        var filtered = m.View("yd");
        Assert.Single(filtered.ListItems!);
        Assert.Equal(0, filtered.ListIndex);

        Assert.Equal(NameBoxOutcome.Reseed, m.Commit("yd", false));
        Assert.Same(Yd, m.Picked);
        Assert.Equal("yd", m.Seed);
        Assert.Equal(new[] { Yd }, h.Requested);
        Assert.False(m.MoveList(1)); // no list once picked
    }

    [Fact]
    public void ANewFilter_StartsAtItsTopMatch()
    {
        var m = new Harness().Model(new[] { Mp, Yd, Grid });
        m.View("");
        m.MoveList(2);
        Assert.Equal(2, m.View("").ListIndex);

        Assert.Equal(0, m.View("d").ListIndex);
        m.MoveList(1);
        Assert.Equal(0, m.View("").ListIndex); // cleared: back to the top
    }

    [Fact]
    public void AnIncompleteCaptureCheck_SaysSo_AndNeedsASecondEnter()
    {
        var h = new Harness();
        var m = h.Model(new[] { Mp });
        m.SetImpact(Mp, new RenameImpact(1, 1, 0, 0, Array.Empty<ReadingSite>(), new[] { "Big" }, 2));

        var view = m.View("board");
        Assert.Contains("Capture not checked on Big; 2 formulas couldn't be read.", view.Warning);
        Assert.Contains("Enter twice", view.Warning);
        Assert.True(view.CanCommit);

        Assert.Equal(NameBoxOutcome.Stay, m.Commit("board", false));
        Assert.Empty(h.Commits);
        Assert.Contains("Enter again", m.View("board").Warning);
        Assert.Equal(NameBoxOutcome.Stay, m.Commit("other", false)); // a different name arms again
        Assert.Equal(NameBoxOutcome.Close, m.Commit("other", false));
        Assert.Equal("other", Assert.Single(h.Commits).NewName);
    }

    [Fact]
    public void AFailedCount_SaysSo_AndStillLetsATwiceEnterThrough()
    {
        var h = new Harness();
        var m = h.Model(new[] { Mp });
        m.SetImpact(Mp, RenameImpact.CountFailed);

        var view = m.View("board");

        Assert.Equal("mp → board: couldn't count uses", view.Reference);
        Assert.Contains("capture wasn't checked", view.Warning);
        Assert.Equal(NameBoxOutcome.Stay, m.Commit("board", false));
        Assert.Equal(NameBoxOutcome.Close, m.Commit("board", false));
    }

    [Fact]
    public void ACompleteCheck_OneEnterIsEnough()
    {
        var h = new Harness();
        var m = h.Model(new[] { Mp });
        m.SetImpact(Mp, RenameImpact.None);

        Assert.Null(m.View("board").Warning);
        Assert.Equal(NameBoxOutcome.Close, m.Commit("board", false));
    }

    [Fact]
    public void NoMatch_SaysSo_AndEnterStays()
    {
        var h = new Harness();
        var m = h.Model(new[] { Mp, Yd });

        var view = m.View("zzz");

        Assert.Empty(view.ListItems!);
        Assert.Contains("No name matches", view.Note);
        Assert.Equal(NameBoxOutcome.Stay, m.Commit("zzz", false));
    }

    [Fact]
    public void NamesWindow_AlwaysLists_AndAltNOpensNameManager()
    {
        var h = new Harness();
        var m = h.Model(new[] { Mp }, namesWindow: true);

        Assert.Null(m.Picked);
        Assert.Equal("Names", m.Header);
        Assert.Contains("Alt+N: Name Manager", m.View("").Footer);
        Assert.False(m.Alt("Q"));
        Assert.True(m.Alt("N"));
        Assert.Equal(1, h.NameManagerOpened);
    }

    [Fact]
    public void HiddenNames_AreDimmed()
    {
        var hidden = RenameTarget.Defined("solver_adj", "=Case!$A$1", hidden: true);
        var m = new Harness().Model(new[] { Mp, hidden }, namesWindow: true);

        var items = m.View("").ListItems!;

        Assert.False(items[0].Dim);
        Assert.True(items[1].Dim);
    }
}

public class UnifiedNameRulesTests
{
    [Theory]
    [InlineData("sp1")]
    [InlineData("loc2")]
    [InlineData("RC")]
    [InlineData("R5C")]
    [InlineData("t")]
    [InlineData("N")]
    [InlineData("_xlTotal")]
    [InlineData("Print_Area")]
    [InlineData("print_titles")]
    [InlineData("_FilterDatabase")]
    [InlineData("SUM")]
    [InlineData("birow")]
    [InlineData("j")]
    [InlineData("1abc")]
    public void NamingAndRenaming_RefuseTheSameNames(string name)
    {
        var library = new[] { "BIROW" };
        var tables = new[] { "j" };
        var existing = new[] { new ExistingName("j", null, IsTable: true) };

        Assert.NotNull(NameRules.Refusal(name, library, tables));
        Assert.False(NameDefinitionRules.Validate(name, library, tables).IsValid);
        Assert.NotNull(DefinedNameRename.Refusal("old", name, null, existing, library));
    }

    [Theory]
    [InlineData("downs")]
    [InlineData("mpTop")]
    [InlineData("_30")]
    public void NamingAndRenaming_AcceptTheSameNames(string name)
    {
        Assert.Null(NameRules.Refusal(name, new[] { "BIROW" }, new[] { "j" }));
        Assert.True(NameDefinitionRules.Validate(name, new[] { "BIROW" }, new[] { "j" }).IsValid);
        Assert.Null(DefinedNameRename.Refusal("old", name, null, Array.Empty<ExistingName>(), new[] { "BIROW" }));
    }
}

public class LetRenamerQualifiedRangeEndTests
{
    [Theory]
    [InlineData("e")]
    [InlineData("ab")]
    public void AColumnLikeName_IsRefused_WhereAUseEndsAQualifiedRange(string newName)
    {
        // "total" isn't column-like, so Sheet1!A1:total reads the LET name (a three-letter name
        // there would read as a column and never be a use).
        const string formula = "=LET(total,B5,SUM(Sheet1!A1:total))";

        var result = LetRenamer.Rename(formula, 5, newName);

        Assert.False(result.Succeeded);
        Assert.Contains("sheet range", result.Refusal);
    }

    [Fact]
    public void AnOrdinaryName_IsRenamedThere()
    {
        var result = LetRenamer.Rename("=LET(total,B5,SUM(Sheet1!A1:total))", 5, "amount");

        Assert.Equal("=LET(amount,B5,SUM(Sheet1!A1:amount))", result.Formula);
    }

    [Fact]
    public void AColumnLikeName_IsFine_WhenNoUseEndsAQualifiedRange()
    {
        Assert.Equal("=LET(ab,B5,ab+1)", LetRenamer.Rename("=LET(foo,B5,foo+1)", 5, "ab").Formula);
    }
}

public class LetRenameUndoTests
{
    [Fact]
    public void LetRename_UndoesByPuttingTheFormulaBack()
    {
        var step = NameUndoLog.UndoOf(new NameOp(NameOpKind.LetRename, "Book1", "Case!H3",
            "=LET(x,1,x)", "=LET(step,1,step)"));

        Assert.Equal(NameUndoKind.SetFormula, step.Kind);
        Assert.Equal("Case!H3", step.FullName);
        Assert.Equal("=LET(x,1,x)", step.RefersTo);
        Assert.True(NameUndoLog.StillAsLeft(step, "=LET(step,1,step)"));
        Assert.False(NameUndoLog.StillAsLeft(step, "=LET(other,1,other)"));
    }
}
