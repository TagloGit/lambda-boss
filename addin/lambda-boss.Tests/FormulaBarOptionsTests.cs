using LambdaBoss.FormulaBar.Editor;
using LambdaBoss.FormulaBar.Options;

using Xunit;

namespace LambdaBoss.Tests;

[Collection("Settings.Current")]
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
    public void TheNote_SaysWhenAChangeCounts()
    {
        Assert.Equal(FormulaBarOptions.Hints.Help, FormulaBarOptions.Hints.Note(editing: true));
        Assert.Equal(FormulaBarOptions.OpenWith.Help, FormulaBarOptions.OpenWith.Note(editing: false));
        Assert.EndsWith("from the next edit.", FormulaBarOptions.OpenWith.Note(editing: true));
        Assert.StartsWith("Not in this build yet.", (FormulaBarOptions.Hints with { NotYet = true }).Note(editing: false));
    }

    [Fact]
    public void APreset_DropsTheChanges_AndAResetPutsOneBack()
    {
        var before = Settings.Current;
        try
        {
            Settings.SetCurrent(new Settings
            {
                FormulaBar = new FormulaBarSettings { Preset = BarPresets.Minimal, Changed = new() { ["wrap"] = "off", ["tab"] = "spaces" } }
            });
            FormulaBarOptions.FilePath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "settings.json");
            FormulaBarOptions.Set(FormulaBarOptions.Wrap, FormulaBarOptions.Wrap.DefaultIn(BarPresets.Minimal));
            Assert.False(FormulaBarOptions.IsChanged(FormulaBarOptions.Wrap));
            Assert.True(FormulaBarOptions.IsChanged(FormulaBarOptions.Tab));
            FormulaBarOptions.UsePreset(BarPresets.Everything);
            Assert.DoesNotContain(FormulaBarOptions.All, FormulaBarOptions.IsChanged);
            Assert.True(FormulaBarOptions.IsOn(FormulaBarOptions.Minimap));
        }
        finally
        {
            FormulaBarOptions.FilePath = Settings.FilePath;
            Settings.SetCurrent(before);
        }
    }

    [Fact]
    public void NoPreset_ClearsTheUndoListUnasked() =>
        Assert.All(BarPresets.All, p => Assert.Equal("ask", FormulaBarOptions.EvalUndo.DefaultIn(p.Id)));

    [Fact]
    public void AChange_KeepsWhatAnotherExcelSaved()
    {
        InAFile("{\"CacheTtlMinutes\": 7, \"Unknown\": [1], \"LabsSwitchesOn\": [\"names\", \"formulabar\"],"
                + " \"FormulaBar\": {\"Preset\": \"minimal\", \"Changed\": {\"tab\": \"spaces\"}}}", path =>
        {
            FormulaBarOptions.Set(FormulaBarOptions.Wrap, "off");
            Assert.False(FormulaBarOptions.SessionOnly);
            Assert.Equal(BarPresets.Minimal, FormulaBarOptions.Preset);
            Assert.Equal("spaces", FormulaBarOptions.Get(FormulaBarOptions.Tab));
            Assert.True(FormulaBarOptions.TurnOff());

            Assert.Contains("\"Unknown\"", File.ReadAllText(path));
            var saved = Settings.Load(path);
            Assert.Equal(7, saved.CacheTtlMinutes);
            Assert.Equal(new[] { "names" }, saved.LabsSwitchesOn);
            Assert.Equal("off", saved.FormulaBar!.Changed["wrap"]);
            Assert.Equal("spaces", saved.FormulaBar.Changed["tab"]);
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));
        });
    }

    /// <summary>A second Excel changes options after this one read the file.</summary>
    [Fact]
    public void TwoExcels_KeepEachOthersOptions()
    {
        InAFile("{\"PopupShortcutMoved\": true, \"LabsSwitchesOn\": [\"formulabar\"]}", path =>
        {
            FormulaBarOptions.Set(FormulaBarOptions.Wrap, "off");
            Other(path, s => s.FormulaBar!.Changed["tab"] = "spaces");

            // Another setting saved here leaves the bar's alone.
            Settings.Current.CacheTtlMinutes = 7;
            Assert.True(Settings.Current.Save(path));
            Assert.Equal("spaces", Settings.Load(path).FormulaBar!.Changed["tab"]);

            // One option changed here leaves the other, and is then the value here too.
            FormulaBarOptions.Set(FormulaBarOptions.CurrentLine, Flip(FormulaBarOptions.CurrentLine));
            var saved = Settings.Load(path).FormulaBar!.Changed;
            Assert.Equal(new[] { "current-line", "tab", "wrap" }, saved.Keys.OrderBy(k => k));
            Assert.Equal("spaces", FormulaBarOptions.Get(FormulaBarOptions.Tab));

            // Turning the bar off leaves the other's switches.
            Other(path, s => s.LabsSwitchesOn.Add("names"));
            Assert.True(FormulaBarOptions.TurnOff());
            Assert.Equal(new[] { "names" }, Settings.Load(path).LabsSwitchesOn);
            Assert.Equal(7, Settings.Load(path).CacheTtlMinutes);
        });
    }

    [Fact]
    public void BackToWhatThisExcelRead_IsSavedOverTheOthersChange()
    {
        InAFile("{\"PopupShortcutMoved\": true, \"FormulaBar\": {\"Preset\": \"minimal\", \"Changed\": {}}}", path =>
        {
            Other(path, s => s.FormulaBar = new FormulaBarSettings { Preset = BarPresets.Everything });
            FormulaBarOptions.UsePreset(BarPresets.Minimal);
            Assert.Equal(BarPresets.Minimal, Settings.Load(path).FormulaBar!.Preset);
        });
    }

    [Fact]
    public void AFileThatCantBeRead_IsReplaced_WithACopyBesideIt()
    {
        InAFile("{\"CacheTtlMinutes\": 7, oops", path =>
        {
            FormulaBarOptions.Set(FormulaBarOptions.Tab, "spaces");
            Assert.False(FormulaBarOptions.SessionOnly);
            Assert.Equal("spaces", Settings.Load(path).FormulaBar!.Changed["tab"]);
            Assert.Equal("{\"CacheTtlMinutes\": 7, oops", File.ReadAllText(path + ".unreadable"));
        });
    }

    [Fact]
    public void AFileThatCantBeOpened_IsLeftAlone_AndTheNextSaveTakesTheChangeAlong()
    {
        InAFile("{\"PopupShortcutMoved\": true, \"CacheTtlMinutes\": 7}", path =>
        {
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                FormulaBarOptions.Set(FormulaBarOptions.Tab, "spaces");
                Assert.True(FormulaBarOptions.SessionOnly);
                Assert.Equal("spaces", FormulaBarOptions.Get(FormulaBarOptions.Tab));
                Assert.False(FormulaBarOptions.TurnOff());
            }

            FormulaBarOptions.Set(FormulaBarOptions.Wrap, "off");
            Assert.False(FormulaBarOptions.SessionOnly);
            var saved = Settings.Load(path);
            Assert.Equal(7, saved.CacheTtlMinutes);
            Assert.Equal("spaces", saved.FormulaBar!.Changed["tab"]);
            Assert.Equal("off", saved.FormulaBar.Changed["wrap"]);
        });
    }

    private static string Flip(BarOption option) => FormulaBarOptions.IsOn(option) ? "off" : "on";

    private static void Other(string path, Action<Settings> change)
    {
        var other = Settings.Load(path);
        change(other);
        Assert.True(other.Save(path));
    }

    private static void InAFile(string text, Action<string> test)
    {
        var before = Settings.Current;
        var folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "settings.json");
        try
        {
            File.WriteAllText(path, text);
            Settings.SetCurrent(Settings.Load(path));
            FormulaBarOptions.FilePath = path;
            test(path);
        }
        finally
        {
            FormulaBarOptions.FilePath = Settings.FilePath;
            Settings.SetCurrent(before);
            Directory.Delete(folder, true);
        }
    }

    [Theory]
    [InlineData(true, false, false, false, "Covered")]
    [InlineData(false, false, false, false, "Excels")]
    [InlineData(false, false, false, true, "Covered")]
    [InlineData(false, true, false, true, "Spilled")]
    [InlineData(true, false, true, true, "Excels")]
    public void TheCellsCovered(bool formula, bool spilled, bool array, bool all, string expected) =>
        Assert.Equal(expected, CellViews.Of(formula, spilled, array, all).ToString());

    [Fact]
    public void TheWindow_OpensUnderTheBar_InsideTheScreen()
    {
        var screen = new PixelRect(0, 0, 1000, 700);
        Assert.Equal(new PixelRect(400, 138, 600, 500), OverlayGeometry.UnderBar(new PixelRect(100, 100, 900, 30), 600, 500, 8, screen));
        Assert.Equal(new PixelRect(0, 0, 600, 700), OverlayGeometry.UnderBar(new PixelRect(0, 100, 300, 30), 600, 900, 8, screen));
    }

    [Fact]
    public void AtTheCell_IsWideEnough_AndStaysInTheWindow()
    {
        Assert.Equal(new PixelRect(200, 300, 320, 20), OverlayGeometry.AtCell(new PixelRect(200, 300, 64, 20), 320, 0, 1000));
        Assert.Equal(new PixelRect(680, 300, 320, 20), OverlayGeometry.AtCell(new PixelRect(900, 300, 64, 20), 320, 0, 1000));
    }

    [Fact]
    public void CtrlComma_OpensTheOptions()
    {
        Assert.Equal(OverlayKey.Options, OverlayKeys.Classify(OverlayKeys.VkComma, true, false, false, -1, true));
        Assert.Equal(OverlayKey.None, OverlayKeys.Classify(OverlayKeys.VkComma, false, false, false, -1, true));
        Assert.Equal(OverlayKey.None, OverlayKeys.Classify(OverlayKeys.VkComma, true, true, false, -1, true));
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

    [Theory]
    [InlineData("[]")]
    [InlineData("\"everything\"")]
    [InlineData("{\"Preset\": 3, \"Changed\": {\"font-size\": 12, \"tab\": \"spaces\"}}")]
    [InlineData("{\"Changed\": true}")]
    public void AnOddSection_LeavesTheOtherSettingsAlone(string section)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "{\"PopupShortcutMoved\": true, \"CacheTtlMinutes\": 7, \"FormulaBar\": " + section + "}");
            var settings = Settings.Load(path);
            Assert.Equal(7, settings.CacheTtlMinutes);
            Assert.DoesNotContain("font-size", settings.FormulaBar!.Changed.Keys);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void PresetAndChanges_SurviveASave()
    {
        var path = Path.GetTempFileName();
        try
        {
            new Settings
            {
                FormulaBar = new FormulaBarSettings { Preset = "everything", Changed = new() { ["tab"] = "spaces" } }
            }.Save(path);
            var read = Settings.Load(path).FormulaBar!;
            Assert.Equal("everything", read.Preset);
            Assert.Equal("spaces", read.Changed["tab"]);
        }
        finally
        {
            File.Delete(path);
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
