using Upkeep.App.Core.Reminders;
using Upkeep.App.Tests.Fakes;
using Upkeep.App.ViewModels;

namespace Upkeep.App.Tests.ViewModels;

public class ReminderViewModelTests
{
    private readonly FakeReminderSchedule _schedule = new();

    private ReminderViewModel Create(string? exe = @"C:\Upkeep\Upkeep.App.exe") =>
        new(_schedule, new FakeLocalizationService(), new FakeAppLogger(), exe);

    [Fact]
    public async Task Load_ReadsTaskScheduler_NotASavedSetting()
    {
        _schedule.Scheduled = true;
        var viewModel = Create();

        await viewModel.LoadAsync(CancellationToken.None);

        Assert.True(viewModel.IsEnabled);
    }

    [Fact]
    public async Task On_SchedulesThisExe()
    {
        var viewModel = Create();

        await viewModel.SetEnabledAsync(true, CancellationToken.None);

        Assert.True(viewModel.IsEnabled);
        Assert.Equal(@"C:\Upkeep\Upkeep.App.exe", _schedule.ScheduledPath);
        Assert.Null(viewModel.StatusMessage);
    }

    [Fact]
    public async Task Off_RemovesTheTask()
    {
        _schedule.Scheduled = true;
        var viewModel = Create();

        await viewModel.SetEnabledAsync(false, CancellationToken.None);

        Assert.False(viewModel.IsEnabled);
    }

    [Fact]
    public async Task Refused_SaysSoAndShowsWhatTaskSchedulerHas()
    {
        _schedule.Succeeds = false;
        var viewModel = Create();

        await viewModel.SetEnabledAsync(true, CancellationToken.None);

        Assert.False(viewModel.IsEnabled);
        Assert.Equal("SettingsReminderRefused", viewModel.StatusMessage);
    }

    [Fact]
    public async Task NoKnownExePath_RefusesRatherThanScheduleNothing()
    {
        var viewModel = Create(exe: null);

        await viewModel.SetEnabledAsync(true, CancellationToken.None);

        Assert.False(viewModel.IsEnabled);
        Assert.Null(_schedule.ScheduledPath);
    }
}

public sealed class FakeReminderSchedule : IReminderSchedule
{
    public bool Scheduled { get; set; }

    public bool Succeeds { get; set; } = true;

    public string? ScheduledPath { get; private set; }

    public Task<bool> IsScheduledAsync(CancellationToken cancellationToken = default) => Task.FromResult(Scheduled);

    public Task<bool> ScheduleAsync(string executablePath, CancellationToken cancellationToken = default)
    {
        if (Succeeds)
        {
            ScheduledPath = executablePath;
            Scheduled = true;
        }

        return Task.FromResult(Succeeds);
    }

    public Task<bool> RemoveAsync(CancellationToken cancellationToken = default)
    {
        if (Succeeds)
        {
            Scheduled = false;
        }

        return Task.FromResult(Succeeds);
    }
}
