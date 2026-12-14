using LambdaBoss.FormulaBar.Text;
using Xunit;

namespace LambdaBoss.Tests;

public class FormulaPrettyPrinterTests
{
    private static string F(string formula, int width = 60) =>
        FormulaPrettyPrinter.Format(formula, new FormatOptions { MaxLineWidth = width });

    [Fact]
    public void OneLineLet_ReflowsToOneBindingPerLine()
    {
        Assert.Equal("=LET(\n  x, 1,\n  y, x+1,\n  y*2\n)", F("=LET(x,1,y,x+1,y*2)"));
    }

    [Fact]
    public void Let_KeepsOperatorSpacingAsWritten()
    {
        Assert.Equal("=LET(\n  x, 1,\n  y, x + 1,\n  y\n)", F("=LET(x, 1, y, x + 1, y)"));
    }

    [Fact]
    public void LetInsideLetValue_IndentsAndClosesAtItsOwnIndent()
    {
        Assert.Equal("=LET(\n  a, LET(\n    b, 1,\n    b\n  ),\n  a\n)", F("=LET(a,LET(b,1,b),a)"));
    }

    [Fact]
    public void ShortCall_StaysOnOneLine_WithCommaSpaces()
    {
        Assert.Equal("=SUM(A1, B1)", F("=SUM(A1,B1)"));
        Assert.Equal("=SUM(A1, B1)", F("=SUM(  A1 ,\n B1 )"));
    }

    [Fact]
    public void LongCall_OneArgumentPerLine()
    {
        Assert.Equal("=IF(\n  A1>0,\n  \"positive\",\n  \"negative\"\n)",
            F("=IF(A1>0,\"positive\",\"negative\")", 20));
    }

    [Fact]
    public void Lambda_StaysInlineWhenItFits()
    {
        Assert.Equal("=MAP(A1:A3, LAMBDA(x, x*2))", F("=MAP(A1:A3,LAMBDA(x,x*2))"));
        Assert.Equal("=MAP(\n  A1:A3,\n  LAMBDA(x, x*2)\n)", F("=MAP(A1:A3,LAMBDA(x,x*2))", 20));
    }

    [Fact]
    public void Lambda_TooLong_ParamsOnFirstLineBodyBelow()
    {
        Assert.Equal("=MAP(\n  A1:A3,\n  LAMBDA(x,\n    x*2\n  )\n)", F("=MAP(A1:A3,LAMBDA(x,x*2))", 12));
    }

    [Fact]
    public void LambdaHoldingLet_AlwaysBreaks()
    {
        Assert.Equal("=LAMBDA(a,\n  LET(\n    b, a+1,\n    b\n  )\n)", F("=LAMBDA(a,LET(b,a+1,b))"));
    }

    [Fact]
    public void IntersectionSpace_IsKeptAsOneSpace()
    {
        Assert.Equal("=SUM(A1:B5 B2:C3)", F("=SUM(A1:B5 B2:C3)"));
        Assert.Equal("=SUM(A1:B5 B2:C3)", F("=SUM(A1:B5   B2:C3)"));
    }

    [Fact]
    public void StringsArraysAndStructuredRefs_Untouched()
    {
        Assert.Equal("=CONCAT(\"a,b\", \"c  d\")", F("=CONCAT(\"a,b\",  \"c  d\")"));
        Assert.Equal("=SUM({1,2;3,4}, 3)", F("=SUM({1,2;3,4},3)"));
        Assert.Equal("=SUM(Table1[[#This Row],[Col A]], 'My Sheet'!A1)",
            F("=SUM(Table1[[#This Row],[Col A]],'My Sheet'!A1)"));
    }

    [Fact]
    public void EmptyArgument_GetsNoSpace()
    {
        Assert.Equal("=IF(A1,, 1)", F("=IF(A1,,1)"));
    }

    [Fact]
    public void NoEqualsSign_IsKeptOff()
    {
        Assert.Equal("SUM(A1, B1)", F("SUM(A1,B1)"));
    }

    [Theory]
    [InlineData("=SUM(")]
    [InlineData("=\"unterminated")]
    [InlineData("=A3:A13.FILTER(B3:B13=1).UNIQUE")]
    [InlineData("")]
    public void Unparseable_ReturnedUnchanged(string input)
    {
        Assert.Equal(input, FormulaPrettyPrinter.Format(input));
        Assert.Equal(input, FormulaPrettyPrinter.Minify(input));
    }

    [Fact]
    public void Minify_StripsLayout_KeepsIntersectionAndStrings()
    {
        Assert.Equal("=LET(x,1,x+1)", FormulaPrettyPrinter.Minify("=LET(\n  x, 1,\n  x + 1\n)"));
        Assert.Equal("=SUM(A1:B5 B2:C3)", FormulaPrettyPrinter.Minify("=SUM( A1:B5  B2:C3 )"));
        Assert.Equal("=CONCAT(\"a  b\",\" \")", FormulaPrettyPrinter.Minify("=CONCAT( \"a  b\" , \" \" )"));
    }

    [Theory]
    [InlineData("=LET(x,1,y,x+1,y*2)")]
    [InlineData("=LET(a,LET(b,1,b),a)")]
    [InlineData("=LAMBDA(a,LET(b,a+1,b))")]
    [InlineData("=MAP(A1:A3,LAMBDA(x,x*2))")]
    [InlineData("=IF(A1>0,\"positive\",\"negative\")")]
    [InlineData("=SUM(A1:B5   B2:C3)")]
    [InlineData("=LET(data,FILTER(A2:A100,(B2:B100>0)*(C2:C100<>\"\")),total,SUM(data),IF(total>100,XLOOKUP(total,D2:D10,E2:E10,\"none\"),-total))")]
    [InlineData("=-LET(x,1,x)%")]
    [InlineData("=SORT(UNIQUE(FILTER(A3:A13,B3:B13=1)),1,-1)&TEXTJOIN(\", \",TRUE,{\"a\",\"b\"})")]
    [InlineData("=REDUCE(0,SEQUENCE(10),LAMBDA(acc,n,IF(MOD(n,2)=0,acc+n,acc)))")]
    [InlineData("=IF(A1,,1)")]
    public void Format_IsIdempotent_AndMinifyIgnoresLayout(string formula)
    {
        foreach (var width in new[] { 60, 30, 10 })
        {
            var once = F(formula, width);
            Assert.Equal(once, F(once, width));
            Assert.Equal(FormulaPrettyPrinter.Minify(formula), FormulaPrettyPrinter.Minify(once));
            // Layout never changes the formula's meaning: the tree reads back to the same tokens.
            Assert.Equal(Tokens(formula), Tokens(once));
        }
    }

    private static string Tokens(string formula) =>
        string.Join("|", FormulaParser.Tokenize(formula).Select(t => t.Text));
}
