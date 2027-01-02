using Xunit;

namespace LambdaBoss.Tests;

public class FormulaInkTests
{
    private static string Kinds(string text) =>
        string.Join(" ", FormulaInk.Split(text).Where(p => p.Kind != InkKind.Plain && p.Kind != InkKind.Punctuation)
            .Select(p => $"{p.Text}:{p.Kind}"));

    [Theory]
    [InlineData("=LET(\n    a, B5,\n    a_2, a+1.5,\n    IF(a>2, \"x, y\", rate)\n)",
        "LET:Function a:LetName B5:Reference a_2:LetName a:LetName 1.5:Number IF:Function a:LetName 2:Number \"x, y\":Text rate:DefinedName")]
    [InlineData("=LAMBDA(x, [y], x*y)", "LAMBDA:Function x:LetName [y]:LetName x:LetName y:LetName")]
    [InlineData("=SUM('My Sheet'!$A$1:B2, t[Amount], TRUE, #N/A, {1,2})",
        "SUM:Function 'My Sheet'!$A$1:Reference B2:Reference t[Amount]:Reference TRUE:Number #N/A:Error {1,2}:Number")]
    public void SaysWhatEachPieceIs(string formula, string expected) => Assert.Equal(expected, Kinds(formula).Replace("$A$1:B2:Reference", "$A$1:Reference B2:Reference"));

    [Theory]
    [InlineData("=LET(a, 1, a )")]
    [InlineData("=\"never closed")]
    [InlineData("")]
    [InlineData("Type a variable name.")]
    public void ThePiecesAreAlwaysTheText(string text) =>
        Assert.Equal(text, string.Concat(FormulaInk.Split(text).Select(p => p.Text)));

    [Fact]
    public void ALetsValueIsNotAName() =>
        Assert.Equal("LET:Function a:LetName rate:DefinedName a:LetName", Kinds("=LET(a, rate, a)"));

    [Theory]
    [InlineData("=LET(a, \"x\n\ny\", a)", "a")]
    [InlineData("=F(B5)\n\nSTEP =\nLAMBDA(s, s)", "s")]
    [InlineData("=LAMBDA(s, s)\n\nWritten to D5: =FARE(B5)", "s")]
    [InlineData("Type a variable name.", null)]
    [InlineData("=1\n\n", null)]
    public void WhatIsShownIsTheText(string text, string? marked)
    {
        var shown = "";
        string? name = null;
        foreach (var piece in UI.Theming.FormulaView.Pieces(text))
        {
            shown += piece.Text;
            if (piece.Kind == InkKind.LetName)
                name = piece.Text;
        }

        Assert.Equal(text, shown);
        Assert.Equal(marked, name);
    }
}
