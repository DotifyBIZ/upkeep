using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Upkeep.App.Core.Abstractions;
using Upkeep.App.Core.Drivers;
using Upkeep.App.Core.Formatting;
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

    public ObservableCollection<HealthCheckDisplay> Checks { get; } = [];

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

            var sessions = await LoadFromJournalAsync(cancellationToken);

            // Never prompts: the timings come only if the helper is already running or Speed check
            // read them earlier this run.
            await _bootPerformance.ReadAsync(allowPrompt: false, cancellationToken);

            BuildChecks(drives, sessions);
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

    private void BuildChecks(IReadOnlyList<DriveSnapshot> drives, IReadOnlyList<SessionManifest>? sessions)
    {
        Checks.Clear();

        // Nothing has ever happened here, so a score would only count defaults. Say so instead.
        IsFirstRun = sessions is { Count: 0 };
        if (IsFirstRun)
        {
            HasChecks = false;
            return;
        }

        Checks.Add(DiskCheck(drives));
        Checks.Add(CleanupCheck(sessions));
        Checks.Add(StartupCheck(_bootPerformance.Cached));
        Checks.Add(DriversCheck());
        Checks.Add(WindowsUpdateCheck());

        ScoreHeadline = _localization.GetString("HomeScoreFormat", Checks.Count(check => check.IsGood), Checks.Count);
        HasChecks = true;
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

        var last = sessions.FirstOrDefault(session => session.Kind == SessionKind.Cleanup && session.CompletedAt is not null);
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
