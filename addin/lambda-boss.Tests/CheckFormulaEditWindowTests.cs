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
    public void SelectAllChordSendsHomeAsAnExtendedKey()
    {
        // Ctrl+Shift+Home: Home must be the extended key, or Shift is ignored with Num Lock on.
        var inputs = new List<FormulaFixer.Input>();
        FormulaFixer.Chord(inputs, 0x24, 0x11, 0x10);
        var home = inputs.Where(i => i.U.Ki.Vk == 0x24).ToList();
        Assert.Equal(2, home.Count);
        Assert.All(home, i => Assert.Equal(1u, i.U.Ki.Flags & 1u));
        Assert.All(inputs.Where(i => i.U.Ki.Vk is 0x10 or 0x11), i => Assert.Equal(0u, i.U.Ki.Flags & 1u));
    }

    [Theory]
    [InlineData(0x23, true)] // End
    [InlineData(0x24, true)] // Home
    [InlineData(0x25, true)] // Left
    [InlineData(0x56, false)] // V
    [InlineData(0x71, false)] // F2
    [InlineData(0x1B, false)] // Esc
    public void OnlyNavigationKeysAreExtended(int vk, bool extended)
    {
        Assert.Equal(extended, FormulaFixer.IsExtended((ushort)vk));
    }

    [Fact]
    public void NoForegroundWindowFallsBackToTheLoadWindow()
    {
        Assert.Equal(AtLoad, FormulaEditHook.PickEditWindow(IntPtr.Zero, 0, 42, AtLoad));
    }
}
