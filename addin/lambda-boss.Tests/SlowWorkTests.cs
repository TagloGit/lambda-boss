using System.Windows.Threading;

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
    public void APieceThatNeverEnded_DoesntSilenceTheRest()
    {
        _work.Begin(new object());
        Pass(50);
        _work.Pause();
        Pass(600);
        _work.Pause();
        Assert.Contains("without a pause for 600 ms", Assert.Single(_said));
    }

    [Fact]
    public void ADialogStillOpen_LeavesItsPieceGoingOn()
    {
        object opens = new();
        _work.Begin(opens);
        Pass(600);
        _work.Pause(modal: true);
        _work.End(opens, () => "Opens");
        Assert.Contains("Opens took 600 ms", Assert.Single(_said));
    }

    [Fact]
    public void TheTimeTheBarWasOff_IsntCounted()
    {
        Pass(60000, working: false);
        _work.Restart();
        Pass(100);
        _work.Pause();
        Assert.Empty(_said);
    }

    [Fact]
    public void Names_TellTimersPostsAndAwaitsApart()
    {
        var names = new List<string>();
        Exception? failed = null;
        var thread = new Thread(() =>
        {
            try
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                dispatcher.Hooks.OperationCompleted += (_, e) => names.Add(WorkName.Of(e.Operation));
                _ = new Lists(dispatcher);
                Post(dispatcher, ShowsTheList);
                _ = ReadsValues();
                dispatcher.BeginInvoke(new Action(() => { }), DispatcherPriority.Background);
                var stop = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(300) };
                stop.Tick += (_, _) => dispatcher.InvokeShutdown();
                stop.Start();
                Dispatcher.Run();
            }
            catch (Exception ex)
            {
                failed = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failed);
        var all = string.Join("\n", names);
        Assert.Contains("Lists._listTimer (", all);
        Assert.Contains("Lists._marksTimer (", all);
        Assert.Contains("SlowWorkTests.ShowsTheList through SlowWorkTests.Post", all);
        Assert.Contains("SlowWorkTests.ReadsValues", all);
    }

    private static void Post(Dispatcher dispatcher, Action<int> action) => dispatcher.BeginInvoke(new Action(() => action(1)));

    private static void ShowsTheList(int _)
    {
    }

    private static async Task ReadsValues() => await Task.Delay(20);

    private sealed class Lists
    {
        private readonly DispatcherTimer _listTimer;
        private readonly DispatcherTimer _marksTimer;
        private int _ticks;

        public Lists(Dispatcher dispatcher)
        {
            _listTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(10) };
            _marksTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(10) };
            _listTimer.Tick += (_, _) => Stop(_listTimer);
            _marksTimer.Tick += (_, _) => Stop(_marksTimer);
            _listTimer.Start();
            _marksTimer.Start();
        }

        private void Stop(DispatcherTimer timer)
        {
            _ticks++;
            timer.Stop();
        }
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
