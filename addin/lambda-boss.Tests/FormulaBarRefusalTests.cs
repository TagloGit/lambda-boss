using System.Diagnostics;
using System.Reflection;
using System.Windows.Threading;

using LambdaBoss.Commands;
using LambdaBoss.FormulaBar.Editor;
using LambdaBoss.FormulaBar.Undo;

using Xunit;

namespace LambdaBoss.Tests;

/// <summary>A commit that is refused gives the keyboard back. One thread plays Excel's and the overlay's.</summary>
[Collection("Settings.Current")]
public class FormulaBarRefusalTests
{
    [Fact]
    public void AnEditOnTheWrongCell_IsRefused_AndNoKeyStaysHeld()
    {
        Exception? failed = null;
        var thread = new Thread(() =>
        {
            FormulaBarOverlay? overlay = null;
            try
            {
                var source = new SourceCell("Book1", "Sheet1", "A1");
                overlay = new FormulaBarOverlay();
                Field("_dispatcher").SetValue(null, Dispatcher.CurrentDispatcher);
                typeof(FormulaBarCommand).GetProperty("Overlay", Statics)!.SetValue(null, overlay);
                overlay.CommitRequested += r => FormulaBarCommand.WriteCell(r);
                overlay.ShowCell(source, "=1", CellView.Covered);
                Assert.True(overlay.BeginEdit("=1+2", caretAtEnd: true));
                Field("_wrongCell").SetValue(null, source);

                // Twice: after the first the user can go on, and is refused again.
                for (var i = 0; i < 2; i++)
                {
                    overlay.RetryCommit();
                    Assert.False(KeyGate.IsIdle);
                    Pump(() => KeyGate.IsIdle);
                    Assert.True(KeyGate.IsIdle, "the keyboard is still held");
                    Assert.False(FormulaBarOverlay.OpeningAnyThread);
                    Assert.True(overlay.IsEditing);
                    Assert.Equal("=1+2", overlay.Editor.Text);
                }
            }
            catch (Exception ex)
            {
                failed = ex;
            }
            finally
            {
                Field("_wrongCell").SetValue(null, null);
                typeof(FormulaBarCommand).GetProperty("Overlay", Statics)!.SetValue(null, null);
                Field("_dispatcher").SetValue(null, null);
                KeyGate.Drop("the test is over");
                overlay?.Close();
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failed is not null)
            throw new InvalidOperationException(failed.Message, failed);
    }

    /// <summary>
    ///     A double-click on the fill handle right after Enter and Up: the click isn't done, and then the Up
    ///     played back selects the cell with the formula.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AClickLostAfterEnter_IsTold_WhateverCellComesNext(bool duringTheCommit)
    {
        var lost = KeyGate.LostText(1, afterEnter: false, isOpen: false);
        Exception? failed = null;
        var thread = new Thread(() =>
        {
            FormulaBarOverlay? overlay = null;
            try
            {
                var source = new SourceCell("Book1", "Sheet1", "A1");
                overlay = new FormulaBarOverlay();
                var asked = 0;
                overlay.CommitRequested += _ => asked++;
                overlay.ShowCell(source, "=1", CellView.Covered);
                Assert.True(overlay.BeginEdit("=1+2", caretAtEnd: true));
                overlay.RetryCommit();
                Assert.Equal(1, asked);
                if (duringTheCommit)
                {
                    overlay.TellOfKeys(lost);
                    overlay.CommitFailed("Refused."); // told here as well
                    Assert.Equal($"Refused. {lost}", overlay.Status);
                    overlay.RetryCommit();
                    Assert.Equal(2, asked);
                    overlay.TellOfKeys(lost);
                }

                overlay.CommitSucceeded();
                if (!duringTheCommit)
                    overlay.TellOfKeys(lost);
                Assert.Equal(lost, overlay.Status);

                overlay.ShowCell(source with { Address = "A2" }, "", CellView.Excels);
                Assert.Equal(lost, overlay.Status);
                overlay.ShowCell(source, "=1+2", CellView.Covered);
                Assert.Equal(lost, overlay.Status);

                lost = KeyGate.LostText(2, afterEnter: false, isOpen: false);
                overlay.TellOfKeys(lost); // the count, not a second message
                Assert.Equal(lost, overlay.Status);

                overlay.Tell("Close it again."); // doesn't take the place of it
                Assert.Equal($"Close it again. {lost}", overlay.Status);
                overlay.SetPassingStatus("Entered directly.");
                Assert.Equal($"Entered directly. Close it again. {lost}", overlay.Status);
                overlay.ShowCell(source with { Address = "A3" }, "=3", CellView.Covered);
                Assert.Equal($"Entered directly. Close it again. {lost}", overlay.Status);
            }
            catch (Exception ex)
            {
                failed = ex;
            }
            finally
            {
                KeyGate.Drop("the test is over");
                overlay?.Close();
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failed is not null)
            throw new InvalidOperationException(failed.Message, failed);
    }

    [Theory]
    [InlineData(1, false, false, "1 key or click was lost. If something didn't happen, do it again.")]
    [InlineData(2, false, true, "2 keys or clicks were lost. Check the formula before you press Enter.")]
    [InlineData(2, true, false, "2 keys or clicks after Enter were dropped.")]
    public void WhatIsSaidOfLostKeys(int keys, bool afterEnter, bool isOpen, string said) =>
        Assert.Equal(said, KeyGate.LostText(keys, afterEnter, isOpen));

    private const BindingFlags Statics = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

    private static FieldInfo Field(string name) => typeof(FormulaBarCommand).GetField(name, Statics)!;

    /// <summary>Lets messages and timers run until <paramref name="done" />, for 5 s at most: less than a forgotten hold.</summary>
    private static void Pump(Func<bool> done)
    {
        var clock = Stopwatch.StartNew();
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) => frame.Continue = !done() && clock.ElapsedMilliseconds < 5000;
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
    }
}
