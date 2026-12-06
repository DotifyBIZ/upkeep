using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Upkeep.App.Core.Abstractions;
using Upkeep.App.Core.Drivers;
using Upkeep.App.Core.Formatting;
using Upkeep.App.Core.Health;
using Upkeep.App.Core.Logging;
using Upkeep.App.Core.Performance;
using Upkeep.App.Core.Platform;
using Upkeep.App.Core.Sessions;
using Upkeep.App.Core.Storage;
using Upkeep.App.Core.Updates;

namespace Upkeep.App.ViewModels;

/// <summary>
/// Home: five checks on how this PC stands, what Upkeep did recently, and the drives.
/// <para>
/// The score is a count of checks that look good, never a number out of 100: every check is a
/// fact Upkeep already holds, so there is nothing to weight and nothing to invent. Home only reads
/// what is already there — drive usage, the journal, the HKLM pause value, and whatever Speed check
/// and the driver search read earlier this run. It never scans and never raises an administrator
/// prompt; a check it can't back up says "Not checked" rather than guessing.
/// </para>
/// </summary>
public sealed partial class HomeViewModel : ObservableObject
{
    /// <summary>A drive at or beyond this usage (under 10% free) is running low.</summary>
    private const double LowDiskThreshold = 0.90;

    private readonly IDriveScanner _driveScanner;
    private readonly IUpdateCheckService _updateCheckService;
    private readonly ISessionJournal _journal;
    private readonly IBootPerformanceSource _bootPerformance;
    private readonly DriverUpdateStatus _driverUpdates;
    private readonly IRegistryProbe _registry;
    private readonly IMachineHealthReader _machineHealth;
    private readonly IWindowsUiLauncher _launcher;
    private readonly ILocalizationService _localization;
    private readonly IAppLogger _logger;
    private readonly TimeProvider _timeProvider;

