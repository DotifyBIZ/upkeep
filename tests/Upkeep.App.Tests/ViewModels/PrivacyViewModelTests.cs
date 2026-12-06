using Upkeep.App.Core.Platform;
using Upkeep.App.Core.Privacy;
using Upkeep.App.Core.Sessions;
using Upkeep.App.Tests.Fakes;
using Upkeep.App.ViewModels;

namespace Upkeep.App.Tests.ViewModels;

public class PrivacyViewModelTests : IDisposable
{
    private readonly string _journalDirectory = Path.Combine(Path.GetTempPath(), $"upkeep-privacy-vm-{Guid.NewGuid():N}");
    private readonly FakePrivacySettings _settings = new();
    private readonly FakeRecentListCleaner _recent = new();
    private readonly SessionJournal _journal;

    public PrivacyViewModelTests() => _journal = new SessionJournal(_journalDirectory);

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        _journal.Dispose();

        try
        {
            Directory.Delete(_journalDirectory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
        }
    }

    private PrivacyViewModel Create() => new(_settings, _recent, _journal, new FakeLocalizationService(), new FakeAppLogger());

    private static PrivacySwitchRow Row(PrivacyViewModel viewModel, string id) => viewModel.Switches.Single(row => row.Id == id);

    [Fact]
    public void Load_ListsEverySwitchWithItsResourceNames()
    {
        var viewModel = Create();

        Assert.Equal(PrivacySettings.Switches.Count, viewModel.Switches.Count);
        var row = Row(viewModel, PrivacySettings.AdvertisingId);
        Assert.Equal("PrivacyAdvertisingId", row.Name);
        Assert.Equal("PrivacyAdvertisingIdDetail", row.Detail);
        Assert.True(row.IsOn);
    }

    [Fact]
    public void Load_SetByPolicy_HidesTheSwitch()
    {
        _settings.Managed.Add(PrivacySettings.AdvertisingId);

        var row = Row(Create(), PrivacySettings.AdvertisingId);

        Assert.False(row.IsSwitchVisible);
        Assert.False(row.IsOn);
    }

    [Fact]
    public async Task Set_JournalsACompletedRevertablePrivacySession()
    {
        var viewModel = Create();

        await viewModel.SetAsync(Row(viewModel, PrivacySettings.LanguageList), false, CancellationToken.None);

        Assert.False(Row(viewModel, PrivacySettings.LanguageList).IsOn);
        var session = Assert.Single(await _journal.ListAsync());
        Assert.Equal(SessionKind.Privacy, session.Kind);
        Assert.NotNull(session.CompletedAt);
        var entry = Assert.IsType<SystemSettingChangedEntry>(Assert.Single(session.Entries));
        Assert.Equal(PrivacySettings.LanguageList, entry.SettingId);
        Assert.Equal(bool.TrueString, entry.PreviousValue);
        Assert.True(entry.Completed);
    }

    [Fact]
    public async Task Set_Refused_SaysSoAndShowsWhatWindowsHas()
    {
        _settings.Succeeds = false;
        var viewModel = Create();

        await viewModel.SetAsync(Row(viewModel, PrivacySettings.AdvertisingId), false, CancellationToken.None);

        Assert.True(Row(viewModel, PrivacySettings.AdvertisingId).IsOn);
        Assert.True(viewModel.HasStatusMessage);
        Assert.False(Assert.Single(Assert.Single(await _journal.ListAsync()).Entries).Completed);
    }

    [Fact]
    public async Task Set_ManagedOrUnchanged_WritesNothing()
    {
        _settings.Managed.Add(PrivacySettings.AdvertisingId);
        var viewModel = Create();

        await viewModel.SetAsync(Row(viewModel, PrivacySettings.AdvertisingId), true, CancellationToken.None);
        await viewModel.SetAsync(Row(viewModel, PrivacySettings.TrackAppLaunches), true, CancellationToken.None);

        Assert.Empty(_settings.Changes);
        Assert.Empty(await _journal.ListAsync());
    }

