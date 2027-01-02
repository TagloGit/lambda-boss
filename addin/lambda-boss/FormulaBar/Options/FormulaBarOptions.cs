using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using LambdaBoss.Common;

namespace LambdaBoss.FormulaBar.Options;

/// <summary>One choice of an option: the id settings.json stores (never rename it) and its label.</summary>
internal sealed record BarChoice(string Id, string Label)
{
    /// <summary>The theme's drop-down shows its chosen item as plain text.</summary>
    public override string ToString() => Label;
}

/// <summary>
///     One switchable choice about how the formula bar behaves, with its value in each preset. The
///     options window is built from this list, so an option added here shows up there by itself.
/// </summary>
internal sealed record BarOption(
    string Id,
    string Group,
    string Title,
    string Help,
    BarChoice[] Choices,
    string Minimal,
    string Standard,
    string Everything)
{
    /// <summary>Only read when an edit starts, so a change mid-edit waits for the next one.</summary>
    public bool NextEdit { get; init; }

    /// <summary>Declared, but nothing reads it yet: the options window shows it greyed.</summary>
    public bool NotYet { get; init; }

    public bool IsSwitch => Choices.Length == 2 && Accepts("on") && Accepts("off");

    public string LabelOf(string value) => Choices.First(c => c.Id == value).Label;

    /// <summary>The line under the title in the options window.</summary>
    public string Note(bool editing)
    {
        var when = NotYet ? "Not in this build yet." : NextEdit && editing ? "A change counts from the next edit." : "";
        return Help.Length == 0 ? when : when.Length == 0 ? Help : $"{Help} {when}";
    }

    public string DefaultIn(string preset) => preset switch
    {
        BarPresets.Minimal => Minimal,
        BarPresets.Everything => Everything,
        _ => Standard
    };

    public bool Accepts(string? value) => value is not null && Choices.Any(c => c.Id == value);
}

internal static class BarPresets
{
    /// <summary>Excel's own bar with colours: nothing appears unless asked for.</summary>
    public const string Minimal = "minimal";

    public const string Standard = "standard";
    public const string Everything = "everything";

    public static readonly BarChoice[] All =
    {
        new(Minimal, "Minimal"), new(Standard, "Standard"), new(Everything, "Everything")
    };
}

/// <summary>What settings.json keeps: the preset, and only the options changed from it.</summary>
public sealed class FormulaBarSettings
{
    public string Preset { get; set; } = BarPresets.Standard;

    public Dictionary<string, string> Changed { get; set; } = new();
}

/// <summary>
///     Reads the section whatever its shape, keeping only the text values, so one odd value typed in
///     the file can't make the whole settings file unreadable and reset the rest.
/// </summary>
internal sealed class FormulaBarSettingsConverter : JsonConverter<FormulaBarSettings>
{
    public override FormulaBarSettings Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var result = new FormulaBarSettings();
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            return result;
        foreach (var part in document.RootElement.EnumerateObject())
        {
            if (part.Name == nameof(FormulaBarSettings.Preset) && part.Value.ValueKind == JsonValueKind.String)
                result.Preset = part.Value.GetString()!;
            else if (part.Name == nameof(FormulaBarSettings.Changed) && part.Value.ValueKind == JsonValueKind.Object)
                foreach (var option in part.Value.EnumerateObject())
                    if (option.Value.ValueKind == JsonValueKind.String)
                        result.Changed[option.Name] = option.Value.GetString()!;
        }

        return result;
    }

    public override void Write(Utf8JsonWriter writer, FormulaBarSettings value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString(nameof(FormulaBarSettings.Preset), value.Preset);
        writer.WriteStartObject(nameof(FormulaBarSettings.Changed));
        foreach (var option in value.Changed)
            writer.WriteString(option.Key, option.Value);
        writer.WriteEndObject();
        writer.WriteEndObject();
    }
}

/// <summary>
///     The formula bar's options (spec 0023): a preset, plus the options changed from it. Read at
///     each use, so a change applies at once; <see cref="Changed"/> tells what must redraw. Any thread
///     may read. An unknown id or value in the file counts as not set.
/// </summary>
internal static class FormulaBarOptions
{
    private const string On = "on";
    private const string Off = "off";

