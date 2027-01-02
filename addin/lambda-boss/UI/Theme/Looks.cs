using static LambdaBoss.UI.Theming.ThemeKeys;

namespace LambdaBoss.UI.Theming;

/// <summary>
///     One look: its colours in light and dark, its type and spacing, and how it arranges windows.
///     A null palette means the classic look, which has one per <see cref="ThemeSurface" />.
/// </summary>
internal sealed record Look(
    string Id,
    string Name,
    string Purpose,
    LookLayout Layout,
    string OwnColours,
    Palette? Light,
    Palette? Dark,
    LookMetrics Metrics)
{
    public bool IsClassic => Light == null;

    /// <summary>No title bar: the window is dragged by its background and closed with Esc.</summary>
    public bool Borderless => Layout == LookLayout.Minimal;

    /// <summary>Rows show the key that runs them.</summary>
    public bool ShowsRowKeys => Layout is LookLayout.Minimal or LookLayout.Side;

    public LookPlace OwnPlace => Layout switch
    {
        LookLayout.Minimal => LookPlace.Top,
        LookLayout.Side => LookPlace.Side,
        LookLayout.Script => LookPlace.Cell,
        _ => LookPlace.Centre
    };
}

/// <summary>A look's type sizes and spacing at normal text size and density.</summary>
internal sealed record LookMetrics(
    string UiFont,
    double Small,
    double Note,
    double Body,
    double Input,
    double Title,
    double Heading,
    double Search,
    double Window,
    double Gap,
    double RowY,
    double RowX,
    double FieldY,
    double FieldX,
    double ButtonY,
    double ButtonX,
    double Radius,
    double CardRadius,
    bool BoldHeadings);

/// <summary>The looks to choose from (#584). Each is a different answer to "what should this feel like?".</summary>
internal static class Looks
{
    private const string Fluent = "Segoe UI Variable Text, Segoe UI";

    public static readonly Look Classic = new(
        "classic", "Classic", "Lambda Boss as it has always been.",
        LookLayout.Classic, "dark", null, null,
        new LookMetrics("Segoe UI", 11, 12, 13, 14, 16, 13, 14, 12, 12, 3, 4, 4, 6, 4, 16, 2, 0, true));

    public static readonly Look Excel = new(
        "excel", "Excel", "Part of Excel: white, green, a form with labels on the left and a proper table.",
        LookLayout.Form, "light",
        Make(false, window: "#F5F5F5", surface: "#FFFFFF", field: "#FFFFFF", border: "#D6D6D6", fieldBorder: "#8A8A8A",
            text: "#242424", muted: "#5C5C5C", accent: "#107C41", onAccent: "#FFFFFF", heading: "#242424",
            name: "#0B5A2E", hint: "#3B6B50", selection: "#DDEFE4", hover: "#F0F4F1", edge: "#107C41"),
        Make(true, window: "#292929", surface: "#1F1F1F", field: "#1F1F1F", border: "#454545", fieldBorder: "#7A7A7A",
            text: "#F2F2F2", muted: "#BDBDBD", accent: "#107C41", onAccent: "#FFFFFF", heading: "#FFFFFF",
            name: "#8FD9AE", hint: "#A9CDB8", selection: "#234433", hover: "#303030", edge: "#33A566"),
        new LookMetrics(Fluent, 12, 12, 13, 14, 18, 13, 14, 16, 12, 4, 8, 5, 8, 6, 20, 4, 4, false));

