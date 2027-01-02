using System.Windows;
using System.Windows.Media;

using LambdaBoss.UI.Theming;

namespace LambdaBoss.FormulaBar.Editor;

/// <summary>
///     Every colour, font and size of the formula bar, by the name <see cref="FormulaBarTheme" /> gives
///     it: Excel's white, or taken from the Lambda Boss look in force. Never changed once made, and the
///     brushes are frozen, so it can be handed from thread to thread. Pure.
/// </summary>
internal sealed class BarLook
{
    /// <summary>What text needs against what's behind it (WCAG AA).</summary>
    public const double LeastContrast = 4.5;

    /// <summary>11 pt in DIPs: Excel's own bar.</summary>
    public const double EditorFontSize = 11 * 96.0 / 72.0;

    private const double TextClearOfMarks = 0.6;
    private const double SelectionStrength = 0.25;

    // As Excel colours them. Before Excel, which is made from it.
    private static readonly Color[] ExcelBrackets =
        new[] { "#C0392B", "#7B3FC4", "#1E8449", "#B06000", "#006DB3", "#B02A7C" }.Select(Parse).ToArray();

    private readonly Dictionary<string, object> _values = new();
    private readonly LookOptions? _madeFrom;

    private BarLook(LookOptions? madeFrom) => _madeFrom = madeFrom;

    public IReadOnlyDictionary<string, object> Values => _values;

    /// <summary>The theme's own keys (<c>Lb.…</c>) for the controls in the bar's windows; null for Excel's white.</summary>
    public IReadOnlyDictionary<string, object>? Controls { get; private set; }

    public bool IsDark { get; private set; }

    public double TextScale { get; private set; } = 1;

    /// <summary>Brackets by depth: the outermost pair has the text's colour, then this cycle.</summary>
    public IReadOnlyList<Brush> Brackets { get; private set; } = Array.Empty<Brush>();

    /// <summary>Behind selected text in the formula, over any marks, and its edge.</summary>
    public Brush Selection { get; private set; } = null!;

    public Pen SelectionEdge { get; private set; } = null!;

    /// <summary>How a card with an old value is greyed: by its opacity, or in italics, which stay readable.</summary>
    public double OldCardOpacity { get; private set; } = 0.55;

    /// <summary>The bar as it was before it followed the theme: white, dark text, Excel's green.</summary>
    public static BarLook Excel { get; } = MakeExcel();

    /// <summary>
    ///     The bar for these options. With the look switch off, in the classic look, or when
    ///     <paramref name="follow" /> is false it is <see cref="Excel" /> itself.
    /// </summary>
    public static BarLook For(LookOptions options, bool follow) =>
        !follow || !options.On || options.Look.IsClassic ? Excel : Make(options);

    /// <summary>Made from the same options: nothing to draw again.</summary>
    public bool IsSameAs(BarLook other) =>
        ReferenceEquals(this, other) || (_madeFrom is not null && _madeFrom == other._madeFrom);

