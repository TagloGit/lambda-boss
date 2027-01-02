using Microsoft.Win32;

namespace LambdaBoss.UI.Theming;

/// <summary>How a look arranges a dialog's parts.</summary>
public enum LookLayout
{
    /// <summary>As Lambda Boss always has: one column at a fixed size.</summary>
    Classic,

    /// <summary>A form: labels on the left, a table, buttons at the bottom right.</summary>
    Form,

    /// <summary>What you change on the left, what you get on the right.</summary>
    Panes,

    /// <summary>One column with no headings or frame; what the cell already shows is left out.</summary>
    Minimal,

    /// <summary>A tall panel down Excel's right-hand side, clear of the sheet.</summary>
    Side,

    /// <summary>The formula is the form: its names are edited where they stand in it.</summary>
    Script
}

/// <summary>Where a window opens.</summary>
internal enum LookPlace
{
    Centre,

    /// <summary>Centred near the top of Excel, like a command palette.</summary>
    Top,

    /// <summary>Just below the active cell.</summary>
    Cell,

    /// <summary>Down the right-hand side of the sheet.</summary>
    Right,

    /// <summary>Down the right-hand side, or the left when the active cell would be covered.</summary>
    Side,

    /// <summary>Where it was last dragged to, measured from Excel's corner.</summary>
    Left
}

/// <summary>
///     The look in force, read from the settings. With the Labs switch off it is always the classic
///     one at its own size, so nothing set here can leak out.
/// </summary>
internal sealed record LookOptions(
    Look Look,
    bool Dark,
    double TextScale,
    double DensityScale,
    string CodeFont,
    LookPlace? Place,
    bool On,
    bool PreviewBelow = false,
    Palette? Colouring = null,
    string Preview = "own",
    bool ShowValues = true,
    bool SideFits = false)
{
    /// <summary>A dialog that can, shows the formula itself with its names as boxes, and no separate preview.</summary>
    public bool InFormula => On && !Look.IsClassic
        && (Preview == "formula" || (Preview != "below" && Look.Layout is LookLayout.Script or LookLayout.Side));

    public static readonly IReadOnlyList<(string Id, string Label)> StateEnters = new[]
    {
        ("save", "Saves"), ("next", "Next name; saves on an empty one")
    };

    public static readonly IReadOnlyList<(string Id, string Label)> CheckEnters = new[]
    {
        ("close", "Closes"), ("fix", "Uses the fix, when there is just one")
    };

    public static readonly IReadOnlyList<(string Id, string Label)> LoadPrefixes = new[]
    {
        ("own", "The library's own"), ("none", "None"), ("last", "As the last time")
    };

    public static readonly IReadOnlyList<(string Id, string Label)> SettingsPages = new[]
    {
        ("tabs", "In tabs (Ctrl+Tab)"), ("page", "All on one page")
    };

    public static readonly IReadOnlyList<(string Id, string Label)> InputRows = new[]
    {
        ("value", "The value it holds now"), ("reference", "Its address, as in the formula")
    };

    public static readonly IReadOnlyList<(string Id, string Label, double Scale)> TextSizes = new[]
    {
        ("small", "Small", 0.9), ("normal", "Normal", 1.0), ("large", "Large", 1.15), ("larger", "Larger", 1.3)
    };

    public static readonly IReadOnlyList<(string Id, string Label, double Scale)> Densities = new[]
    {
        ("compact", "Compact", 0.6), ("normal", "Normal", 1.0), ("roomy", "Roomy", 1.4)
    };

    public static readonly IReadOnlyList<(string Id, string Label)> Colours = new[]
    {
        ("own", "As designed"), ("light", "Light"), ("dark", "Dark"), ("windows", "Match Windows")
    }.Concat(Looks.Extra.Select(e => (e.Id, e.Label))).ToList();

    public static readonly IReadOnlyList<(string Id, string Label)> Places = new[]
    {
        ("own", "The look's own place, clear of its cells"), ("centre", "Centre of Excel"), ("top", "Near the top of Excel"), ("cell", "Beside the active cell"),
        ("side", "The side away from the active cell, full height"), ("side-fit", "That side, only as tall as it needs"),
        ("right", "Right-hand side of the sheet"), ("left", "Where I last left it")
    };

    public static readonly IReadOnlyList<(string Id, string Label)> Previews = new[]
    {
        ("own", "As the look has it"), ("below", "Below the list"),
        ("formula", "No preview: names are edited in the formula")
    };

    public const string DefaultCodeFont = "Consolas";

    public static LookOptions Classic { get; } =
        new(Looks.Classic, true, 1, 1, DefaultCodeFont, null, false);

    public static LookOptions From(Settings settings, Func<bool>? windowsIsDark = null)
    {
        if (!settings.LabsSwitchesOn.Contains(Labs.LookAndFeel.Id))
            return Classic;

        var look = Looks.Find(settings.Look);
        var colours = settings.LookColours == "own" ? look.OwnColours : settings.LookColours;
        var extra = Looks.Extra.FirstOrDefault(e => e.Id == colours).Palette;
        var dark = extra?.IsDark ?? colours switch
        {
            "light" => false,
            "dark" => true,
            "windows" => (windowsIsDark ?? WindowsIsDark)(),
            _ => true
        };
        LookPlace? place = settings.WindowPlace switch
        {
            "centre" => LookPlace.Centre,
            "top" => LookPlace.Top,
            "cell" => LookPlace.Cell,
            "side" or "side-fit" => LookPlace.Side,
            "right" => LookPlace.Right,
            "left" => LookPlace.Left,
            _ => null
        };
        return new LookOptions(look, dark,
            ScaleOf(TextSizes, settings.TextSize), ScaleOf(Densities, settings.Density),
            string.IsNullOrWhiteSpace(settings.CodeFont) ? DefaultCodeFont : settings.CodeFont.Trim(), place, true,
            settings.FormulaPreview == "below", extra, settings.FormulaPreview,
            settings.InputRows != "reference", settings.WindowPlace == "side-fit");
    }

    private static double ScaleOf(IReadOnlyList<(string Id, string Label, double Scale)> options, string? id)
    {
        foreach (var o in options)
            if (string.Equals(o.Id, id, StringComparison.OrdinalIgnoreCase))
                return o.Scale;
        return 1;
    }

    /// <summary>Windows' own choice for apps; light when it can't be read.</summary>
    public static bool WindowsIsDark()
    {
        try
        {
            return Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1) is 0;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
