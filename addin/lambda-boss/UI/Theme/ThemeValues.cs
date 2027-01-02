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

    /// <summary>The values for these options, one entry per <see cref="ThemeSurface" />.</summary>
    public static ThemeValues[] For(LookOptions options)
    {
        var palettes = options.Look.IsClassic
            ? new[] { ClassicLook.Dialogs, ClassicLook.Notes, ClassicLook.Editor }
            : Enumerable.Repeat(options.Colouring ?? (options.Dark ? options.Look.Dark! : options.Look.Light!), 3).ToArray();
        return palettes.Select(p =>
        {
            var values = new ThemeValues(p);
            if (options.Look.IsClassic)
                values.ClassicMetrics(options);
            else
                values.Metrics(options);
            return values;
        }).ToArray();
    }

    /// <summary>The classic look at its own size.</summary>
    public static ThemeValues[] Classic() => For(LookOptions.Classic);

    private void Shared(LookOptions o)
    {
        var t = o.TextScale;
        _resources[CodeFont] = new FontFamily(o.CodeFont + ", Consolas");
        _resources[SizeEditor] = 11 * 96.0 / 72.0 * t;
        _resources[ColumnTick] = new GridLength(28);
        _resources[ColumnAddress] = new GridLength((o.Look.IsClassic ? 70 : o.Look.Layout == LookLayout.Side ? 98 : 84) * t);
        _resources[ColumnRole] = new GridLength(60 * t);
        _resources[ColumnName] = new GridLength(160 * t);
        _resources[ColumnCommand] = new GridLength(190 * t);
        _resources[WidthName] = 140 * t;
        _resources[WidthDefault] = 170 * t;
    }

    private void ClassicMetrics(LookOptions o)
    {
        var r = _resources;
        double S(double v) => v * o.TextScale;
        Thickness P(double x, double y) => new(x * o.DensityScale, y * o.DensityScale, x * o.DensityScale, y * o.DensityScale);
        double D(double v) => v * o.DensityScale;

        Shared(o);
        r[UiFont] = new FontFamily("Segoe UI");
        r[ListFont] = r[CodeFont];
        r[ShowKeys] = Visibility.Collapsed;
        r[WeightHeading] = FontWeights.Bold;
        r[WeightName] = FontWeights.Bold;
        r[SizeTiny] = S(10);
        r[SizeSmall] = S(11);
        r[SizeNote] = S(12);
        r[SizeBody] = S(13);
        r[SizeInput] = S(14);
        r[SizeTitle] = S(16);
        r[SizeHeading] = S(13);
        r[SizeSearch] = S(14);

        r[PadDialog] = P(12, 12);
        r[PadPopup] = P(8, 8);
        r[PadField] = P(6, 4);
        r[PadFieldRow] = P(4, 2);
        r[PadFieldTight] = P(4, 1);
        r[PadRow] = P(4, 3);
        r[PadRowLine] = P(4, 2);
        r[PadRowTable] = P(6, 3);
        r[PadButton] = P(16, 4);
        r[PadButtonInline] = P(12, 2);
        r[GapHeading] = new Thickness(0, D(12), 0, D(4));
        r[GapHeadingFirst] = new Thickness(0, 0, 0, D(4));
        r[GapBlock] = new Thickness(0, D(12), 0, 0);
        r[GapBlockSmall] = new Thickness(0, D(8), 0, 0);
        r[FocusLine] = new Thickness(1);
        r[Radius] = new CornerRadius(2);
        r[RadiusBadge] = new CornerRadius(3);
        r[RadiusCard] = new CornerRadius(0);
    }

    private void Metrics(LookOptions o)
    {
        var r = _resources;
        var m = o.Look.Metrics;
        double S(double v) => Math.Round(v * o.TextScale * 2) / 2;
        double D(double v) => Math.Round(v * o.DensityScale);
        Thickness P(double x, double y) => new(D(x), D(y), D(x), D(y));

        Shared(o);
        r[UiFont] = new FontFamily(m.UiFont);
        r[ListFont] = r[UiFont];
        r[ShowKeys] = o.Look.ShowsRowKeys ? Visibility.Visible : Visibility.Collapsed;
        r[WeightHeading] = m.BoldHeadings ? FontWeights.Bold : FontWeights.SemiBold;
        r[WeightName] = FontWeights.SemiBold;
        r[SizeTiny] = S(m.Small - 1);
        r[SizeSmall] = S(m.Small);
        r[SizeNote] = S(m.Note);
        r[SizeBody] = S(m.Body);
        r[SizeInput] = S(m.Input);
        r[SizeTitle] = S(m.Title);
        r[SizeHeading] = S(m.Heading);
        r[SizeSearch] = S(m.Search);

        r[PadDialog] = P(m.Window, m.Window);
        r[PadPopup] = P(m.Window, m.Window);
        r[PadField] = P(m.FieldX, m.FieldY);
        r[PadFieldRow] = P(m.FieldX * 0.75, m.FieldY * 0.6);
        r[PadFieldTight] = P(m.FieldX * 0.75, m.FieldY * 0.6);
        r[PadRow] = P(m.RowX, m.RowY);
        r[PadRowLine] = P(m.RowX, m.RowY);
        r[PadRowTable] = P(m.RowX, m.RowY * 0.75);
        r[PadButton] = P(m.ButtonX, m.ButtonY);
        r[PadButtonInline] = P(m.ButtonX * 0.7, m.ButtonY * 0.6);
        r[GapHeading] = new Thickness(0, D(m.Gap), 0, D(6));
        r[GapHeadingFirst] = new Thickness(0, 0, 0, D(6));
        r[GapBlock] = new Thickness(0, D(m.Gap), 0, 0);
        r[GapBlockSmall] = new Thickness(0, D(m.Gap * 0.6), 0, 0);
        // Excel underlines the box you're in; the others ring it.
        r[FocusLine] = o.Look.Layout is LookLayout.Form or LookLayout.Script ? new Thickness(0, 0, 0, 2) : new Thickness(2);
        r[Radius] = new CornerRadius(m.Radius);
        r[RadiusBadge] = new CornerRadius(Math.Min(4, m.Radius));
        r[RadiusCard] = new CornerRadius(m.CardRadius);
    }
}
