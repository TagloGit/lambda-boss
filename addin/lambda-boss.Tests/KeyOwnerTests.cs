using LambdaBoss.FormulaBar.Editor;
using Xunit;

namespace LambdaBoss.Tests;

public class KeyOwnerTests
{
    [Theory]
    // The sheet, or nothing for a moment with the workbook in front: as ever, caught up or not.
    [InlineData((int)WindowKind.Sheet, (int)WindowKind.ExcelMain, false, (int)KeyOwner.Editor, (int)KeyOwner.Editor)]
    [InlineData((int)WindowKind.Sheet, (int)WindowKind.Editor, false, (int)KeyOwner.Editor, (int)KeyOwner.Editor)]
    [InlineData((int)WindowKind.None, (int)WindowKind.ExcelMain, false, (int)KeyOwner.Editor, (int)KeyOwner.Editor)]
    [InlineData((int)WindowKind.ExcelMain, (int)WindowKind.ExcelMain, false, (int)KeyOwner.Editor, (int)KeyOwner.Editor)]
    // The overlay is just getting the keyboard.
    [InlineData((int)WindowKind.Editor, (int)WindowKind.Editor, false, (int)KeyOwner.Editor, (int)KeyOwner.Nobody)]
    [InlineData((int)WindowKind.Editor, (int)WindowKind.ExcelMain, false, (int)KeyOwner.Editor, (int)KeyOwner.Nobody)]
    [InlineData((int)WindowKind.None, (int)WindowKind.Editor, false, (int)KeyOwner.Editor, (int)KeyOwner.Nobody)]
    [InlineData((int)WindowKind.None, (int)WindowKind.None, false, (int)KeyOwner.Editor, (int)KeyOwner.Nobody)]
    // The user has gone on: to our options, or to another program.
    [InlineData((int)WindowKind.EditorThread, (int)WindowKind.EditorThread, false, (int)KeyOwner.Nobody, (int)KeyOwner.Nobody)]
    [InlineData((int)WindowKind.None, (int)WindowKind.EditorThread, false, (int)KeyOwner.Nobody, (int)KeyOwner.Nobody)]
    [InlineData((int)WindowKind.None, (int)WindowKind.OtherProgram, false, (int)KeyOwner.Nobody, (int)KeyOwner.Nobody)]
    [InlineData((int)WindowKind.ExcelMain, (int)WindowKind.OtherProgram, false, (int)KeyOwner.Nobody, (int)KeyOwner.Nobody)]
    [InlineData((int)WindowKind.ExcelMain, (int)WindowKind.None, false, (int)KeyOwner.Nobody, (int)KeyOwner.Nobody)]
    // Typed into something of Excel's: a dialog, the ribbon, the Name Box.
    [InlineData((int)WindowKind.Other, (int)WindowKind.ExcelMain, false, (int)KeyOwner.Excel, (int)KeyOwner.Excel)]
    [InlineData((int)WindowKind.Other, (int)WindowKind.Other, true, (int)KeyOwner.Excel, (int)KeyOwner.Excel)]
    [InlineData((int)WindowKind.Other, (int)WindowKind.OtherProgram, false, (int)KeyOwner.Excel, (int)KeyOwner.Excel)]
    [InlineData((int)WindowKind.None, (int)WindowKind.ExcelMain, true, (int)KeyOwner.Excel, (int)KeyOwner.Excel)]
    [InlineData((int)WindowKind.None, (int)WindowKind.OtherProgram, true, (int)KeyOwner.Excel, (int)KeyOwner.Excel)]
    public void AKeyOfAnOpenFormula_IsNeverLeftToTheCells(int focus, int front, bool dialog, int caughtUp, int behind)
    {
        Assert.Equal((KeyOwner)caughtUp, KeyOwners.Of((WindowKind)focus, (WindowKind)front, dialog, isCaughtUp: true));
        Assert.Equal((KeyOwner)behind, KeyOwners.Of((WindowKind)focus, (WindowKind)front, dialog, isCaughtUp: false));
    }
}
