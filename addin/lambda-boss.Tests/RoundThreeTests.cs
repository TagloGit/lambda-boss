using LambdaBoss.UI.Theming;

using Xunit;

namespace LambdaBoss.Tests;

/// <summary>Names made from labels, the order of the names list, and the choices added in look and feel's third round (#584).</summary>
public class RoundThreeTests
{
    [Theory]
    [InlineData("p1", "p_1")]
    [InlineData("gap1", "gap_1")]
    [InlineData("BAD1", "bAD_1")]
    [InlineData("TRUE", "true_")]
    [InlineData("r", "r_")]
    [InlineData("R1C1", "r1c1_")]
    [InlineData("Price", "price")]
    [InlineData("Level 12", "level12")]
    [InlineData("30", "_30")]
    public void Usable_GivesANameGatherAccepts(string label, string expected)
    {
        var name = LetNameSanitizer.Usable(label);

        Assert.Equal(expected, name);
        Assert.Null(GatherNameValidator.Problem(name, Array.Empty<string>()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("--")]
    public void Usable_NothingToUse_IsNull(string? label) => Assert.Null(LetNameSanitizer.Usable(label));

    [Theory]
    [InlineData("p1", "p_1")]
    [InlineData("not a name", "notAName")]
    public void Problem_SaysWhyAndWhatWouldDo(string typed, string suggestion)
    {
        var problem = GatherNameValidator.Problem(typed, Array.Empty<string>());

        Assert.Contains(typed, problem);
        Assert.EndsWith($"Try {suggestion}.", problem);
    }

    [Fact]
    public void Usable_AParagraph_IsNoName()
    {
        Assert.Null(LetNameSanitizer.Usable(string.Join(" ", Enumerable.Repeat("instructions", 40))));
        Assert.StartsWith("Name is too long", GatherNameValidator.Problem(new string('a', 300), Array.Empty<string>()));
    }

    [Fact]
    public void Problem_Empty_AsksForAName() =>
        Assert.Equal("Give every variable a name before saving", GatherNameValidator.Problem("", Array.Empty<string>()));

    [Fact]
    public void InOrder_OwnFirst_PutsHiddenAndAddInNamesLast()
    {
        var all = new[] { "zeta", "IQ_CH", "hid", "alpha", "LIB" }
            .Select(n => new RenameTarget(RenameTargetKind.DefinedName, n, Hidden: n == "hid", IsLibrary: n == "LIB")).ToList();

        Assert.Equal(new[] { "alpha", "zeta", "LIB", "hid", "IQ_CH" }, NameRenaming.InOrder(all, true).Select(t => t.Name));
        Assert.Equal(new[] { "alpha", "hid", "IQ_CH", "LIB", "zeta" }, NameRenaming.InOrder(all, false).Select(t => t.Name));
    }

    [Fact]
    public void NewChoices_StartAsToday()
    {
        var settings = new Settings();

        Assert.Equal("save", settings.StateEnter);
        Assert.Equal("own", settings.LoadPrefix);
        Assert.Contains(LookOptions.StateEnters, c => c.Id == settings.StateEnter);
        Assert.Contains(LookOptions.CheckEnters, c => c.Id == settings.CheckEnter);
        Assert.Contains(LookOptions.LoadPrefixes, c => c.Id == settings.LoadPrefix);
        Assert.Contains(LookOptions.SettingsPages, c => c.Id == settings.SettingsShows);
    }

    [Theory]
    [InlineData(0x001C0001, false)]
    [InlineData(0x401C0001, true)]
    public void WasDown_ReadsTheKeyMessage(int lParam, bool expected) =>
        Assert.Equal(expected, RowKeys.WasDown(new IntPtr(lParam)));
}