    private static BarLook MakeExcel()
    {
        var look = new BarLook(null) { IsDark = false };
        void Set(string name, string colour) => look._values[name] = Frozen(Parse(colour));
        void Pen(string name, string colour) => look._values[name] = FrozenPen(Parse(colour));

        Set(nameof(FormulaBarTheme.Background), "#FFFFFF");
        Set(nameof(FormulaBarTheme.Foreground), "#1F1F1F");
        Set(nameof(FormulaBarTheme.SpilledForeground), "#8E8E8E");
        Set(nameof(FormulaBarTheme.HelpForeground), "#6A6A6A");
        Set(nameof(FormulaBarTheme.ReadOnlyBorder), "#D4D4D4");
        Set(nameof(FormulaBarTheme.EditingBorder), "#217346");
        Set(nameof(FormulaBarTheme.LineNumbers), "#A0A0A0");
        Set(nameof(FormulaBarTheme.CurrentLine), "#F2F7F4");
        Set(nameof(FormulaBarTheme.StatusBackground), "#FDECEA");
        Set(nameof(FormulaBarTheme.StatusForeground), "#A4262C");
        Set(nameof(FormulaBarTheme.BracketMatch), "#C8DCF5");
        Set(nameof(FormulaBarTheme.BracketLone), "#F8C4C4");
        Set(nameof(FormulaBarTheme.ButtonForeground), "#808080");
        Set(nameof(FormulaBarTheme.ModeForeground), "#8E8E8E");
        look._values[nameof(FormulaBarTheme.WindowText)] = SystemColors.ControlTextBrush;
        look._values[nameof(FormulaBarTheme.PanelText)] = Brushes.Black;
        Set(nameof(FormulaBarTheme.PopupText), "#1F1F1F");
        look._values[nameof(FormulaBarTheme.FoldMarker)] = Brushes.Gray;
        look._values[nameof(FormulaBarTheme.FoldMarkerSelected)] = Brushes.Black;

        Set(nameof(FormulaBarTheme.CardBackground), "#FAFAFA");
        Set(nameof(FormulaBarTheme.CardBorder), "#C8C8C8");
        Set(nameof(FormulaBarTheme.CardPinned), "#217346");
        Set(nameof(FormulaBarTheme.CardHeader), "#404040");
        Set(nameof(FormulaBarTheme.CardMuted), "#707070");
        Set(nameof(FormulaBarTheme.CardError), "#C00000");
        Set(nameof(FormulaBarTheme.CardBoolean), "#0033B3");
        Set(nameof(FormulaBarTheme.CardGridLine), "#E6E6E6");
        Set(nameof(FormulaBarTheme.CardLink), "#0B5CAD");

        Set(nameof(FormulaBarTheme.Function), "#0033B3");
        Set(nameof(FormulaBarTheme.Reference), "#B35C00");
        Set(nameof(FormulaBarTheme.DefinedName), "#007A7A");
        Set(nameof(FormulaBarTheme.LetName), "#7A3E9D");
        Set(nameof(FormulaBarTheme.String), "#A31515");
        Set(nameof(FormulaBarTheme.Number), "#098658");
        Set(nameof(FormulaBarTheme.Error), "#D00000");
        look.Brackets = ExcelBrackets.Select(c => (Brush)Frozen(c)).ToArray();

        foreach (var (name, colour) in new[]
                 {
                     (nameof(FormulaBarTheme.ListLetName), "#7A3E9D"), (nameof(FormulaBarTheme.ListFunction), "#0033B3"),
                     (nameof(FormulaBarTheme.ListName), "#007A7A"), (nameof(FormulaBarTheme.ListValue), "#098658"),
                     (nameof(FormulaBarTheme.ListSheet), "#B35C00"), (nameof(FormulaBarTheme.ListTable), "#1E8449")
                 })
            Set(name, colour);
        Set(nameof(FormulaBarTheme.ListBorder), "#C6C6C6");
        Set(nameof(FormulaBarTheme.ListSelected), "#D5E8DC");
        Set(nameof(FormulaBarTheme.ListDetail), "#707070");
        Set(nameof(FormulaBarTheme.ListKind), "#9A9A9A");
        Set(nameof(FormulaBarTheme.ListThumb), "#C8C8C8");
        Set(nameof(FormulaBarTheme.TipBackground), "#FBFBF4");

        Set(nameof(FormulaBarTheme.Ghost), "#8E8E8E");
        Set(nameof(FormulaBarTheme.Problem), "#C00000");
        Set(nameof(FormulaBarTheme.ProblemBackground), "#FDE2E2");
        Set(nameof(FormulaBarTheme.Evaluated), "#559CC3E6");
        Set(nameof(FormulaBarTheme.ErrorOrigin), "#40E83B3B");
        Pen(nameof(FormulaBarTheme.Squiggle), "#D00000");
        Set(nameof(FormulaBarTheme.Occurrence), "#40F0B020");
        Pen(nameof(FormulaBarTheme.OccurrenceEdge), "#C0D09010");
        Set(nameof(FormulaBarTheme.MapBackground), "#14808080");
        Set(nameof(FormulaBarTheme.MapInk), "#90606070");
        Set(nameof(FormulaBarTheme.MapView), "#283070D0");
        Pen(nameof(FormulaBarTheme.MapViewEdge), "#903070D0");
        Set(nameof(FormulaBarTheme.StepperBackground), "#E8F1EC");
        Set(nameof(FormulaBarTheme.StepperBorder), "#9CC3AD");
        Set(nameof(FormulaBarTheme.StepperForeground), "#217346");
        Set(nameof(FormulaBarTheme.StepperOff), "#999999");
        Set(nameof(FormulaBarTheme.RenameBorder), "#3070D0");
        look._values[nameof(FormulaBarTheme.SheetBorder)] = Brushes.Gray;
        look._values[nameof(FormulaBarTheme.SheetMuted)] = Brushes.Gray;

        look._values[nameof(FormulaBarTheme.BoxSelection)] = 0.4; // WPF's own
        look._values[nameof(FormulaBarTheme.StepperCorner)] = new CornerRadius(3);
        // Windows' blue left numbers at 1.6 to 1. Pale yellow is the tint that costs these colours least:
        // the green of numbers has nothing to spare, even on white. Solid, so that no mark darkens it.
        look.Selection = Frozen(Parse("#FFFFD8"));
        look.SelectionEdge = FrozenPen(Parse("#005FB8"));
        look.Sizes(1, new FontFamily("Consolas"), new FontFamily("Segoe UI"));
        return look;
    }

