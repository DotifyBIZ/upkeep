using Upkeep.App.Core.Files;
using Upkeep.App.Tests.Fakes;
using Upkeep.App.ViewModels;

namespace Upkeep.App.Tests.ViewModels;

public class ScanActivityTests
{
    private readonly ScanActivity _activity = new(new FakeLocalizationService());

    [Fact]
    public async Task RunAsync_Finishes_ReportsSuccessAndStopsRunning()
    {
        bool sawRunning = false;

        bool finished = await _activity.RunAsync("Label", _ =>
        {
            sawRunning = _activity.IsRunning;
            return Task.CompletedTask;
        }, CancellationToken.None);

        Assert.True(finished);
        Assert.True(sawRunning);
        Assert.False(_activity.IsRunning);
        Assert.False(_activity.ShowCancelled);
    }

    [Fact]
    public async Task Cancel_WhileRunning_StopsTheWorkAndSaysSo()
    {
        var run = _activity.RunAsync("Label", token => Task.Delay(Timeout.Infinite, token), CancellationToken.None);

        _activity.CancelCommand.Execute(null);

        Assert.False(await run);
        Assert.True(_activity.ShowCancelled);
    }

    [Fact]
    public async Task Cancel_WorkThatCannotBeCancelled_IsIgnored()
    {
        var release = new TaskCompletionSource();
        var run = _activity.RunAsync("Label", _ => release.Task, CancellationToken.None, canCancel: false);

        _activity.CancelCommand.Execute(null);
        release.SetResult();

        Assert.True(await run);
        Assert.False(_activity.WasCancelled);
    }

    [Fact]
    public async Task RunAsync_CallerCancels_RethrowsRatherThanSayingTheUserDid()
    {
        using var caller = new CancellationTokenSource();
        var run = _activity.RunAsync("Label", token => Task.Delay(Timeout.Infinite, token), caller.Token);

        await caller.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.False(_activity.WasCancelled);
    }

    [Fact]
    public async Task RunAsync_AgainAfterACancel_ClearsTheCancelledNote()
    {
        var first = _activity.RunAsync("Label", token => Task.Delay(Timeout.Infinite, token), CancellationToken.None);
        _activity.CancelCommand.Execute(null);
        await first;

        await _activity.RunAsync("Label", _ => Task.CompletedTask, CancellationToken.None);

        Assert.False(_activity.ShowCancelled);
    }

    [Fact]
    public void Report_InQuickSuccession_KeepsOnlyTheFirst()
    {
        // Scanners report once per folder; only one update per interval reaches the page.
        _activity.Report(new FileScanProgress(@"C:\a", 10));
        _activity.Report(new FileScanProgress(@"C:\b", 20));

        Assert.Equal("ScanFilesCheckedFormat(10)", _activity.Detail);
    }
}
