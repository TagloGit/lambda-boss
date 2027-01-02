using LambdaBoss.FormulaBar.Commands;
using LambdaBoss.FormulaBar.Text;

using Xunit;

namespace LambdaBoss.Tests;

/// <summary>The formula bar POC's text features (spec 0023, #2, #13, #14, #20, #23, #25).</summary>
public class CaretMapTests
{
    [Theory]
    // Caret inside a token stays on the same character of it.
    [InlineData("=LET(x,1,y,x+1,y*2)", "y*2", 1)]
    [InlineData("=LET(x,1,y,x+1,y*2)", "x+1", 0)]
    [InlineData("=LET(x,1,y,x+1,y*2)", "1,y", 0)]
    public void AfterFormat_TheCaretStaysOnTheSameCharacter(string text, string at, int into)
    {
        var caret = text.IndexOf(at, StringComparison.Ordinal) + into;
        var formatted = FormulaPrettyPrinter.Format(text);
        Assert.NotEqual(text, formatted);
        var mapped = CaretMap.AfterWhitespaceChange(text, caret, formatted);
        Assert.Equal(text.Substring(caret), formatted.Substring(mapped).Replace(" ", "").Replace("\n", "").Replace("\r", ""));
    }

    [Fact]
    public void AfterMinify_TheCaretBeforeATokenStaysBeforeIt()
    {
        const string text = "=SUM(\n  A1,\n  B1\n)";
        var caret = text.IndexOf("B1", StringComparison.Ordinal);
        var minified = FormulaPrettyPrinter.Minify(text);
        Assert.Equal("=SUM(A1,B1)", minified);
        Assert.Equal(minified.IndexOf("B1", StringComparison.Ordinal), CaretMap.AfterWhitespaceChange(text, caret, minified));
    }

    [Fact]
    public void Ends_MapToEnds()
    {
        Assert.Equal(0, CaretMap.AfterWhitespaceChange("=A1", 0, "= A1"));
        Assert.Equal(4, CaretMap.AfterWhitespaceChange("=A1", 3, "= A1"));
    }
}

public class TokenOccurrencesTests
{
    [Fact]
    public void TokenAt_FindsTheWholeReference()
    {
        const string text = "=B3+SUM(B3,B30)*B3";
        var span = TokenOccurrences.TokenAt(text, 2);
        Assert.Equal(new TextSpan(1, 2), span);
        // At a token's end (B3|+): that token.
        Assert.Equal(new TextSpan(1, 2), TokenOccurrences.TokenAt(text, 3));
    }

    [Fact]
    public void Next_MatchesWholeTokensOnly_AndWraps()
    {
        const string text = "=B3+SUM(B3,B30,\"B3\",Sheet1!B3)*b3";
        var first = new TextSpan(1, 2);
        var taken = new List<TextSpan> { first };
        var second = TokenOccurrences.Next(text, "B3", first.End, taken);
        Assert.Equal(text.IndexOf("(B3", StringComparison.Ordinal) + 1, second!.Value.Start);
        taken.Add(second.Value);
        var third = TokenOccurrences.Next(text, "B3", second.Value.End, taken);
        Assert.Equal(text.LastIndexOf("b3", StringComparison.Ordinal), third!.Value.Start); // case-insensitive
        taken.Add(third.Value);
        Assert.Null(TokenOccurrences.Next(text, "B3", third.Value.End, taken));
    }

    [Fact]
    public void Next_WrapsToTheStart()
    {
        const string text = "=A1+A1+A1";
        var taken = new List<TextSpan> { new(7, 2) };
        Assert.Equal(new TextSpan(1, 2), TokenOccurrences.Next(text, "A1", 9, taken));
    }

    [Fact]
    public void LinkedEdit_ReplacesEveryOccurrence()
    {
        const string text = "=B3+SUM(B3)*B3";
        var spans = TokenOccurrences.All(text, "B3");
        Assert.Equal(3, spans.Count);
        var result = LinkedEdit.Apply(text, spans, 0, 2, "B7");
        Assert.Equal("=B7+SUM(B7)*B7", result!.Value.Text);

        // Typing at the end of each: B7 → B71, spans grow.
        var typed = LinkedEdit.Apply(result.Value.Text, result.Value.Spans, 2, 0, "1");
        Assert.Equal("=B71+SUM(B71)*B71", typed!.Value.Text);
        Assert.All(typed.Value.Spans, s => Assert.Equal("B71", typed.Value.Text.Substring(s.Start, s.Length)));

        // Backspace in each.
        var back = LinkedEdit.Apply(typed.Value.Text, typed.Value.Spans, 2, 1, "");
        Assert.Equal("=B7+SUM(B7)*B7", back!.Value.Text);
    }

