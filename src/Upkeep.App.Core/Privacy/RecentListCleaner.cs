using Upkeep.App.Core.Platform;
using Upkeep.App.Core.Quarantine;
using Upkeep.App.Core.Sessions;

namespace Upkeep.App.Core.Privacy;

/// <summary>The lists Windows keeps of what the person opened or typed (ADR-0013).</summary>
public enum RecentList
{
    RecentFiles,
    JumpLists,
    TypedPaths,
    RunHistory,
}

/// <summary>One list and how many items it holds now.</summary>
public sealed record RecentListCount(RecentList List, int Count);

public sealed record RecentListClearOutcome(string SessionId, int ClearedCount, int FailedCount);

public interface IRecentListCleaner
{
    IReadOnlyList<RecentListCount> Scan();

    Task<RecentListClearOutcome> ClearAsync(IReadOnlyCollection<RecentList> lists, CancellationToken cancellationToken = default);
}

/// <summary>
/// Clears recent lists, keeping all of it recoverable: files go to quarantine, and the two registry
/// lists are exported before their keys go. Paths are derived here, never taken from the caller,
/// and re-derived when clearing, so only what still exists in those places is touched.
/// </summary>
public sealed class RecentListCleaner : IRecentListCleaner
{
    public const string TypedPathsKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\TypedPaths";
    public const string RunHistoryKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\RunMRU";

    /// <summary>RunMRU's ordering value, which is not an entry.</summary>
    private const string RunOrderValue = "MRUList";

    private readonly IQuarantineStore _quarantine;
    private readonly ISessionJournal _journal;
    private readonly IRegistryProbe _registry;
    private readonly IWellKnownPaths _paths;

    public RecentListCleaner(IQuarantineStore quarantine, ISessionJournal journal, IRegistryProbe registry, IWellKnownPaths paths)
    {
        _quarantine = quarantine;
        _journal = journal;
        _registry = registry;
        _paths = paths;
    }

    private string RecentDirectory => Path.Combine(_paths.RoamingAppData, "Microsoft", "Windows", "Recent");

    public IReadOnlyList<RecentListCount> Scan() =>
    [
        new(RecentList.RecentFiles, FilesOf(RecentList.RecentFiles).Count),
        new(RecentList.JumpLists, FilesOf(RecentList.JumpLists).Count),
        new(RecentList.TypedPaths, _registry.GetValueNames(RegistryHiveName.CurrentUser, TypedPathsKey).Count),
        new(RecentList.RunHistory, _registry.GetValueNames(RegistryHiveName.CurrentUser, RunHistoryKey).Count(name => name != RunOrderValue)),
    ];

    public async Task<RecentListClearOutcome> ClearAsync(IReadOnlyCollection<RecentList> lists, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lists);

        var session = await _journal.StartAsync(SessionKind.Privacy, cancellationToken);
        int cleared = 0;
        int failed = 0;

        foreach (var list in lists.Distinct())
        {
            if (list is RecentList.TypedPaths or RecentList.RunHistory)
            {
                string key = list == RecentList.TypedPaths ? TypedPathsKey : RunHistoryKey;
                if (!_registry.KeyExists(RegistryHiveName.CurrentUser, key))
                {
                    continue;
                }

                (session, bool removed) = await JournaledRemoval.RemoveCurrentUserKeyAsync(
                    _journal, _registry, session, key, Path.Combine(_paths.LocalAppData, "Upkeep", "Sessions"), cancellationToken);
                (cleared, failed) = removed ? (cleared + 1, failed) : (cleared, failed + 1);
                continue;
            }

            foreach (string file in FilesOf(list))
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Explorer can hold one of these open; that one is skipped and recorded, not forced.
                (session, bool moved, _) = await JournaledRemoval.QuarantineFileAsync(_journal, _quarantine, session, file, cancellationToken);
                (cleared, failed) = moved ? (cleared + 1, failed) : (cleared, failed + 1);
            }
        }

        await _journal.SaveAsync(session with { CompletedAt = DateTimeOffset.UtcNow }, cancellationToken);
        return new RecentListClearOutcome(session.Id, cleared, failed);
    }

    /// <summary>Only the top level of each folder, and only the file types Windows writes there.</summary>
    private List<string> FilesOf(RecentList list) => list switch
    {
        RecentList.RecentFiles => Files(RecentDirectory, "*.lnk"),
        RecentList.JumpLists =>
        [
            .. Files(Path.Combine(RecentDirectory, "AutomaticDestinations"), "*.automaticDestinations-ms"),
            .. Files(Path.Combine(RecentDirectory, "CustomDestinations"), "*.customDestinations-ms"),
        ],
        _ => [],
    };

    private static List<string> Files(string directory, string pattern)
    {
        try
        {
            return Directory.Exists(directory) ? [.. Directory.GetFiles(directory, pattern, SearchOption.TopDirectoryOnly)] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
