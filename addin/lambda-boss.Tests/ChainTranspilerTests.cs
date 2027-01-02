using LambdaBoss.FormulaBar.Text;
using Xunit;

namespace LambdaBoss.Tests;

public class ChainTranspilerTests
{
    // ------------------------------------------------------------ ToNested

    [Theory]
    // The competitor's examples (V2 0:22, 0:46).
    [InlineData("=A3:A13.FILTER(B3:B13=1).UNIQUE.SORT", "=SORT(UNIQUE(FILTER(A3:A13,B3:B13=1)))")]
    [InlineData("=p.TEXTAFTER(\":\").TEXTSPLIT(\"-\").VALUE.SUM", "=SUM(VALUE(TEXTSPLIT(TEXTAFTER(p,\":\"),\"-\")))")]
    // Pipe slots.
    [InlineData("=x.TEXTJOIN(\"\",1)", "=TEXTJOIN(\"\",1,x)")]
    [InlineData("=x.TEXTJOIN", "=TEXTJOIN(,,x)")]
    [InlineData("=A1:A5.REDUCE(0, LAMBDA(a,b,a+b))", "=REDUCE(0,A1:A5, LAMBDA(a,b,a+b))")]
    [InlineData("=A1:A5.SCAN(0,LAMBDA(a,b,a+b))", "=SCAN(0,A1:A5,LAMBDA(a,b,a+b))")]
    [InlineData("=A1.FIND(\"-\")", "=FIND(\"-\",A1)")]
    [InlineData("=k.CHOOSE(\"a\",\"b\")", "=CHOOSE(k,\"a\",\"b\")")]
    [InlineData("=A1:A9.XLOOKUP(C1:C9,D1:D9)", "=XLOOKUP(A1:A9,C1:C9,D1:D9)")]
    // Receivers: ranges, sheet-qualified, spill, call, parentheses, string, numbers.
    [InlineData("='My Sheet'!A1:A5.SUM", "=SUM('My Sheet'!A1:A5)")]
    [InlineData("=Sheet1!A1:A5.SUM", "=SUM(Sheet1!A1:A5)")]
    [InlineData("=A1#.SORT", "=SORT(A1#)")]
    [InlineData("=SEQUENCE(5).SUM", "=SUM(SEQUENCE(5))")]
    [InlineData("=(A1+B1).ROUND(2)", "=ROUND((A1+B1),2)")]
    [InlineData("=\"a.b\".LEN", "=LEN(\"a.b\")")]
    [InlineData("=1.5.ROUND(0)", "=ROUND(1.5,0)")]
    [InlineData("=1.ROUND(0)", "=ROUND(1,0)")]
    [InlineData("={1,2,3}.SUM", "=SUM({1,2,3})")]
    [InlineData("=Table1[Qty].SUM", "=SUM(Table1[Qty])")]
    // Operators bind looser than a chain.
    [InlineData("=-A1:A3.SUM", "=-SUM(A1:A3)")]
    [InlineData("=1+A1.ABS*2", "=1+ABS(A1)*2")]
    [InlineData("=2^-A1.ABS", "=2^-ABS(A1)")]
    [InlineData("=A1:.A9.SUM", "=SUM(A1:.A9)")] // a trimmed range
    [InlineData("=A1.:.A9.SUM", "=SUM(A1.:.A9)")]
    // Chains inside arguments and LET values; whitespace outside chains kept.
    [InlineData("=A1:A9.FILTER(B1:B9.ISNUMBER).SUM", "=SUM(FILTER(A1:A9,ISNUMBER(B1:B9)))")]
    [InlineData("=LET(d,A1:A9.UNIQUE,d.COUNTA)", "=LET(d,UNIQUE(A1:A9),COUNTA(d))")]
    [InlineData("=LET(\n  d, A1:A9.UNIQUE,\n  d.COUNTA\n)", "=LET(\n  d, UNIQUE(A1:A9),\n  COUNTA(d)\n)")]
    [InlineData("=MAP(A1:A8, LAMBDA(p, p.TEXTAFTER(\":\").VALUE))", "=MAP(A1:A8, LAMBDA(p, VALUE(TEXTAFTER(p,\":\"))))")]
    // Lower case, dotted native names, unknown functions with parentheses.
    [InlineData("=a1:a3.sum", "=sum(a1:a3)")]
    [InlineData("=x.BETA.DIST(1,2,TRUE)", "=BETA.DIST(x,1,2,TRUE)")]
    [InlineData("=x.N.SUM", "=SUM(N(x))")]
    [InlineData("=x.MYFN(2)", "=MYFN(x,2)")]
    [InlineData("=x.UNIQUE.MYFN(2)", "=MYFN(UNIQUE(x),2)")]
    [InlineData("=_xlpm.x.SUM", "=SUM(_xlpm.x)")]
    [InlineData("=my.index.SUM", "=SUM(index(my))")]
    public void ToNested_Transpiles(string chained, string nested)
    {
        Assert.Equal(nested, ChainTranspiler.ToNested(chained));
    }

