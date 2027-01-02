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

    /// <summary>A formula that can't be edited here: another cell's spill.</summary>
    public static readonly Brush SpilledForeground = Frozen(0x9A, 0x9A, 0x9A);
    public static readonly Brush HelpForeground = Frozen(0x6A, 0x6A, 0x6A);
    public static readonly Brush ReadOnlyBorder = Frozen(0xD4, 0xD4, 0xD4);
    public static readonly Brush EditingBorder = Frozen(0x21, 0x73, 0x46);
    public static readonly Brush LineNumbers = Frozen(0xA0, 0xA0, 0xA0);
    public static readonly Brush CurrentLine = Frozen(0xF2, 0xF7, 0xF4);
    public static readonly Brush StatusBackground = Frozen(0xFD, 0xEC, 0xEA);
    public static readonly Brush StatusForeground = Frozen(0xA4, 0x26, 0x2C);
    public static readonly Brush BracketMatch = Frozen(0xC8, 0xDC, 0xF5);
    public static readonly Brush BracketLone = Frozen(0xF8, 0xC4, 0xC4);
    public static readonly Brush ButtonForeground = Frozen(0x80, 0x80, 0x80);

    /// <summary>The quiet Enter, Edit or Point at the right of the text.</summary>
    public static readonly Brush ModeForeground = Frozen(0x9A, 0x9A, 0x9A);

    public const double ModeFontSize = 10;

    /// <summary>Excel's own colours for the ranges a formula uses, in its order (read off the screen).</summary>
    public static readonly Brush[] Ranges =
    {
        Frozen(0x32, 0x6A, 0xC7), Frozen(0xC0, 0x35, 0x3E), Frozen(0x81, 0x57, 0xB7), Frozen(0x00, 0x7C, 0x20),
        Frozen(0xB0, 0x3E, 0x84), Frozen(0xB6, 0x49, 0x00), Frozen(0x26, 0x73, 0x92)
    };

    /// <summary>How strongly a range is tinted inside its outline.</summary>
    public const double RangeTint = 0.1;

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

    /// <summary>Brackets by depth, as Excel colours them: the outermost pair black, then a cycle.</summary>
    private static readonly Brush[] Brackets =
    {
        Frozen(0xC0, 0x39, 0x2B), Frozen(0x7B, 0x3F, 0xC4), Frozen(0x1E, 0x84, 0x49), Frozen(0xC2, 0x6A, 0x00),
        Frozen(0x00, 0x6D, 0xB3), Frozen(0xB0, 0x2A, 0x7C)
    };

    // ---- the options window
    public const double OptionsWidth = 620;
    public const double OptionsHeight = 600;
    public const double OptionsChoiceWidth = 230;
    public const double OptionsGroupFontSize = 14;

    /// <summary>The least room for editing at a narrow cell.</summary>
    public const double CellEditMinWidth = 320;

    // ---- the completion list and the argument tip
    public static readonly FontFamily ListFont = new("Segoe UI");
    public const double ListFontSize = 12;
    public const double ListWidth = 620;
    public const int ListRows = 10;
    public const double TipWidth = 760;
    public static readonly Brush ListBorder = Frozen(0xC6, 0xC6, 0xC6);
    public static readonly Brush ListSelected = Frozen(0xD5, 0xE8, 0xDC);
    public static readonly Brush ListDetail = Frozen(0x70, 0x70, 0x70);
    public static readonly Brush ListKind = Frozen(0x9A, 0x9A, 0x9A);
    public static readonly Brush ListThumb = Frozen(0xC8, 0xC8, 0xC8);
    public static readonly Brush TipBackground = Frozen(0xFB, 0xFB, 0xF4);
    public static readonly Brush ListTable = Frozen(0x1E, 0x84, 0x49);

    /// <summary>A completion item's colour, the one it has in the text.</summary>
    public static Brush BrushFor(Assist.CompletionKind kind) => kind switch
    {
        Assist.CompletionKind.LetName or Assist.CompletionKind.LambdaParameter => LetName,
        Assist.CompletionKind.Native => Function,
        Assist.CompletionKind.WorkbookLambda or Assist.CompletionKind.WorkbookName => DefinedName,
        Assist.CompletionKind.Value => Number,
        Assist.CompletionKind.Table or Assist.CompletionKind.TableColumn or Assist.CompletionKind.TablePart => ListTable,
        Assist.CompletionKind.Sheet => Reference,
        _ => ListDetail
    };

    /// <summary>The foreground for a span, or null to leave the default.</summary>
    public static Brush? BrushFor(FormulaSpan span) =>
        span.Kind != FormulaSpanKind.Bracket ? BrushFor(span.Kind)
        : span.Depth == 0 ? null
        : span.Depth < 0 ? Error
        : Brackets[(span.Depth - 1) % Brackets.Length];

    /// <summary>The foreground for a kind of span, or null to leave the default.</summary>
    public static Brush? BrushFor(FormulaSpanKind kind) => kind switch
    {
        FormulaSpanKind.Function => Function,
        FormulaSpanKind.Reference => Reference,
        FormulaSpanKind.DefinedName => DefinedName,
        FormulaSpanKind.LetName => LetName,
        FormulaSpanKind.String => String,
        FormulaSpanKind.Number or FormulaSpanKind.Boolean or FormulaSpanKind.Array => Number,
        FormulaSpanKind.Error => Error,
        _ => null
    };

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
