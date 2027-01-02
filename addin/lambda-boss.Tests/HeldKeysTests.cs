using LambdaBoss.FormulaBar.Undo;
using Xunit;

namespace LambdaBoss.Tests;

public class HeldKeysTests
{
    private readonly HeldKeys _held = new();

    private void Excel(char key, int? at, bool up = false) => Add(key, at, up, true);

    private void Overlay(char key, int? at, bool up = false) => Add(key, at, up, false);

    private void Add(char key, int? at, bool up, bool first) =>
        _held.Add(new KeyStroke(key, up), first, at is { } made ? (made, false) : null);

    private string Order => string.Concat(_held.Select(k => k == CommitKeys.Click ? "*" : (char)k.Vk + (k.Up ? "^" : "")));

    [Fact]
    public void OneThread_KeepsTheOrderOfArrival()
    {
        Excel('A', 15);
        Excel('A', 15, up: true);
        Excel('B', 15);
        Excel('B', 30, up: true);
        Assert.Equal("AA^BB^", Order);
    }

    [Fact]
    public void KeysOfABusyFirstThread_ComeBeforeTheSecondOnes()
    {
        Overlay('C', 45);
        Excel('A', 15);
        Overlay('D', 60);
        Excel('B', 30);
        Assert.Equal("ABCD", Order);
    }

    [Fact]
    public void BackOnTheFirstThread_LaterKeysStayLater()
    {
        Excel('A', 15);
        Overlay('B', 30);
        Overlay('C', 45);
        Excel('7', 300);
        Excel('8', 315);
        Assert.Equal("ABC78", Order);
    }

    [Fact]
    public void BackOnTheFirstThread_TheSecondOnesLateKeysStillGoBefore()
    {
        Excel('A', 15);
        Excel('7', 300);
        Overlay('B', 30);
        Overlay('C', 45);
        Excel('8', 315);
        Assert.Equal("ABC78", Order);
    }

    [Fact]
    public void OnOneTick_TheFirstThreadsKeyWasFirst()
    {
        Overlay('B', 15);
        Excel('A', 15);
        Assert.Equal("AB", Order);
    }

    [Fact]
    public void OnOneTick_BackOnTheFirstThread_ItsNextKeysStayBehind()
    {
        Excel('A', 15);
        Overlay('B', 30);
        Excel('7', 45);
        Overlay('C', 45);
        Excel('8', 45);
        Assert.Equal("AB78C", Order); // C can't be told from a key typed after the 7
    }

    [Fact]
    public void AReleaseOnTheSecondThread_StaysBehindItsPressOnTheFirst()
    {
        Overlay('S', 15, up: true);
        Excel('S', 15);
        Assert.Equal("SS^", Order);
    }

    [Fact]
    public void AKeyTypedBeforeAClick_GoesBeforeIt()
    {
        _held.AddClick(30);
        Overlay('A', 15);
        Overlay('B', 30);
        Assert.Equal("A*B", Order);
    }

    [Fact]
    public void NothingPassesAKeyWhoseTimeIsNotKnown()
    {
        Overlay('A', null);
        Overlay('B', 15);
        Assert.Equal("AB", Order);
    }

    [Fact]
    public void WindowsClockStartingAgain_ChangesNothing()
    {
        Overlay('B', int.MinValue + 5);
        Overlay('A', int.MaxValue - 5);
        Assert.Equal("AB", Order);
    }
}
