namespace LambdaBoss.UI.Theming;

/// <summary>
///     The names every window asks the theme for, by role and never by colour. XAML uses them as
///     <c>{DynamicResource Lb.Text}</c>, code as <c>Theme.Brush(ThemeKeys.Text)</c>.
///     A new key needs a value in every palette; <c>ThemeTests</c> checks that.
/// </summary>
public static class ThemeKeys
{
    // ---- colours: surfaces, from the back to the front
    public const string Window = "Lb.Window";
    /// <summary>Lists and read-only blocks on the window.</summary>
    public const string Surface = "Lb.Surface";
    /// <summary>A text box on the window, and a boxed prompt.</summary>
    public const string Field = "Lb.Field";
    /// <summary>A text box on a <see cref="Surface" /> row or inside a <see cref="Field" /> panel.</summary>
    public const string FieldInset = "Lb.FieldInset";
    public const string Border = "Lb.Border";
    public const string FieldBorder = "Lb.FieldBorder";
    public const string FocusBorder = "Lb.FocusBorder";
    /// <summary>Behind text chosen in a box, drawn see-through.</summary>
    public const string TextSelection = "Lb.TextSelection";

    // ---- colours: text
    public const string Text = "Lb.Text";
    /// <summary>Descriptions, status lines, hints of keys.</summary>
    public const string Muted = "Lb.Muted";
    /// <summary>Separators, ellipses, footers.</summary>
    public const string Faint = "Lb.Faint";
    /// <summary>A row that is switched off.</summary>
    public const string Off = "Lb.Off";
    /// <summary>A section's heading.</summary>
    public const string Heading = "Lb.Heading";
    /// <summary>A name: a command, a LAMBDA, a LET variable.</summary>
    public const string Name = "Lb.Name";
    /// <summary>Counts, library labels, tags.</summary>
    public const string Info = "Lb.Info";
    /// <summary>Explanations and the role "step".</summary>
    public const string Hint = "Lb.Hint";

    // ---- colours: meaning
    public const string Error = "Lb.Error";
    /// <summary>An error on a field of a row: softer, as it may be mid-typing.</summary>
    public const string FieldError = "Lb.FieldError";
    public const string Warning = "Lb.Warning";
    public const string WarningSurface = "Lb.WarningSurface";
    public const string WarningBorder = "Lb.WarningBorder";
    public const string Success = "Lb.Success";
    /// <summary>A note that isn't a problem (Check Formula's "Note:").</summary>
    public const string NoteText = "Lb.NoteText";

    // ---- colours: actions
    public const string Accent = "Lb.Accent";
    public const string OnAccent = "Lb.OnAccent";
    public const string Badge = "Lb.Badge";
    public const string BadgeText = "Lb.BadgeText";
    /// <summary>A button that isn't the main one.</summary>
    public const string Button = "Lb.Button";
    public const string ButtonBorder = "Lb.ButtonBorder";
    /// <summary>The chosen row of a list, the row under the pointer, and the bar that marks the chosen one.</summary>
    public const string Selection = "Lb.Selection";
    public const string Hover = "Lb.Hover";
    public const string SelectionBar = "Lb.SelectionBar";
    public const string ScrollThumb = "Lb.ScrollThumb";
    /// <summary>A key cap in a hint.</summary>
    public const string KeyCap = "Lb.KeyCap";
    public const string KeyCapText = "Lb.KeyCapText";
    /// <summary>The frame of a borderless window.</summary>
    public const string Edge = "Lb.Edge";

    // ---- colours: marks behind formula text
    public const string MarkError = "Lb.Mark.Error";
    public const string MarkNote = "Lb.Mark.Note";
    public const string MarkRelated = "Lb.Mark.Related";
    public const string MarkFix = "Lb.Mark.Fix";
    public const string FixSurface = "Lb.FixSurface";
    public const string MatchOutline = "Lb.MatchOutline";

    // ---- colours: formula syntax and the formula bar's editor
    public const string SyntaxFunction = "Lb.Syntax.Function";
    public const string SyntaxReference = "Lb.Syntax.Reference";
    public const string SyntaxDefinedName = "Lb.Syntax.DefinedName";
    public const string SyntaxLetName = "Lb.Syntax.LetName";
    public const string SyntaxString = "Lb.Syntax.String";
    public const string SyntaxNumber = "Lb.Syntax.Number";
    public const string SyntaxError = "Lb.Syntax.Error";
    public const string SyntaxPunctuation = "Lb.Syntax.Punctuation";
    public const string EditorLineNumbers = "Lb.Editor.LineNumbers";
    public const string EditorCurrentLine = "Lb.Editor.CurrentLine";
    public const string EditorBracketMatch = "Lb.Editor.BracketMatch";
    public const string EditorBracketLone = "Lb.Editor.BracketLone";
    public const string EditorStatusSurface = "Lb.Editor.StatusSurface";

