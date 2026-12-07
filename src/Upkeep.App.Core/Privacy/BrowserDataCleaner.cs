using System.Text.Json;
using Upkeep.App.Core.Platform;
using Upkeep.App.Core.Quarantine;
using Upkeep.App.Core.Sessions;

namespace Upkeep.App.Core.Privacy;

/// <summary>What can be cleared from a browser profile (ADR-0014). Saved passwords, form data,
/// bookmarks and open tabs are never on this list.</summary>
public enum BrowserDataKind
{
    History,
    Cookies,
}

/// <summary>One browser profile and the size of each kind of data it holds; zero when absent or
/// not offered.</summary>
public sealed record BrowserProfile(
    string BrowserId,
    string BrowserName,
    string ProfileFolder,
    string ProfileName,
    bool IsBrowserRunning,
    long HistoryBytes,
    long CookieBytes);

/// <summary>What the person ticked: a kind of data in one profile, named, never a path.</summary>
public sealed record BrowserDataSelection(string BrowserId, string ProfileFolder, BrowserDataKind Kind);

public sealed record BrowserDataClearOutcome(string SessionId, int ClearedCount, int SkippedCount);

public interface IBrowserDataCleaner
{
    IReadOnlyList<BrowserProfile> Scan();

    Task<BrowserDataClearOutcome> ClearAsync(IReadOnlyCollection<BrowserDataSelection> selections, CancellationToken cancellationToken = default);
}

/// <summary>
/// Clears browser history and cookies into quarantine, so History can put them back. Paths are
/// derived here from the browsers' own fixed layout and re-derived when clearing; the caller only
/// names a browser, a profile folder and a kind, and only what matches a fresh scan is touched. A
/// browser that is running holds these files open, so its profiles are skipped rather than forced.
/// </summary>
public sealed class BrowserDataCleaner : IBrowserDataCleaner
{
    private sealed record Browser(string Id, string Name, bool IsFirefox, Func<IWellKnownPaths, string> Root, string ProcessName);

    private static readonly Browser[] Browsers =
    [
        new("edge", "Microsoft Edge", false, paths => Path.Combine(paths.LocalAppData, "Microsoft", "Edge", "User Data"), "msedge"),
        new("chrome", "Google Chrome", false, paths => Path.Combine(paths.LocalAppData, "Google", "Chrome", "User Data"), "chrome"),
        new("brave", "Brave", false, paths => Path.Combine(paths.LocalAppData, "BraveSoftware", "Brave-Browser", "User Data"), "brave"),
        new("firefox", "Mozilla Firefox", true, paths => Path.Combine(paths.RoamingAppData, "Mozilla", "Firefox", "Profiles"), "firefox"),
    ];

    private static readonly string[] ChromiumHistory = ["History", "Visited Links", "Top Sites"];

    private static readonly string[] ChromiumCookies =
        [Path.Combine("Network", "Cookies"), "Cookies"];

    // Firefox keeps bookmarks in places.sqlite with the history, and rebuilds them from its own
    // bookmarkbackups when the file is missing; history is offered only where such a backup exists.
    private static readonly string[] FirefoxHistory = ["places.sqlite"];

    private static readonly string[] FirefoxCookies = ["cookies.sqlite"];

    private static readonly string[] SqliteSidecars = ["-journal", "-wal"];

    private readonly IQuarantineStore _quarantine;
    private readonly ISessionJournal _journal;
    private readonly IWellKnownPaths _paths;
    private readonly IRunningProcesses _processes;

    public BrowserDataCleaner(IQuarantineStore quarantine, ISessionJournal journal, IWellKnownPaths paths, IRunningProcesses processes)
    {
        _quarantine = quarantine;
        _journal = journal;
        _paths = paths;
        _processes = processes;
    }

    public IReadOnlyList<BrowserProfile> Scan()
    {
        var profiles = new List<BrowserProfile>();
        foreach (var browser in Browsers)
        {
            bool running = _processes.IsRunning(browser.ProcessName);
            foreach (string directory in ProfileDirectories(browser))
            {
                profiles.Add(new BrowserProfile(
                    browser.Id,
                    browser.Name,
                    Path.GetFileName(directory),
                    DisplayName(browser, directory),
                    running,
                    SizeOf(FilesFor(browser, directory, BrowserDataKind.History)),
                    SizeOf(FilesFor(browser, directory, BrowserDataKind.Cookies))));
            }
        }

        return profiles;
    }

    public async Task<BrowserDataClearOutcome> ClearAsync(IReadOnlyCollection<BrowserDataSelection> selections, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selections);

