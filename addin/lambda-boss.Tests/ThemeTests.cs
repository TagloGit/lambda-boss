using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Windows.Media;

using LambdaBoss.UI.Theming;

using Xunit;

namespace LambdaBoss.Tests;

/// <summary>The theme gives every key, and no window goes round it with colours or sizes of its own.</summary>
public class ThemeTests
{
    private static string UiFolder([CallerFilePath] string here = "") =>
        Path.Combine(Path.GetDirectoryName(here)!, "..", "lambda-boss", "UI");

    private static IEnumerable<ThemeValues> Everything() => ThemeValues.Classic().Concat(
        from look in Looks.All
        from dark in new[] { false, true }
        from values in ThemeValues.For(new LookOptions(look, dark, 1, 1, "Consolas", null, true))
        select values).Concat(Looks.Extra.SelectMany(e =>
            ThemeValues.For(new LookOptions(Looks.Excel, false, 1, 1, "Consolas", null, true, Colouring: e.Palette))));

    [Fact]
    public void EveryPaletteGivesEveryColour()
    {
        foreach (var values in Everything())
            Assert.Empty(ThemeKeys.Colours.Where(k => !values.Resources.ContainsKey(k)));
    }

    [Fact]
    public void EveryKeyIsGiven()
    {
        var keys = typeof(ThemeKeys).GetFields().Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue());
        foreach (var values in Everything())
            Assert.Empty(keys.Where(k => !values.Resources.ContainsKey(k)));
    }

    [Fact]
    public void BrushesCanBeUsedOnAnyThread()
    {
        foreach (var values in Everything())
            Assert.All(values.Resources.Values.OfType<Brush>(), b => Assert.True(b.IsFrozen));
    }

    /// <summary>
    ///     WCAG AA for text (4.5) wherever each look puts it. The classic look is exempt: it has
    ///     pairs under that, and it stays as it was.
    /// </summary>
    [Fact]
    public void TextCanBeReadInEveryLook()
    {
        var onPage = new[]
        {
            ThemeKeys.Text, ThemeKeys.Muted, ThemeKeys.Heading, ThemeKeys.Name, ThemeKeys.Hint, ThemeKeys.Error,
            ThemeKeys.Warning, ThemeKeys.Success, ThemeKeys.NoteText
        };
        var pages = new[] { ThemeKeys.Window, ThemeKeys.Surface, ThemeKeys.Field };
        var pairs = (from text in onPage from page in pages select (text, page)).ToList();
        foreach (var row in new[] { ThemeKeys.Selection, ThemeKeys.Hover })
            pairs.AddRange(new[] { ThemeKeys.Text, ThemeKeys.Muted, ThemeKeys.Name, ThemeKeys.Hint, ThemeKeys.Success, ThemeKeys.Warning }
                .Select(t => (t, row)));
        pairs.AddRange(new[] { ThemeKeys.MarkError, ThemeKeys.MarkNote, ThemeKeys.MarkRelated, ThemeKeys.MarkFix, ThemeKeys.FixSurface }
            .Select(m => (ThemeKeys.Text, m)));
        pairs.AddRange(new[]
        {
            (ThemeKeys.OnAccent, ThemeKeys.Accent), (ThemeKeys.KeyCapText, ThemeKeys.KeyCap), (ThemeKeys.Warning, ThemeKeys.WarningSurface),
            (ThemeKeys.Muted, ThemeKeys.WarningSurface), (ThemeKeys.Error, ThemeKeys.WarningSurface), (ThemeKeys.Error, ThemeKeys.EditorStatusSurface)
        });
        pairs.AddRange(ThemeKeys.Colours.Where(k => k.Contains("Syntax")).SelectMany(k => new[] { (k, ThemeKeys.Window), (k, ThemeKeys.EditorCurrentLine) }));

        var palettes = Looks.All.Where(l => !l.IsClassic)
            .SelectMany(l => new[] { (Id: l.Id + " light", Palette: l.Light!), (Id: l.Id + " dark", Palette: l.Dark!) })
            .Concat(Looks.Extra.Select(e => (e.Id, e.Palette)));
        pairs.AddRange(ThemeKeys.Colours.Where(k => k.Contains("Syntax")).Select(k => (k, ThemeKeys.Surface)));
        pairs.Add((ThemeKeys.SyntaxLetName, ThemeKeys.MarkRelated));
        var faint = from p in palettes
            let palette = p.Palette
            from pair in pairs
            let ratio = Contrast(palette.Brushes[pair.Item1], palette.Brushes[pair.Item2])
            where ratio < 4.5
            select $"{p.Id}: {pair.Item1} on {pair.Item2} is {ratio:0.0}";
        Assert.Empty(faint);
    }

    private static double Contrast(Brush a, Brush b)
    {
        double one = Luminance(a), two = Luminance(b);
        return (Math.Max(one, two) + 0.05) / (Math.Min(one, two) + 0.05);
    }

    private static double Luminance(Brush brush)
    {
        static double Part(byte v) => v / 255.0 is var c && c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        var colour = ((SolidColorBrush)brush).Color;
        return 0.2126 * Part(colour.R) + 0.7152 * Part(colour.G) + 0.0722 * Part(colour.B);
    }

    [Theory]
    [InlineData("""{ "Look": 5, "CodeFont": null, "TextSize": {}, "WindowPlace": [1], "Windows": null, "PopupOpensOn": "Libraries" }""")]
    [InlineData("""{ "Windows": { "a": null, "b": [-5, 300, 0, 0], "c": [600, 0, 0, 0], "d": ["NaN", 1, 1, 1], "e": [1, 2] }, "PopupOpensOn": "Libraries" }""")]
    [InlineData("""{ "Windows": 7, "Density": true, "PopupOpensOn": "Libraries" }""")]
    public void BadLookSettingsReadAsTheDefaultAndKeepTheRest(string json)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, json);
            var settings = Settings.Load(path);
            settings.LabsSwitchesOn.Add(Labs.LookAndFeel.Id);
            var options = LookOptions.From(settings);

            Assert.Equal(PopupOpensOn.Libraries, settings.PopupOpensOn);
            Assert.Empty(settings.Windows);
            Assert.True(options.Look.IsClassic);
            Assert.Equal(LookOptions.DefaultCodeFont, options.CodeFont);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SwitchOffIsTheClassicLookWhateverTheSettingsSay()
    {
        var settings = new Settings { Look = "arena", LookColours = "light", TextSize = "larger", Density = "roomy", CodeFont = "Courier New", WindowPlace = "cell" };
        Assert.Equal(LookOptions.Classic, LookOptions.From(settings));
        Assert.False(LookOptions.From(settings).On);
    }

    [Fact]
    public void EachChoiceStandsAlone()
    {
        Settings On(Action<Settings> change)
        {
            var s = new Settings();
            s.LabsSwitchesOn.Add(Labs.LookAndFeel.Id);
            change(s);
            return s;
        }

        var plain = LookOptions.From(On(_ => { }));
        Assert.Same(Looks.Classic, plain.Look);
        Assert.Equal(1, plain.TextScale);
        Assert.Equal(1.3, LookOptions.From(On(s => s.TextSize = "larger")).TextScale);
        Assert.Equal(0.6, LookOptions.From(On(s => s.Density = "compact")).DensityScale);
        Assert.Equal("Courier New", LookOptions.From(On(s => s.CodeFont = "Courier New")).CodeFont);
        Assert.Equal(LookPlace.Cell, LookOptions.From(On(s => s.WindowPlace = "cell")).Place);
        Assert.Equal(LookPlace.Side, LookOptions.From(On(s => s.WindowPlace = "side")).Place);
        Assert.True(LookOptions.From(On(s => s.FormulaPreview = "below")).PreviewBelow);
        Assert.False(LookOptions.From(On(_ => { })).PreviewBelow);

        // Names from a newer version, or a hand-edited file, read as the defaults.
        Assert.Same(Looks.Classic, LookOptions.From(On(s => s.Look = "no such look")).Look);
        Assert.Equal(1, LookOptions.From(On(s => s.TextSize = "enormous")).TextScale);
    }

    [Theory]
    [InlineData("excel", "own", false, false)]
    [InlineData("soft", "own", false, true)]
    [InlineData("palette", "own", true, true)]
    [InlineData("palette", "own", false, false)]
    [InlineData("excel", "dark", false, true)]
    [InlineData("soft", "windows", false, false)]
    public void ColoursFollowTheLookTheChoiceOrWindows(string look, string colours, bool windowsIsDark, bool dark)
    {
        var settings = new Settings { Look = look, LookColours = colours };
        settings.LabsSwitchesOn.Add(Labs.LookAndFeel.Id);
        Assert.Equal(dark, LookOptions.From(settings, () => windowsIsDark).Dark);
    }

    [Fact]
    public void NextLookGoesRoundThemAll()
    {
        var look = Looks.Classic;
        var seen = new List<string>();
        do
        {
            seen.Add(look.Id);
            look = Looks.After(look);
        } while (look != Looks.Classic && seen.Count < 20);

        Assert.Equal(Looks.All.Select(l => l.Id), seen);
    }

    [Fact]
    public void WindowSizesSurviveSaving()
    {
        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            var settings = new Settings { Look = "soft" };
            settings.Windows["soft:gather"] = new[] { 900.0, 500, 12, 34 };
            settings.Save(path);
            var back = Settings.Load(path);
            Assert.Equal("soft", back.Look);
            Assert.Equal(new[] { 900.0, 500, 12, 34 }, back.Windows["soft:gather"]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void XamlAsksOnlyForKeysThatExist()
    {
        var known = Everything().First().Resources;
        foreach (var file in Directory.GetFiles(UiFolder(), "*.xaml", SearchOption.AllDirectories))
        foreach (Match m in Regex.Matches(File.ReadAllText(file), @"\{DynamicResource (Lb\.[\w.]+)\}"))
            Assert.True(known.ContainsKey(m.Groups[1].Value), $"{Path.GetFileName(file)}: {m.Groups[1].Value}");
    }

    [Fact]
    public void WindowsHaveNoColoursOfTheirOwn()
    {
        foreach (var file in Directory.GetFiles(UiFolder()))
        {
            var text = File.ReadAllText(file);
            Assert.False(Regex.IsMatch(text, "\"#[0-9A-Fa-f]{6,8}\"|Color\\.FromRgb|FontFamily=\"Consolas\"|new FontFamily\\(|FontSize = [0-9]|FontSize=\"[0-9]"),
                $"{Path.GetFileName(file)} has a colour or font of its own: add a role to ThemeKeys instead");
        }
    }
}