    [Fact]
    public void RecentLists_CountedOnOpen_JumpListsOptIn()
    {
        _recent.Counts[RecentList.RecentFiles] = 12;

        var viewModel = Create();

        var files = viewModel.RecentLists.Single(row => row.List == RecentList.RecentFiles);
        Assert.Equal(12, files.Count);
        Assert.True(files.IsChecked);
        Assert.False(viewModel.RecentLists.Single(row => row.List == RecentList.JumpLists).IsChecked);
    }

    [Fact]
    public void ChosenLists_LeavesOutEmptyAndUnchecked()
    {
        _recent.Counts[RecentList.RecentFiles] = 3;
        _recent.Counts[RecentList.JumpLists] = 5;

        var chosen = Create().ChosenLists;

        Assert.Equal(RecentList.RecentFiles, Assert.Single(chosen).List);
    }

    [Fact]
    public async Task ClearRecentLists_ClearsWhatWasConfirmed_AndRecounts()
    {
        _recent.Counts[RecentList.RecentFiles] = 3;
        var viewModel = Create();

        await viewModel.ClearRecentListsAsync(viewModel.ChosenLists, CancellationToken.None);

        Assert.Equal([RecentList.RecentFiles], _recent.Cleared);
        Assert.Equal(0, viewModel.RecentLists.Single(row => row.List == RecentList.RecentFiles).Count);
        Assert.StartsWith("PrivacyRecentClearedFormat", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ClearRecentLists_SomeInUse_SaysSo()
    {
        _recent.Counts[RecentList.RecentFiles] = 3;
        _recent.FailedCount = 1;
        var viewModel = Create();

        await viewModel.ClearRecentListsAsync(viewModel.ChosenLists, CancellationToken.None);

        Assert.StartsWith("PrivacyRecentClearedSomeFailedFormat", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ClearRecentLists_NothingConfirmed_DoesNothing()
    {
        await Create().ClearRecentListsAsync([], CancellationToken.None);

        Assert.Empty(_recent.Cleared);
    }

    [Theory]
    [InlineData("privacy-advertising-id", "PrivacyAdvertisingId")]
    [InlineData("privacy-track-app-launches", "PrivacyTrackAppLaunches")]
    public void ResourceKey_IsPascalCase(string id, string expected) =>
        Assert.Equal(expected, PrivacyViewModel.ResourceKey(id));
}

/// <summary>Every switch starts on; tests turn some off or hand them to Group Policy.</summary>
public sealed class FakePrivacySettings : IPrivacySettings
{
    private readonly Dictionary<string, bool> _on = PrivacySettings.Switches.ToDictionary(item => item.Id, _ => true);

    public HashSet<string> Managed { get; } = [];

    public bool Succeeds { get; set; } = true;

    public List<(string Id, bool Enabled)> Changes { get; } = [];

    public IReadOnlyList<PrivacySwitchState> Read() =>
        [.. PrivacySettings.Switches.Select(item => new PrivacySwitchState(item, !Managed.Contains(item.Id) && _on[item.Id], Managed.Contains(item.Id)))];

    public bool SetEnabled(string id, bool enabled, out string? failure)
    {
        Changes.Add((id, enabled));
        failure = Succeeds ? null : "Access is denied.";
        if (Succeeds)
        {
            _on[id] = enabled;
        }

        return Succeeds;
    }
}

/// <summary>Counts what the test says; clearing empties the chosen lists.</summary>
public sealed class FakeRecentListCleaner : IRecentListCleaner
{
    public Dictionary<RecentList, int> Counts { get; } = Enum.GetValues<RecentList>().ToDictionary(list => list, _ => 0);

    public List<RecentList> Cleared { get; } = [];

    public int FailedCount { get; set; }

    public IReadOnlyList<RecentListCount> Scan() => [.. Counts.Select(pair => new RecentListCount(pair.Key, pair.Value))];

    public Task<RecentListClearOutcome> ClearAsync(IReadOnlyCollection<RecentList> lists, CancellationToken cancellationToken = default)
    {
        int cleared = 0;
        foreach (var list in lists)
        {
            Cleared.Add(list);
            cleared += Counts[list];
            Counts[list] = 0;
        }

        return Task.FromResult(new RecentListClearOutcome("session", cleared - FailedCount, FailedCount));
    }
}
