using LambdaBoss.Commands;

using Xunit;

namespace LambdaBoss.Tests;

/// <summary>
///     Check Formula mid-edit (#527): the fix and the window's close go to the workbook window in
///     front when the key is pressed, not the one Excel gave at load.
/// </summary>
public class CheckFormulaEditWindowTests
{
    private static readonly IntPtr AtLoad = new(0x1111);
    private static readonly IntPtr SecondBook = new(0x2222);

    [Fact]
    public void ExcelsOwnForegroundWindowWins()
    {
        Assert.Equal(SecondBook, FormulaEditHook.PickEditWindow(SecondBook, 42, 42, AtLoad));
    }

    [Fact]
    public void AnotherProcessInFrontFallsBackToTheLoadWindow()
    {
        Assert.Equal(AtLoad, FormulaEditHook.PickEditWindow(SecondBook, 7, 42, AtLoad));
    }

    [Fact]
    public void NoForegroundWindowFallsBackToTheLoadWindow()
    {
        Assert.Equal(AtLoad, FormulaEditHook.PickEditWindow(IntPtr.Zero, 0, 42, AtLoad));
    }
}
