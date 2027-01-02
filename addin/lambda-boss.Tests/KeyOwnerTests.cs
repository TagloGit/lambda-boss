using LambdaBoss.FormulaBar.Editor;
using Xunit;

namespace LambdaBoss.Tests;

public class KeyOwnerTests
{
    [Theory]
    [InlineData(true, false, true, (int)KeyOwner.Editor)] // the sheet has the focus
    [InlineData(true, false, false, (int)KeyOwner.Editor)]
    [InlineData(false, true, true, (int)KeyOwner.Editor)] // the overlay has it by now
    [InlineData(false, true, false, (int)KeyOwner.Nobody)] // but older keys still wait there
    [InlineData(false, false, true, (int)KeyOwner.Excel)] // a dialog, the ribbon
    [InlineData(false, false, false, (int)KeyOwner.Excel)]
    public void AKeyOfAnOpenFormula_IsNeverLeftToTheCells(bool onGrid, bool onEditor, bool isCaughtUp, int expected) =>
        Assert.Equal((KeyOwner)expected, KeyOwners.Of(onGrid, onEditor, isCaughtUp));
}