    private static readonly BarChoice[] OnOff = { new(Off, "Off"), new(On, "On") };

    private static BarOption Switch(string id, string group, string title, string help, bool minimal, bool standard,
        bool everything) =>
        new(id, group, title, help, OnOff, minimal ? On : Off, standard ? On : Off, everything ? On : Off);

    private static BarOption Pick(string id, string group, string title, string help, string minimal, string standard,
        string everything, params (string Id, string Label)[] choices) =>
        new(id, group, title, help, choices.Select(c => new BarChoice(c.Id, c.Label)).ToArray(), minimal, standard, everything);

    // ---- editing
    public static readonly BarOption OpenWith = Pick("open-with", "Editing", "What opens the editor",
        "Anything else typed on the sheet stays Excel's own.", "f2-equals", "f2-equals", "f2-equals",
        ("f2-equals", "F2 and ="), ("f2", "F2 only"), ("click", "Only a click on it")) with { NextEdit = true };

    public static readonly BarOption ShowFor = Pick("show-for", "Editing", "Cells it covers",
        "Numbers, text and dates are edited in Excel's own bar unless this says all.", "formulas", "formulas", "formulas",
        ("formulas", "Formulas"), ("all", "All cells")) with { NextEdit = true };

    public static readonly BarOption Place = Pick("place", "Editing", "Where you edit",
        "Over the formula bar, or over the cell itself.", "bar", "bar", "bar",
        ("bar", "In the bar"), ("cell", "At the cell"), ("floating", "Floating window"));

    public static readonly BarOption Commit = Pick("commit", "Editing", "How Enter writes the cell",
        "Through Excel's own edit: Ctrl+Z works as always. Directly: one step of our own undo, and Excel's earlier undo list is lost.",
        "excel", "excel", "excel", ("excel", "Through Excel's edit"), ("direct", "Directly"));

    public static readonly BarOption Arrows = Pick("arrows", "Editing", "Arrow keys after =",
        "Excel's way: they point at cells until F2 is pressed. Or they always move the caret.", "excel", "excel", "excel",
        ("excel", "Point at cells, F2 switches"), ("caret", "Move the caret")) with { NotYet = true };

    public static readonly BarOption Tab = Pick("tab", "Editing", "Tab with no list open", "", "excel", "excel", "excel",
        ("excel", "Enter and move right"), ("spaces", "Two spaces"));

    public static readonly BarOption CtrlEnter = Pick("ctrl-enter", "Editing", "Ctrl+Enter",
        "Alt+Enter is always a new line.", "excel", "excel", "excel",
        ("excel", "Enter in the whole selection"), ("newline", "New line"));

    public static readonly BarOption AutoBrackets = Switch("auto-brackets", "Editing", "Close brackets as you type",
        "Typing ( adds ); typing ) steps over it. Enter closes open brackets either way.", false, false, true);

    public static readonly BarOption FormatOnEdit = Switch("format-on-edit", "Editing", "Lay out long formulas when you edit",
        "One LET name per line. Ctrl+Shift+F does it on demand.", false, false, false) with { NextEdit = true };

    public static readonly BarOption Chaining = Switch("chaining", "Editing", "Dot chaining",
        "A1:A9.UNIQUE.SORT is written as SORT(UNIQUE(A1:A9)).", false, false, true);

    // ---- help while typing
    public static readonly BarOption Autocomplete = Pick("autocomplete", "Help while typing", "Autocomplete list opens",
        "Ctrl+Space opens it in every setting but Off.", "instant", "instant", "instant",
        ("instant", "At once"), ("pause", "After a short pause"), ("key", "Only on Ctrl+Space"), ("off", "Off"));

    public static readonly BarOption Accept = Pick("accept", "Help while typing", "What accepts from the list",
        "With Tab and Enter, Enter accepts when the word isn't finished, or after you pick with the arrows.", "tab", "tab-pick", "tab-enter",
        ("tab", "Tab"), ("tab-pick", "Tab, or Enter on an item picked with the arrows"), ("tab-enter", "Tab and Enter"));