    /// <summary>Every colour key: a palette must give each one.</summary>
    public static readonly IReadOnlyList<string> Colours = new[]
    {
        Window, Surface, Field, FieldInset, Border, FieldBorder, FocusBorder, TextSelection,
        Text, Muted, Faint, Off, Heading, Name, Info, Hint,
        Error, FieldError, Warning, WarningSurface, WarningBorder, Success, NoteText,
        Accent, OnAccent, Badge, BadgeText, Button, ButtonBorder,
        Selection, Hover, SelectionBar, ScrollThumb, KeyCap, KeyCapText, Edge,
        MarkError, MarkNote, MarkRelated, MarkFix, FixSurface, MatchOutline,
        SyntaxFunction, SyntaxReference, SyntaxDefinedName, SyntaxLetName, SyntaxString, SyntaxNumber,
        SyntaxError, SyntaxPunctuation,
        EditorLineNumbers, EditorCurrentLine, EditorBracketMatch, EditorBracketLone, EditorStatusSurface
    };

    // ---- type (double, WPF units)
    public const string SizeTiny = "Lb.Size.Tiny";
    public const string SizeSmall = "Lb.Size.Small";
    public const string SizeNote = "Lb.Size.Note";
    public const string SizeBody = "Lb.Size.Body";
    public const string SizeInput = "Lb.Size.Input";
    public const string SizeTitle = "Lb.Size.Title";
    public const string SizeHeading = "Lb.Size.Heading";
    /// <summary>The popup's search box, and a dialog's own name box in the looks that lead with it.</summary>
    public const string SizeSearch = "Lb.Size.Search";
    /// <summary>The formula bar's text.</summary>
    public const string SizeEditor = "Lb.Size.Editor";
    /// <summary>Everything that isn't code (FontFamily), and the weights (FontWeight).</summary>
    public const string UiFont = "Lb.UiFont";
    /// <summary>The popup's rows: the code font in the classic look (FontFamily).</summary>
    public const string ListFont = "Lb.ListFont";
    /// <summary>Whether buttons show the key that presses them (Visibility).</summary>
    public const string ShowKeys = "Lb.ShowKeys";
    public const string WeightHeading = "Lb.Weight.Heading";
    public const string WeightName = "Lb.Weight.Name";
    /// <summary>The font for formulas, names and addresses.</summary>
    public const string CodeFont = "Lb.CodeFont";

    // ---- spacing (Thickness)
    public const string PadDialog = "Lb.Pad.Dialog";
    public const string PadPopup = "Lb.Pad.Popup";
    public const string PadField = "Lb.Pad.Field";
    /// <summary>A text box in a row.</summary>
    public const string PadFieldRow = "Lb.Pad.FieldRow";
    /// <summary>A text box in a dense row (Gather).</summary>
    public const string PadFieldTight = "Lb.Pad.FieldTight";
    public const string PadRow = "Lb.Pad.Row";
    /// <summary>A one-line row (commands, LAMBDAs).</summary>
    public const string PadRowLine = "Lb.Pad.RowLine";
    /// <summary>A row of a table with columns (Gather).</summary>
    public const string PadRowTable = "Lb.Pad.RowTable";
    public const string PadButton = "Lb.Pad.Button";
    public const string PadButtonInline = "Lb.Pad.ButtonInline";
    /// <summary>A heading that starts a section, and the one at the top of a window.</summary>
    public const string GapHeading = "Lb.Gap.Heading";
    public const string GapHeadingFirst = "Lb.Gap.HeadingFirst";
    /// <summary>Above a block that follows another block.</summary>
    public const string GapBlock = "Lb.Gap.Block";
    public const string GapBlockSmall = "Lb.Gap.BlockSmall";

    // ---- widths of table columns, which grow with the text (GridLength; WidthName is a double)
    public const string ColumnTick = "Lb.Column.Tick";
    public const string ColumnAddress = "Lb.Column.Address";
    public const string ColumnRole = "Lb.Column.Role";
    public const string ColumnName = "Lb.Column.Name";
    public const string ColumnCommand = "Lb.Column.Command";
    public const string WidthName = "Lb.Width.Name";
    public const string WidthDefault = "Lb.Width.Default";

    // ---- the line a focused text box gets (Thickness)
    public const string FocusLine = "Lb.FocusLine";

    // ---- corners (CornerRadius)
    public const string RadiusCard = "Lb.Radius.Card";
    public const string Radius = "Lb.Radius";
    public const string RadiusBadge = "Lb.Radius.Badge";
}
