using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Upkeep.App.Core.Abstractions;
using Upkeep.App.Core.Cleanup;
using Upkeep.App.Core.Formatting;
using Upkeep.App.Core.Privacy;
using Upkeep.App.Core.Quarantine;
using Upkeep.App.Core.Sessions;
using Upkeep.App.Core.Settings;

namespace Upkeep.App.ViewModels;

public enum TuneUpPart
{
    Caches,
    ExpiredQuarantine,
    RecentList,
}

/// <summary>One line of the Tune up preview. Each can be unticked; what can't be undone starts unticked.</summary>
public sealed partial class TuneUpRow : ObservableObject
{
    public TuneUpRow(TuneUpPart part, string label, string amount, long bytes, bool isIrreversible)
    {
        Part = part;
        Label = label;
        Amount = amount;
        Bytes = bytes;
        IsIrreversible = isIrreversible;
        IsSelected = !isIrreversible;
    }

    public TuneUpPart Part { get; }

    public string Label { get; }

    public string Amount { get; }

    public long Bytes { get; }

    public bool IsIrreversible { get; }

    /// <summary>The quarantine session an <see cref="TuneUpPart.ExpiredQuarantine"/> row deletes.</summary>
    public string? SessionId { get; init; }

    /// <summary>The list a <see cref="TuneUpPart.RecentList"/> row clears.</summary>
    public RecentList? List { get; init; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>
/// One-click Tune up on Home: measures the safe defaults across sections, shows them as one
/// preview, and runs only what stays ticked. Nothing here needs administrator approval: the caches
/// are the user-scope ones (<see cref="JunkCatalog.TuneUp"/>), expired quarantine is what Settings
/// already offers for deletion, each session named and unticked (ADR-0011), and the recent lists
/// are named one by one and leave jump lists out (ADR-0013).
/// </summary>
public sealed partial class TuneUpViewModel : ObservableObject
{
    /// <summary>The recent lists Tune up clears; jump lists stay opt-in because pins share their files.</summary>
    public static readonly IReadOnlyList<RecentList> RecentLists = [RecentList.RecentFiles, RecentList.TypedPaths, RecentList.RunHistory];

    private readonly IJunkScanner _scanner;
    private readonly ICleanupExecutor _executor;
    private readonly IQuarantineStore _quarantine;
    private readonly IRecentListCleaner _recentLists;
    private readonly IAppSettingsService _settings;
    private readonly ISessionJournal _journal;
    private readonly ILocalizationService _localization;
    private readonly TimeProvider _timeProvider;

    private List<JunkCategoryScan> _cacheScans = [];
    private TimeSpan _retention;

    public TuneUpViewModel(
        IJunkScanner scanner,
        ICleanupExecutor executor,
        IQuarantineStore quarantine,
        IRecentListCleaner recentLists,
        IAppSettingsService settings,
        ISessionJournal journal,
        ILocalizationService localization,
        TimeProvider? timeProvider = null)
    {
        _scanner = scanner;
        _executor = executor;
        _quarantine = quarantine;
        _recentLists = recentLists;
        _settings = settings;
        _journal = journal;
        _localization = localization;
        _timeProvider = timeProvider ?? TimeProvider.System;
        Scan = new ScanActivity(localization);
    }

    public ScanActivity Scan { get; }

    public ObservableCollection<TuneUpRow> Rows { get; } = [];

    [ObservableProperty]
    public partial string? ResultMessage { get; set; }

    /// <summary>The preview's run button: what it will free, or that there is nothing to do.</summary>
    public string RunLabel => _localization.GetString("TuneUpRunFormat", ByteSize.Format(SelectedBytes));

    public bool CanRun => Rows.Any(row => row.IsSelected);

    private long SelectedBytes => Rows.Where(row => row.IsSelected).Sum(row => row.Bytes);

    /// <summary>Measures everything Tune up would touch. Returns false if cancelled. Changes nothing.</summary>
    public async Task<bool> PrepareAsync(CancellationToken cancellationToken)
    {
        ResultMessage = null;

        return await Scan.RunAsync(_localization.GetString("TuneUpScanningLabel"), async token =>
        {
            var cacheIds = JunkCatalog.TuneUp.Select(category => category.Id).ToHashSet();
            var cacheScans = (await _scanner.ScanUserCategoriesAsync(token))
                .Where(scan => cacheIds.Contains(scan.CategoryId) && scan.ItemCount > 0)
                .ToList();

            var settings = await _settings.LoadAsync(token);
            var retention = TimeSpan.FromDays(Math.Clamp(settings.QuarantineRetentionDays, 1, 90));
            var now = _timeProvider.GetUtcNow();
            var expired = await Task.Run(() => _quarantine.ListExpired(retention, now), token);
            var sessions = expired.Count > 0 ? await ListSessionsAsync(token) : [];

            var recent = (await Task.Run(_recentLists.Scan, token))
                .Where(list => RecentLists.Contains(list.List) && list.Count > 0)
                .ToList();

            _cacheScans = cacheScans;
            _retention = retention;

            foreach (var row in Rows)
            {
                row.PropertyChanged -= OnRowChanged;
            }

            Rows.Clear();

            long cacheBytes = cacheScans.Sum(scan => scan.TotalBytes);
            if (cacheBytes > 0)
            {
                Add(new TuneUpRow(TuneUpPart.Caches, _localization.GetString("TuneUpCaches"), ByteSize.Format(cacheBytes), cacheBytes, isIrreversible: false));
            }

            // Each list by its own name: the preview says what goes, not a total (ADR-0013).
            foreach (var list in recent)
            {
                string label = _localization.GetString($"PrivacyRecent{list.List}");
                Add(new TuneUpRow(TuneUpPart.RecentList, label, _localization.GetString("TuneUpItemsFormat", list.Count), 0, isIrreversible: false) { List = list.List });
            }

            // Each expired session by name, as Settings lists them (ADR-0011).
            foreach (var session in expired)
            {
                string label = _localization.GetString("TuneUpExpiredSessionFormat", SettingsViewModel.LabelForExpired(session, sessions, _localization));
                Add(new TuneUpRow(TuneUpPart.ExpiredQuarantine, label, ByteSize.Format(session.SizeBytes), session.SizeBytes, isIrreversible: true) { SessionId = session.SessionId });
            }

            Refresh();

            if (Rows.Count == 0)
            {
                ResultMessage = _localization.GetString("TuneUpNothingToDo");
            }
        }, cancellationToken);
    }

    /// <summary>Runs what stayed ticked in the preview the person just saw.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var chosen = Rows.Where(row => row.IsSelected).ToList();
        string[] expiredIds = [.. chosen.Select(row => row.SessionId).OfType<string>()];
        RecentList[] lists = [.. chosen.Select(row => row.List).OfType<RecentList>()];
        long freed = 0;

        if (chosen.Any(row => row.Part == TuneUpPart.Caches) && _cacheScans.Count > 0)
        {
            var plan = CleanupPlan.From(_cacheScans, _cacheScans.Select(scan => scan.CategoryId).ToHashSet());
            freed += (await _executor.ExecuteAsync(plan, progress: null, cancellationToken)).FreedBytes;
        }

        if (expiredIds.Length > 0)
        {
            var retention = _retention;
            var now = _timeProvider.GetUtcNow();

            // The store deletes only sessions still past retention now, so nothing newer can go.
            freed += await Task.Run(() => _quarantine.PurgeExpired(expiredIds, retention, now), cancellationToken);
        }

        if (lists.Length > 0)
        {
            await _recentLists.ClearAsync(lists, cancellationToken);
        }

        Rows.Clear();
        Refresh();
        ResultMessage = _localization.GetString("TuneUpDoneFormat", ByteSize.Format(freed));
    }

    private async Task<IReadOnlyList<SessionManifest>> ListSessionsAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _journal.ListAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Without the journal a session is named by its date alone, which is still true.
            return [];
        }
    }

    private void Add(TuneUpRow row)
    {
        row.PropertyChanged += OnRowChanged;
        Rows.Add(row);
    }

    private void OnRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Refresh();

    private void Refresh()
    {
        OnPropertyChanged(nameof(RunLabel));
        OnPropertyChanged(nameof(CanRun));
    }
}