    [Fact]
    public void LinkedEdit_RefusesAnEditOutsideASpan()
    {
        Assert.Null(LinkedEdit.Apply("=A1+A1", new[] { new TextSpan(1, 2), new TextSpan(4, 2) }, 1, 2, "x"));
    }
}

public class RenameScopeTests
{
    [Fact]
    public void Find_InAnUnfinishedFormula()
    {
        const string text = "=LET(qty,2,cost,qty*3,SUM(qty";
        var target = RenameScope.Find(text, 6, out _);
        Assert.Equal("=LET(n,2,cost,n*3,SUM(n", RenameScope.Apply(text, target!, "n", out _));
    }

    private static string Rename(string text, string at, string newName, int into = 0)
    {
        var target = RenameScope.Find(text, text.IndexOf(at, StringComparison.Ordinal) + into, out var error);
        Assert.True(target is not null, error);
        var result = RenameScope.Apply(text, target!, newName, out error);
        Assert.True(result is not null, error);
        return result!;
    }

    [Fact]
    public void RenamesTheLetNameAndItsUses()
    {
        Assert.Equal("=LET(total,A1:A5,n,ROWS(total),SUM(total)/n)",
            Rename("=LET(x,A1:A5,n,ROWS(x),SUM(x)/n)", "x,A1", "total"));
    }

    [Fact]
    public void FromAUse_RenamesTheBinding()
    {
        Assert.Equal("=LET(v,2,v*v)", Rename("=LET(x,2,x*x)", "x*x", "v"));
    }

    [Fact]
    public void AShadowingInnerBindingIsLeftAlone()
    {
        const string text = "=LET(x,1,y,LET(x,2,x+1),x+y)";
        // The outer x: its own uses only (the inner LET rebinds x).
        Assert.Equal("=LET(a,1,y,LET(x,2,x+1),a+y)", Rename(text, "x,1", "a"));
        // The inner x.
        Assert.Equal("=LET(x,1,y,LET(b,2,b+1),x+y)", Rename(text, "x,2", "b"));
    }

    [Fact]
    public void LambdaParameters_RenameInTheBody_IncludingOptionalOnes()
    {
        Assert.Equal("=MAP(A1:A3,LAMBDA(row,row*2))", Rename("=MAP(A1:A3,LAMBDA(r,r*2))", "r,", "row"));
        Assert.Equal("=LAMBDA(a,[step],IF(ISOMITTED(step),a,a+step))",
            Rename("=LAMBDA(a,[s],IF(ISOMITTED(s),a,a+s))", "s]", "step"));
    }

    [Fact]
    public void ALetBoundLambdaCallIsRenamed_ABuiltInOfTheSameSpellingIsNot()
    {
        Assert.Equal("=LET(g,LAMBDA(v,v+1),g(2))", Rename("=LET(f,LAMBDA(v,v+1),f(2))", "f,", "g"));
        Assert.Equal("=LET(top,5,MAX(top,1))", Rename("=LET(max,5,MAX(max,1))", "max,", "top"));
    }

    [Fact]
    public void ReferencesAndStringsAreNotTouched()
    {
        Assert.Equal("=LET(k,1,k&\"x\"&Sheet1!x)", Rename("=LET(x,1,x&\"x\"&Sheet1!x)", "x,", "k"));
    }

