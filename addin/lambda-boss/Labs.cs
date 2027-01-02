namespace LambdaBoss;

/// <summary>
///     One switchable Labs feature. Id is what the user's settings store, so never rename it.
/// </summary>
public sealed record LabsSwitch(string Id, string Title, string Description);

/// <summary>
///     New add-in features ship off by default behind a switch here, until Tim picks them.
///     To add one: declare it, list it in <see cref="All"/>, and guard the feature with
///     <see cref="IsOn"/>. The settings window shows every listed switch and saves its state.
///     Delete a switch (and its guard) once its feature ships to everyone, or is dropped.
/// </summary>
public static class Labs
{
    public static readonly LabsSwitch PopupChannelBadge = new(
        "popup-channel-badge",
        "Show library channel in the popup",
        "Adds the channel the library is read from to the popup's status bar.");

    /// <summary>
    ///     /State from any form of a state engine (spec 0015, #429). It replaced the four 0011
    ///     switches (state-let-to-lambda, state-scaffold, state-edit-lambda, state-edit), so it
    ///     also turns on the state-aware LET to LAMBDA and Edit Lambda's fold stepper.
    /// </summary>
    public static readonly LabsSwitch State = new(
        "state-any-form",
        "/State from any form",
        "/State on the active cell: add, rename or remove a state variable, and move the engine between REDUCE, SCAN, library folds and the unfolded LET step, inline or named. Also turns on state steps in LET to LAMBDA and Edit Lambda's k stepper on a fold.");

    public static readonly LabsSwitch CheckFormula = new(
        "check-formula",
        "Check Formula (Ctrl+Shift+C)",
        "Points at unmatched or misplaced brackets and unknown names in the active cell's formula, or in the formula being edited. Also a ribbon button. The key is the CheckFormulaShortcut setting in settings.json, read when Excel starts.");

    public static readonly LabsSwitch GatherNext = new(
        "gather-next",
        "Gather next",
        "Gather walks ranges over formula cells, names inputs and steps from the nearest label, and can save the gathered LET as a named LAMBDA from its own dialog (Lambda name box, Alt+Up/Down to reorder inputs, Alt+I to change a row's role: input, step, or the value it holds now, Alt+Right/Left to write the result to a cell further right and keep the start cell).");

    /// <summary>The example check (spec 0020, excel-esports#80).</summary>
    public static readonly LabsSwitch ExampleCheck = new(
        "example-check",
        "Example check on fills and spills",
        "When a formula is filled to several cells, or spills, flags a value left in from the worked example (a typed 0.09 that is the example row's threshold, the example's district \"A\", a number from the level's example text). Silent otherwise. How it shows is the Example check setting below. Read-only: Excel's undo is untouched.");

    /// <summary>The formula bar POC (spec 0023, #543): an editor over Excel's formula bar.</summary>
    public static readonly LabsSwitch FormulaBar = new(
        "formulabar",
        "Formula bar (POC)",
        "A proof of concept: an editor over Excel's formula bar that shows the active cell's formula, evaluates any part of it on a hidden sheet, and steps through folds. Rough by design: Tim keeps or prunes its features.");

    /// <summary>Names under the clock (spec 0022, lambda-boss#536).</summary>
    public static readonly LabsSwitch Names = new(
        "names",
        "Names: Ctrl+Shift+N, Ctrl+Shift+R, Ctrl+F3",
        "Ctrl+Shift+N names the selection the right way (a spill as =A1#, a Table column as =Table[Column], else the range with a warning when it stops short of its data), a name made in the Name Box on a spill's range becomes =A1#, Ctrl+Shift+R renames the name at hand (every formula following), Ctrl+F3 lists every name in place of Name Manager (Alt+N there opens it), and the popup's Names: undo reverses the add-in's last name change.");

    /// <summary>Several looks to choose from (#584). Off: the classic look, whatever the settings say.</summary>
    public static readonly LabsSwitch LookAndFeel = new(
        "look-and-feel",
        "Look and feel: choose how Lambda Boss looks",
        "Adds a Look section at the top of this window: five looks, light or dark, text size, spacing, code font and where windows open. Changes show at once. The popup also gets Next look, and Alt+1 to Alt+9 run its first nine rows. Off puts everything back as it was.");

    public static readonly IReadOnlyList<LabsSwitch> All =
        new[] { PopupChannelBadge, State, CheckFormula, GatherNext, ExampleCheck, FormulaBar, Names, LookAndFeel };

    public static bool IsOn(LabsSwitch labsSwitch) =>
        Settings.Current.LabsSwitchesOn.Contains(labsSwitch.Id);

    /// <summary>
    ///     The short name of a channel, as the ribbon, About box and popup show it.
    /// </summary>
    public static string ChannelLabel(LibraryChannel channel) =>
        channel == LibraryChannel.Labs
            ? $"Labs · {RepoConfig.LabsBranch}"
            : $"Stable · {RepoConfig.StableBranch}";
}
