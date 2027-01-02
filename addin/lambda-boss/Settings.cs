using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

using LambdaBoss.Common;

namespace LambdaBoss;

/// <summary>
///     Which branch of Lambda Boss's own library the add-in reads.
/// </summary>
public enum LibraryChannel
{
    Stable,
    Labs
}

/// <summary>
///     Saves the channel by name and reads anything unknown as Stable, so one bad value can't
///     reset the rest of the user's settings.
/// </summary>
internal sealed class LibraryChannelConverter : JsonConverter<LibraryChannel>
{
    public override LibraryChannel Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String
        && string.Equals(reader.GetString(), nameof(LibraryChannel.Labs), StringComparison.OrdinalIgnoreCase)
            ? LibraryChannel.Labs
            : LibraryChannel.Stable;

    public override void Write(Utf8JsonWriter writer, LibraryChannel value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}

/// <summary>
///     What the popup shows when it opens (spec 0017): its commands, or the library list as before.
/// </summary>
public enum PopupOpensOn
{
    Commands,
    Libraries
}

/// <summary>
///     Saves the choice by name and reads anything unknown as Commands, the default.
/// </summary>
internal sealed class PopupOpensOnConverter : JsonConverter<PopupOpensOn>
{
    public override PopupOpensOn Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String
        && string.Equals(reader.GetString(), nameof(PopupOpensOn.Libraries), StringComparison.OrdinalIgnoreCase)
            ? PopupOpensOn.Libraries
            : PopupOpensOn.Commands;

    public override void Write(Utf8JsonWriter writer, PopupOpensOn value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}

/// <summary>
///     Reads anything that isn't text as empty, which means the default: a slip in a hand-edited
///     look must not cost the user the rest of the settings.
/// </summary>
internal sealed class LooseTextConverter : JsonConverter<string>
{
    public override bool HandleNull => true;

    public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
            return reader.GetString() ?? "";
        reader.Skip();
        return "";
    }

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value ?? "");
}

/// <summary>Remembered windows (width, height, left, top); an entry that can't be a window is dropped.</summary>
internal sealed class WindowSizesConverter : JsonConverter<Dictionary<string, double[]>>
{
    public override bool HandleNull => true;

    public override Dictionary<string, double[]> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var sizes = new Dictionary<string, double[]>();
        using var json = JsonDocument.ParseValue(ref reader);
        if (json.RootElement.ValueKind != JsonValueKind.Object)
            return sizes;
        foreach (var entry in json.RootElement.EnumerateObject())
        {
            if (entry.Value.ValueKind != JsonValueKind.Array || entry.Value.GetArrayLength() != 4
                || entry.Value.EnumerateArray().Any(n => n.ValueKind != JsonValueKind.Number))
                continue;
            var v = entry.Value.EnumerateArray().Select(n => n.TryGetDouble(out var d) ? d : double.NaN).ToArray();
            if (v[0] is >= 200 and <= 10000 && v[1] is >= 100 and <= 10000 && Math.Abs(v[2]) <= 20000 && Math.Abs(v[3]) <= 20000)
                sizes[entry.Name] = v;
        }

        return sizes;
    }

    public override void Write(Utf8JsonWriter writer, Dictionary<string, double[]> value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        foreach (var entry in value)
        {
            writer.WriteStartArray(entry.Key);
            foreach (var n in entry.Value)
                writer.WriteNumberValue(n);
            writer.WriteEndArray();
        }

        writer.WriteEndObject();
    }
}

/// <summary>
///     Persists user settings to %APPDATA%\LambdaBoss\settings.json.
/// </summary>
public sealed class Settings
{
    private static readonly string SettingsDir =
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LambdaBoss");

    internal static readonly string SettingsPath =
        Path.Combine(SettingsDir, "settings.json");