    private static BarLook Make(LookOptions options)
    {
        var theme = ThemeValues.For(options)[(int)ThemeSurface.Editor];
        var look = new BarLook(options) { IsDark = theme.IsDark, TextScale = options.TextScale };
        Color Of(string key) => ((SolidColorBrush)theme.Resources[key]).Color;
        void Set(string name, Color colour) => look._values[name] = Frozen(colour);
        void Pen(string name, Color colour) => look._values[name] = FrozenPen(colour);

        var page = Of(ThemeKeys.Surface);
        var panel = Of(ThemeKeys.Window);
        var line = Of(ThemeKeys.EditorCurrentLine);
        var status = Of(ThemeKeys.EditorStatusSurface);
        var match = Of(ThemeKeys.EditorBracketMatch);
        var lone = Of(ThemeKeys.EditorBracketLone);
        var row = Of(ThemeKeys.Selection);
        var tip = Of(ThemeKeys.Field);
        var evaluated = WithAlpha(Of(ThemeKeys.MarkRelated), TextClearOfMarks);
        var origin = WithAlpha(Of(ThemeKeys.MarkError), TextClearOfMarks);
        var occurrence = WithAlpha(Of(ThemeKeys.MarkNote), TextClearOfMarks);

        // All that can lie behind a letter of the formula.
        var plain = new[] { page, line, match, lone };
        var behind = plain.Concat(from mark in new[] { evaluated, origin, occurrence } from p in plain select Over(mark, p)).ToArray();
        // The editor's text colours stay as they are when selected, so they have to do for that too. The fill
        // is faint to leave them their colour: the edge shows where it ends.
        var selection = WithAlpha(Of(ThemeKeys.TextSelection), SelectionStrength);
        behind = behind.Concat(behind.Select(b => Over(selection, b))).ToArray();
        look.Selection = Frozen(selection);
        look.SelectionEdge = FrozenPen(Of(ThemeKeys.TextSelection));
        look.OldCardOpacity = 1;
        var panels = new[] { page, panel, line, status, tip };
        var rows = new[] { page, row };

        Set(nameof(FormulaBarTheme.Background), page);
        Set(nameof(FormulaBarTheme.Foreground), Readable(Of(ThemeKeys.Text), behind));
        Set(nameof(FormulaBarTheme.SpilledForeground), Readable(Of(ThemeKeys.Muted), behind));
        Set(nameof(FormulaBarTheme.HelpForeground), Readable(Of(ThemeKeys.Muted), panels));
        Set(nameof(FormulaBarTheme.ReadOnlyBorder), Of(ThemeKeys.Border));
        Set(nameof(FormulaBarTheme.EditingBorder), Of(ThemeKeys.FocusBorder));
        Set(nameof(FormulaBarTheme.LineNumbers), Readable(Of(ThemeKeys.EditorLineNumbers), page, line));
        Set(nameof(FormulaBarTheme.CurrentLine), line);
        Set(nameof(FormulaBarTheme.StatusBackground), status);
        Set(nameof(FormulaBarTheme.StatusForeground), Readable(Of(ThemeKeys.Error), status, page));
        Set(nameof(FormulaBarTheme.BracketMatch), match);
        Set(nameof(FormulaBarTheme.BracketLone), lone);
        Set(nameof(FormulaBarTheme.ButtonForeground), Readable(Of(ThemeKeys.Muted), page));
        Set(nameof(FormulaBarTheme.ModeForeground), Readable(Of(ThemeKeys.Muted), page, line));
        Set(nameof(FormulaBarTheme.WindowText), Readable(Of(ThemeKeys.Text), panels));
        Set(nameof(FormulaBarTheme.PanelText), Readable(Of(ThemeKeys.Text), panels));
        Set(nameof(FormulaBarTheme.PopupText), Readable(Of(ThemeKeys.Text), panels));
        Set(nameof(FormulaBarTheme.FoldMarker), Readable(Of(ThemeKeys.Muted), behind));
        Set(nameof(FormulaBarTheme.FoldMarkerSelected), Readable(Of(ThemeKeys.Text), page, line));

        Set(nameof(FormulaBarTheme.CardBackground), panel);
        Set(nameof(FormulaBarTheme.CardBorder), Of(ThemeKeys.Border));
        Set(nameof(FormulaBarTheme.CardPinned), Readable(Of(ThemeKeys.Accent), panel));
        Set(nameof(FormulaBarTheme.CardHeader), Readable(Of(ThemeKeys.Text), panel));
        Set(nameof(FormulaBarTheme.CardMuted), Readable(Of(ThemeKeys.Muted), panels));
        Set(nameof(FormulaBarTheme.CardError), Readable(Of(ThemeKeys.Error), panels));
        Set(nameof(FormulaBarTheme.CardBoolean), Readable(Of(ThemeKeys.SyntaxFunction), panels));
        Set(nameof(FormulaBarTheme.CardGridLine), Of(ThemeKeys.Border));
        Set(nameof(FormulaBarTheme.CardLink), Readable(Of(ThemeKeys.Hint), panels));

        foreach (var (name, inList, key) in new[]
                 {
                     (nameof(FormulaBarTheme.Function), nameof(FormulaBarTheme.ListFunction), ThemeKeys.SyntaxFunction),
                     (nameof(FormulaBarTheme.Reference), nameof(FormulaBarTheme.ListSheet), ThemeKeys.SyntaxReference),
                     (nameof(FormulaBarTheme.DefinedName), nameof(FormulaBarTheme.ListName), ThemeKeys.SyntaxDefinedName),
                     (nameof(FormulaBarTheme.LetName), nameof(FormulaBarTheme.ListLetName), ThemeKeys.SyntaxLetName),
                     (nameof(FormulaBarTheme.Number), nameof(FormulaBarTheme.ListValue), ThemeKeys.SyntaxNumber),
                     (nameof(FormulaBarTheme.String), "", ThemeKeys.SyntaxString),
                     (nameof(FormulaBarTheme.Error), "", ThemeKeys.SyntaxError)
                 })
        {
            Set(name, Readable(Of(key), behind));
            if (inList.Length > 0)
                Set(inList, Readable(Of(key), rows));
        }

        look.Brackets = ExcelBrackets.Select(c => (Brush)Frozen(Readable(c, behind))).ToArray();

        Set(nameof(FormulaBarTheme.ListTable), Readable(Of(ThemeKeys.Success), rows));
        Set(nameof(FormulaBarTheme.ListBorder), Of(ThemeKeys.FieldBorder));
        Set(nameof(FormulaBarTheme.ListSelected), row);
        Set(nameof(FormulaBarTheme.ListDetail), Readable(Of(ThemeKeys.Muted), page, row, tip));
        Set(nameof(FormulaBarTheme.ListKind), Readable(Of(ThemeKeys.Muted), rows));
        Set(nameof(FormulaBarTheme.ListThumb), Of(ThemeKeys.ScrollThumb));
        Set(nameof(FormulaBarTheme.TipBackground), tip);

        var problem = Of(ThemeKeys.MarkError);
        Set(nameof(FormulaBarTheme.Ghost), Readable(Of(ThemeKeys.Muted), behind));
        Set(nameof(FormulaBarTheme.Problem), Readable(Of(ThemeKeys.Error), problem));
        Set(nameof(FormulaBarTheme.ProblemBackground), problem);
        Set(nameof(FormulaBarTheme.Evaluated), evaluated);
        Set(nameof(FormulaBarTheme.ErrorOrigin), origin);
        Pen(nameof(FormulaBarTheme.Squiggle), Of(ThemeKeys.SyntaxError));
        Set(nameof(FormulaBarTheme.Occurrence), occurrence);
        Pen(nameof(FormulaBarTheme.OccurrenceEdge), Of(ThemeKeys.WarningBorder));
        Set(nameof(FormulaBarTheme.MapBackground), WithAlpha(Of(ThemeKeys.Muted), 0.1));
        Set(nameof(FormulaBarTheme.MapInk), WithAlpha(Of(ThemeKeys.Muted), 0.6));
        Set(nameof(FormulaBarTheme.MapView), WithAlpha(Of(ThemeKeys.Accent), 0.2));
        Pen(nameof(FormulaBarTheme.MapViewEdge), WithAlpha(Of(ThemeKeys.Accent), 0.7));
        Set(nameof(FormulaBarTheme.StepperBackground), row);
        Set(nameof(FormulaBarTheme.StepperBorder), Of(ThemeKeys.FieldBorder));
        Set(nameof(FormulaBarTheme.StepperForeground), Readable(Of(ThemeKeys.Accent), row));
        Set(nameof(FormulaBarTheme.StepperOff), Readable(Of(ThemeKeys.Muted), row));
        Set(nameof(FormulaBarTheme.RenameBorder), Of(ThemeKeys.FocusBorder));
        Set(nameof(FormulaBarTheme.SheetBorder), Of(ThemeKeys.FieldBorder));
        Set(nameof(FormulaBarTheme.SheetMuted), Readable(Of(ThemeKeys.Muted), page));

        look._values[nameof(FormulaBarTheme.BoxSelection)] = 0.2;
        look._values[nameof(FormulaBarTheme.StepperCorner)] = theme.Resources[ThemeKeys.RadiusBadge];
        look.Sizes(options.TextScale, (FontFamily)theme.Resources[ThemeKeys.CodeFont], (FontFamily)theme.Resources[ThemeKeys.UiFont]);

        // The theme's controls at the bar's own, smaller sizes.
        var controls = theme.Resources.ToDictionary(p => p.Key, p => p.Value);
        controls[ThemeKeys.SizeBody] = look._values[nameof(FormulaBarTheme.ListFontSize)];
        controls[ThemeKeys.SizeNote] = look._values[nameof(FormulaBarTheme.ListFontSize)];
        controls[ThemeKeys.SizeSmall] = look._values[nameof(FormulaBarTheme.SmallFontSize)];
        controls[ThemeKeys.PadField] = new Thickness(5, 2, 5, 2);
        controls[ThemeKeys.ShowKeys] = Visibility.Collapsed;
        look.Controls = controls;
        return look;
    }

