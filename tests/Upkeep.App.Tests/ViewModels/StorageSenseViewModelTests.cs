using Upkeep.App.Core.Sessions;
using Upkeep.App.Core.Storage;
using Upkeep.App.Tests.Fakes;
using Upkeep.App.ViewModels;

namespace Upkeep.App.Tests.ViewModels;

public class StorageSenseViewModelTests : IDisposable
{
    private readonly string _journalDirectory = Path.Combine(Path.GetTempPath(), $"upkeep-sense-vm-{Guid.NewGuid():N}");
    private readonly FakeStorageSenseSettings _settings = new();
    private readonly SessionJournal _journal;

    public StorageSenseViewModelTests() => _journal = new SessionJournal(_journalDirectory);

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

    private StorageSenseViewModel Create() => new(_settings, _journal, new FakeLocalizationService(), new FakeAppLogger());

    [Theory]
    [InlineData(1, "CleanupStorageSenseDaily")]
    [InlineData(7, "CleanupStorageSenseWeekly")]
    [InlineData(30, "CleanupStorageSenseMonthly")]
    [InlineData(0, "CleanupStorageSenseLowSpace")]
    [InlineData(null, "CleanupStorageSenseLowSpace")]
    public void On_SaysHowOftenWindowsCleans(int? cadence, string expected)
    {
        _settings.State = new StorageSenseState(true, cadence, false);

        var viewModel = Create();

        Assert.True(viewModel.IsEnabled);
        Assert.Equal(expected, viewModel.Detail);
    }

    [Fact]
    public void Off_SaysWhatTurningItOnWouldDo() =>
        Assert.Equal("CleanupStorageSenseOff", Create().Detail);

    [Theory]
    [InlineData(true, "CleanupStorageSensePolicyOn")]
    [InlineData(false, "CleanupStorageSensePolicyOff")]
    public void SetByPolicy_HidesTheSwitch(bool enabled, string expected)
    {
        _settings.State = new StorageSenseState(enabled, 7, true);

        var viewModel = Create();

        Assert.False(viewModel.IsSwitchVisible);
        Assert.Equal(expected, viewModel.Detail);
    }

    [Fact]
    public async Task SetEnabled_JournalsACompletedRevertableSession()
    {
        var viewModel = Create();

        await viewModel.SetEnabledAsync(true, CancellationToken.None);

        Assert.True(viewModel.IsEnabled);
        Assert.Equal([true], _settings.Changes);
        var session = Assert.Single(await _journal.ListAsync());
        Assert.Equal(SessionKind.Cleanup, session.Kind);
        Assert.NotNull(session.CompletedAt);
        var entry = Assert.IsType<SystemSettingChangedEntry>(Assert.Single(session.Entries));
        Assert.Equal(StorageSenseSettingIds.Enabled, entry.SettingId);
        Assert.Equal(bool.FalseString, entry.PreviousValue);
        Assert.True(entry.Completed);
    }

    [Fact]
    public async Task SetEnabled_Refused_SaysSoAndShowsWhatWindowsHas()
    {
        _settings.Succeeds = false;
        var viewModel = Create();

        await viewModel.SetEnabledAsync(true, CancellationToken.None);

        Assert.False(viewModel.IsEnabled);
        Assert.Equal("CleanupStorageSenseRefused", viewModel.StatusMessage);
        var entry = Assert.Single(Assert.Single(await _journal.ListAsync()).Entries);
        Assert.False(entry.Completed);
    }

    [Fact]
    public async Task SetEnabled_AlreadyThatWay_WritesNothing()
    {
        var viewModel = Create();

        await viewModel.SetEnabledAsync(false, CancellationToken.None);

        Assert.Empty(_settings.Changes);
        Assert.Empty(await _journal.ListAsync());
    }
}
