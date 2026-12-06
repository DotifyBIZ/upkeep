using Upkeep.App.Core.Drivers;
using Upkeep.App.Core.Health;
using Upkeep.App.Core.Performance;
using Upkeep.App.Core.Sessions;
using Upkeep.App.Core.Storage;
using Upkeep.App.Core.Updates;
using Upkeep.App.Tests.Fakes;
using Upkeep.App.ViewModels;

namespace Upkeep.App.Tests.ViewModels;

public class HomeViewModelTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 9, 17, 8, 0, 0, TimeSpan.Zero);

    /// <summary>Not checked first (startup and drivers, nothing read this run), then the good ones,
    /// each group in its own order.</summary>
    private static readonly string[] ExpectedCheckOrder =
    [
        "HomeCheckStartup", "HomeCheckDrivers",
        "HomeCheckDisk", "HomeCheckCleanup", "HomeCheckWindowsUpdate", "HomeCheckRestart", "HomeCheckDriveHealth", "HomeCheckSecurity",
    ];

    private readonly string _journalDirectory = Path.Combine(Path.GetTempPath(), $"upkeep-home-vm-{Guid.NewGuid():N}");
    private readonly FakeDriveScanner _drives = new();
    private readonly FakeUpdateCheckService _updateCheck = new();
    private readonly FakeBootPerformanceSource _boot = new();
    private readonly DriverUpdateStatus _driverUpdates = new();
    private readonly FakeRegistryReader _registry = new();
    private readonly FakeMachineHealthReader _machine = new();
    private readonly FakeWindowsUiLauncher _launcher = new();
    private readonly SessionJournal _journal;

    public HomeViewModelTests() => _journal = new SessionJournal(_journalDirectory, new FixedTimeProvider(Now));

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

    private HomeViewModel CreateViewModel() => new(
        _drives,
        _updateCheck,
        _journal,
        _boot,
        _driverUpdates,
        _registry,
        _machine,
        _launcher,
        new FakeLocalizationService(),
        new FakeAppLogger(),
        new FixedTimeProvider(Now));

    private async Task<HomeViewModel> LoadedAsync()
    {
        var viewModel = CreateViewModel();
        await viewModel.LoadAsync(CancellationToken.None);
        return viewModel;
    }

    private async Task<SessionManifest> WriteCompletedCleanupAsync(DateTimeOffset completedAt, long freedBytes = 0)
    {
        var manifest = await _journal.StartAsync(SessionKind.Cleanup);
        manifest = manifest with { StartedAt = completedAt, CompletedAt = completedAt };

        if (freedBytes > 0)
        {
            var entry = new FileDeletedEntry("C:\\Temp\\a.tmp", freedBytes) { Completed = true };
            manifest = await _journal.AppendAsync(manifest, entry);
        }
        else
        {
            manifest = await _journal.SaveAsync(manifest);
        }

        return manifest;
    }

    private static HealthCheckDisplay CheckNamed(HomeViewModel viewModel, string nameKey) =>
        Assert.Single(viewModel.Checks, check => check.Name == nameKey);

    [Theory]
    [InlineData(0.5, false)]
    [InlineData(0.89, false)]
    [InlineData(0.90, true)]
    [InlineData(0.99, true)]
    public void IsDriveLow_IsUnderTenPercentFree(double usedFraction, bool expected) =>
        Assert.Equal(expected, HomeViewModel.IsDriveLow(usedFraction));

    [Fact]
    public void IsCleanupStale_AfterOneCalendarMonth()
    {
        Assert.False(HomeViewModel.IsCleanupStale(Now.AddDays(-29), Now));
        Assert.False(HomeViewModel.IsCleanupStale(Now.AddMonths(-1), Now));
        Assert.True(HomeViewModel.IsCleanupStale(Now.AddMonths(-1).AddMinutes(-1), Now));
    }

    [Fact]
    public async Task LoadAsync_NothingEverHappened_GivesNoScore()
    {
        // A score would only count defaults; the first-run card says so instead.
        _drives.Drives.Add(new DriveSnapshot("C:", "C:\\", 512_000_000_000, 200_000_000_000));

        var viewModel = await LoadedAsync();

        Assert.True(viewModel.IsFirstRun);
        Assert.False(viewModel.HasChecks);
        Assert.Empty(viewModel.Checks);
    }

    [Fact]
    public void BeforeAnyLoad_ShowsNeitherChecksNorFirstRun()
    {
        var viewModel = CreateViewModel();

        Assert.False(viewModel.HasChecks);
        Assert.False(viewModel.IsFirstRun);
    }

    [Fact]
    public async Task LoadAsync_ListsProblemsFirstAndCountsTheGoodOnes()
    {
        _drives.Drives.Add(new DriveSnapshot("C:", "C:\\", 512_000_000_000, 200_000_000_000));
        await WriteCompletedCleanupAsync(Now.AddDays(-2), freedBytes: 1024);

        var viewModel = await LoadedAsync();

        Assert.True(viewModel.HasChecks);
        Assert.Equal(
            ExpectedCheckOrder,
            viewModel.Checks.Select(check => check.Name));

        // Startup and drivers aren't checked yet; the other six are known and fine. No battery, no row.
        Assert.Equal("HomeScoreFormat(6|8)", viewModel.ScoreHeadline);
    }

    [Fact]
    public async Task Row_IsAnnouncedWithItsStatusAndDetail()
    {
        await WriteCompletedCleanupAsync(Now.AddDays(-2));

        var viewModel = await LoadedAsync();

        Assert.Equal("HomeCheckUpdatesOn", CheckNamed(viewModel, "HomeCheckWindowsUpdate").Detail);
        Assert.Equal("HomeCheckWindowsUpdate: HomeStatusGood. HomeCheckUpdatesOn", CheckNamed(viewModel, "HomeCheckWindowsUpdate").ToString());
    }

    [Fact]
    public async Task DiskCheck_FullestDriveUnderTenPercentFree_OffersLargeFiles()
    {
        await WriteCompletedCleanupAsync(Now.AddDays(-2));
        _drives.Drives.Add(new DriveSnapshot("C:", "C:\\", 512_000_000_000, 200_000_000_000));
        _drives.Drives.Add(new DriveSnapshot("Data", "D:\\", 1_000_000_000_000, 20_000_000_000)); // 98% used, labelled

        var disk = CheckNamed(await LoadedAsync(), "HomeCheckDisk");

        Assert.Equal(HealthStatus.Attention, disk.Status);
        Assert.StartsWith("HomeCheckDiskFormat(D:|", disk.Detail, StringComparison.Ordinal);
        Assert.Equal("Files", disk.ActionTarget);
    }

    [Fact]
    public async Task DiskCheck_RoomEverywhere_IsGoodWithNoAction()
    {
        await WriteCompletedCleanupAsync(Now.AddDays(-2));
        _drives.Drives.Add(new DriveSnapshot("C:", "C:\\", 512_000_000_000, 200_000_000_000));

        var disk = CheckNamed(await LoadedAsync(), "HomeCheckDisk");

        Assert.True(disk.IsGood);
        Assert.False(disk.HasAction);
    }

    [Fact]
    public async Task DiskCheck_NoDrivesRead_SaysNotChecked()
    {
        await WriteCompletedCleanupAsync(Now.AddDays(-2));

        Assert.True(CheckNamed(await LoadedAsync(), "HomeCheckDisk").IsNotChecked);
    }

    [Fact]
    public async Task CleanupCheck_Recent_IsGoodAndSaysWhatWasFreed()
    {
        await WriteCompletedCleanupAsync(Now.AddDays(-2), freedBytes: 1024);

        var cleanup = CheckNamed(await LoadedAsync(), "HomeCheckCleanup");

        Assert.True(cleanup.IsGood);
        Assert.StartsWith("HomeCheckCleanupFreedFormat", cleanup.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CleanupCheck_NothingFreed_ShowsOnlyTheDate()
    {
        // Claiming "0 B freed" would be a small lie in an otherwise honest line.
        await WriteCompletedCleanupAsync(Now.AddDays(-1));

        var cleanup = CheckNamed(await LoadedAsync(), "HomeCheckCleanup");

        Assert.DoesNotContain("Freed", cleanup.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CleanupCheck_OverAMonthAgo_OffersACleanup()
    {
        await WriteCompletedCleanupAsync(Now.AddDays(-40), freedBytes: 1024);

        var cleanup = CheckNamed(await LoadedAsync(), "HomeCheckCleanup");

        Assert.True(cleanup.IsAttention);
        Assert.Equal("Cleanup", cleanup.ActionTarget);
    }

    [Fact]
    public async Task CleanupCheck_OnlyAnUnfinishedCleanup_CountsAsNone()
    {
        // Started but never completed: the session exists, but nothing was cleaned.
        await _journal.StartAsync(SessionKind.Cleanup);

        var cleanup = CheckNamed(await LoadedAsync(), "HomeCheckCleanup");

        Assert.True(cleanup.IsAttention);
        Assert.Equal("HomeCheckNeverCleaned", cleanup.Detail);
    }

    [Fact]
    public async Task CleanupCheck_OnlyAStorageSenseSwitch_CountsAsNone()
    {
        // Switching Storage Sense is journaled under Cleanup so History groups it there; it cleaned nothing.
        var manifest = await _journal.StartAsync(SessionKind.Cleanup);
        manifest = await _journal.AppendAsync(manifest, new SystemSettingChangedEntry("storage-sense", "False", "True") { Completed = true });
        await _journal.SaveAsync(manifest with { CompletedAt = Now.AddDays(-1) });

        var cleanup = CheckNamed(await LoadedAsync(), "HomeCheckCleanup");

        Assert.Equal("HomeCheckNeverCleaned", cleanup.Detail);
    }

    [Fact]
    public async Task StartupCheck_NotMeasuredThisRun_SaysSoAndNeverPrompts()
    {
        await WriteCompletedCleanupAsync(Now.AddDays(-2));

        var startup = CheckNamed(await LoadedAsync(), "HomeCheckStartup");

        Assert.True(startup.IsNotChecked);
        Assert.Equal("Startup", startup.ActionTarget);
        Assert.False(Assert.Single(_boot.Reads));
    }

    [Theory]
    [InlineData(false, HealthStatus.Good)]
    [InlineData(true, HealthStatus.Attention)]
    public async Task StartupCheck_FollowsWindowsOwnVerdictOnTheLastStart(bool degraded, HealthStatus expected)
    {
        await WriteCompletedCleanupAsync(Now.AddDays(-2));
        _boot.AlreadyElevated = true;
        _boot.Available = new BootPerformance(
            [new BootRecord(Now.AddHours(-1), TimeSpan.FromSeconds(48), degraded), new BootRecord(Now.AddDays(-1), TimeSpan.FromSeconds(30), !degraded)],
            []);

        var startup = CheckNamed(await LoadedAsync(), "HomeCheckStartup");

        Assert.Equal(expected, startup.Status);
        Assert.Equal("HomeCheckStartupFormat(CommonSecondsFormat(48))", startup.Detail);
    }

    [Fact]
    public async Task StartupCheck_WindowsHasNoTimings_SaysSoWithNothingToDo()
    {
        await WriteCompletedCleanupAsync(Now.AddDays(-2));
        _boot.AlreadyElevated = true;
        _boot.Available = BootPerformance.Empty;

        var startup = CheckNamed(await LoadedAsync(), "HomeCheckStartup");

        Assert.True(startup.IsNotChecked);
        Assert.False(startup.HasAction);
    }

    [Fact]
    public async Task DriversCheck_NotSearchedThisRun_OffersACheck()
    {
        await WriteCompletedCleanupAsync(Now.AddDays(-2));

        var drivers = CheckNamed(await LoadedAsync(), "HomeCheckDrivers");

        Assert.True(drivers.IsNotChecked);
        Assert.Equal("Drivers", drivers.ActionTarget);
    }

    [Theory]
    [InlineData(0, HealthStatus.Good)]
    [InlineData(2, HealthStatus.Attention)]
    public async Task DriversCheck_UsesTheLastSearch(int found, HealthStatus expected)
    {
        await WriteCompletedCleanupAsync(Now.AddDays(-2));
        _driverUpdates.Record(found, Now.AddMinutes(-5));

        Assert.Equal(expected, CheckNamed(await LoadedAsync(), "HomeCheckDrivers").Status);
    }

    [Fact]
    public async Task WindowsUpdateCheck_Paused_SaysUntilWhen()
    {
        await WriteCompletedCleanupAsync(Now.AddDays(-2));
        _registry.Strings[(WindowsUpdatePolicy.PauseKeyPath, WindowsUpdatePolicy.PauseExpiryValueName)] =
            WindowsUpdatePolicy.FormatTime(Now.AddDays(5));

        var update = CheckNamed(await LoadedAsync(), "HomeCheckWindowsUpdate");

        Assert.True(update.IsAttention);
        Assert.StartsWith("HomeCheckUpdatesPausedFormat", update.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WindowsUpdateCheck_PauseThatHasRunOut_IsGood()
    {
        await WriteCompletedCleanupAsync(Now.AddDays(-2));
        _registry.Strings[(WindowsUpdatePolicy.PauseKeyPath, WindowsUpdatePolicy.PauseExpiryValueName)] =
            WindowsUpdatePolicy.FormatTime(Now.AddDays(-1));

        Assert.True(CheckNamed(await LoadedAsync(), "HomeCheckWindowsUpdate").IsGood);
    }

    [Fact]
    public async Task LoadAsync_NoSessionsEver_RecentActivityIsEmptyAndSaysSo()
    {
        var viewModel = await LoadedAsync();

        Assert.Empty(viewModel.RecentActivity);
        Assert.True(viewModel.HasNoRecentActivity);
    }

    [Fact]
    public void BeforeAnyLoad_DoesNotClaimThereIsNothing()
    {
        // The empty-state message would be a lie told before the journal was ever actually read.
        var viewModel = CreateViewModel();

        Assert.False(viewModel.HasNoRecentActivity);
    }

    [Fact]
    public async Task LoadAsync_SeveralSessions_ShowsTheThreeMostRecent()
    {
        for (int i = 0; i < 5; i++)
        {
            await WriteCompletedCleanupAsync(Now.AddDays(-i));
        }

        var viewModel = await LoadedAsync();

        Assert.Equal(3, viewModel.RecentActivity.Count);
        Assert.False(viewModel.HasNoRecentActivity);
    }

    [Theory]
    [InlineData(5, "HomeGreetingMorning")]
    [InlineData(11, "HomeGreetingMorning")]
    [InlineData(12, "HomeGreetingAfternoon")]
    [InlineData(17, "HomeGreetingAfternoon")]
    [InlineData(18, "HomeGreetingEvening")]
    [InlineData(22, "HomeGreetingEvening")]
    [InlineData(23, "HomeGreetingNight")]
    [InlineData(0, "HomeGreetingNight")]
    [InlineData(4, "HomeGreetingNight")]
    public void GreetingKeyFor_PicksTheGreetingForThatHour(int hour, string expectedKey) =>
        Assert.Equal(expectedKey, HomeViewModel.GreetingKeyFor(hour));

    [Fact]
    public void GreetingKeyFor_CoversEveryHourOfTheDay()
    {
        // No hour may fall through to an empty greeting on the first screen of the app.
        for (int hour = 0; hour < 24; hour++)
        {
            Assert.False(string.IsNullOrEmpty(HomeViewModel.GreetingKeyFor(hour)));
        }
    }

    [Fact]
    public async Task GoodChecks_AreFoldedUntilAskedFor()
    {
        await WriteCompletedCleanupAsync(Now.AddDays(-2));
        _drives.Drives.Add(new DriveSnapshot("C:", "C:\\", 512_000_000_000, 200_000_000_000));

        var viewModel = await LoadedAsync();

        Assert.Equal(ExpectedCheckOrder[..2], viewModel.OpenChecks.Select(check => check.Name));
        Assert.Equal(6, viewModel.GoodChecks.Count);
        Assert.False(viewModel.IsGoodChecksVisible);
        Assert.Equal("HomeShowGoodChecksFormat(6)", viewModel.GoodChecksToggleLabel);

        viewModel.ToggleGoodChecksCommand.Execute(null);

        Assert.True(viewModel.IsGoodChecksVisible);
        Assert.Equal("HomeHideGoodChecksFormat(6)", viewModel.GoodChecksToggleLabel);
    }

    [Fact]
    public async Task GoodChecks_ReloadKeepsWhetherTheyWereShown()
    {
        await WriteCompletedCleanupAsync(Now.AddDays(-2));
        var viewModel = await LoadedAsync();
        viewModel.ToggleGoodChecksCommand.Execute(null);

        await viewModel.LoadAsync(CancellationToken.None);

        Assert.True(viewModel.IsGoodChecksVisible);
        Assert.StartsWith("HomeHideGoodChecksFormat", viewModel.GoodChecksToggleLabel, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HomeViewModel.RebootRequiredKey)]
    [InlineData(HomeViewModel.RebootPendingKey)]
    public async Task RestartCheck_EitherFlag_OffersWindowsUpdate(string key)
    {
        await WriteCompletedCleanupAsync(Now.AddDays(-2));
        _registry.Keys.Add(key);

        var viewModel = await LoadedAsync();
        var restart = CheckNamed(viewModel, "HomeCheckRestart");

        Assert.True(restart.IsAttention);
        Assert.Equal("WindowsUpdateSettings", restart.ActionTarget);
        Assert.Same(restart, viewModel.Checks[0]);
    }

    [Theory]
    [InlineData(DiskHealth.Warning)]
    [InlineData(DiskHealth.Unhealthy)]
    public async Task DriveHealthCheck_ADiskReportsAProblem_NamesIt(DiskHealth health)
    {
        await WriteCompletedCleanupAsync(Now.AddDays(-2));
        _machine.Disks.Add(new DiskHealthReading("Old HDD", health));

        var drive = CheckNamed(await LoadedAsync(), "HomeCheckDriveHealth");

        Assert.True(drive.IsAttention);
        Assert.Equal("HomeCheckDriveHealthProblemFormat(Old HDD)", drive.Detail);
    }

    [Fact]
    public async Task DriveHealthCheck_NoDiskReports_SaysNotChecked()
    {
        await WriteCompletedCleanupAsync(Now.AddDays(-2));
        _machine.Disks.Clear();

        Assert.True(CheckNamed(await LoadedAsync(), "HomeCheckDriveHealth").IsNotChecked);
    }

    [Theory]
    [InlineData(false, null, true, "HomeCheckSecurityAntivirusOff")]
    [InlineData(true, false, true, "HomeCheckSecurityDefinitionsOld")]
    [InlineData(true, true, false, "HomeCheckSecurityFirewallOff")]
    public async Task SecurityCheck_NamesTheFirstProblem(bool antivirusOn, bool? upToDate, bool firewallOn, string expected)
    {
        await WriteCompletedCleanupAsync(Now.AddDays(-2));
        _machine.Security = new SecurityState(antivirusOn, upToDate, firewallOn);

        var security = CheckNamed(await LoadedAsync(), "HomeCheckSecurity");

        Assert.True(security.IsAttention);
        Assert.Equal(expected, security.Detail);
        Assert.Equal("WindowsSecurity", security.ActionTarget);
    }

    [Fact]
    public async Task SecurityCheck_WindowsSaysNothing_IsNotCalledGood()
    {
        await WriteCompletedCleanupAsync(Now.AddDays(-2));
        _machine.Security = SecurityState.Unknown;

        Assert.True(CheckNamed(await LoadedAsync(), "HomeCheckSecurity").IsNotChecked);
    }

    [Theory]
    [InlineData(38510, false)]
    [InlineData(30000, true)]
    public async Task BatteryCheck_WornBelowEightyPercent(long fullCharge, bool worn)
    {
        await WriteCompletedCleanupAsync(Now.AddDays(-2));
        _machine.Battery = new BatteryHealth(47700, fullCharge);

        var battery = CheckNamed(await LoadedAsync(), "HomeCheckBattery");

        Assert.Equal(worn, battery.IsAttention);
        Assert.StartsWith("HomeCheckBatteryFormat(", battery.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("WindowsUpdateSettings", "ms-settings:windowsupdate")]
    [InlineData("WindowsSecurity", "windowsdefender:")]
    public void OpenWindowsPage_OpensWindowsOwnPage(string target, string expected)
    {
        var viewModel = CreateViewModel();

        Assert.True(viewModel.OpenWindowsPage(target));
        Assert.Equal(expected, Assert.Single(_launcher.Opened).Target);
    }

    [Theory]
    [InlineData("Drivers")]
    [InlineData(null)]
    public void OpenWindowsPage_UpkeepSection_IsLeftToThePage(string? target)
    {
        var viewModel = CreateViewModel();

        Assert.False(viewModel.OpenWindowsPage(target));
        Assert.Empty(_launcher.Opened);
    }
}