    [Theory]
    [InlineData("=SUM(A1:A3)")]
    [InlineData("=ROUND(1.5,0)")]
    [InlineData("=A1*1.5+.5")]
    [InlineData("=x.5+1")]
    [InlineData("=Sheet1.x+1")]
    [InlineData("=A1.B2")]
    [InlineData("=my.name")]
    [InlineData("=\"x.SUM\"")]
    [InlineData("=_xlfn.SINGLE(A1)")]
    [InlineData("=T.TEST(A1:A5,B1:B5,2,1)")]
    [InlineData("=F.DIST(1,2,3,TRUE)")]
    [InlineData("=x.MYFN")] // unknown bare name: a name, not a chain
    [InlineData("=x.LET(1)")] // LET is never a link
    [InlineData("=x.PI")] // takes no argument
    [InlineData("=A1 .SUM")] // a chain dot follows its receiver directly
    [InlineData("=SUM(")]
    [InlineData("")]
    public void ToNested_NoChain_ReturnsNull(string text)
    {
        Assert.Null(ChainTranspiler.ToNested(text));
    }

    [Fact]
    public void DefinedName_WinsOverChain()
    {
        var o = new ChainOptions { IsDefinedName = n => n.Equals("my.sum", StringComparison.OrdinalIgnoreCase) };
        Assert.Null(ChainTranspiler.ToNested("=my.sum*2", o));
        Assert.Equal("=sum(my)*2", ChainTranspiler.ToNested("=my.sum*2")); // link name kept as written
    }

    [Fact]
    public void DefinedNamePrefix_IsTheReceiver()
    {
        var o = new ChainOptions { IsDefinedName = n => n == "my.index" };
        Assert.Equal("=SUM(my.index)", ChainTranspiler.ToNested("=my.index.SUM", o));
    }

    [Fact]
    public void IsFunction_AllowsBareLibraryLinks()
    {
        var o = new ChainOptions { IsFunction = n => n == "MYFN" };
        Assert.Equal("=MYFN(x)", ChainTranspiler.ToNested("=x.MYFN", o));
    }

    // ------------------------------------------------------------- ToChain

    [Theory]
    [InlineData("=SORT(UNIQUE(FILTER(A3:A13,B3:B13=1)))", "=A3:A13.FILTER(B3:B13=1).UNIQUE.SORT")]
    [InlineData("=REDUCE(0,A1:A5,LAMBDA(a,b,a+b))", "=A1:A5.REDUCE(0,LAMBDA(a,b,a+b))")]
    [InlineData("=TEXTJOIN(\",\",TRUE,A1:A3)", "=A1:A3.TEXTJOIN(\",\",TRUE)")]
    [InlineData("=ROUND(1.5,0)", "=1.5.ROUND(0)")]
    [InlineData("=SUM('My Sheet'!A1:A5)", "='My Sheet'!A1:A5.SUM")]
    [InlineData("=SORT(UNIQUE(A1:A5*2))", "=UNIQUE(A1:A5*2).SORT")]
    [InlineData("=SUM((A1+B1))", "=(A1+B1).SUM")]
    public void ToChain_ConvertsTheCallAtTheCaret(string nested, string chained)
    {
        Assert.Equal(chained, ChainTranspiler.ToChain(nested, 1, 1));
        Assert.Equal(nested, ChainTranspiler.ToNested(chained));
    }

    [Fact]
    public void ToChain_SelectionPicksTheOutermostCallInside()
    {
        const string text = "=SORT(UNIQUE(FILTER(A3:A13,B3:B13=1)))";
        Assert.Equal("=A3:A13.FILTER(B3:B13=1).UNIQUE.SORT", ChainTranspiler.ToChain(text, 0, text.Length));
    }