    private void Sizes(double scale, FontFamily code, FontFamily ui)
    {
        _values[nameof(FormulaBarTheme.Font)] = code;
        _values[nameof(FormulaBarTheme.ListFont)] = ui;
        foreach (var (name, size) in new[]
                 {
                     (nameof(FormulaBarTheme.SmallFontSize), 11.0), (nameof(FormulaBarTheme.MetaFontSize), 10.5),
                     (nameof(FormulaBarTheme.TinyFontSize), 10), (nameof(FormulaBarTheme.ModeFontSize), 10), (nameof(FormulaBarTheme.ListFontSize), 12),
                     (nameof(FormulaBarTheme.OptionsGroupFontSize), 14),
                     (nameof(FormulaBarTheme.CardRowHeight), 17), (nameof(FormulaBarTheme.CardCellMaxWidth), 140),
                     (nameof(FormulaBarTheme.NearMaxWidth), 560), (nameof(FormulaBarTheme.SideWidth), 300),
                     (nameof(FormulaBarTheme.ListWidth), 620), (nameof(FormulaBarTheme.TipWidth), 760),
                     (nameof(FormulaBarTheme.OptionsWidth), 620), (nameof(FormulaBarTheme.OptionsChoiceWidth), 230),
                     (nameof(FormulaBarTheme.CardsHeight), 300), (nameof(FormulaBarTheme.SheetTextWidth), 460), (nameof(FormulaBarTheme.SheetHeight), 520)
                 })
            _values[name] = size * scale;
    }

