using LambdaBoss.FormulaBar.Undo;

using Xunit;

namespace LambdaBoss.Tests;

public class FormulaBarCommitWaitsTests
{
    [Fact]
    public void A_quick_commit_gets_no_line()
    {
        var waits = new CommitWaits();
        waits.Start(1000, "the edit to open");
        waits.Look(1015);
        Assert.Null(waits.End(1000 + CommitWaits.SlowMs - 1));
    }

    [Fact]
    public void The_longest_wait_comes_first()
    {
        var waits = new CommitWaits();
        waits.Start(0, "our keys to reach Excel");
        waits.Look(15);
        waits.Because("the clipboard");
        for (var now = 30; now <= 315; now += 15)
            waits.Look(now);
        waits.Because("the cell to change");
        waits.Look(330);
        Assert.Equal("slow commit, 330 ms: the clipboard 300 ms, our keys to reach Excel 15 ms, the cell to change 15 ms", waits.End(330));
    }

    [Fact]
    public void A_long_gap_between_looks_is_Excel_being_busy()
    {
        var waits = new CommitWaits();
        waits.Start(0, "the edit to open");
        waits.Look(900);
        waits.Look(915);
        Assert.Equal("slow commit, 915 ms: the edit to open while Excel was busy 900 ms (at most 900 at a time), the edit to open 15 ms", waits.End(915));
    }

    [Fact]
    public void A_gap_as_long_as_the_limit_still_has_its_own_reason()
    {
        var waits = new CommitWaits();
        waits.Start(0, "the edit to open");
        for (var now = CommitWaits.BusyMs; now <= 300; now += CommitWaits.BusyMs)
            waits.Look(now);
        Assert.Equal("slow commit, 300 ms: the edit to open 300 ms", waits.End(300));
    }

    [Fact]
    public void Every_commit_starts_afresh_and_the_clock_may_wrap()
    {
        var waits = new CommitWaits();
        waits.Start(0, "an earlier one");
        waits.Look(50);
        waits.Start(int.MaxValue - 10, "the edit to open");
        for (var i = 1; i <= 20; i++)
            waits.Look(unchecked(int.MaxValue - 10 + 15 * i));
        Assert.Equal("slow commit, 300 ms: the edit to open 300 ms", waits.End(unchecked(int.MaxValue - 10 + 300)));
    }

    [Fact]
    public void What_the_commit_did_itself_has_its_own_name_however_long()
    {
        var waits = new CommitWaits();
        waits.Start(0);
        waits.Did("read the clipboard", 700);
        waits.Because("the edit to open");
        waits.Look(715);
        Assert.Equal("slow commit, 720 ms: read the clipboard 700 ms (at most 700 at a time), the edit to open 15 ms, the rest 5 ms", waits.End(720));
    }
}