    [ObservableProperty]
    public partial string GreetingDisplay { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasUpdateAvailable { get; set; }

    [ObservableProperty]
    public partial string UpdateBannerMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    /// <summary>"3 of 5 checks look good".</summary>
    [ObservableProperty]
    public partial string ScoreHeadline { get; set; } = string.Empty;

    /// <summary>True once the checks are worth showing: loaded, and not a first run.</summary>
    [ObservableProperty]
    public partial bool HasChecks { get; set; }

    /// <summary>Upkeep has never done anything here, so there is no score to give yet.</summary>
    [ObservableProperty]
    public partial bool IsFirstRun { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoRecentActivity))]
    public partial bool HasLoadedActivity { get; set; }

    /// <summary>Every check, problems first: what the bar beside the headline draws.</summary>
    public ObservableCollection<HealthCheckDisplay> Checks { get; } = [];

    /// <summary>Checks that need a look or couldn't be made — always shown.</summary>
    public ObservableCollection<HealthCheckDisplay> OpenChecks { get; } = [];

    /// <summary>Checks that look good, folded away until asked for.</summary>
    public ObservableCollection<HealthCheckDisplay> GoodChecks { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGoodChecksVisible))]
    public partial bool HasGoodChecks { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGoodChecksVisible))]
    public partial bool IsGoodChecksExpanded { get; set; }

    public bool IsGoodChecksVisible => HasGoodChecks && IsGoodChecksExpanded;

    /// <summary>"Show the 6 that look good" or "Hide the 6 that look good".</summary>
    [ObservableProperty]
    public partial string GoodChecksToggleLabel { get; set; } = string.Empty;

    public ObservableCollection<DriveDisplay> Drives { get; } = [];

    public ObservableCollection<HistorySessionDisplay> RecentActivity { get; } = [];

    /// <summary>The empty-state message is only honest once a load has actually happened.</summary>
    public bool HasNoRecentActivity => HasLoadedActivity && RecentActivity.Count == 0;

    private string? _releaseUrl;

    public HomeViewModel(
        IDriveScanner driveScanner,
        IUpdateCheckService updateCheckService,
        ISessionJournal journal,
        IBootPerformanceSource bootPerformance,
        DriverUpdateStatus driverUpdates,
        IRegistryProbe registry,
        IMachineHealthReader machineHealth,
        IWindowsUiLauncher launcher,
        ILocalizationService localization,
        IAppLogger logger,
        TimeProvider? timeProvider = null)
    {
        _driveScanner = driveScanner;
        _updateCheckService = updateCheckService;
        _journal = journal;
        _bootPerformance = bootPerformance;
        _driverUpdates = driverUpdates;
        _registry = registry;
        _machineHealth = machineHealth;
        _launcher = launcher;
        _localization = localization;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        GreetingDisplay = _localization.GetString(GreetingKeyFor(DateTime.Now.Hour));
    }

    /// <summary>Which greeting applies, by local hour. Separated out so it is testable without a clock.</summary>
    public static string GreetingKeyFor(int hour) => hour switch
    {
        >= 5 and < 12 => "HomeGreetingMorning",
        >= 12 and < 18 => "HomeGreetingAfternoon",
        >= 18 and < 23 => "HomeGreetingEvening",
        _ => "HomeGreetingNight",
    };

    /// <summary>A cleanup is due once a calendar month has passed — the rhythm Milestones counts in.</summary>
    public static bool IsCleanupStale(DateTimeOffset lastCompletedCleanupAt, DateTimeOffset now) =>
        now > lastCompletedCleanupAt.AddMonths(1);

    /// <summary>A drive at or beyond <see cref="LowDiskThreshold"/> usage is running low.</summary>
    public static bool IsDriveLow(double usedFraction) => usedFraction >= LowDiskThreshold;

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        IsLoading = true;
        try
        {
            var drives = _driveScanner.GetFixedDrives();
            LoadDrives(drives);

            // Started together: none needs elevation, and the first battery read takes a second.
            var disksTask = _machineHealth.ReadDisksAsync(cancellationToken);
            var securityTask = _machineHealth.ReadSecurityAsync(cancellationToken);
            var batteryTask = _machineHealth.ReadBatteryAsync(cancellationToken);

            var sessions = await LoadFromJournalAsync(cancellationToken);

            // Never prompts: the timings come only if the helper is already running or Speed check
            // read them earlier this run.
            await _bootPerformance.ReadAsync(allowPrompt: false, cancellationToken);

            var machine = new MachineReadings(await disksTask, await securityTask, await batteryTask);
            BuildChecks(drives, sessions, machine);
            await CheckForUpdateAsync(cancellationToken);
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void LoadDrives(IReadOnlyList<DriveSnapshot> drives)
    {
        Drives.Clear();

        foreach (var drive in drives)
        {
            string summary = _localization.GetString(
                "DriveFreeOfTotalFormat",
                ByteSize.Format(drive.FreeBytes),
                ByteSize.Format(drive.TotalBytes));

            Drives.Add(new DriveDisplay(drive.Name, summary, drive.UsedFraction));
        }
    }

    /// <summary>
    /// Reads the journal already on disk — no rescan. One read backs both the cleanup check and
    /// the activity list. Null when the journal can't be read, which is not the same as empty.
    /// </summary>
    private async Task<IReadOnlyList<SessionManifest>?> LoadFromJournalAsync(CancellationToken cancellationToken)
    {
        RecentActivity.Clear();

        // Reset, so a reload that finds sessions clears an empty-state message left by one that
        // didn't: setting this to true when it is already true raises no change notification.
        HasLoadedActivity = false;

        try
        {
            var sessions = await _journal.ListAsync(cancellationToken);

            // Newest first already, per the journal's own contract — Home just takes the front of it.
            foreach (var session in sessions.Take(3))
            {
                RecentActivity.Add(HistoryViewModel.BuildDisplay(session, _localization));
            }

            return sessions;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await _logger.LogWarningAsync($"Home could not read session history: {ex.Message}", cancellationToken);
            return null;
        }
        finally
        {
            HasLoadedActivity = true;
        }
    }

    private sealed record MachineReadings(IReadOnlyList<DiskHealthReading> Disks, SecurityState Security, BatteryHealth? Battery);

    private void BuildChecks(IReadOnlyList<DriveSnapshot> drives, IReadOnlyList<SessionManifest>? sessions, MachineReadings machine)
    {
        Checks.Clear();
        OpenChecks.Clear();
        GoodChecks.Clear();

        // Nothing has ever happened here, so a score would only count defaults. Say so instead.
        IsFirstRun = sessions is { Count: 0 };
        if (IsFirstRun)
        {
            HasChecks = false;
            return;
        }

        var checks = new List<HealthCheckDisplay>
        {
            DiskCheck(drives),
            CleanupCheck(sessions),
            StartupCheck(_bootPerformance.Cached),
            DriversCheck(),
            WindowsUpdateCheck(),
            RestartCheck(),
            DriveHealthCheck(machine.Disks),
            SecurityCheck(machine.Security),
        };

        // A desktop has no battery, and a check that can't apply isn't one it failed.
        if (machine.Battery is not null)
        {
            checks.Add(BatteryCheck(machine.Battery));
        }

        // Problems first, then what couldn't be checked, then the good ones; OrderBy is stable,
        // so each group keeps the order above.
        foreach (var check in checks.OrderBy(check => check.Status switch
        {
            HealthStatus.Attention => 0,
            HealthStatus.NotChecked => 1,
            _ => 2,
        }))
        {
            Checks.Add(check);
            (check.IsGood ? GoodChecks : OpenChecks).Add(check);
        }

        ScoreHeadline = _localization.GetString("HomeScoreFormat", GoodChecks.Count, Checks.Count);
        HasGoodChecks = GoodChecks.Count > 0;
        UpdateGoodChecksToggleLabel();
        HasChecks = true;
    }

    [RelayCommand]
    private void ToggleGoodChecks()
    {
        IsGoodChecksExpanded = !IsGoodChecksExpanded;
        UpdateGoodChecksToggleLabel();
    }

    private void UpdateGoodChecksToggleLabel() =>
        GoodChecksToggleLabel = _localization.GetString(
            IsGoodChecksExpanded ? "HomeHideGoodChecksFormat" : "HomeShowGoodChecksFormat",
            GoodChecks.Count);

    /// <summary>Opens one of Windows' own pages a check points to. Returns false for a target that
    /// isn't one of them, so the page can treat it as one of Upkeep's own sections.</summary>
    public bool OpenWindowsPage(string? target)
    {
        string? uri = target switch
        {
            "WindowsUpdateSettings" => WindowsUiLauncher.WindowsUpdate,
            "WindowsSecurity" => WindowsSecurityUri,
            _ => null,
        };

        if (uri is null)
        {
            return false;
        }

        _launcher.Open(uri);
        return true;
    }

    /// <summary>Opens the Windows Security app, where antivirus and firewall are actually managed.</summary>
    private const string WindowsSecurityUri = "windowsdefender:";

    /// <summary>The flags Windows Update and component servicing set while a restart is owed.</summary>
    private HealthCheckDisplay RestartCheck()
    {
        bool pending =
            _registry.KeyExists(RegistryHiveName.LocalMachine, RebootRequiredKey)
            || _registry.KeyExists(RegistryHiveName.LocalMachine, RebootPendingKey);

        return pending
            ? Check("HomeCheckRestart", _localization.GetString("HomeCheckRestartPending"), HealthStatus.Attention, "HomeActionOpenWindowsUpdate", "WindowsUpdateSettings")
            : Check("HomeCheckRestart", _localization.GetString("HomeCheckRestartNone"), HealthStatus.Good);
    }

    public const string RebootRequiredKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired";
    public const string RebootPendingKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending";

    /// <summary>The disks' own health status, as Windows' storage stack reports it.</summary>
    private HealthCheckDisplay DriveHealthCheck(IReadOnlyList<DiskHealthReading> disks) =>
        MachineHealthInterpreter.Worst(disks) switch
        {
            DiskHealth.Healthy => Check("HomeCheckDriveHealth", _localization.GetString("HomeCheckDriveHealthGood"), HealthStatus.Good),
            DiskHealth.Unknown => Check("HomeCheckDriveHealth", _localization.GetString("HomeCheckDriveHealthUnknown"), HealthStatus.NotChecked),
            _ => Check(
                "HomeCheckDriveHealth",
                _localization.GetString("HomeCheckDriveHealthProblemFormat", disks.First(disk => disk.Health is DiskHealth.Unhealthy or DiskHealth.Warning).Name),
                HealthStatus.Attention),
        };

    /// <summary>Antivirus and firewall, as Windows Security reports them. The first problem is named.</summary>
    private HealthCheckDisplay SecurityCheck(SecurityState security)
    {
        string? problem = security switch
        {
            { AntivirusOn: false } => "HomeCheckSecurityAntivirusOff",
            { AntivirusUpToDate: false } => "HomeCheckSecurityDefinitionsOld",
            { FirewallOn: false } => "HomeCheckSecurityFirewallOff",
            _ => null,
        };

        if (problem is not null)
        {
            return Check("HomeCheckSecurity", _localization.GetString(problem), HealthStatus.Attention, "HomeActionOpenWindowsSecurity", "WindowsSecurity");
        }

        // Nothing wrong but nothing reported either is "not checked", never "good".
        return security.AntivirusOn is null || security.FirewallOn is null
            ? Check("HomeCheckSecurity", _localization.GetString("HomeCheckNotCheckedDetail"), HealthStatus.NotChecked, "HomeActionOpenWindowsSecurity", "WindowsSecurity")
            : Check("HomeCheckSecurity", _localization.GetString("HomeCheckSecurityGood"), HealthStatus.Good);
    }

    private HealthCheckDisplay BatteryCheck(BatteryHealth battery)
    {
        string detail = _localization.GetString(
            "HomeCheckBatteryFormat",
            (int)Math.Round(battery.Fraction * 100));

        return battery.IsWorn
            ? Check("HomeCheckBattery", detail, HealthStatus.Attention)
            : Check("HomeCheckBattery", detail, HealthStatus.Good);
    }

    private HealthCheckDisplay DiskCheck(IReadOnlyList<DriveSnapshot> drives)
    {
        var fullest = drives.MaxBy(drive => drive.UsedFraction);
        if (fullest is null)
        {
            return Check("HomeCheckDisk", _localization.GetString("HomeCheckNotCheckedDetail"), HealthStatus.NotChecked);
        }

        // The letter, not the label: "Local Disk" doesn't say which drive is running low.
        string detail = _localization.GetString(
            "HomeCheckDiskFormat",
            fullest.RootPath.TrimEnd('\\'),
            ByteSize.Format(fullest.FreeBytes),
            ByteSize.Format(fullest.TotalBytes));

        return IsDriveLow(fullest.UsedFraction)
            ? Check("HomeCheckDisk", detail, HealthStatus.Attention, "HomeActionFindLargeFiles", "Files")
            : Check("HomeCheckDisk", detail, HealthStatus.Good);
    }

    /// <summary>The last *completed* cleanup decides it — an interrupted one cleaned nothing.</summary>
    private HealthCheckDisplay CleanupCheck(IReadOnlyList<SessionManifest>? sessions)
    {
        if (sessions is null)
        {
            return Check("HomeCheckCleanup", _localization.GetString("HomeCheckNotCheckedDetail"), HealthStatus.NotChecked);
        }

        // Switching Storage Sense is journaled as a Cleanup session too, but it cleaned nothing.
        var last = sessions.FirstOrDefault(session =>
            session.Kind == SessionKind.Cleanup
            && session.CompletedAt is not null
            && !session.Entries.Any(entry => entry is SystemSettingChangedEntry));
        if (last?.CompletedAt is not DateTimeOffset completedAt)
        {
            return Check("HomeCheckCleanup", _localization.GetString("HomeCheckNeverCleaned"), HealthStatus.Attention, "HomeActionCleanUp", "Cleanup");
        }

        string when = completedAt.ToLocalTime().ToString("d", CultureInfo.CurrentCulture);

        // Nothing freed is reported as nothing, not as "0 B freed".
        string detail = last.FreedBytes > 0
            ? _localization.GetString("HomeCheckCleanupFreedFormat", when, ByteSize.Format(last.FreedBytes))
            : when;

        return IsCleanupStale(completedAt, _timeProvider.GetUtcNow())
            ? Check("HomeCheckCleanup", detail, HealthStatus.Attention, "HomeActionCleanUp", "Cleanup")
            : Check("HomeCheckCleanup", detail, HealthStatus.Good);
    }

    /// <summary>Windows' own verdict on the last start; Upkeep sets no threshold of its own.</summary>
    private HealthCheckDisplay StartupCheck(BootPerformance? performance)
    {
        if (performance is null)
        {
            return Check("HomeCheckStartup", _localization.GetString("HomeCheckStartupNotMeasured"), HealthStatus.NotChecked, "HomeActionOpenSpeedCheck", "Startup");
        }

        // Newest first, per BootPerformance.
        if (performance.Boots.Count == 0)
        {
            return Check("HomeCheckStartup", _localization.GetString("HomeCheckStartupNoTimings"), HealthStatus.NotChecked);
        }

        var last = performance.Boots[0];

        string seconds = _localization.GetString(
            "CommonSecondsFormat",
            last.Duration.TotalSeconds.ToString("0", CultureInfo.CurrentCulture));
        string detail = _localization.GetString("HomeCheckStartupFormat", seconds);

        return last.IsDegraded
            ? Check("HomeCheckStartup", detail, HealthStatus.Attention, "HomeActionReviewStartup", "Startup")
            : Check("HomeCheckStartup", detail, HealthStatus.Good);
    }

    private HealthCheckDisplay DriversCheck()
    {
        if (_driverUpdates.CheckedAt is null)
        {
            return Check("HomeCheckDrivers", _localization.GetString("HomeCheckNotCheckedDetail"), HealthStatus.NotChecked, "HomeActionCheck", "Drivers");
        }

        return _driverUpdates.UpdatesFound == 0
            ? Check("HomeCheckDrivers", _localization.GetString("HomeCheckDriversUpToDate"), HealthStatus.Good)
            : Check(
                "HomeCheckDrivers",
                _localization.GetString("HomeCheckDriversFoundFormat", _driverUpdates.UpdatesFound),
                HealthStatus.Attention,
                "HomeActionReviewDrivers",
                "Drivers");
    }

    /// <summary>Read from the same HKLM value Settings writes; readable without elevation.</summary>
    private HealthCheckDisplay WindowsUpdateCheck()
    {
        var expiry = WindowsUpdatePolicy.ParseTime(_registry.GetStringValue(
            RegistryHiveName.LocalMachine,
            WindowsUpdatePolicy.PauseKeyPath,
            WindowsUpdatePolicy.PauseExpiryValueName));

        if (expiry is DateTimeOffset until && WindowsUpdatePolicy.IsPauseActive(expiry, _timeProvider.GetUtcNow()))
        {
            return Check(
                "HomeCheckWindowsUpdate",
                _localization.GetString("HomeCheckUpdatesPausedFormat", until.ToLocalTime().ToString("d", CultureInfo.CurrentCulture)),
                HealthStatus.Attention,
                "HomeActionReviewUpdates",
                "Drivers");
        }

        return Check("HomeCheckWindowsUpdate", _localization.GetString("HomeCheckUpdatesOn"), HealthStatus.Good);
    }

    private HealthCheckDisplay Check(string nameKey, string detail, HealthStatus status, string? actionKey = null, string? target = null) =>
        new(
            _localization.GetString(nameKey),
            detail,
            status,
            _localization.GetString(status switch
            {
                HealthStatus.Good => "HomeStatusGood",
                HealthStatus.Attention => "HomeStatusAttention",
                _ => "HomeStatusNotChecked",
            }),
            actionKey is null ? null : _localization.GetString(actionKey),
            target);

    private async Task CheckForUpdateAsync(CancellationToken cancellationToken)
    {
        try
        {
            var result = await _updateCheckService.CheckForUpdateAsync(cancellationToken);
            HasUpdateAvailable = result.IsUpdateAvailable;
            _releaseUrl = result.ReleaseUrl;

            if (result.IsUpdateAvailable && result.LatestVersion is not null)
            {
                UpdateBannerMessage = _localization.GetString("HomeUpdateAvailableFormat", result.LatestVersion);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // The check is a convenience; a failure never blocks Home (ADR-0004).
            await _logger.LogWarningAsync($"Home could not check for updates: {ex.Message}", cancellationToken);
        }
    }

    [RelayCommand]
    private async Task OpenReleaseAsync()
    {
        if (_releaseUrl is null)
        {
            return;
        }

        await Windows.System.Launcher.LaunchUriAsync(new Uri(_releaseUrl));
    }
}