    // ---- colours from colours

    /// <summary>
    ///     <paramref name="text" />, moved towards white or black only as far as it takes to read it on
    ///     each of <paramref name="on" />.
    /// </summary>
    internal static Color Readable(Color text, params Color[] on)
    {
        var end = on.Average(Luminance) < 0.18 ? Colors.White : Colors.Black;
        for (var part = 0.0; part < 1; part += 0.04)
        {
            var tried = Mix(text, end, part);
            if (on.All(b => Contrast(tried, b) >= LeastContrast))
                return tried;
        }

        return end;
    }

    internal static double Contrast(Color a, Color b)
    {
        double one = Luminance(a), two = Luminance(b);
        return (Math.Max(one, two) + 0.05) / (Math.Min(one, two) + 0.05);
    }

    /// <summary>What a see-through colour looks like over a solid one.</summary>
    internal static Color Over(Color top, Color under) => Mix(under, Color.FromRgb(top.R, top.G, top.B), top.A / 255.0);

    private static double Luminance(Color c)
    {
        static double Part(byte v) => v / 255.0 is var p && p <= 0.03928 ? p / 12.92 : Math.Pow((p + 0.055) / 1.055, 2.4);
        return 0.2126 * Part(c.R) + 0.7152 * Part(c.G) + 0.0722 * Part(c.B);
    }

    private static Color Mix(Color from, Color to, double part)
    {
        byte Of(byte a, byte b) => (byte)Math.Round(a + (b - a) * part);
        return Color.FromRgb(Of(from.R, to.R), Of(from.G, to.G), Of(from.B, to.B));
    }

    private static Color WithAlpha(Color c, double alpha) => Color.FromArgb((byte)Math.Round(alpha * 255), c.R, c.G, c.B);

    private static Color Parse(string colour) => (Color)ColorConverter.ConvertFromString(colour);

    /// <summary>A frozen brush of a fixed colour.</summary>
    public static Brush Solid(string colour) => Frozen(Parse(colour));

    private static SolidColorBrush Frozen(Color colour)
    {
        var brush = new SolidColorBrush(colour);
        brush.Freeze();
        return brush;
    }

    private static Pen FrozenPen(Color colour)
    {
        var pen = new Pen(Frozen(colour), 1);
        pen.Freeze();
        return pen;
    }
}