    [Fact]
    public void ToChain_CaretInsideInnerCall_ChainsOnlyThatCall()
    {
        const string text = "=SORT(UNIQUE(FILTER(A3:A13,B3:B13=1)))";
        var caret = text.IndexOf("FILTER", StringComparison.Ordinal) + 2;
        Assert.Equal("=SORT(UNIQUE(A3:A13.FILTER(B3:B13=1)))", ChainTranspiler.ToChain(text, caret, caret));
    }

    [Fact]
    public void ToChain_InsideLet_ChainsOffTheLetName()
    {
        const string text = "=LET(p,A1,SUM(VALUE(TEXTSPLIT(TEXTAFTER(p,\":\"),\"-\"))))";
        var caret = text.IndexOf("SUM", StringComparison.Ordinal);
        Assert.Equal("=LET(p,A1,p.TEXTAFTER(\":\").TEXTSPLIT(\"-\").VALUE.SUM)", ChainTranspiler.ToChain(text, caret, caret));
    }

    [Theory]
    [InlineData("=SUM(A1+B1)")] // the piped argument would need new parentheses
    [InlineData("=A1+B1")] // no call
    [InlineData("=LET(x,1,x)")] // LET can't be piped into
    [InlineData("=PI()")]
    public void ToChain_NothingToChain_ReturnsInputUnchanged(string text)
    {
        Assert.Equal(text, ChainTranspiler.ToChain(text, 1, 1));
    }

    [Fact]
    public void ToChain_DottedDefinedName_ChainsOnlyWhenKnown()
    {
        var o = new ChainOptions { IsDefinedName = n => n == "my.index" };
        Assert.Equal("=my.index.SUM", ChainTranspiler.ToChain("=SUM(my.index)", 1, 1, o));
        Assert.Equal("=SUM(my.index)", ChainTranspiler.ToNested("=my.index.SUM", o));
    }

    [Theory]
    [InlineData("=SORT(UNIQUE(FILTER(A3:A13,B3:B13=1)))")]
    [InlineData("=SUM(VALUE(TEXTSPLIT(TEXTAFTER(A1,\":\"),\"-\")))")]
    [InlineData("=TEXTJOIN(\", \",TRUE,SORT(UNIQUE(A1:A9)))")]
    [InlineData("=COUNTA(UNIQUE(TOCOL(A1:C9,1)))")]
    [InlineData("=ROUND(AVERAGE(FILTER(B2:B9,A2:A9=\"x\")),2)")]
    public void RoundTrip_ToNestedOfToChain_IsTheOriginal(string nested)
    {
        var chained = ChainTranspiler.ToChain(nested, 0, nested.Length);
        Assert.NotEqual(nested, chained);
        Assert.Equal(nested, ChainTranspiler.ToNested(chained));
    }

    // -------------------------------------------------------- ToNestedPart

    private const string Chained = "=A3:A13.FILTER(B3:B13=1).UNIQUE.SORT";

    [Fact]
    public void ToNestedPart_Caret_ExpandsTheWholeChain()
    {
        Assert.Equal("=SORT(UNIQUE(FILTER(A3:A13,B3:B13=1)))", ChainTranspiler.ToNestedPart(Chained, 5, 5));
    }

    [Fact]
    public void ToNestedPart_SelectionOfFirstLinks_ExpandsOnlyThose()
    {
        var end = Chained.IndexOf(".UNIQUE", StringComparison.Ordinal);
        Assert.Equal("=FILTER(A3:A13,B3:B13=1).UNIQUE.SORT", ChainTranspiler.ToNestedPart(Chained, 1, end));
    }

    [Fact]
    public void ToNestedPart_OnlyTheSelectedChainOfTwo()
    {
        const string text = "=A1:A3.SUM+B1:B3.SUM";
        var start = text.IndexOf('B');
        Assert.Equal("=A1:A3.SUM+SUM(B1:B3)", ChainTranspiler.ToNestedPart(text, start, text.Length));
        Assert.Equal("=SUM(A1:A3)+SUM(B1:B3)", ChainTranspiler.ToNestedPart(text, 0, text.Length));
    }

    [Fact]
    public void ToNestedPart_InnerChainInArguments_StaysChained()
    {
        const string text = "=A1:A9.FILTER(B1:B9.ISNUMBER).SUM";
        Assert.Equal("=SUM(FILTER(A1:A9,B1:B9.ISNUMBER))", ChainTranspiler.ToNestedPart(text, 2, 2));
    }

