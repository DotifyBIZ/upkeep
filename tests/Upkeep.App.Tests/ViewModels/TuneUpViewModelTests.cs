using Upkeep.App.Core.Cleanup;
using Upkeep.App.Core.Privacy;
using Upkeep.App.Core.Quarantine;
using Upkeep.App.Tests.Fakes;
using Upkeep.App.ViewModels;

namespace Upkeep.App.Tests.ViewModels;

public class TuneUpViewModelTests
{
    private readonly FakeJunkScanner _scanner = new();
    private readonly FakeCleanupExecutor _executor = new();
    private readonly FakeQuarantineStore _quarantine = new();
    private readonly FakeRecentListCleaner _recentLists = new();

    private TuneUpViewModel CreateViewModel() => new(
        _scanner,
        _executor,
        _quarantine,
        _recentLists,
        new FakeAppSettingsService(),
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
    public async Task PrepareAsync_ExpiredQuarantineIsMarkedIrreversible()
    {
        _quarantine.Expired.Add(new QuarantinedSession("old", DateTimeOffset.UnixEpoch, 2048));
        var viewModel = CreateViewModel();

        await viewModel.PrepareAsync(CancellationToken.None);

        Assert.True(Assert.Single(viewModel.Rows).IsIrreversible);
    }

    [Fact]
    public async Task RunAsync_RunsOnlyWhatStayedTicked()
    {
        _scanner.UserScans.Add(ScanWith(JunkCategoryId.UserTemp, 1000));
        _scanner.UserScans.Add(ScanWith(JunkCategoryId.RecycleBin, 5000));
        _quarantine.Expired.Add(new QuarantinedSession("old", DateTimeOffset.UnixEpoch, 2048));
        _recentLists.Counts[RecentList.RecentFiles] = 12;
        var viewModel = CreateViewModel();
        await viewModel.PrepareAsync(CancellationToken.None);

        viewModel.Rows.Single(row => row.Part == TuneUpPart.ExpiredQuarantine).IsSelected = false;
        await viewModel.RunAsync(CancellationToken.None);

        var plan = Assert.IsType<CleanupPlan>(_executor.ExecutedPlan);
        var planned = Assert.Single(plan.Categories);
        Assert.Equal(JunkCategoryId.UserTemp, planned.Scan.CategoryId);
        Assert.Empty(_quarantine.PurgedSessions);
        Assert.DoesNotContain(RecentList.JumpLists, _recentLists.Cleared);
        Assert.Contains(RecentList.RecentFiles, _recentLists.Cleared);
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