    [Theory]
    [InlineData("=LET(x,1,y,2,x+y)", "x,1", "y")] // another LET name
    [InlineData("=LET(x,1,x+total)", "x,1", "total")] // a free name read in the scope
    [InlineData("=LET(x,1,x+1)", "x,1", "A1")] // a cell reference
    [InlineData("=LET(x,1,x+1)", "x,1", "1x")] // not a name
    [InlineData("=LET(x,1,x+1)", "x,1", "a.b")] // dots
    public void ClashesAndBadNamesAreRefused(string text, string at, string newName)
    {
        var target = RenameScope.Find(text, text.IndexOf(at, StringComparison.Ordinal), out _);
        Assert.NotNull(target);
        Assert.Null(RenameScope.Apply(text, target!, newName, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void NotOnABinding_IsRefusedWithAReason()
    {
        Assert.Null(RenameScope.Find("=SUM(A1:A5)", 6, out var error));
        Assert.NotNull(error);
        Assert.Null(RenameScope.Find("=LET(x,1,x+*)", 5, out error));
        Assert.NotNull(error);
    }
}

public class FoldRegionsTests
{
    [Fact]
    public void MultiLineCallsFold_BetweenTheirBrackets()
    {
        const string text = "=LET(\n  x, SUM(A1:A5),\n  y, IF(\n    x > 1,\n    1,\n    2\n  ),\n  y\n)";
        var regions = FoldRegions.Find(text)!;
        Assert.Equal(2, regions.Count);
        Assert.Equal("LET", regions[0].Name);
        Assert.Equal(text.IndexOf('(') + 1, regions[0].Start);
        Assert.Equal(text.LastIndexOf(')'), regions[0].End);
        Assert.Equal("IF", regions[1].Name);
    }

    [Fact]
    public void OneLineCallsDoNotFold_AndUnparsedTextGivesNull()
    {
        Assert.Empty(FoldRegions.Find("=SUM(A1:A5)")!);
        Assert.Null(FoldRegions.Find("=SUM(\nA1"));
    }
}

public class ChainNamesTests
{
    private static readonly ChainNames Names = new(
        new[] { ("rates", "=Sheet1!$A$1:$A$5"), ("Sheet1!my.sum", "=Sheet1!$B$1"), ("DOUBLE", "=LAMBDA(x,x*2)"), ("_xlfn.SINGLE", "=x") },
        new[] { "Sales" },
        new[] { "array.BIROW", "BIROW" });

    [Fact]
    public void Snapshot_DefinedNamesTablesAndLibraryLambdas()
    {
        Assert.True(Names.IsDefinedName("rates"));
        Assert.True(Names.IsDefinedName("my.sum")); // sheet-scoped, listed bare
        Assert.True(Names.IsDefinedName("sales"));
        Assert.True(Names.IsDefinedName("array.BIROW"));
        Assert.False(Names.IsDefinedName("_xlfn.SINGLE"));
        var options = Names.OptionsFor("=A1");
        Assert.True(options.IsFunction!("double"));
        Assert.True(options.IsFunction!("BIROW"));
        Assert.False(options.IsFunction!("rates"));
    }

    [Fact]
    public void DottedDefinedNamesStayNames_InTheTranspiler()
    {
        Assert.Null(ChainTranspiler.ToNested("=my.sum+1", Names.OptionsFor("=my.sum+1")));
        Assert.Null(ChainTranspiler.ToNested("=array.BIROW(A1:C3)", Names.OptionsFor("=array.BIROW(A1:C3)")));
    }

    [Theory]
    [InlineData("=Sheet1!my.sum+1")]
    [InlineData("=Sheet2!my.sum*2")]
    [InlineData("='My Sheet'!my.sum")]
    [InlineData("=Book1.xlsx!other.max")] // another workbook's: never split
    [InlineData("=[1]Sheet1!other.max")]
    public void QualifiedDottedNamesStayNames(string text)
    {
        Assert.Null(ChainTranspiler.ToNested(text, Names.OptionsFor(text)));
    }

    [Fact]
    public void ADottedLetNameStaysAName()
    {
        const string text = "=LET(a.sum,A1:A5,a.sum*2)";
        Assert.Null(ChainTranspiler.ToNested(text, ChainNames.Empty.OptionsFor(text)));
        // A plain LET name is still a receiver.
        const string chained = "=LET(d,A1:A5,d.UNIQUE)";
        Assert.Equal("=LET(d,A1:A5,UNIQUE(d))", ChainTranspiler.ToNested(chained, ChainNames.Empty.OptionsFor(chained)));
    }

    [Fact]
    public void WorkbookAndLetLambdasAreBareLinks()
    {
        Assert.Equal("=DOUBLE(A1)", ChainTranspiler.ToNested("=A1.DOUBLE", Names.OptionsFor("=A1.DOUBLE")));
        const string let = "=LET(sq,LAMBDA(v,v*v),A1.sq)";
        Assert.Equal("=LET(sq,LAMBDA(v,v*v),sq(A1))", ChainTranspiler.ToNested(let, ChainNames.Empty.OptionsFor(let)));
    }

    [Fact]
    public void BoundNames_ReadsLetNamesAndLambdaParameters()
    {
        var bound = ChainNames.BoundNames("=LET(a,1,b,A1:A5.FILTER(a),c,LAMBDA(x,[y],x+y),c(b,1))");
        Assert.Contains("a", bound);
        Assert.Contains("b", bound);
        Assert.Contains("c", bound);
        Assert.Contains("x", bound);
        Assert.Contains("y", bound);
        Assert.DoesNotContain("A1:A5.FILTER", bound);
    }
}

public class ChainCommandTests
{
    private static readonly ChainNames Library = new(Array.Empty<(string, string)>(), Array.Empty<string>(),
        new[] { "array.BIROW" });

    [Fact]
    public void Enter_WithoutThisEditsNames_WaitsAndNeverTranspiles()
    {
        const string text = "=array.BIROW(A1:C3)";
        Assert.Equal(ChainCommitKind.WaitForNames, ChainCommit.Decide(text, true, namesArrived: false, null).Kind);
        // Given up on (too slow, or the read failed): the edit stays open and says so; Enter again writes it as typed.
        Assert.Equal(ChainCommitKind.Refuse, ChainCommit.Decide(text, true, namesArrived: true, null).Kind);
        var late = ChainCommit.Decide(text, true, namesArrived: true, null, told: true);
        Assert.Equal(ChainCommitKind.AsTyped, late.Kind);
        Assert.Equal(text, late.Text);
        // With the names: a name, not a chain.
        Assert.Equal(ChainCommitKind.AsTyped, ChainCommit.Decide(text, true, true, Library).Kind);
    }

    [Theory]
    [InlineData("=A1*1.5")]
    [InlineData("=EXPON.DIST(A1,2,TRUE)")]
    [InlineData("=\"a.b\"&A1")]
    public void Enter_DoesNotWaitForNames_WhenTheDotsCannotBeAChain(string text) =>
        Assert.Equal(ChainCommitKind.AsTyped, ChainCommit.Decide(text, true, namesArrived: false, null).Kind);

    [Theory]
    [InlineData("=x.MYFN")]
    [InlineData("=Sales.UNIQUE")]
    public void Enter_WaitsForNames_WhenTheyDecide(string text) =>
        Assert.Equal(ChainCommitKind.WaitForNames, ChainCommit.Decide(text, true, namesArrived: false, null).Kind);

    [Fact]
    public void Enter_TranspilesChains_RefusesUnreadableOnes_AndSkipsTextWithoutDots()
    {
        var nested = ChainCommit.Decide("=A1:A5.UNIQUE.SORT", true, true, Library);
        Assert.Equal(ChainCommitKind.Transpiled, nested.Kind);
        Assert.Equal("=SORT(UNIQUE(A1:A5))", nested.Text);

        var refused = ChainCommit.Decide("=A1:A5.FILTER(B1:B5=1", true, true, Library);
        Assert.Equal(ChainCommitKind.Refuse, refused.Kind);
        Assert.Contains("Esc", refused.Message, StringComparison.Ordinal);

        Assert.Equal(ChainCommitKind.AsTyped, ChainCommit.Decide("=SUM(A1:A5)", true, false, null).Kind);
        Assert.Equal(ChainCommitKind.AsTyped, ChainCommit.Decide("=A1:A5.UNIQUE", false, false, null).Kind);
    }

    [Fact]
    public void Problem_OnlyForChainedTextThatDoesNotRead()
    {
        Assert.Null(ChainTranspiler.Problem("=A1:A5.UNIQUE.SORT"));
        Assert.Null(ChainTranspiler.Problem("=SUM(A1:A5"));
        Assert.NotNull(ChainTranspiler.Problem("=A1:A5.FILTER(B1:B5=1"));
        Assert.NotNull(ChainTranspiler.Problem("=A1:A5.UNIQUE+"));
    }

    [Fact]
    public void ChainLinks_CarryTheChainStart_AndTheLinkUnderTheCaretIsFound()
    {
        const string text = "=LET(d,A3:A13,d.FILTER(B3:B13=1).UNIQUE.SORT)";
        var links = ChainTranspiler.ChainLinks(text);
        Assert.Equal(3, links.Count);
        Assert.All(links, l => Assert.Equal(text.IndexOf("d.F", StringComparison.Ordinal), l.ChainStart));

        var link = ChainLinkTarget.At(links, text.IndexOf("UNIQUE", StringComparison.Ordinal) + 2);
        Assert.Equal("UNIQUE", link!.FunctionName);
        Assert.Equal("UNIQUE(FILTER(d,B3:B13=1))", link.Nested);

        // The link's nested form in the formula with every chain nested, near where the chain was.
        var replaced = text.Substring(0, link.ChainStart) + link.Nested + text.Substring(link.End);
        var full = ChainTranspiler.ToNested(replaced) ?? replaced;
        Assert.Equal("=LET(d,A3:A13,SORT(UNIQUE(FILTER(d,B3:B13=1))))", full);
        var at = ChainLinkTarget.NearestIndex(full, link.Nested, link.ChainStart);
        Assert.Equal(full.IndexOf("UNIQUE", StringComparison.Ordinal), at);
    }

    [Fact]
    public void ChainLinkAt_NoneOnTheReceiver()
    {
        const string text = "=A3:A13.UNIQUE";
        Assert.Null(ChainLinkTarget.At(ChainTranspiler.ChainLinks(text), 2));
    }
}
