using Xunit;

#pragma warning disable CA1707

namespace LambdaBoss.Tests;

[Collection("Settings.Current")]
public class SettingsTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _settingsPath;

    public SettingsTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "LambdaBoss_SettingsTests_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempDir);
        _settingsPath = Path.Combine(_tempDir, "settings.json");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, true);
    }

    [Fact]
    public void Load_WhenFileDoesNotExist_ReturnsDefaults()
    {
        var settings = Settings.Load(_settingsPath);

        Assert.Single(settings.Repos);
        Assert.Equal("https://github.com/TagloGit/lambda-boss", settings.Repos[0].Url);
        Assert.Equal("^+J", settings.KeyboardShortcut);
        Assert.Equal(60, settings.CacheTtlMinutes);
    }

    [Fact]
    public void Save_ThenLoad_RoundTrips()
    {
        var settings = new Settings
        {
            KeyboardShortcut = "^+M",
            CacheTtlMinutes = 120
        };
        settings.Repos.Add(new RepoConfig { Url = "https://github.com/Test/repo2" });

        settings.Save(_settingsPath);

        var loaded = Settings.Load(_settingsPath);

        Assert.Equal("^+M", loaded.KeyboardShortcut);
        Assert.Equal(120, loaded.CacheTtlMinutes);
        Assert.Equal(2, loaded.Repos.Count);
    }

    [Fact]
    public void Load_WhenFileIsInvalidJson_ReturnsDefaults()
    {
        File.WriteAllText(_settingsPath, "not valid json {{{");

        var settings = Settings.Load(_settingsPath);

        Assert.Single(settings.Repos);
        Assert.Equal("^+J", settings.KeyboardShortcut);
    }

    [Fact]
    public void Load_WhenReposEmpty_AddsDefaultRepo()
    {
        File.WriteAllText(_settingsPath, """{"Repos":[],"KeyboardShortcut":"^+L","CacheTtlMinutes":60}""");

        var settings = Settings.Load(_settingsPath);

        Assert.Single(settings.Repos);
        Assert.Equal("https://github.com/TagloGit/lambda-boss", settings.Repos[0].Url);
    }

    [Fact]
    public void AddRepo_NewUrl_ReturnsTrue()
    {
        var settings = new Settings();
        var result = settings.AddRepo("https://github.com/Test/new-repo");

        Assert.True(result);
        Assert.Equal(2, settings.Repos.Count);
    }

    [Fact]
    public void AddRepo_DuplicateUrl_ReturnsFalse()
    {
        var settings = new Settings();
        settings.AddRepo("https://github.com/Test/new-repo");
        var result = settings.AddRepo("https://github.com/Test/new-repo");

        Assert.False(result);
        Assert.Equal(2, settings.Repos.Count);
    }

    [Fact]
    public void AddRepo_DuplicateWithTrailingSlash_ReturnsFalse()
    {
        var settings = new Settings();
        settings.AddRepo("https://github.com/Test/new-repo");
        var result = settings.AddRepo("https://github.com/Test/new-repo/");

        Assert.False(result);
    }

    [Fact]
    public void AddRepo_CaseInsensitive_ReturnsFalse()
    {
        var settings = new Settings();
        settings.AddRepo("https://github.com/Test/New-Repo");
        var result = settings.AddRepo("https://github.com/test/new-repo");

        Assert.False(result);
    }

    [Fact]
    public void RemoveRepo_ExistingUrl_ReturnsTrue()
    {
        var settings = new Settings();
        settings.AddRepo("https://github.com/Test/new-repo");

        var result = settings.RemoveRepo("https://github.com/Test/new-repo");

        Assert.True(result);
        Assert.Single(settings.Repos);
    }

    [Fact]
    public void RemoveRepo_NonExistentUrl_ReturnsFalse()
    {
        var settings = new Settings();
        var result = settings.RemoveRepo("https://github.com/Test/nonexistent");

        Assert.False(result);
    }

    [Fact]
    public void DefaultRepo_IsNotSharedBetweenInstances()
    {
        var first = new Settings();
        first.Repos[0].Enabled = false;

        Assert.True(new Settings().Repos[0].Enabled);
    }

    [Fact]
    public void EnabledRepos_ExcludesDisabled()
    {
        var settings = new Settings();
        settings.Repos[0].Enabled = false;
        settings.AddRepo("https://github.com/Test/enabled-repo");

        var enabled = settings.EnabledRepos;

        Assert.Single(enabled);
        Assert.Equal("https://github.com/Test/enabled-repo", enabled[0].Url);
    }

    [Fact]
    public void Save_CreatesDirectoryIfNeeded()
    {
        var deepPath = Path.Combine(_tempDir, "sub", "deep", "settings.json");

        var settings = new Settings();
        settings.Save(deepPath);

        Assert.True(File.Exists(deepPath));
    }

    [Fact]
    public void SetCurrent_OverridesSingleton()
    {
        var custom = new Settings { CacheTtlMinutes = 999 };
        Settings.SetCurrent(custom);

        Assert.Equal(999, Settings.Current.CacheTtlMinutes);

        // Reset for other tests
        Settings.SetCurrent(new Settings());
    }

    [Fact]
    public void Save_KeepsWhatAnotherExcelChanged_AndWhatItDoesNotKnow()
    {
        var path = Path.Combine(_tempDir, "two.json");
        new Settings { ExampleCheckMode = "toast", KeyboardShortcut = "^+j", PopupShortcutMoved = true }.Save(path);
        var one = Settings.Load(path);
        var two = Settings.Load(path);

        one.LibraryChannel = LibraryChannel.Labs;
        one.Save(path);
        File.WriteAllText(path, File.ReadAllText(path).Insert(1, "\"FromLater\": { \"A\": 1 },"));
        two.ExampleCheckMode = "prompt";
        two.Save(path);

        var now = Settings.Load(path);
        Assert.Equal(LibraryChannel.Labs, now.LibraryChannel);
        Assert.Equal("prompt", now.ExampleCheckMode);
        Assert.Contains("FromLater", File.ReadAllText(path));

        // Back to what it was when read is a change too.
        two.ExampleCheckMode = "toast";
        two.Save(path);
        Assert.Equal("toast", Settings.Load(path).ExampleCheckMode);
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
    }

    [Theory]
    [InlineData("{ \"Repos\": [ oops")]
    [InlineData("{ \"CacheTtlMinutes\": { } }")]
    [InlineData("{ \"LabsSwitchesOn\": null }")]
    [InlineData("{ \"Look\": \"excel\", \"Look\": \"soft\" }")]
    public void Save_KeepsACopyOfAFileThatIsNotSettings(string text)
    {
        var path = Path.Combine(_tempDir, "broken.json");
        File.WriteAllText(path, text);
        var settings = Settings.Load(path);
        settings.ExampleCheckMode = "prompt";
        settings.Save(path);

        Assert.Equal("prompt", Settings.Load(path).ExampleCheckMode);
        Assert.Equal(text, File.ReadAllText(path + ".unreadable"));
    }

    [Fact]
    public void Save_LeavesAFileItCannotOpen()
    {
        var path = Path.Combine(_tempDir, "locked.json");
        new Settings { ExampleCheckMode = "toast" }.Save(path);
        var settings = Settings.Load(path);
        settings.ExampleCheckMode = "prompt";
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            settings.Save(path);
        Assert.Equal("toast", Settings.Load(path).ExampleCheckMode);

        // Not lost: the next save has it.
        settings.Save(path);
        Assert.Equal("prompt", Settings.Load(path).ExampleCheckMode);
    }

    [Fact]
    public void Save_TwoExcelsThatBothStartedWithoutAFile()
    {
        var one = Settings.Load(_settingsPath);
        var two = Settings.Load(_settingsPath);
        one.LibraryChannel = LibraryChannel.Labs;
        one.Save(_settingsPath);
        two.ExampleCheckMode = "prompt";
        two.Save(_settingsPath);
        Assert.Equal(LibraryChannel.Labs, Settings.Load(_settingsPath).LibraryChannel);
    }

    [Fact]
    public void Save_AFetchIsNoChangeToTheRepos()
    {
        new Settings { PopupShortcutMoved = true }.Save(_settingsPath);
        var one = Settings.Load(_settingsPath);
        var two = Settings.Load(_settingsPath);
        two.Repos[0].LastFetched = DateTime.UtcNow;
        one.AddRepo("https://github.com/Test/other");
        one.Save(_settingsPath);
        two.ExampleCheckMode = "prompt";
        two.Save(_settingsPath);
        var now = Settings.Load(_settingsPath);
        Assert.Equal(2, now.Repos.Count);
        Assert.NotNull(now.Repos[0].LastFetched);
    }
}
