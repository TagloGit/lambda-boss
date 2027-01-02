using static LambdaBoss.UI.Theming.ThemeKeys;

namespace LambdaBoss.UI.Theming;

/// <summary>
///     Lambda Boss as it has always looked: dark dialogs, white windows for Check Formula, the
///     example check and Names, and the formula bar's Excel-like white. Nothing here may change
///     without a visible change to the default look.
/// </summary>
internal static class ClassicLook
{
    // The formula bar's colours (#543). They are also what the other two surfaces give for these keys.
    private static readonly Dictionary<string, string> LightSyntax = new()
    {
        [SyntaxFunction] = "#0033B3",
        [SyntaxReference] = "#B35C00",
        [SyntaxDefinedName] = "#007A7A",
        [SyntaxLetName] = "#7A3E9D",
        [SyntaxString] = "#A31515",
        [SyntaxNumber] = "#098658",
        [SyntaxError] = "#D00000",
        [SyntaxPunctuation] = "#606060",
        [EditorLineNumbers] = "#A0A0A0",
        [EditorCurrentLine] = "#F2F7F4",
        [EditorBracketMatch] = "#C8DCF5",
        [EditorBracketLone] = "#F8C4C4",
        [EditorStatusSurface] = "#FDECEA"
    };

    private static readonly Dictionary<string, string> DarkSyntax = new()
    {
        [SyntaxFunction] = "#569CD6",
        [SyntaxReference] = "#CE9178",
        [SyntaxDefinedName] = "#4EC9B0",
        [SyntaxLetName] = "#DCDCAA",
        [SyntaxString] = "#CE9178",
        [SyntaxNumber] = "#B5CEA8",
        [SyntaxError] = "#F48771",
        [SyntaxPunctuation] = "#808080",
        [EditorLineNumbers] = "#6A6A6A",
        [EditorCurrentLine] = "#252526",
        [EditorBracketMatch] = "#264F78",
        [EditorBracketLone] = "#5A1D1D",
        [EditorStatusSurface] = "#5A1D1D"
    };

    /// <summary>The popup, the dialogs and Settings.</summary>
    public static readonly Palette Dialogs = new(true, With(DarkSyntax, new()
    {
        [Window] = "#1E1E1E",
        [Surface] = "#252526",
        [Field] = "#2D2D2D",
        [FieldInset] = "#1E1E1E",
        [Border] = "#3E3E3E",
        [FieldBorder] = "#3E3E3E",
        [FocusBorder] = "#569CD6",
        [TextSelection] = "#569CD6",
        [Text] = "#CCCCCC",
        [Muted] = "#808080",
        [Faint] = "#555555",
        [Off] = "#6A6A6A",
        [Heading] = "#DCDCAA",
        [Name] = "#DCDCAA",
        [Info] = "#569CD6",
        [Hint] = "#9CDCFE",
        [Error] = "#E74856",
        [FieldError] = "#F48771",
        [Warning] = "#D7BA7D",
        [WarningSurface] = "#3A3220",
        [WarningBorder] = "#D7BA7D",
        [Success] = "#608B4E",
        [NoteText] = "#D7BA7D",
        [Accent] = "#0E639C",
        [OnAccent] = "#FFFFFF",
        [Button] = "#1E1E1E",
        [ButtonBorder] = "#3E3E3E",
        [Selection] = "#37373D",
        [Hover] = "#2A2D2E",
        [SelectionBar] = "#569CD6",
        [ScrollThumb] = "#5A5A5A",
        [KeyCap] = "#3A3D41",
        [KeyCapText] = "#CCCCCC",
        [Badge] = "#3A3D41",
        [BadgeText] = "#569CD6",
        [Edge] = "#3E3E3E",
        [MarkError] = "#5A1D1D",
        [MarkNote] = "#4D3F1A",
        [MarkRelated] = "#264F78",
        [MarkFix] = "#1F4D2B",
        [FixSurface] = "#22302A",
        [MatchOutline] = "#1F6FEB"
    }));

    /// <summary>Check Formula, the example check and the naming box.</summary>
    public static readonly Palette Notes = new(false, With(LightSyntax, new()
    {
        [Window] = "#FFFFFF",
        [Surface] = "#FAFAFA",
        [Field] = "#FFFFFF",
        [FieldInset] = "#FFFFFF",
        [Border] = "#D3D3D3",
        [FieldBorder] = "#ABADB3",
        [FocusBorder] = "#569DE5",
        [TextSelection] = "#569DE5",
        [Text] = "#000000",
        [Muted] = "#696969",
        [Faint] = "#808080",
        [Off] = "#808080",
        [Heading] = "#000000",
        [Name] = "#000000",
        [Info] = "#1F6FEB",
        [Hint] = "#696969",
        [Error] = "#B01E1E",
        [FieldError] = "#B01E1E",
        [Warning] = "#9A5B00",
        [WarningSurface] = "#FFF8E5",
        [WarningBorder] = "#E68A00",
        [Success] = "#1E7B34",
        [NoteText] = "#B8860B",
        [Accent] = "#217346",
        [OnAccent] = "#FFFFFF",
        [Button] = "#FFFFFF",
        [ButtonBorder] = "#D3D3D3",
        [Selection] = "#CCE8FF",
        [Hover] = "#E5F3FF",
        [SelectionBar] = "#217346",
        [ScrollThumb] = "#C0C0C0",
        [KeyCap] = "#F0F0F0",
        [KeyCapText] = "#404040",
        [Badge] = "#E6E6E6",
        [BadgeText] = "#1F6FEB",
        [Edge] = "#217346",
        [MarkError] = "#FFC9C9",
        [MarkNote] = "#FFECB3",
        [MarkRelated] = "#C9DDFF",
        [MarkFix] = "#B8F0C0",
        [FixSurface] = "#F0FAF2",
        [MatchOutline] = "#1F6FEB"
    }));

    /// <summary>The formula bar: the values of its own theme before it shared this one.</summary>
    public static readonly Palette Editor = new(false, With(
        Notes.Brushes.ToDictionary(p => p.Key, p => p.Value.Color.ToString()), new()
        {
            [Text] = "#1F1F1F",
            [Border] = "#D4D4D4",
            [FieldBorder] = "#D4D4D4",
            [FocusBorder] = "#217346",
            [TextSelection] = "#217346",
            [Faint] = "#808080",
            [Error] = "#A4262C"
        }));

    private static Dictionary<string, string> With(IDictionary<string, string> first, Dictionary<string, string> second)
    {
        var all = new Dictionary<string, string>(first);
        foreach (var pair in second)
            all[pair.Key] = pair.Value;
        return all;
    }
}
