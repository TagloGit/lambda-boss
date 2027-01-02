using LambdaBoss.FormulaBar.Editor;
using Xunit;

namespace LambdaBoss.Tests;

public class SlowWorkTests
{
    private readonly List<string> _said = new();
    private readonly SlowWork _work;
    private double _now;
    private double _processor;

    public SlowWorkTests() => _work = new SlowWork(() => _now, () => _processor, _said.Add);

    private void Pass(double ms, bool working = true)
    {
        _now += ms;
        if (working)
            _processor += ms;
    }

    [Fact]
    public void OnlyTheSlowPiece_IsNamed_AndNotTheOneAroundIt()
    {
        object key = new(), list = new();
        _work.Begin(key);
        Pass(20);
        _work.Begin(list);
        Pass(300, working: false);
        _work.End(list, () => "List");
        Pass(20);
        _work.End(key, () => "KeyDown");
        Assert.Equal("slow on the editor's thread: List took 300 ms, processor 0 ms in all", Assert.Single(_said));
    }

    [Fact]
    public void WorkAroundAnother_TellsItsOwnTime()
    {
        object key = new(), list = new();
        _work.Begin(key);
        _work.Begin(list);
        Pass(50);
        _work.End(list, () => "List");
        Pass(150);
        _work.End(key, () => "KeyDown");
        Assert.Equal("slow on the editor's thread: KeyDown took 150 ms and 50 ms in others, processor 200 ms in all", Assert.Single(_said));
    }

    [Fact]
    public void ManyShortPieces_WithoutAPause_AreToldOnce()
    {
        for (var i = 0; i < 20; i++)
        {
            object key = new();
            _work.Begin(key);
            Pass(40);
            _work.End(key, () => "KeyDown");
        }

        _work.Pause();
        Pass(100);
        _work.Pause();
        Assert.Equal("editor's thread without a pause for 800 ms: 20 pieces of work, 800 ms in all, the longest 40 ms, processor 800 ms", Assert.Single(_said));
    }

    [Fact]
    public void AKeyCalledOff_LeavesTheNextOnesAlone()
    {
        object outer = new(), calledOff = new();
        _work.Begin(outer);
        _work.Begin(calledOff);
        Pass(150);
        _work.End(outer, () => "Outer");
        _work.End(calledOff, () => "Called off");
        Assert.Contains("Outer took 150 ms", Assert.Single(_said));
    }

    [Fact]
    public void TheLog_IsNeverFlooded()
    {
        for (var i = 0; i < 100; i++)
        {
            object key = new();
            _work.Begin(key);
            Pass(110);
            _work.End(key, () => "KeyDown");
        }

        Assert.Equal(30, _said.Count);
    }
}