    public static readonly BarOption Hints = Pick("hints", "Help while typing", "Argument hints", "", "tip", "tip", "both",
        ("tip", "A tip under the line"), ("ghost", "Grey names in the text"), ("both", "Both"), (Off, "Off"));

    public static readonly BarOption Problems = Pick("problems", "Help while typing", "Missing or extra arguments",
        "Marked in red in the text.", Off, "pause", "live",
        (Off, "Off"), ("pause", "After a pause"), ("live", "As you type"));

    public static readonly BarOption GridColours = Switch("grid-colours", "Help while typing", "Colour the cells a formula uses",
        "Coloured outlines on the sheet while editing, as Excel does.", true, true, true) with { NotYet = true };

    // ---- results
    public static readonly BarOption F9 = Pick("f9", "Results", "F9",
        "On the selected text, or the call at the caret.", "replace", "show", "show",
        ("show", "Shows the value"), ("replace", "Puts the value in the text, as Excel does"));

    public static readonly BarOption AutoResults = Pick("auto-results", "Results", "Values without asking", "", Off, Off, "paren",
        (Off, "Off"), ("paren", "On typing )"), ("caret", "For the call at the caret, after a pause"));

    public static readonly BarOption ResultsPlace = Pick("results-place", "Results", "Where values appear", "", "line", "near", "card",
        ("card", "Cards under the text"), ("near", "Small card at the caret"), ("side", "Panel at the side"), ("line", "One status line"));

    public static readonly BarOption EvalUndo = Pick("eval-undo", "Results", "When a value would cost Excel's undo list",
        "Most values don't touch undo. A long formula goes through a hidden sheet, and then Ctrl+Z can't undo anything done before it. Values that come by themselves never do this.", "ask", "ask", "ask",
        ("ask", "Ask: F9 goes ahead"), ("always", "Go ahead: the undo list is lost"), ("never", "Don't"));

    public static readonly BarOption Steppers = Switch("steppers", "Results", "Step controls on REDUCE, SCAN, MAP",
        "Alt+Left and Alt+Right step. Ctrl+Shift+G opens the debugger in every setting.", false, false, true);

    // ---- looks
    public static readonly BarOption Look = Pick("look", "Looks", "Colours and fonts",
        "From the look chosen for Lambda Boss, when its Labs switch is on. Its text size counts on top of the one below.",
        "lambda-boss", "lambda-boss", "lambda-boss",
        ("lambda-boss", "As the rest of Lambda Boss"), ("excel", "Excel's white"));

    public static readonly BarOption FontSize = Pick("font-size", "Looks", "Text size", "", "11", "11", "11",
        ("9", "9"), ("10", "10"), ("11", "11"), ("12", "12"), ("14", "14"), ("16", "16"), ("18", "18"));

    public static readonly BarOption Wrap = Switch("wrap", "Looks", "Wrap long lines",
        "Off: a long line runs out of view to the right.", true, true, true);

    public static readonly BarOption SyntaxColours = Switch("syntax-colours", "Looks", "Colour functions, names and text", "",
        true, true, true);

    public static readonly BarOption LineNumbers = Pick("line-numbers", "Looks", "Line numbers", "", Off, "multi", On,
        (Off, "Off"), ("multi", "With more than one line"), (On, "Always"));

    public static readonly BarOption CurrentLine = Switch("current-line", "Looks", "Shade the current line", "", false, false, true);

    public static readonly BarOption Minimap = Switch("minimap", "Looks", "Map of a long formula", "", false, false, true);

    /// <summary>Every option, in the order the options window shows them.</summary>
    public static readonly IReadOnlyList<BarOption> All = new[]
    {
        OpenWith, ShowFor, Place, Commit, Arrows, Tab, CtrlEnter, AutoBrackets, FormatOnEdit, Chaining,
        Autocomplete, Accept, Hints, Problems, GridColours,
        F9, AutoResults, ResultsPlace, EvalUndo, Steppers,
        Look, FontSize, Wrap, SyntaxColours, LineNumbers, CurrentLine, Minimap
    };

    /// <summary>An option or the preset changed. Raised on the thread that changed it.</summary>
    public static event Action? Changed;

