using LambdaBoss.FormulaBar;
using LambdaBoss.FormulaBar.Undo;

using Xunit;

namespace LambdaBoss.Tests;

/// <summary>The first commit's work done ahead, and where a commit's time goes.</summary>
public class FormulaBarWarmUpTests
{
    [Fact]
    public void OneStepPerTurn_AndNoneWhileBusy()
    {
        var ran = new List<string>();
        var steps = new WarmUpSteps(new (string, Func<bool>)[] { ("a", () => Add(ran, "a")), ("b", () => Add(ran, "b")) });

        Assert.False(steps.Turn(idle: false));
        Assert.Empty(ran);
        Assert.True(steps.Turn(idle: true));
        Assert.Equal(new[] { "a" }, ran);
        Assert.False(steps.Turn(idle: false)); // a key came
        Assert.Equal(new[] { "a" }, ran);
        Assert.True(steps.Turn(idle: true));
        Assert.True(steps.IsFinished);
        Assert.False(steps.Turn(idle: true));
        Assert.Equal(new[] { "a", "b" }, ran);
    }

    [Fact]
    public void AStepThatCantRunYet_IsTriedAgain()
    {
        var hasCell = false;
        var steps = new WarmUpSteps(new (string, Func<bool>)[] { ("cell", () => hasCell) });
        Assert.False(steps.Turn(idle: true));
        Assert.Equal(0, steps.Done);
        hasCell = true;
        Assert.True(steps.Turn(idle: true));
        Assert.True(steps.IsFinished);
    }

    [Fact]
    public void AFailedStep_DoesntStopTheRest_AndEachTimeIsSaid()
    {
        var clock = 0.0;
        var steps = new WarmUpSteps(new (string, Func<bool>)[]
        {
            ("bad", () => throw new InvalidOperationException("no")),
            ("slow", () => { clock += 12.5; return true; })
        }, () => clock);
        steps.Turn(idle: true);
        steps.Turn(idle: true);
        Assert.Equal("2 of 2 steps, in ms: bad 0.0 (failed: no), slow 12.5", steps.ToString());
    }

    [Fact]
    public void CommitTimes_SayEachStepSinceTheOneBefore()
    {
        var clock = 100.0;
        var times = new CommitTimes(() => clock);
        times.Start();
        clock = 103;
        times.Step("text checked");
        clock = 110.5;
        times.Step("Excel's turn");
        clock = 111;
        Assert.Equal("written 11.0 ms after the key: text checked 3.0, Excel's turn 7.5", times.End("written"));
        Assert.Null(times.End("written"));
    }

    [Fact]
    public void CommitTimes_ForgetAKeyThatCameToNothing_AndStepsOutsideACommit()
    {
        var clock = 0.0;
        var times = new CommitTimes(() => clock);
        times.Step("stray");
        Assert.Null(times.End("written"));
        times.Start();
        times.Step("refused by the check");
        clock = 50;
        times.Start();
        clock = 51;
        times.Step("text checked");
        Assert.Equal("written 1.0 ms after the key: text checked 1.0", times.End("written"));
    }

    /// <summary>Compiling must not run anything, and Windows' own functions are only looked up.</summary>
    [Fact]
    public void Precompile_TakesTheCommitClasses() =>
        Assert.True(Precompile.Run(new[] { typeof(ExcelEditCommit), typeof(ClipboardKeeper), typeof(CommitTimes) }) > 50);

    private static bool Add(List<string> to, string what)
    {
        to.Add(what);
        return true;
    }
}
