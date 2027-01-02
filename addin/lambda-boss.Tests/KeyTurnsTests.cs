using LambdaBoss.FormulaBar.Undo;

using Xunit;

namespace LambdaBoss.Tests;

public class KeyTurnsTests
{
    private static KeyTurns Opening(bool arrived)
    {
        var turns = new KeyTurns();
        turns.Begin(excel: true, 100);
        turns.Move(toExcel: false, 100);
        if (arrived)
            turns.Arrived(150);
        return turns;
    }

    /// <summary>The keyboard has moved once, by us: Excel's keys come first, however late it takes them.</summary>
    [Fact]
    public void AfterOneMove_TheFirstThreadsKeysAreFirst()
    {
        var turns = Opening(arrived: true);
        var (late, overlay) = (turns.Of(excel: true, after: 90, taken: 900), turns.Of(excel: false, after: 110, taken: 200));
        Assert.True(KeyTurns.IsBefore(late, overlay));
        Assert.False(KeyTurns.IsBefore(overlay, late));
    }

    /// <summary>Back to Excel: its key is from before or after, unless it had none waiting in between.</summary>
    [Theory]
    [InlineData(90, false)]
    [InlineData(160, true)]
    public void AfterTwoMoves_ExcelMustHaveBeenFreeSince(int excelFree, bool isTold)
    {
        var turns = Opening(arrived: true);
        var overlay = turns.Of(excel: false, after: 110, taken: 400);
        turns.Move(toExcel: true, 300);
        var key = turns.Of(excel: true, excelFree, taken: 420);
        Assert.Equal(isTold, KeyTurns.IsBefore(overlay, key));
        Assert.False(KeyTurns.IsBefore(key, overlay));
    }

    /// <summary>The user has changed windows: only times count.</summary>
    [Theory]
    [InlineData(400, false)]
    [InlineData(399, true)]
    public void AfterAChangeOfWindow_OnlyTimesCount(int taken, bool isTold)
    {
        var turns = Opening(arrived: true);
        turns.Loose(300);
        Assert.Equal(isTold, KeyTurns.IsBefore(turns.Of(excel: true, after: 350, taken), turns.Of(excel: false, after: 400, taken: 500)));
    }

    [Fact]
    public void OneThreadsKeys_AreInTheOrderTaken()
    {
        var turns = Opening(arrived: false);
        turns.Loose(50);
        Assert.True(KeyTurns.IsBefore(turns.Of(excel: true, 0, 200), turns.Of(excel: true, 0, 300)));
    }

    /// <summary>Both from after the user's change of window: our next move says nothing of them.</summary>
    [Fact]
    public void AfterAChangeOfWindow_AMoveOfOursOrdersNothing()
    {
        var turns = Opening(arrived: true);
        turns.Loose(200);
        var excel = turns.Of(excel: true, after: 205, taken: 300);
        turns.Move(toExcel: true, 400);
        var overlay = turns.Of(excel: false, after: 210, taken: 500);
        Assert.False(KeyTurns.IsBefore(excel, overlay));
        Assert.False(KeyTurns.IsBefore(overlay, excel));
    }
}