    [Fact]
    public void ToNestedPart_NoChainUnderSpan_Unchanged()
    {
        const string text = "=A1:A3.SUM+1";
        Assert.Equal(text, ChainTranspiler.ToNestedPart(text, text.Length, text.Length));
        Assert.Equal("=SUM(1)", ChainTranspiler.ToNestedPart("=SUM(1)", 2, 2));
    }

    // ---------------------------------------------------------- ChainLinks

    [Fact]
    public void ChainLinks_GiveEachLinksSpanAndNestedText()
    {
        var links = ChainTranspiler.ChainLinks(Chained);
        Assert.Equal(3, links.Count);

        Assert.Equal(new ChainLink(7, 24, "FILTER", "FILTER(A3:A13,B3:B13=1)") { ChainStart = 1 }, links[0]);
        Assert.Equal(new ChainLink(24, 31, "UNIQUE", "UNIQUE(FILTER(A3:A13,B3:B13=1))") { ChainStart = 1 }, links[1]);
        Assert.Equal(new ChainLink(31, 36, "SORT", "SORT(UNIQUE(FILTER(A3:A13,B3:B13=1)))") { ChainStart = 1 }, links[2]);
        Assert.Equal(".FILTER(B3:B13=1)", Chained.Substring(links[0].Start, links[0].End - links[0].Start));
    }

    [Fact]
    public void ChainLinks_NestedChainsInArgumentsAreListedAndExpanded()
    {
        var links = ChainTranspiler.ChainLinks("=A1:A9.FILTER(B1:B9.ISNUMBER).SUM");
        Assert.Equal(new[] { "FILTER", "SUM", "ISNUMBER" }, links.Select(l => l.FunctionName));
        Assert.Equal("FILTER(A1:A9,ISNUMBER(B1:B9))", links[0].Nested);
        Assert.Equal("ISNUMBER(B1:B9)", links[2].Nested);
    }

    [Fact]
    public void ChainLinks_NoChain_Empty()
    {
        Assert.Empty(ChainTranspiler.ChainLinks("=SUM(A1:A3)"));
        Assert.Empty(ChainTranspiler.ChainLinks("=SUM("));
    }

    // -------------------------------------------------- pipe slots and args

    [Theory]
    [InlineData("TEXTJOIN", 3)]
    [InlineData("REDUCE", 2)]
    [InlineData("SCAN", 2)]
    [InlineData("SEARCH", 2)]
    [InlineData("FILTER", 1)]
    [InlineData("XLOOKUP", 1)]
    [InlineData("INDEX", 1)]
    [InlineData("IF", 1)]
    [InlineData("SWITCH", 1)]
    [InlineData("CHOOSE", 1)]
    [InlineData("MYLIBFN", 1)]
    [InlineData("_xlfn.TEXTJOIN", 3)]
    public void PipeSlot_Table(string name, int slot)
    {
        Assert.Equal(slot, PipeSlots.Slot(name));
    }

    [Theory]
    [InlineData("LET")]
    [InlineData("LAMBDA")]
    [InlineData("MAKEARRAY")]
    [InlineData("PI")]
    [InlineData("TRUE")]
    public void PipeSlot_CantPipe(string name)
    {
        Assert.Null(PipeSlots.Slot(name));
    }

    [Fact]
    public void PipeArguments_DropsThePipedParameter()
    {
        Assert.Equal(new[] { "delimiter", "ignore_empty", "[text2]" },
            ChainTranspiler.PipeArguments("TEXTJOIN", new[] { "delimiter", "ignore_empty", "text1", "[text2]" }));
        Assert.Equal(new[] { "[initial_value]", "lambda" },
            ChainTranspiler.PipeArguments("REDUCE", new[] { "[initial_value]", "array", "lambda" }));
        Assert.Equal(new[] { "a", "b" }, ChainTranspiler.PipeArguments("LET", new[] { "a", "b" }));
    }

    [Fact]
    public void PipeArguments_FromSignatures()
    {
        Assert.Equal(new[] { "delimiter", "ignore_empty", "[text2]" }, ChainTranspiler.PipeArguments("TEXTJOIN"));
        Assert.Equal(new[] { "include", "[if_empty]" }, ChainTranspiler.PipeArguments("filter"));
        Assert.Empty(ChainTranspiler.PipeArguments("NOSUCHFUNCTION"));
    }
}
