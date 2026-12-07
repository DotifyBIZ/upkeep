using Upkeep.App.Core.Privacy;
using Upkeep.App.Core.Quarantine;
using Upkeep.App.Core.Sessions;
using Upkeep.App.Core.Tests.Fakes;

namespace Upkeep.App.Core.Tests.Privacy;

public sealed class BrowserDataCleanerTests : IDisposable
{
    private readonly FakeWellKnownPaths _paths = new();
    private readonly string _sessions = Path.Combine(Path.GetTempPath(), $"upkeep-browser-{Guid.NewGuid():N}");
    private readonly SessionJournal _journal;

    public BrowserDataCleanerTests() => _journal = new SessionJournal(_sessions);

    public void Dispose()
    {
        _paths.Dispose();
        if (Directory.Exists(_sessions))
        {
            Directory.Delete(_sessions, recursive: true);
        }
    }

    private BrowserDataCleaner CreateCleaner(params string[] running) =>
        new(new QuarantineStore(_paths), _journal, _paths, new FakeRunningProcesses(running));

    private string ChromeProfile(string folder, string preferences = """{"profile":{"name":"Work"}}""")
    {
        string directory = Path.Combine(_paths.LocalAppData, "Google", "Chrome", "User Data", folder);
        Directory.CreateDirectory(Path.Combine(directory, "Network"));
        File.WriteAllText(Path.Combine(directory, "Preferences"), preferences);
        File.WriteAllText(Path.Combine(directory, "History"), "0123456789");
        File.WriteAllText(Path.Combine(directory, "Network", "Cookies"), "01234");
        File.WriteAllText(Path.Combine(directory, "Bookmarks"), "keep");
        File.WriteAllText(Path.Combine(directory, "Login Data"), "keep");
        return directory;
    }

    private string FirefoxProfile(bool withBookmarkBackup)
    {
        string directory = Path.Combine(_paths.RoamingAppData, "Mozilla", "Firefox", "Profiles", "ab12cd.default-release");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "prefs.js"), "");
        File.WriteAllText(Path.Combine(directory, "places.sqlite"), "history");
        File.WriteAllText(Path.Combine(directory, "cookies.sqlite"), "cookies");
        if (withBookmarkBackup)
        {
            Directory.CreateDirectory(Path.Combine(directory, "bookmarkbackups"));
            File.WriteAllText(Path.Combine(directory, "bookmarkbackups", "bookmarks-2026-12-01.jsonlz4"), "b");
        }

        return directory;
    }

    [Fact]
    public void Scan_ChromiumProfile_UsesItsOwnNameAndSizes()
    {
        ChromeProfile("Default");

        var profile = Assert.Single(CreateCleaner().Scan());

        Assert.Equal("chrome", profile.BrowserId);
        Assert.Equal("Default", profile.ProfileFolder);
        Assert.Equal("Work", profile.ProfileName);
        Assert.Equal(10, profile.HistoryBytes);
        Assert.Equal(5, profile.CookieBytes);
        Assert.False(profile.IsBrowserRunning);
    }

    [Fact]
    public void Scan_MalformedPreferences_FallsBackToTheFolderName()
    {
        ChromeProfile("Profile 2", preferences: "{not json");

        Assert.Equal("Profile 2", Assert.Single(CreateCleaner().Scan()).ProfileName);
    }

    [Fact]
    public void Scan_FolderWithoutPreferences_IsNotAProfile()
    {
        Directory.CreateDirectory(Path.Combine(_paths.LocalAppData, "Google", "Chrome", "User Data", "ShaderCache"));

        Assert.Empty(CreateCleaner().Scan());
    }

    [Theory]
    [InlineData(true, 7)]
    [InlineData(false, 0)]
    public void Scan_FirefoxHistory_OnlyOfferedWithABookmarkBackup(bool withBackup, long expectedHistoryBytes)
    {
        FirefoxProfile(withBackup);

        var profile = Assert.Single(CreateCleaner().Scan());

        Assert.Equal("default-release", profile.ProfileName);
        Assert.Equal(expectedHistoryBytes, profile.HistoryBytes);
        Assert.Equal(7, profile.CookieBytes);
    }

    [Fact]
    public async Task ClearAsync_History_QuarantinesOnlyHistoryAndNeverBookmarksOrPasswords()
    {
        string profile = ChromeProfile("Default");

        var outcome = await CreateCleaner().ClearAsync([new BrowserDataSelection("chrome", "Default", BrowserDataKind.History)]);

        Assert.Equal(1, outcome.ClearedCount);
        Assert.False(File.Exists(Path.Combine(profile, "History")));
        Assert.True(File.Exists(Path.Combine(profile, "Network", "Cookies")));
        Assert.True(File.Exists(Path.Combine(profile, "Bookmarks")));
        Assert.True(File.Exists(Path.Combine(profile, "Login Data")));

        var session = Assert.Single(await _journal.ListAsync());
        Assert.Equal(SessionKind.Privacy, session.Kind);
        Assert.All(session.Entries, entry => Assert.IsType<FileQuarantinedEntry>(entry));
    }

    [Theory]
    [InlineData("", 1)]
    [InlineData("unfinished write", 0)]
    public async Task ClearAsync_LeavesSidecarsAndSkipsADatabaseWithPendingWrites(string journal, int expectedCleared)
    {
        string profile = ChromeProfile("Default");
        string sidecar = Path.Combine(profile, "History-journal");
        File.WriteAllText(sidecar, journal);

        var outcome = await CreateCleaner().ClearAsync([new BrowserDataSelection("chrome", "Default", BrowserDataKind.History)]);

        Assert.Equal(expectedCleared, outcome.ClearedCount);
        Assert.True(File.Exists(sidecar));
        Assert.Equal(expectedCleared == 0, File.Exists(Path.Combine(profile, "History")));
    }

    [Fact]
    public async Task ClearAsync_BrowserRunning_SkipsItsProfiles()
    {
        string profile = ChromeProfile("Default");

        var outcome = await CreateCleaner("chrome").ClearAsync([new BrowserDataSelection("chrome", "Default", BrowserDataKind.Cookies)]);

        Assert.Equal(0, outcome.ClearedCount);
        Assert.Equal(1, outcome.SkippedCount);
        Assert.True(File.Exists(Path.Combine(profile, "Network", "Cookies")));
    }

    [Theory]
    [InlineData("chrome", @"..\..\Edge\User Data\Default")]
    [InlineData("chrome", "Nope")]
    [InlineData("opera", "Default")]
    public async Task ClearAsync_SelectionAFreshScanDoesNotFind_IsLeftAlone(string browserId, string folder)
    {
        string profile = ChromeProfile("Default");

        var outcome = await CreateCleaner().ClearAsync([new BrowserDataSelection(browserId, folder, BrowserDataKind.History)]);

        Assert.Equal(0, outcome.ClearedCount);
        Assert.True(File.Exists(Path.Combine(profile, "History")));
    }
}
