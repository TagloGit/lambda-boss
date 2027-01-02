using LambdaBoss.Common;
using LambdaBoss.Commands;

namespace LambdaBoss.UI.Theming;

/// <summary>
///     Compiles the dialogs' code on a quiet thread soon after Excel starts, so the first of them opens
///     about as fast as the next (#584). It makes no window and doesn't touch Excel.
/// </summary>
internal static class WarmUp
{
    private static int _started;

    public static void StartIfOn()
    {
        if (!Theme.Options.On || Interlocked.Exchange(ref _started, 1) != 0)
            return;
        new Thread(Run) { IsBackground = true, Priority = ThreadPriority.Lowest, Name = "LambdaBoss warm-up" }.Start();
    }

    private static void Run()
    {
        try
        {
            // Excel is still opening; its own work goes first.
            Thread.Sleep(2000);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            foreach (var type in new[]
                     {
                         typeof(GatherCommand), typeof(GatherEngine), typeof(FormulaParser), typeof(GatherWindow), typeof(GatherRowVm),
                         typeof(LookFrame), typeof(DialogLayout), typeof(ClearPlace), typeof(FormulaView), typeof(CodeLine), typeof(CodeRow),
                         typeof(RowKeys), typeof(Ui), typeof(RefactorToLetWindow), typeof(UnnestToLetWindow), typeof(LetToLambdaWindow)
                     })
                ExampleCheckCommand.PreJit(type);
            Logger.Info($"WarmUp: done in {clock.ElapsedMilliseconds} ms");
        }
        catch (Exception ex)
        {
            Logger.Error("WarmUp", ex);
        }
    }
}
