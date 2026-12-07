using Upkeep.App.Core.Abstractions;
using Upkeep.App.Core.Files;
using Upkeep.App.Tests.Fakes;
using Upkeep.App.ViewModels;

namespace Upkeep.App.Tests.ViewModels;

public class ShredderViewModelTests
{
    private readonly FakeFileShredder _shredder = new();
    private readonly FakeFilePicker _picker = new();

    private ShredderViewModel CreateViewModel() => new(_shredder, _picker, new FakeLocalizationService());

    [Fact]
    public async Task ChooseAsync_NothingPicked_ShowsNoPreview()
    {
        var viewModel = CreateViewModel();

        Assert.False(await viewModel.ChooseAsync(CancellationToken.None));
        Assert.False(viewModel.CanShred);
    }

    [Fact]
    public async Task ChooseAsync_RefusedFile_SaysWhyAndCannotBeShredded()
    {
        _picker.Paths.Add(@"C:\Windows\win.ini");
        _shredder.NextPlan = new ShredPlan([new ShredCandidate(@"C:\Windows\win.ini", 10, ShredRefusal.ProtectedLocation, false)], false);
        var viewModel = CreateViewModel();

        Assert.True(await viewModel.ChooseAsync(CancellationToken.None));

        var row = Assert.Single(viewModel.Rows);
        Assert.Equal("ShredderRefusedProtectedLocation", row.Detail);
        Assert.False(viewModel.CanShred);
    }

    [Fact]
    public async Task ShredAsync_SendsThePlanAndReports()
    {
        _picker.Paths.Add(@"C:\Users\Test\a.txt");
        _shredder.NextPlan = new ShredPlan([new ShredCandidate(@"C:\Users\Test\a.txt", 10, ShredRefusal.None, true)], RecoveryMayRemain: true);
        var viewModel = CreateViewModel();
        await viewModel.ChooseAsync(CancellationToken.None);

        Assert.True(viewModel.RecoveryMayRemain);
        Assert.True(viewModel.AnyCloudSynced);

        await viewModel.ShredAsync(CancellationToken.None);

        Assert.Same(_shredder.NextPlan, _shredder.Shredded);
        Assert.Equal("ShredderDoneFormat(1)", viewModel.ResultMessage);
        Assert.False(viewModel.CanShred);
    }

    [Fact]
    public async Task ShredAsync_SaysApartWhatWasUnchangedAndWhatWasOverwrittenButLeft()
    {
        _picker.Paths.Add(@"C:\Users\Test\a.txt");
        _shredder.NextPlan = new ShredPlan([new ShredCandidate(@"C:\Users\Test\a.txt", 10, ShredRefusal.None, false)], RecoveryMayRemain: false);
        _shredder.NextOutcome = new ShredOutcome("session", 1, 2, 10, OverwrittenCount: 3);
        var viewModel = CreateViewModel();
        await viewModel.ChooseAsync(CancellationToken.None);

        await viewModel.ShredAsync(CancellationToken.None);

        Assert.Equal("ShredderDoneFormat(1) · ShredderUnchangedFormat(2) · ShredderOverwrittenOnlyFormat(3)", viewModel.ResultMessage);
    }
}

public sealed class FakeFileShredder : IFileShredder
{
    public ShredPlan NextPlan { get; set; } = new([], false);

    public ShredOutcome? NextOutcome { get; set; }

    public ShredPlan? Shredded { get; private set; }

    public ShredPlan Plan(IEnumerable<string> paths) => NextPlan;

    public Task<ShredOutcome> ShredAsync(ShredPlan plan, CancellationToken cancellationToken = default)
    {
        Shredded = plan;
        return Task.FromResult(NextOutcome ?? new ShredOutcome("session", plan.Shreddable.Count(), 0, plan.Bytes));
    }
}

public sealed class FakeFilePicker : IFilePickerService
{
    public List<string> Paths { get; } = [];

    public Task<IReadOnlyList<string>> PickFilesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>([.. Paths]);
}