    public static readonly Look Soft = new(
        "soft", "Soft", "Calm and roomy: soft slate, rounded cards, what you change on the left and the result on the right.",
        LookLayout.Panes, "dark",
        Make(false, window: "#F4F1EB", surface: "#FFFDF9", field: "#FFFFFF", border: "#E0D9CC", fieldBorder: "#CFC6B6",
            text: "#35302A", muted: "#6B6357", accent: "#3D6A94", onAccent: "#FFFFFF", heading: "#6B6357",
            name: "#7A4A12", hint: "#47688A", selection: "#E6EDF3", hover: "#F3EFE7", edge: "#CFC6B6"),
        Make(true, window: "#262A33", surface: "#2F343F", field: "#383E4B", border: "#3D4452", fieldBorder: "#4B5364",
            text: "#E6E9F0", muted: "#B6BECC", accent: "#8DB9E8", onAccent: "#14212F", heading: "#B6BECC",
            name: "#F0D9A8", hint: "#A9CBE8", selection: "#414A5C", hover: "#373D4A", edge: "#4B5364"),
        new LookMetrics(Fluent, 12, 13, 14, 15, 20, 12.5, 17, 22, 18, 7, 12, 8, 12, 9, 24, 8, 12, false));

    public static readonly Look Palette = new(
        "palette", "Palette", "Out of the way: no frame, near the top of Excel, one line a row, keys first. Follows Windows' light or dark.",
        LookLayout.Minimal, "windows",
        Make(false, window: "#FCFCFD", surface: "#FCFCFD", field: "#F2F2F5", border: "#E3E3E8", fieldBorder: "#F2F2F5",
            text: "#1B1B1F", muted: "#62626B", accent: "#1B1B1F", onAccent: "#FFFFFF", heading: "#62626B",
            name: "#1B1B1F", hint: "#55556A", selection: "#E9E9F0", hover: "#F2F2F5", edge: "#C9C9D1", textSelection: "#5B9BFF"),
        Make(true, window: "#18181B", surface: "#18181B", field: "#232327", border: "#303036", fieldBorder: "#232327",
            text: "#F4F4F6", muted: "#A6A6B0", accent: "#F4F4F6", onAccent: "#18181B", heading: "#A6A6B0",
            name: "#F4F4F6", hint: "#B9B9CC", selection: "#2F2F37", hover: "#232327", edge: "#45454E", textSelection: "#6C9CFF"),
        new LookMetrics(Fluent, 12, 12.5, 14, 15, 18, 12, 20, 16, 12, 6, 12, 5, 10, 6, 16, 8, 0, false));

    public static readonly Look Arena = new(
        "arena", "Arena", "On the clock: big, high contrast, every key shown, docked at the side so the sheet stays in view.",
        LookLayout.Side, "dark",
        Make(false, window: "#FFFFFF", surface: "#FFFFFF", field: "#FFFFFF", border: "#000000", fieldBorder: "#000000",
            text: "#000000", muted: "#3D3D3D", accent: "#0037B8", onAccent: "#FFFFFF", heading: "#0037B8",
            name: "#000000", hint: "#0037B8", selection: "#FFE873", hover: "#F0F0F0", edge: "#000000"),
        Make(true, window: "#000000", surface: "#000000", field: "#141414", border: "#5E5E5E", fieldBorder: "#8C8C8C",
            text: "#FFFFFF", muted: "#D0D0D0", accent: "#FFD60A", onAccent: "#000000", heading: "#FFD60A",
            name: "#FFFFFF", hint: "#8FE3FF", selection: "#3A3400", hover: "#1E1E1E", edge: "#FFD60A"),
        new LookMetrics(Fluent, 13, 14, 16, 18, 22, 14, 20, 16, 14, 6, 10, 6, 10, 9, 22, 3, 0, true));

