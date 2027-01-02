using LambdaBoss.FormulaBar.Undo;
using Xunit;

namespace LambdaBoss.Tests;

/// <summary>A key pressed with Alt up isn't played back with Alt, wherever Alt's release went.</summary>
public class AltLetGoTests
{
    private const ushort LAlt = 0xA4;
    private const ushort AltGr = 0xA5;
    private const ushort LShift = 0xA0;

    [Fact]
    public void ReleaseNeverHeard_ItGoesBeforeTheKey()
    {
        var keys = Keys((LAlt, false, false), (CommitKeys.VkReturn, false, true));
        keys.LetAltGo(Array.Empty<ushort>());
        Assert.Equal("A4v A4^ 0Dv", Show(keys));
    }

    [Fact]
    public void DownBeforeTheFirstKey_TheSame()
    {
        var keys = Keys(('5', false, true));
        keys.LetAltGo(new[] { LAlt, LShift });
        Assert.Equal("A4^ 35v", Show(keys)); // Shift is another matter
    }

    [Fact]
    public void PressedWithAlt_StaysSo()
    {
        var keys = Keys((LAlt, false, false), (CommitKeys.VkReturn, false, false), (CommitKeys.VkReturn, true, false), (LAlt, true, false));
        keys.LetAltGo(Array.Empty<ushort>());
        Assert.Equal("A4v 0Dv 0D^ A4^", Show(keys));
    }

    [Fact]
    public void OneRelease_ForAllThatFollows_AndAltAgainCounts()
    {
        var keys = Keys((AltGr, false, false), ('A', false, true), ('B', false, true), (AltGr, false, false), ('C', false, false));
        keys.LetAltGo(Array.Empty<ushort>());
        Assert.Equal("A5v A5^ 41v 42v A5v 43v", Show(keys));
        keys.LetAltGo(Array.Empty<ushort>());
        Assert.Equal("A5v A5^ 41v 42v A5v 43v", Show(keys)); // a play-back can be tried again
    }

    [Fact]
    public void TheNextKeyOfTheFirstThread_StillGoesBeforeTheOthers()
    {
        var keys = Keys((LAlt, false, false), ('A', false, true));
        keys.Add(new KeyStroke('C', false), onFirstThread: false, noAlt: true);
        keys.LetAltGo(Array.Empty<ushort>());
        keys.Add(new KeyStroke('B', false), onFirstThread: true, noAlt: true);
        Assert.Equal("A4v A4^ 41v 42v 43v", Show(keys));
    }

    [Fact]
    public void TakingKeysAway_KeepsTheRestInStep()
    {
        var keys = Keys((LAlt, false, false), ('A', false, false), (LAlt, true, false), (LAlt, false, false), ('B', false, true));
        keys.PutFirst(new KeyStroke('X', false));
        keys.RemoveFirst(4);
        keys.LetAltGo(Array.Empty<ushort>());
        Assert.Equal("A4v A4^ 42v", Show(keys));
        keys.RemoveLetters();
        keys.Add(new KeyStroke('C', false), onFirstThread: true);
        keys.LetAltGo(new[] { LAlt });
        Assert.Equal("A4v A4^ 43v", Show(keys));
    }

    private static HeldKeys Keys(params (int Vk, bool Up, bool NoAlt)[] keys)
    {
        var held = new HeldKeys();
        foreach (var (vk, up, noAlt) in keys)
            held.Add(new KeyStroke((ushort)vk, up), onFirstThread: true, noAlt);
        return held;
    }

    private static string Show(HeldKeys keys) => string.Join(" ", keys.Select(k => $"{k.Vk:X2}{(k.Up ? '^' : 'v')}"));
}