    internal static string FilePath => SettingsPath;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new LibraryChannelConverter(), new PopupOpensOnConverter() }
    };

    private static Settings? _current;

    /// <summary>
    ///     Configured repository sources.
    /// </summary>
    public List<RepoConfig> Repos { get; set; } = new() { new RepoConfig { Url = RepoConfig.HomeRepoUrl } };

    /// <summary>
    ///     Configured local directory sources.
    /// </summary>
    public List<LocalSourceConfig> LocalSources { get; set; } = new();

    /// <summary>
    ///     The popup's Excel shortcut (OnKey format). Default: Ctrl+Shift+J. It was Ctrl+Shift+L until
    ///     spec 0017; Tim's competition macros use K and L, so a user still on <c>^+L</c> moves once.
    /// </summary>
    public string KeyboardShortcut { get; set; } = DefaultPopupShortcut;

    public const string DefaultPopupShortcut = "^+J";
    internal const string OldPopupShortcut = "^+L";

    /// <summary>
    ///     Set once the one-time move off <c>^+L</c> has run, so a user who chooses <c>^+L</c> again keeps it.
    ///     A settings file written before spec 0017 has no value here, so it reads as false and moves.
    /// </summary>
    public bool PopupShortcutMoved { get; set; }

    /// <summary>
    ///     Check Formula's shortcut (OnKey format), in a cell and while editing. Default: Ctrl+Shift+C.
    /// </summary>
    public string CheckFormulaShortcut { get; set; } = DefaultCheckFormulaShortcut;

    public const string DefaultCheckFormulaShortcut = "^+C";

    /// <summary>Names (spec 0022, Labs): name the selection. OnKey format; default Ctrl+Shift+N.</summary>
    public string NameSelectionShortcut { get; set; } = DefaultNameSelectionShortcut;

    public const string DefaultNameSelectionShortcut = "^+N";

    /// <summary>Names (spec 0022, Labs): rename the name at hand. OnKey format; default Ctrl+Shift+R.</summary>
    public string RenameShortcut { get; set; } = DefaultRenameShortcut;

    public const string DefaultRenameShortcut = "^+R";

    /// <summary>Names (spec 0022, Labs): the Names window. OnKey format; default Ctrl+F3 (native Name Manager's key).</summary>
    public string NamesWindowShortcut { get; set; } = DefaultNamesWindowShortcut;

    public const string DefaultNamesWindowShortcut = "^{F3}";

    /// <summary>
    ///     Names (spec 0022, Labs): the Name Box guard, which turns a Name Box name made on a spill's
    ///     range into <c>=A1#</c>. On by default while the <c>names</c> switch is on.
    /// </summary>
    public bool NameBoxGuard { get; set; } = true;

    /// <summary>
    ///     What the popup opens on (spec 0017). Commands by default; Libraries is the old behaviour.
    /// </summary>
    public PopupOpensOn PopupOpensOn { get; set; } = PopupOpensOn.Commands;

    /// <summary>
    ///     How long cached library data remains valid, in minutes. 0 = no expiry.
    /// </summary>
    public int CacheTtlMinutes { get; set; } = 60;

    /// <summary>
    ///     <see cref="CacheTtlMinutes"/> as a TimeSpan, or null when expiry is disabled (0 or negative).
    /// </summary>
    [JsonIgnore]
    public TimeSpan? CacheTtl => CacheTtlMinutes > 0 ? TimeSpan.FromMinutes(CacheTtlMinutes) : null;

    /// <summary>
    ///     Which branch of Lambda Boss's own library to read: Stable (main) or Labs (develop).
    /// </summary>
    public LibraryChannel LibraryChannel { get; set; } = LibraryChannel.Stable;

    /// <summary>
    ///     Labs switches that are on, by switch id. See <see cref="Labs"/>.
    /// </summary>
    public HashSet<string> LabsSwitchesOn { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    ///     Argument hints for library LAMBDAs (spec 0013). On by default; the settings window
    ///     turns them off. A settings file written before the hints left Labs has no value here,
    ///     so it reads as on.
    /// </summary>
    public bool ArgumentHints { get; set; } = true;

    /// <summary>
    ///     The LAMBDA skeleton (spec 0021): the popup's key, pressed while editing a formula with the
    ///     caret on a LAMBDA argument of a library function, types <c>LAMBDA(p1, p2, …, )</c> there.
    ///     On by default; read at each press. A settings file written before it has no value here,
    ///     so it reads as on.
    /// </summary>
    public bool LambdaSkeleton { get; set; } = true;

    /// <summary>
    ///     How the example check (spec 0020, Labs) shows a finding: "status" (status bar and a drawn
    ///     outline), "toast" (a panel beside the cells that doesn't take focus; the default) or
    ///     "prompt" (a window that takes focus until Enter or Esc).
    /// </summary>
    public string ExampleCheckMode { get; set; } = "toast";

    /// <summary>
    ///     The formula bar (spec 0023, Labs switch <c>formulabar</c>): its preset and the options changed
    ///     from it. Read through <see cref="FormulaBar.Options.FormulaBarOptions"/>.
    /// </summary>
    [JsonConverter(typeof(FormulaBar.Options.FormulaBarSettingsConverter))]
    public FormulaBar.Options.FormulaBarSettings? FormulaBar { get; set; } = new();

    /// <summary>
    ///     Look and feel (Labs, #584), each by name; an unknown name reads as the default. Used only
    ///     while the <c>look-and-feel</c> switch is on. See <c>UI/Theme/LookOptions.cs</c>.
    /// </summary>
    [JsonConverter(typeof(LooseTextConverter))]
    public string Look { get; set; } = "classic";

    /// <summary>"own" (where the look puts it), "below" (always under the list, in a narrower window) or "formula" (none: names are edited in the formula).</summary>
    [JsonConverter(typeof(LooseTextConverter))]
    public string FormulaPreview { get; set; } = "own";

    /// <summary>What a gathered input shows beside its name: "value" (what the cell holds) or "reference".</summary>
    [JsonConverter(typeof(LooseTextConverter))]
    public string InputRows { get; set; } = "value";

    /// <summary>Enter after a variable's name in State: "save" or "next" (to the next one; Enter on the empty row saves).</summary>
    [JsonConverter(typeof(LooseTextConverter))]
    public string StateEnter { get; set; } = "save";

    /// <summary>Enter in Check Formula when it offers one fix: "close" or "fix" (use it). Tab, Enter uses it either way.</summary>
    [JsonConverter(typeof(LooseTextConverter))]
    public string CheckEnter { get; set; } = "close";

    /// <summary>The prefix offered when loading a library: "own" (the library's), "none" or "last" (none if the last one was loaded without).</summary>
    [JsonConverter(typeof(LooseTextConverter))]
    public string LoadPrefix { get; set; } = "own";

    /// <summary>The last library was loaded without a prefix.</summary>
    public bool LastLoadBare { get; set; }

    /// <summary>The Settings window: "tabs" or "page" (everything on one page).</summary>
    [JsonConverter(typeof(LooseTextConverter))]
    public string SettingsShows { get; set; } = "tabs";

    /// <summary>The popup's commands before typing: "listed" (always the same), "recent" or "used" (most used first).</summary>
    [JsonConverter(typeof(LooseTextConverter))]
    public string CommandOrder { get; set; } = "listed";

    /// <summary>Commands kept at the top of the popup: see <c>UI/CommandOrder.cs</c>.</summary>
    [JsonConverter(typeof(LooseTextConverter))]
    public string PinnedCommands { get; set; } = "";

    /// <summary>"own" (as the look was designed), "light", "dark" or "windows" (follow Windows).</summary>
    [JsonConverter(typeof(LooseTextConverter))]
    public string LookColours { get; set; } = "own";

    /// <summary>"small", "normal", "large" or "larger".</summary>
    [JsonConverter(typeof(LooseTextConverter))]
    public string TextSize { get; set; } = "normal";

    /// <summary>"compact", "normal" or "roomy".</summary>
    [JsonConverter(typeof(LooseTextConverter))]
    public string Density { get; set; } = "normal";

    /// <summary>The font for formulas and names; empty is Consolas.</summary>
    [JsonConverter(typeof(LooseTextConverter))]
    public string CodeFont { get; set; } = "";

    /// <summary>Where windows open: "own" (the look's place), "centre", "cell", "right" or "left" (where it was left).</summary>
    [JsonConverter(typeof(LooseTextConverter))]
    public string WindowPlace { get; set; } = "own";

    /// <summary>
    ///     The size a window was last dragged to, and where it stood from Excel's corner, by look and
    ///     window: width, height (WPF units), then left, top (pixels).
    /// </summary>
    [JsonConverter(typeof(WindowSizesConverter))]
    public Dictionary<string, double[]> Windows { get; set; } = new();

    /// <summary>
    ///     Returns the current settings instance, loading from disk on first access.
    /// </summary>
    public static Settings Current => _current ??= Load();

    /// <summary>
    ///     Loads settings from disk. Returns defaults if the file doesn't exist or is invalid.
    /// </summary>
    public static Settings Load(string? path = null)
    {
        var filePath = path ?? SettingsPath;

        try
        {
            if (!File.Exists(filePath))
                return Fresh();

            var json = File.ReadAllText(filePath);
            var settings = JsonSerializer.Deserialize<Settings>(json, JsonOptions);

            if (settings == null)
                return Fresh();
            settings._asRead = settings.Parts();

            if (MovePopupShortcut(settings))
                settings.Save(filePath);

            // The four 0011 state switches became one (spec 0015): whoever had any keeps the feature.
            var legacy = new[] { "state-let-to-lambda", "state-scaffold", "state-edit-lambda", "state-edit" };
            if (settings.LabsSwitchesOn.RemoveWhere(id => legacy.Contains(id, StringComparer.OrdinalIgnoreCase)) > 0)
            {
                settings.LabsSwitchesOn.Add("state-any-form");
                settings.Save(filePath);
            }

            // Ensure there's always at least the default repo
            if (settings.Repos.Count == 0)
                settings.Repos.Add(new RepoConfig { Url = RepoConfig.HomeRepoUrl });

            return settings;
        }
        catch (Exception ex)
        {
            Logger.Error("Settings.Load", ex);
            // Only what is changed from here is ever written over a file that couldn't be read.
            var settings = new Settings();
            settings._asRead = settings.Parts();
            return settings;
        }
    }

    private static Settings Fresh()
    {
        var settings = new Settings { PopupShortcutMoved = true };
        settings._asRead = settings.Parts();
        return settings;
    }

    /// <summary>
    ///     The one-time move of the popup's shortcut off Ctrl+Shift+L (spec 0017). True when the
    ///     settings changed and need saving.
    /// </summary>
    internal static bool MovePopupShortcut(Settings settings)
    {
        if (settings.PopupShortcutMoved)
            return false;

        if (string.Equals(settings.KeyboardShortcut?.Trim(), OldPopupShortcut, StringComparison.OrdinalIgnoreCase))
            settings.KeyboardShortcut = DefaultPopupShortcut;
        settings.PopupShortcutMoved = true;
        return true;
    }

    // Each setting's text when it was last read or saved here; null when it came from no file.
    private Dictionary<string, string>? _asRead;

    private JsonObject AsJson() => (JsonObject)JsonSerializer.SerializeToNode(this, JsonOptions)!;

    private Dictionary<string, string> Parts() =>
        AsJson().ToDictionary(p => p.Key, p => p.Value?.ToJsonString() ?? "null");

    // Fetching a library notes the time in its repo: that alone is no change to the list of repos.
    private static string Compared(string part) => FetchTime.Replace(part, "");

    private static readonly Regex FetchTime = new(@",?""LastFetched"":(null|""[^""]*"")", RegexOptions.CultureInvariant);

    /// <summary>
    ///     Saves to disk what has changed since these settings were read or last saved. The rest of the
    ///     file stays as it is: another Excel may have saved since, and a newer version may have
    ///     settings this one doesn't know. False when the file couldn't be written: what has changed
    ///     goes with the next save.
    /// </summary>
    public bool Save(string? path = null)
    {
        var filePath = path ?? SettingsPath;
        string? temporary = null;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);

            var exists = File.Exists(filePath);
            var file = exists ? ReadForSave(filePath) : null;
            var mine = AsJson();
            var parts = Parts();
            foreach (var part in parts)
                if (file != null && (_asRead == null || !_asRead.TryGetValue(part.Key, out var was) || Compared(was) != Compared(part.Value)))
                    file[part.Key] = JsonNode.Parse(part.Value);

            // The fetch times go to the repos that are in the file, whoever put them there.
            foreach (var repo in Repos.Where(r => r.LastFetched != null))
                if ((file?[nameof(Repos)] as JsonArray)?.OfType<JsonObject>()
                    .FirstOrDefault(r => r[nameof(RepoConfig.Url)]?.ToString() == repo.Url) is { } saved)
                    saved[nameof(RepoConfig.LastFetched)] = JsonSerializer.SerializeToNode(repo.LastFetched, JsonOptions);

            // Swapped in whole, so that no other Excel reads half a file.
            temporary = $"{filePath}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(temporary, (file ?? mine).ToJsonString(JsonOptions));
            if (exists)
                File.Replace(temporary, filePath, null, ignoreMetadataErrors: true);
            else
                File.Move(temporary, filePath);
            _asRead = parts;
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error("Settings.Save", ex);
            try
            {
                // A swap that failed half way can have taken the old file away: then this is the only one.
                if (temporary != null && File.Exists(temporary))
                {
                    if (File.Exists(filePath))
                        File.Delete(temporary);
                    else
                        File.Move(temporary, filePath);
                }
            }
            catch (Exception)
            {
                // Left behind, it does no harm.
            }

            return false;
        }
    }

    /// <summary>
    ///     Reads the file again before one setting is changed, for a setting that holds several choices:
    ///     <see cref="Save" /> writes it whole, and would put back what another Excel has changed in it. From
    ///     here that setting counts as read now, so take its value from the result. Null when there is no
    ///     readable file.
    /// </summary>
    internal Settings? ReadAgain(string setting, string? path = null)
    {
        try
        {
            var filePath = path ?? SettingsPath;
            if (!File.Exists(filePath) || JsonSerializer.Deserialize<Settings>(File.ReadAllText(filePath), JsonOptions) is not { } now)
                return null;
            if (_asRead != null)
                _asRead[setting] = now.Parts()[setting];
            return now;
        }
        catch (Exception ex)
        {
            Logger.Error("Settings.ReadAgain", ex);
            return null;
        }
    }

    /// <summary>
    ///     The file's settings, or null when it can't be read as settings: a copy of it is kept beside it
    ///     then. A file that can't be opened throws, and isn't written over.
    /// </summary>
    private static JsonObject? ReadForSave(string filePath)
    {
        var text = File.ReadAllText(filePath);
        try
        {
            if (JsonSerializer.Deserialize<Settings>(text, JsonOptions) is { Repos: not null, LocalSources: not null, LabsSwitchesOn: not null }
                && JsonNode.Parse(text) is JsonObject file)
            {
                // Looking one up is what finds a setting that is there twice: it throws.
                _ = file.ContainsKey(nameof(Repos));
                return file;
            }
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            // Kept below.
        }

        if (text.Trim().Length > 0)
            File.Copy(filePath, filePath + ".unreadable", overwrite: true);
        return null;
    }

    /// <summary>
    ///     Returns only the enabled repos, each pointed at the branch the library channel selects.
    ///     Lambda Boss's own repo follows the channel; other repos stay on main.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<RepoConfig> EnabledRepos =>
        Repos.Where(r => r.Enabled)
            .Select(r => r.OnBranch(r.IsHomeRepo && LibraryChannel == LibraryChannel.Labs
                ? RepoConfig.LabsBranch
                : RepoConfig.StableBranch))
            .ToList();

    /// <summary>
    ///     Returns only the enabled local sources.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<LocalSourceConfig> EnabledLocalSources =>
        LocalSources.Where(s => s.Enabled).ToList();

    /// <summary>
    ///     Adds a repo by URL if not already present. Returns true if added.
    /// </summary>
    public bool AddRepo(string url)
    {
        url = url.TrimEnd('/');

        if (Repos.Any(r => string.Equals(r.Url.TrimEnd('/'), url, StringComparison.OrdinalIgnoreCase)))
            return false;

        Repos.Add(new RepoConfig { Url = url });
        return true;
    }

    /// <summary>
    ///     Removes a repo by URL. Returns true if removed.
    /// </summary>
    public bool RemoveRepo(string url)
    {
        url = url.TrimEnd('/');
        return Repos.RemoveAll(r =>
            string.Equals(r.Url.TrimEnd('/'), url, StringComparison.OrdinalIgnoreCase)) > 0;
    }

    /// <summary>
    ///     Adds a local directory source if not already present. Returns true if added.
    /// </summary>
    public bool AddLocalSource(string path)
    {
        path = path.TrimEnd('\\', '/');

        if (LocalSources.Any(s => string.Equals(
            s.Path.TrimEnd('\\', '/'), path, StringComparison.OrdinalIgnoreCase)))
            return false;

        LocalSources.Add(new LocalSourceConfig { Path = path });
        return true;
    }

    /// <summary>
    ///     Removes a local directory source by path. Returns true if removed.
    /// </summary>
    public bool RemoveLocalSource(string path)
    {
        path = path.TrimEnd('\\', '/');
        return LocalSources.RemoveAll(s =>
            string.Equals(s.Path.TrimEnd('\\', '/'), path, StringComparison.OrdinalIgnoreCase)) > 0;
    }

    /// <summary>
    ///     Replaces the singleton with a fresh load from disk. Used after settings UI changes.
    /// </summary>
    public static void Reload(string? path = null)
    {
        _current = Load(path);
    }

    /// <summary>
    ///     Replaces the singleton with the given instance. Used for testing and after UI edits.
    /// </summary>
    public static void SetCurrent(Settings settings)
    {
        _current = settings;
    }
}
