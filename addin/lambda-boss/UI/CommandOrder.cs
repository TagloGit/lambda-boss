using System.Globalization;

namespace LambdaBoss.UI;

/// <summary>
///     The order the popup's commands stand in before anything is typed (look and feel, #584): as
///     always, last used first, or most used first, with pinned ones above in the order they were
///     pinned. What typing finds never depends on it. Kept as plain text in the settings:
///     <c>Gather;State</c> for pins, and in a file of its own
///     (<see cref="CommandUse" />) <c>Gather=12;State=3</c> for use, the latest first.
/// </summary>
internal static class CommandOrder
{
    public const string AsListed = "listed";
    public const string Recent = "recent";
    public const string MostUsed = "used";
    public const string ImportsLast = "imports-last";

    public static readonly IReadOnlyList<(string Id, string Label)> Choices = new[]
    {
        (AsListed, "Always the same"), (ImportsLast, "The same, imports last"), (Recent, "Last used first"), (MostUsed, "Most used first")
    };

    public static IReadOnlyList<SlashCommand> Arrange(
        IReadOnlyList<SlashCommand> commands, string order, string pinned, string use)
    {
        var pins = Names(pinned);
        var used = Uses(use);
        int Place(string name)
        {
            var at = used.FindIndex(u => u.Name == name);
            return at < 0 ? int.MaxValue : order == MostUsed ? -used[at].Times : at;
        }

        return commands
            .Select((c, i) => (Command: c with { IsPinned = pins.Contains(c.Name), AltKey = Theming.Ui.AltKey(i) }, Index: i))
            .OrderBy(x => x.Command.IsPinned ? pins.IndexOf(x.Command.Name) : int.MaxValue)
            .ThenBy(x => order == ImportsLast && x.Command.Name is PopupCommands.ImportAllBare or PopupCommands.ImportAllPrefixed ? 1 : 0)
            .ThenBy(x => order is Recent or MostUsed ? Place(x.Command.Name) : 0)
            .ThenBy(x => x.Index)
            .Select(x => x.Command)
            .ToList();
    }

    public static IReadOnlyList<SlashCommand> MarkPins(IReadOnlyList<SlashCommand> commands, string pinned)
    {
        var pins = Names(pinned);
        return commands.Select((c, i) => c with { IsPinned = pins.Contains(c.Name), AltKey = Theming.Ui.AltKey(i) }).ToList();
    }

    /// <summary>The pins with <paramref name="name" /> added last, or taken off.</summary>
    public static string TogglePin(string pinned, string name)
    {
        var pins = Names(pinned);
        if (!pins.Remove(name))
            pins.Add(name);
        return string.Join(";", pins);
    }

    public static string Used(string use, string name)
    {
        var used = Uses(use);
        var times = used.Find(u => u.Name == name).Times;
        used.RemoveAll(u => u.Name == name);
        used.Insert(0, (name, Math.Min(times, 999_999) + 1));
        return string.Join(";", used.Select(u => u.Name + "=" + u.Times.ToString(CultureInfo.InvariantCulture)));
    }

    private static List<string> Names(string text) =>
        text.Split(';').Select(n => n.Trim()).Where(n => n.Length > 0).Distinct().ToList();

    private static List<(string Name, int Times)> Uses(string text) =>
        Names(text).Select(n => n.Split('='))
            .Where(p => p.Length == 2 && int.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out _))
            .Select(p => (p[0], int.Parse(p[1], CultureInfo.InvariantCulture))).ToList();
}
