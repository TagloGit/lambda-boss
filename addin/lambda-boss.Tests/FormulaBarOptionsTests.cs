using LambdaBoss.FormulaBar.Options;

using Xunit;

namespace LambdaBoss.Tests;

public class FormulaBarOptionsTests
{
    [Fact]
    public void EveryOption_HasUniqueId_AndPresetValuesItAccepts()
    {
        Assert.Equal(FormulaBarOptions.All.Count, FormulaBarOptions.All.Select(o => o.Id).Distinct().Count());
        foreach (var o in FormulaBarOptions.All)
        foreach (var p in BarPresets.All)
            Assert.True(o.Accepts(o.DefaultIn(p.Id)), $"{o.Id} in {p.Id}");
    }

    [Fact]
    public void EveryDeclaredOption_IsListed()
    {
        var declared = typeof(FormulaBarOptions).GetFields().Where(f => f.FieldType == typeof(BarOption))
            .Select(f => (BarOption)f.GetValue(null)!);
        Assert.Empty(declared.Except(FormulaBarOptions.All));
    }

    [Fact]
    public void AnUnknownValueOrPreset_FallsBackToStandard()
    {
        var before = Settings.Current;
        try
        {
            Settings.SetCurrent(new Settings
            {
                FormulaBar = new FormulaBarSettings { Preset = "odd", Changed = new() { ["hints"] = "odd", ["tab"] = "spaces" } }
            });
            Assert.Equal(BarPresets.Standard, FormulaBarOptions.Preset);
            Assert.Equal(FormulaBarOptions.Hints.Standard, FormulaBarOptions.Get(FormulaBarOptions.Hints));
            Assert.Equal("spaces", FormulaBarOptions.Get(FormulaBarOptions.Tab));
            Assert.True(FormulaBarOptions.IsChanged(FormulaBarOptions.Tab));
        }
        finally
        {
            Settings.SetCurrent(before);
        }
    }

    [Fact]
    public void AFileWithoutTheSection_ReadsAsStandard()
    {
        var before = Settings.Current;
        try
        {
            Settings.SetCurrent(new Settings { FormulaBar = null });
            Assert.Equal("formulas", FormulaBarOptions.Get(FormulaBarOptions.ShowFor));
        }
        finally
        {
            Settings.SetCurrent(before);
        }
    }
}