    public static readonly Look Script = new(
        "script", "Script", "The formula is the form: you edit its names where they stand, each with what its cell holds. Opens beside the cell.",
        LookLayout.Script, "light",
        Make(false, window: "#FBF8F1", surface: "#FFFDF8", field: "#FFFDF8", border: "#E4DCCB", fieldBorder: "#A89B80",
            text: "#2B2620", muted: "#675D4D", accent: "#A33B1F", onAccent: "#FFFFFF", heading: "#675D4D",
            name: "#7A3E9D", hint: "#5A6030", selection: "#F3E6D2", hover: "#F7F1E4", edge: "#A89B80"),
        Make(true, window: "#1D1B18", surface: "#23211D", field: "#23211D", border: "#3B3730", fieldBorder: "#7D7462",
            text: "#F0EBE1", muted: "#BDB4A3", accent: "#FF9F73", onAccent: "#2A1208", heading: "#BDB4A3",
            name: "#D9B8FF", hint: "#C3CC94", selection: "#3D362B", hover: "#2B2823", edge: "#7D7462"),
        new LookMetrics(Fluent, 12, 13, 14, 15, 18, 12, 16, 16, 12, 4, 8, 4, 6, 6, 18, 3, 3, false));

    /// <summary>More sets of colours, for any look but the classic one.</summary>
    public static readonly IReadOnlyList<(string Id, string Label, Palette Palette)> Extra = new[]
    {
        ("paper", "Paper: warm light", Make(false, window: "#F6EFE0", surface: "#FFFAF0", field: "#FFFDF7", border: "#DDD0B5", fieldBorder: "#B9A67E",
            text: "#3A2F1E", muted: "#6A5B41", accent: "#8A4B12", onAccent: "#FFFFFF", heading: "#6A5B41",
            name: "#7A3E0A", hint: "#5F5A2E", selection: "#F0E0BC", hover: "#F8F0DE", edge: "#B9A67E")),
        ("sky", "Sky: cool light", Make(false, window: "#EAF1F8", surface: "#FFFFFF", field: "#FFFFFF", border: "#C7D6E5", fieldBorder: "#8FA9C2",
            text: "#17293B", muted: "#4B6074", accent: "#0F5EA8", onAccent: "#FFFFFF", heading: "#24598A",
            name: "#0B4A85", hint: "#3B627F", selection: "#D5E6F6", hover: "#F0F6FB", edge: "#8FA9C2")),
        ("grey", "Mid-grey", Make(true, window: "#33363B", surface: "#393D42", field: "#2D3034", border: "#5A5F66", fieldBorder: "#7A8089",
            text: "#F1F2F4", muted: "#CBCFD5", accent: "#F0B45B", onAccent: "#241A08", heading: "#F1F2F4",
            name: "#FFD79A", hint: "#CBD9E6", selection: "#4A4F57", hover: "#40444A", edge: "#7A8089")),
        ("excel-dark", "Excel's own dark", Make(true, window: "#0A0A0A", surface: "#141414", field: "#1F1F1F", border: "#333333", fieldBorder: "#666666",
            text: "#FFFFFF", muted: "#C8C8C8", accent: "#21A366", onAccent: "#00150A", heading: "#FFFFFF",
            name: "#9FE3BC", hint: "#9CCBB0", selection: "#17402B", hover: "#262626", edge: "#3D3D3D")),
        ("clear", "High contrast, gentle", Make(true, window: "#11161D", surface: "#11161D", field: "#1B222C", border: "#46525F", fieldBorder: "#7F8FA0",
            text: "#F7F4EC", muted: "#C9D0D8", accent: "#F2CC8F", onAccent: "#1E1708", heading: "#F2CC8F",
            name: "#F7F4EC", hint: "#A8D8EA", selection: "#2C3A49", hover: "#1B222C", edge: "#7F8FA0")),
        ("night", "Night blue", Make(true, window: "#151A2E", surface: "#1B2139", field: "#242B47", border: "#323B5E", fieldBorder: "#4D5A8A",
            text: "#E8EBFA", muted: "#B4BCDD", accent: "#9DB2FF", onAccent: "#10162B", heading: "#B4BCDD",
            name: "#FFD9A0", hint: "#A6C8FF", selection: "#313C66", hover: "#242B47", edge: "#4D5A8A"))
    };

    public static readonly IReadOnlyList<Look> All = new[] { Classic, Excel, Soft, Palette, Arena, Script };

    public static Look Find(string? id) =>
        All.FirstOrDefault(l => string.Equals(l.Id, id, StringComparison.OrdinalIgnoreCase)) ?? Classic;

