using LambdaBoss.UI.Theming;

namespace LambdaBoss.Gallery;

/// <summary>
///     The looks to photograph. Each argument is a look's id, then any of light, dark, small, large,
///     larger, compact, roomy with dots between: "soft.light.large". "excel-to-soft" opens each
///     window in one and switches it while it is open. None: the classic look, switch off.
/// </summary>
internal sealed record Shown(string Name, Action Apply, Action? Then = null)
{
    public static IEnumerable<Shown> From(IEnumerable<string> names)
    {
        var any = false;
        foreach (var name in names)
        {
            any = true;
            var at = name.IndexOf("-to-", StringComparison.Ordinal);
            yield return at < 0
                ? new Shown(name, () => Put(name))
                : new Shown(name, () => Put(name.Substring(0, at)), () => Put(name.Substring(at + 4)));
        }

        if (!any)
            yield return new Shown("", () => { });
    }

    private static void Put(string name)
    {
        var parts = name.Split('.');
        var settings = Settings.Current;
        settings.LabsSwitchesOn.Add(Labs.LookAndFeel.Id);
        settings.Look = parts[0];
        settings.LookColours = parts.FirstOrDefault(p => LookOptions.Colours.Any(o => o.Id == p)) ?? "own";
        settings.TextSize = parts.FirstOrDefault(p => LookOptions.TextSizes.Any(o => o.Id == p)) ?? "normal";
        settings.Density = parts.FirstOrDefault(p => LookOptions.Densities.Any(o => o.Id == p)) ?? "normal";
        settings.FormulaPreview = parts.FirstOrDefault(p => LookOptions.Previews.Any(o => o.Id == p && p != "own")) ?? "own";
        Theme.Refresh();
    }
}