    public static string Preset
    {
        get
        {
            var preset = Settings.Current.FormulaBar?.Preset;
            return BarPresets.All.Any(p => p.Id == preset) ? preset! : BarPresets.Standard;
        }
    }

    /// <summary>The option's value now: what the user chose, else the preset's.</summary>
    public static string Get(BarOption option) =>
        Settings.Current.FormulaBar?.Changed is { } changed && changed.TryGetValue(option.Id, out var value) && option.Accepts(value)
            ? value
            : option.DefaultIn(Preset);

    public static bool Is(BarOption option, string choice) => Get(option) == choice;

    public static bool IsOn(BarOption option) => Get(option) == On;

    /// <summary>The option differs from its preset.</summary>
    public static bool IsChanged(BarOption option) => Get(option) != option.DefaultIn(Preset);

    /// <summary>Where the options are kept; the tests have their own.</summary>
    internal static string FilePath { get; set; } = Settings.FilePath;

    /// <summary>The last change couldn't be saved: it counts until Excel closes.</summary>
    public static bool SessionOnly { get; private set; }

    /// <summary>Sets one option and saves. A value the option doesn't have is ignored.</summary>
    public static void Set(BarOption option, string value)
    {
        if (!option.Accepts(value) || Get(option) == value)
            return;
        Store(now =>
        {
            var preset = BarPresets.All.Any(p => p.Id == now.Preset) ? now.Preset : BarPresets.Standard;
            // A new dictionary each time: another thread may be reading the old one.
            var changed = new Dictionary<string, string>(now.Changed);
            if (value == option.DefaultIn(preset))
                changed.Remove(option.Id);
            else
                changed[option.Id] = value;
            return new FormulaBarSettings { Preset = preset, Changed = changed };
        });
    }

    /// <summary>Switches preset, dropping the options changed by hand.</summary>
    public static void UsePreset(string preset)
    {
        if (BarPresets.All.Any(p => p.Id == preset))
            Store(_ => new FormulaBarSettings { Preset = preset });
    }

    /// <summary>
    ///     Makes the change to what the file says now, which another Excel may have saved; or to this
    ///     session's options, when those never reached the file.
    /// </summary>
    private static void Store(Func<FormulaBarSettings, FormulaBarSettings> change)
    {
        var ours = Settings.Current.FormulaBar ?? new FormulaBarSettings();
        FormulaBarSettings? result = null;
        var saved = SettingsFile.Change(FilePath, root =>
        {
            var inFile = root[nameof(Settings.FormulaBar)] is { } section ? section.Deserialize<FormulaBarSettings>(Json) : null;
            result = change(SessionOnly || inFile is null ? ours : inFile);
            root[nameof(Settings.FormulaBar)] = JsonSerializer.SerializeToNode(result, Json);
        });
        result = saved ? result! : change(ours);
        SessionOnly = !saved;
        Settings.Current.FormulaBar = result;
        Logger.Info($"FormulaBar: options now {result.Preset}" + string.Concat(result.Changed.Select(c => $", {c.Key}={c.Value}"))
                    + (saved ? "" : " (not saved)"));
        Changed?.Invoke();
    }

    private static readonly JsonSerializerOptions Json = new() { Converters = { new FormulaBarSettingsConverter() } };

    /// <summary>Takes the formula bar out of the Labs switches that are on. False when the file couldn't be changed.</summary>
    public static bool TurnOff()
    {
        var saved = SettingsFile.Change(FilePath, root =>
        {
            if (root[nameof(Settings.LabsSwitchesOn)] is not JsonArray on)
                return;
            foreach (var id in on.Where(n => string.Equals(n?.ToString(), Labs.FormulaBar.Id, StringComparison.OrdinalIgnoreCase)).ToList())
                on.Remove(id);
        });
        Settings.Current.LabsSwitchesOn = new HashSet<string>(
            Settings.Current.LabsSwitchesOn.Where(id => !string.Equals(id, Labs.FormulaBar.Id, StringComparison.OrdinalIgnoreCase)),
            StringComparer.OrdinalIgnoreCase);
        return saved;
    }
}