    public static Look After(Look look) => All[(All.ToList().IndexOf(look) + 1) % All.Count];

    /// <summary>
    ///     A palette from the colours that give it its character. Meaning (errors, warnings, marks,
    ///     syntax) is the same in every look, so red always means the same thing.
    /// </summary>
    private static Palette Make(bool dark, string window, string surface, string field, string border, string fieldBorder,
        string text, string muted, string accent, string onAccent, string heading, string name, string hint,
        string selection, string hover, string edge, string? textSelection = null)
    {
        var c = new Dictionary<string, string>
        {
            [Window] = window, [Surface] = surface, [Field] = field, [FieldInset] = field,
            [Border] = border, [FieldBorder] = fieldBorder, [FocusBorder] = accent, [TextSelection] = textSelection ?? accent,
            [Text] = text, [Muted] = muted, [Faint] = muted, [Off] = muted,
            [Heading] = heading, [Name] = name, [Hint] = hint, [Info] = hint,
            [Accent] = accent, [OnAccent] = onAccent, [Button] = field, [ButtonBorder] = fieldBorder,
            [Badge] = selection, [BadgeText] = text, [Selection] = selection, [Hover] = hover, [SelectionBar] = accent,
            [ScrollThumb] = dark ? "#80FFFFFF" : "#70000000", [KeyCap] = hover, [KeyCapText] = text, [Edge] = edge,
            [EditorLineNumbers] = muted, [EditorCurrentLine] = hover
        };
        var meaning = dark
            ? new Dictionary<string, string>
            {
                [Error] = "#FF9D95", [FieldError] = "#FF9D95", [Warning] = "#F2C66D", [WarningSurface] = "#3D3319",
                [WarningBorder] = "#B58A2E", [Success] = "#85D49B", [NoteText] = "#F2C66D",
                [MarkError] = "#7A2E2E", [MarkNote] = "#5C4A17", [MarkRelated] = "#2A4B78", [MarkFix] = "#245C35",
                [FixSurface] = "#1F3327", [MatchOutline] = "#6CA8FF",
                [SyntaxFunction] = "#8CC4FF", [SyntaxReference] = "#F5B37A", [SyntaxDefinedName] = "#6FDCC6",
                [SyntaxLetName] = "#D9B8FF", [SyntaxString] = "#F0A79B", [SyntaxNumber] = "#B5DFA6",
                [SyntaxError] = "#FF9D95", [SyntaxPunctuation] = muted,
                [EditorBracketMatch] = "#2A4B78", [EditorBracketLone] = "#7A2E2E", [EditorStatusSurface] = "#4A2323"
            }
            : new Dictionary<string, string>
            {
                [Error] = "#A81E1E", [FieldError] = "#A81E1E", [Warning] = "#7D4B00", [WarningSurface] = "#FFF6DF",
                [WarningBorder] = "#D99A1E", [Success] = "#1A6B2F", [NoteText] = "#7D4B00",
                [MarkError] = "#FFCDCD", [MarkNote] = "#FFECB3", [MarkRelated] = "#CFE0FF", [MarkFix] = "#BDF0C6",
                [FixSurface] = "#EFF9F1", [MatchOutline] = "#1F6FEB",
                [SyntaxFunction] = "#0033B3", [SyntaxReference] = "#9A4D00", [SyntaxDefinedName] = "#006868",
                [SyntaxLetName] = "#7A3E9D", [SyntaxString] = "#A31515", [SyntaxNumber] = "#066B45",
                [SyntaxError] = "#B80000", [SyntaxPunctuation] = muted,
                [EditorBracketMatch] = "#C8DCF5", [EditorBracketLone] = "#F8C4C4", [EditorStatusSurface] = "#FDECEA"
            };
        foreach (var pair in meaning)
            c[pair.Key] = pair.Value;
        return new Palette(dark, c);
    }
}