        var session = await _journal.StartAsync(SessionKind.Privacy, cancellationToken);
        int cleared = 0;
        int skipped = 0;

        foreach (var selection in selections.Distinct())
        {
            var browser = Browsers.FirstOrDefault(candidate => candidate.Id == selection.BrowserId);
            string? directory = browser is null
                ? null
                : ProfileDirectories(browser).FirstOrDefault(candidate =>
                    string.Equals(Path.GetFileName(candidate), selection.ProfileFolder, StringComparison.OrdinalIgnoreCase));

            // Not a profile a fresh scan finds, a browser holding its files open, or one that closed
            // without finishing a write: left alone.
            if (browser is null || directory is null || _processes.IsRunning(browser.ProcessName))
            {
                skipped++;
                continue;
            }

            var files = FilesFor(browser, directory, selection.Kind);
            if (files.Any(HasPendingWrites))
            {
                skipped++;
                continue;
            }

            foreach (string file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                (session, bool moved, _) = await JournaledRemoval.QuarantineFileAsync(_journal, _quarantine, session, file, cancellationToken);
                (cleared, skipped) = moved ? (cleared + 1, skipped) : (cleared, skipped + 1);
            }
        }

        await _journal.SaveAsync(session with { CompletedAt = DateTimeOffset.UtcNow }, cancellationToken);
        return new BrowserDataClearOutcome(session.Id, cleared, skipped);
    }

    /// <summary>A Chromium profile is a folder with a Preferences file, as the browser itself
    /// decides; a Firefox one has prefs.js.</summary>
    private IEnumerable<string> ProfileDirectories(Browser browser)
    {
        string root = browser.Root(_paths);
        string marker = browser.IsFirefox ? "prefs.js" : "Preferences";
        try
        {
            return Directory.Exists(root)
                ? [.. Directory.EnumerateDirectories(root).Where(directory => File.Exists(Path.Combine(directory, marker)))]
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Only files that exist, at fixed names inside the profile.</summary>
    private static List<string> FilesFor(Browser browser, string directory, BrowserDataKind kind)
    {
        string[] names = (browser.IsFirefox, kind) switch
        {
            (false, BrowserDataKind.History) => ChromiumHistory,
            (false, BrowserDataKind.Cookies) => ChromiumCookies,
            (true, BrowserDataKind.History) => HasBookmarkBackup(directory) ? FirefoxHistory : [],
            _ => FirefoxCookies,
        };

        return [.. names.Select(name => Path.Combine(directory, name)).Where(File.Exists)];
    }

    /// <summary>
    /// A non-empty SQLite journal or WAL means the browser closed mid-write and will replay it on
    /// its next start. Sidecars are never moved: one restored beside a database the browser has
    /// since recreated would be replayed into the wrong file.
    /// </summary>
    private static bool HasPendingWrites(string database) =>
        SqliteSidecars.Any(suffix =>
        {
            var sidecar = new FileInfo(database + suffix);
            return sidecar.Exists && sidecar.Length > 0;
        });

    private static bool HasBookmarkBackup(string directory)
    {
        string backups = Path.Combine(directory, "bookmarkbackups");
        try
        {
            return Directory.Exists(backups) && Directory.EnumerateFiles(backups).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The name the person gave the profile, read from the browser's own file and
    /// validated; the folder name when that can't be read.</summary>
    private static string DisplayName(Browser browser, string directory)
    {
        string folder = Path.GetFileName(directory);
        if (browser.IsFirefox)
        {
            // Firefox folders are "<random>.<name>".
            int dot = folder.IndexOf('.', StringComparison.Ordinal);
            return dot >= 0 && dot < folder.Length - 1 ? folder[(dot + 1)..] : folder;
        }

        try
        {
            using var stream = File.OpenRead(Path.Combine(directory, "Preferences"));
            using var document = JsonDocument.Parse(stream);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("profile", out var profile)
                && profile.ValueKind == JsonValueKind.Object
                && profile.TryGetProperty("name", out var name)
                && name.ValueKind == JsonValueKind.String
                && name.GetString() is { Length: > 0 and <= 100 } text)
            {
                return text;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Unreadable or malformed: the folder name is still true.
            return folder;
        }

        return folder;
    }

    private static long SizeOf(List<string> files)
    {
        long total = 0;
        foreach (string file in files)
        {
            try
            {
                total += new FileInfo(file).Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Gone between listing and sizing; it simply doesn't count.
                continue;
            }
        }

        return total;
    }
}
