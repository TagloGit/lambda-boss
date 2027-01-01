using System.Windows.Media;

namespace LambdaBoss.FormulaBar.Editor;

/// <summary>
///     The overlay's font and colours: Excel-like (white, dark text, Excel green for focus), with
///     the syntax colours of a light code editor. Brushes are frozen so any thread can read them.
/// </summary>
internal static class FormulaBarTheme
{
    public static readonly FontFamily Font = new("Consolas");

    /// <summary>11 pt in DIPs.</summary>
    public const double FontSize = 11 * 96.0 / 72.0;

    public static readonly Brush Background = Frozen(0xFF, 0xFF, 0xFF);
    public static readonly Brush Foreground = Frozen(0x1F, 0x1F, 0x1F);
    public static readonly Brush ReadOnlyBorder = Frozen(0xD4, 0xD4, 0xD4);
    public static readonly Brush EditingBorder = Frozen(0x21, 0x73, 0x46);
    public static readonly Brush LineNumbers = Frozen(0xA0, 0xA0, 0xA0);
    public static readonly Brush CurrentLine = Frozen(0xF2, 0xF7, 0xF4);
    public static readonly Brush StatusBackground = Frozen(0xFD, 0xEC, 0xEA);
    public static readonly Brush StatusForeground = Frozen(0xA4, 0x26, 0x2C);
    public static readonly Brush BracketMatch = Frozen(0xC8, 0xDC, 0xF5);
    public static readonly Brush BracketLone = Frozen(0xF8, 0xC4, 0xC4);
    public static readonly Brush ButtonForeground = Frozen(0x80, 0x80, 0x80);

    // Results and the debugger
    public const double SmallFontSize = 11;
    public const double CardRowHeight = 17;
    public const double CardCellMaxWidth = 140;
    public const double NearMaxWidth = 560;
    public const double SideWidth = 300;
    public const double PanelHeight = 190;
    public static readonly Brush CardBackground = Frozen(0xFA, 0xFA, 0xFA);
    public static readonly Brush CardBorder = Frozen(0xC8, 0xC8, 0xC8);
    public static readonly Brush CardPinned = EditingBorder;
    public static readonly Brush CardHeader = Frozen(0x40, 0x40, 0x40);
    public static readonly Brush CardMuted = Frozen(0x70, 0x70, 0x70);
    public static readonly Brush CardError = Frozen(0xC0, 0x00, 0x00);
    public static readonly Brush CardBoolean = Frozen(0x00, 0x33, 0xB3);
    public static readonly Brush CardGridLine = Frozen(0xE6, 0xE6, 0xE6);
    public static readonly Brush CardLink = Frozen(0x0B, 0x5C, 0xAD);

    private static readonly Brush Function = Frozen(0x00, 0x33, 0xB3);
    private static readonly Brush Reference = Frozen(0xB3, 0x5C, 0x00);
    private static readonly Brush DefinedName = Frozen(0x00, 0x7A, 0x7A);
    private static readonly Brush LetName = Frozen(0x7A, 0x3E, 0x9D);
    private static readonly Brush String = Frozen(0xA3, 0x15, 0x15);
    private static readonly Brush Number = Frozen(0x09, 0x86, 0x58);
    private static readonly Brush Error = Frozen(0xD0, 0x00, 0x00);
    private static readonly Brush Punctuation = Frozen(0x60, 0x60, 0x60);

    /// <summary>The foreground for a span, or null to leave the default.</summary>
    public static Brush? BrushFor(FormulaSpanKind kind) => kind switch
    {
        FormulaSpanKind.Function => Function,
        FormulaSpanKind.Reference => Reference,
        FormulaSpanKind.DefinedName => DefinedName,
        FormulaSpanKind.LetName => LetName,
        FormulaSpanKind.String => String,
        FormulaSpanKind.Number or FormulaSpanKind.Boolean or FormulaSpanKind.Array => Number,
        FormulaSpanKind.Error => Error,
        FormulaSpanKind.Operator or FormulaSpanKind.Bracket => Punctuation,
        _ => null
    };

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
