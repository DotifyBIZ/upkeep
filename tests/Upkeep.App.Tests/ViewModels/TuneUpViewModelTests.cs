using Upkeep.App.Core.Cleanup;
using Upkeep.App.Core.Privacy;
using Upkeep.App.Core.Quarantine;
using Upkeep.App.Core.Sessions;
using Upkeep.App.Tests.Fakes;
using Upkeep.App.ViewModels;

namespace Upkeep.App.Tests.ViewModels;

public sealed class TuneUpViewModelTests : IDisposable
{
    private readonly FakeJunkScanner _scanner = new();
    private readonly FakeCleanupExecutor _executor = new();
    private readonly FakeQuarantineStore _quarantine = new();
    private readonly FakeRecentListCleaner _recentLists = new();
    private readonly string _journalDirectory = Path.Combine(Path.GetTempPath(), $"upkeep-tuneup-vm-{Guid.NewGuid():N}");
    private readonly SessionJournal _journal;

    public TuneUpViewModelTests() => _journal = new SessionJournal(_journalDirectory);

    public void Dispose()
    {
        _journal.Dispose();
        if (Directory.Exists(_journalDirectory))
        {
            Directory.Delete(_journalDirectory, recursive: true);
        }
    }

    private TuneUpViewModel CreateViewModel() => new(
        _scanner,
        _executor,
        _quarantine,
        _recentLists,
        new FakeAppSettingsService(),
        _journal,
        new FakeLocalizationService());

    private static JunkCategoryScan ScanWith(JunkCategoryId id, long bytes) =>
        new(id, [new JunkItem($@"C:\temp\{id}", bytes)]);

    [Fact]
    public async Task PrepareAsync_ListsOnlyWhatHasSomethingToDo()
    {
        _scanner.UserScans.Add(ScanWith(JunkCategoryId.UserTemp, 1000));
        var viewModel = CreateViewModel();

        Assert.True(await viewModel.PrepareAsync(CancellationToken.None));

        var row = Assert.Single(viewModel.Rows);
        Assert.Equal(TuneUpPart.Caches, row.Part);
        Assert.False(row.IsIrreversible);
        Assert.True(row.IsSelected);
    }

    [Fact]
    public async Task PrepareAsync_LeavesTheRecycleBinOut()
    {
        _scanner.UserScans.Add(ScanWith(JunkCategoryId.RecycleBin, 5000));
        var viewModel = CreateViewModel();

        await viewModel.PrepareAsync(CancellationToken.None);

        Assert.Empty(viewModel.Rows);
        Assert.Equal("TuneUpNothingToDo", viewModel.ResultMessage);
    }

    [Fact]
    public async Task PrepareAsync_ExpiredQuarantine_NamedOneSessionPerRowAndStartsUnticked()
    {
        _quarantine.Expired.Add(new QuarantinedSession("old", DateTimeOffset.UnixEpoch, 2048));
        _quarantine.Expired.Add(new QuarantinedSession("older", DateTimeOffset.UnixEpoch, 1024));
        var viewModel = CreateViewModel();

        await viewModel.PrepareAsync(CancellationToken.None);

        Assert.Equal(2, viewModel.Rows.Count);
        Assert.All(viewModel.Rows, row =>
        {
            Assert.True(row.IsIrreversible);
            Assert.False(row.IsSelected);
            Assert.StartsWith("TuneUpExpiredSessionFormat(", row.Label, StringComparison.Ordinal);
        });
        Assert.False(viewModel.CanRun);
    }

    [Fact]
    public async Task PrepareAsync_EachRecentListIsItsOwnRow()
    {
        _recentLists.Counts[RecentList.RecentFiles] = 12;
        _recentLists.Counts[RecentList.TypedPaths] = 3;
        _recentLists.Counts[RecentList.JumpLists] = 9;
        var viewModel = CreateViewModel();

        await viewModel.PrepareAsync(CancellationToken.None);

        Assert.Equal(["PrivacyRecentRecentFiles", "PrivacyRecentTypedPaths"], viewModel.Rows.Select(row => row.Label));
    }

    [Fact]
    public async Task RunAsync_RunsOnlyWhatStayedTicked()
    {
        _scanner.UserScans.Add(ScanWith(JunkCategoryId.UserTemp, 1000));
        _scanner.UserScans.Add(ScanWith(JunkCategoryId.RecycleBin, 5000));
        _quarantine.Expired.Add(new QuarantinedSession("old", DateTimeOffset.UnixEpoch, 2048));
        _quarantine.Expired.Add(new QuarantinedSession("kept", DateTimeOffset.UnixEpoch, 2048));
        _recentLists.Counts[RecentList.RecentFiles] = 12;
        _recentLists.Counts[RecentList.TypedPaths] = 3;
        var viewModel = CreateViewModel();
        await viewModel.PrepareAsync(CancellationToken.None);

        viewModel.Rows.Single(row => row.SessionId == "old").IsSelected = true;
        viewModel.Rows.Single(row => row.List == RecentList.TypedPaths).IsSelected = false;
        await viewModel.RunAsync(CancellationToken.None);

        var plan = Assert.IsType<CleanupPlan>(_executor.ExecutedPlan);
        var planned = Assert.Single(plan.Categories);
        Assert.Equal(JunkCategoryId.UserTemp, planned.Scan.CategoryId);
        Assert.Equal(["old"], _quarantine.PurgedSessions);
        Assert.Equal([RecentList.RecentFiles], _recentLists.Cleared);
    }

    [Fact]
    public async Task RunLabel_FollowsTheTicks()
    {
        _scanner.UserScans.Add(ScanWith(JunkCategoryId.UserTemp, 1000));
        var viewModel = CreateViewModel();
        await viewModel.PrepareAsync(CancellationToken.None);

        viewModel.Rows[0].IsSelected = false;

        Assert.False(viewModel.CanRun);
    }
}
