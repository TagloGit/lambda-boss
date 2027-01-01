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

    private static IEnumerable<ThemeValues> Everything() => ThemeValues.Classic();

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
            Assert.False(Regex.IsMatch(text, "\"#[0-9A-Fa-f]{6,8}\"|Color\\.FromRgb|FontFamily=\"Consolas\""),
                $"{Path.GetFileName(file)} has a colour or font of its own: add a role to ThemeKeys instead");
        }
    }
}
