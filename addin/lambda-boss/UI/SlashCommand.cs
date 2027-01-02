namespace LambdaBoss.UI;

/// <summary>
///     A command in the popup's Commands mode, filtered by typing its name (a leading "/" is optional).
///     <c>Keys</c> is the shortcut that runs it without the popup, when it has one.
/// </summary>
internal sealed record SlashCommand(string Name, string Description, Action Invoke, Func<bool>? IsAvailable = null, string Keys = "")
{
    /// <summary>Kept at the top of the list (look and feel).</summary>
    public bool IsPinned { get; init; }

    /// <summary>Not a command: it looks for what was typed among the LAMBDAs.</summary>
    public bool IsSearch { get; init; }

    /// <summary>Its number with Alt: the same wherever the list puts it. Empty for none.</summary>
    public string AltKey { get; init; } = "";
}
