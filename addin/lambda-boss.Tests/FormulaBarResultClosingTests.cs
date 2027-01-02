using System.Reflection;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

using LambdaBoss.FormulaBar.Editor;
using LambdaBoss.FormulaBar.Options;
using LambdaBoss.FormulaBar.Results;
using LambdaBoss.FormulaBar.Undo;

using Xunit;

namespace LambdaBoss.Tests;

/// <summary>Ctrl+Z and Esc after F9: the first only closes the result.</summary>
[Collection("Settings.Current")]
public class FormulaBarResultClosingTests
{
    private static readonly EditorAt At = new("=SUM(A1)", 1, 7, 8, new SourceCell("Book1", "Sheet1", "A1"));

    [Fact]
    public void CtrlZ_ClosesOnce_ThenUndoes()
    {
        var closing = new ResultClosing();
        closing.Asked(At);
        Assert.True(closing.OnUndo(open: true, repeat: false));
        Assert.False(closing.OnUndo(open: false, repeat: false));
    }

    [Fact]
    public void AfterTypingOrMoving_CtrlZUndoes()
    {
        foreach (var moved in new[] { At with { Text = "=SUM(A12)" }, At with { Caret = 3 }, At with { SelectionLength = 0 } })
        {
            var closing = new ResultClosing();
            closing.Asked(At);
            closing.Moved(moved);
            closing.Moved(At); // and back
            Assert.False(closing.OnUndo(open: true, repeat: false));
        }
    }

    [Fact]
    public void AnEventWithNothingMoved_ChangesNothing()
    {
        var closing = new ResultClosing();
        closing.Asked(At);
        closing.Moved(At with { });
        Assert.True(closing.OnUndo(open: true, repeat: false));
    }

    [Fact]
    public void WithNoResultOpen_OrNotAskedByF9_CtrlZUndoes()
    {
        var closing = new ResultClosing();
        Assert.False(closing.OnUndo(open: true, repeat: false));
        closing.Asked(At);
        Assert.False(closing.OnUndo(open: false, repeat: false));
    }

    [Fact]
    public void Esc_ClosesAnOpenResult_AlsoAfterMoving()
    {
        var closing = new ResultClosing();
        closing.Asked(At);
        closing.Moved(At with { Caret = 3 });
        Assert.True(closing.OnEscape(open: true, repeat: false));
        Assert.False(closing.OnEscape(open: false, repeat: false));
    }

    [Fact]
    public void HeldDown_TheKeyThatClosedDoesNoMore()
    {
        var closing = new ResultClosing();
        closing.Asked(At);
        Assert.True(closing.OnUndo(open: true, repeat: false));
        Assert.True(closing.OnUndo(open: false, repeat: true));
        Assert.False(closing.OnUndo(open: false, repeat: false));
        Assert.False(closing.OnUndo(open: false, repeat: true)); // a held undo goes on
    }

    [Fact]
    public void HeldDown_AnEscThatClosedTheList_StopsAtTheResult()
    {
        Assert.True(new ResultClosing().OnEscape(open: true, repeat: true));
    }

    [Fact]
    public void InTheEditor_TheFirstKeyOnlyClosesTheResult() => InEditor((overlay, results, press) =>
    {
        // Nothing to evaluate: F9 says so on a card, without Excel.
        overlay.ShowCell(Cell, "=", CellView.Covered);
        Assert.True(overlay.BeginEdit("=", caretAtEnd: true));
        overlay.Editor.Document.Insert(1, " ");
        press(Key.F9);
        Assert.True(results.IsOpen);
        Assert.True(results.CloseByUndo(repeat: false));
        Assert.False(results.IsOpen);
        Assert.Equal("= ", overlay.Editor.Text);
        Assert.False(results.CloseByUndo(repeat: false));

        press(Key.F9);
        overlay.Editor.CaretOffset = 0;
        Assert.False(results.CloseByUndo(repeat: false));

        press(Key.F9);
        Assert.True(results.IsOpen);
        press(Key.Escape);
        Assert.False(results.IsOpen);
        Assert.True(overlay.IsEditing);
        Assert.Equal("= ", overlay.Editor.Text);
        press(Key.Escape);
        Assert.False(overlay.IsEditing);
    });

    [Fact]
    public void F9_StopsTheValueThatWouldComeByItself() => InEditor((overlay, results, press) =>
    {
        var before = Settings.Current;
        try
        {
            Settings.SetCurrent(new Settings { FormulaBar = new FormulaBarSettings { Changed = new() { ["auto-results"] = "paren" } } });
            overlay.ShowCell(Cell, "=SUM(1)", CellView.Covered);
            Assert.True(overlay.BeginEdit("=SUM(1)", caretAtEnd: true));
            var timer = (DispatcherTimer)Private("_autoTimer").GetValue(results)!;

            results.ClosingBracketTyped();
            Assert.True(timer.IsEnabled);
            press(Key.F9);
            Assert.False(timer.IsEnabled);

            results.ClosingBracketTyped();
            Assert.True(timer.IsEnabled);
            results.EvaluateIn("=SUM(1)", 1, 7, byKey: true);
            Assert.False(timer.IsEnabled);
        }
        finally
        {
            Settings.SetCurrent(before);
        }
    });

    [Fact]
    public void AValueOnItsWay_SaysSo_AndEscOnlyDropsIt() => InEditor((overlay, results, press) =>
    {
        overlay.ShowCell(Cell, "=SUM(1)", CellView.Covered);
        Assert.True(overlay.BeginEdit("=SUM(1)", caretAtEnd: true));
        Private("_askedGeneration").SetValue(results, Private("_generation").GetValue(results)); // asked, not answered
        typeof(FormulaBarResults).GetMethod("SayWorking", Privates)!.Invoke(results, null);
        Assert.StartsWith("Working", overlay.Status);
        press(Key.Escape);
        Assert.Equal("", overlay.Status);
        Assert.True(overlay.IsEditing);
        Assert.False(results.IsOpen);
    });

    private const BindingFlags Privates = BindingFlags.Instance | BindingFlags.NonPublic;

    private static FieldInfo Private(string name) => typeof(FormulaBarResults).GetField(name, Privates)!;

    private static readonly SourceCell Cell = new("Book1", "Sheet1", "A1");

    /// <summary>Runs <paramref name="test" /> with an editor of its own and real key events.</summary>
    private static void InEditor(Action<FormulaBarOverlay, FormulaBarResults, Action<Key>> test)
    {
        Exception? failed = null;
        var thread = new Thread(() =>
        {
            FormulaBarOverlay? overlay = null;
            FormulaBarResults? results = null;
            try
            {
                overlay = new FormulaBarOverlay();
                results = new FormulaBarResults(overlay);
                using var keys = new HwndSource(0, 0, 0, 0, 0, "keys", IntPtr.Zero);
                test(overlay, results, key => overlay.Editor.TextArea.RaiseEvent(
                    new KeyEventArgs(Keyboard.PrimaryDevice, keys, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent }));
            }
            catch (Exception ex)
            {
                failed = ex;
            }
            finally
            {
                KeyGate.Drop("the test is over");
                results?.Shutdown();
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
}
