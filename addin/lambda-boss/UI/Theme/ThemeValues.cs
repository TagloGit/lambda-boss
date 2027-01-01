using System.Windows;
using System.Windows.Media;

using static LambdaBoss.UI.Theming.ThemeKeys;

namespace LambdaBoss.UI.Theming;

/// <summary>Everything the theme gives one <see cref="ThemeSurface" />, ready to use on any thread.</summary>
internal sealed class ThemeValues
{
    private readonly Dictionary<string, object> _resources = new();

    private ThemeValues(Palette palette)
    {
        IsDark = palette.IsDark;
        foreach (var pair in palette.Brushes)
            _resources[pair.Key] = pair.Value;
    }

    public bool IsDark { get; }

    public IReadOnlyDictionary<string, object> Resources => _resources;

    /// <summary>The classic look, one entry per <see cref="ThemeSurface" />.</summary>
    public static ThemeValues[] Classic() => new[]
    {
        WithClassicMetrics(new ThemeValues(ClassicLook.Dialogs)),
        WithClassicMetrics(new ThemeValues(ClassicLook.Notes)),
        WithClassicMetrics(new ThemeValues(ClassicLook.Editor))
    };

    private static ThemeValues WithClassicMetrics(ThemeValues values)
    {
        var r = values._resources;
        r[SizeTiny] = 10.0;
        r[SizeSmall] = 11.0;
        r[SizeNote] = 12.0;
        r[SizeBody] = 13.0;
        r[SizeInput] = 14.0;
        r[SizeTitle] = 16.0;
        r[CodeFont] = new FontFamily("Consolas");

        r[PadDialog] = new Thickness(12);
        r[PadPopup] = new Thickness(8);
        r[PadField] = new Thickness(6, 4, 6, 4);
        r[PadFieldRow] = new Thickness(4, 2, 4, 2);
        r[PadFieldTight] = new Thickness(4, 1, 4, 1);
        r[PadRow] = new Thickness(4, 3, 4, 3);
        r[PadRowLine] = new Thickness(4, 2, 4, 2);
        r[PadRowTable] = new Thickness(6, 3, 6, 3);
        r[PadButton] = new Thickness(16, 4, 16, 4);
        r[PadButtonInline] = new Thickness(12, 2, 12, 2);
        r[GapHeading] = new Thickness(0, 12, 0, 4);
        r[GapHeadingFirst] = new Thickness(0, 0, 0, 4);
        r[GapBlock] = new Thickness(0, 12, 0, 0);
        r[GapBlockSmall] = new Thickness(0, 8, 0, 0);
        r[Radius] = new CornerRadius(2);
        r[RadiusBadge] = new CornerRadius(3);
        return values;
    }
}
