using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Upkeep.App.Core.Abstractions;
using Upkeep.App.Core.Cleanup;
using Upkeep.App.Core.Formatting;
using Upkeep.App.Core.Privacy;
using Upkeep.App.Core.Quarantine;
using Upkeep.App.Core.Settings;

namespace Upkeep.App.ViewModels;

public enum TuneUpPart
{
    Caches,
    ExpiredQuarantine,
    RecentFiles,
}

/// <summary>One line of the Tune up preview. Each can be unticked.</summary>
public sealed partial class TuneUpRow : ObservableObject
{
    public TuneUpRow(TuneUpPart part, string label, string amount, long bytes, bool isIrreversible)
    {
        Part = part;
        Label = label;
        Amount = amount;
        Bytes = bytes;
        IsIrreversible = isIrreversible;
    }

    public TuneUpPart Part { get; }

    public string Label { get; }

    public string Amount { get; }

    public long Bytes { get; }

    public bool IsIrreversible { get; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; } = true;
}

/// <summary>
/// One-click Tune up on Home: measures the safe defaults across sections, shows them as one
/// preview, and runs only what stays ticked. Nothing here needs administrator approval: the caches
/// are the user-scope ones (<see cref="JunkCatalog.TuneUp"/>), expired quarantine is what Settings
/// already offers for deletion (ADR-0011), and the recent lists leave jump lists out (ADR-0013).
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
    private readonly ILocalizationService _localization;
    private readonly TimeProvider _timeProvider;

    private List<JunkCategoryScan> _cacheScans = [];
    private IReadOnlyList<string> _expiredSessionIds = [];
    private TimeSpan _retention;

    public TuneUpViewModel(
        IJunkScanner scanner,
        ICleanupExecutor executor,
        IQuarantineStore quarantine,
        IRecentListCleaner recentLists,
        IAppSettingsService settings,
        ILocalizationService localization,
        TimeProvider? timeProvider = null)
    {
        _scanner = scanner;
        _executor = executor;
        _quarantine = quarantine;
        _recentLists = recentLists;
        _settings = settings;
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

            int recentCount = (await Task.Run(_recentLists.Scan, token))
                .Where(list => RecentLists.Contains(list.List))
                .Sum(list => list.Count);

            _cacheScans = cacheScans;
            _expiredSessionIds = [.. expired.Select(session => session.SessionId)];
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

            long expiredBytes = expired.Sum(session => session.SizeBytes);
            if (expired.Count > 0)
            {
                Add(new TuneUpRow(TuneUpPart.ExpiredQuarantine, _localization.GetString("TuneUpExpiredQuarantine"), ByteSize.Format(expiredBytes), expiredBytes, isIrreversible: true));
            }

            if (recentCount > 0)
            {
                Add(new TuneUpRow(TuneUpPart.RecentFiles, _localization.GetString("TuneUpRecentFiles"), _localization.GetString("TuneUpItemsFormat", recentCount), 0, isIrreversible: false));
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
        var selected = Rows.Where(row => row.IsSelected).Select(row => row.Part).ToHashSet();
        long freed = 0;

        if (selected.Contains(TuneUpPart.Caches) && _cacheScans.Count > 0)
        {
            var plan = CleanupPlan.From(_cacheScans, _cacheScans.Select(scan => scan.CategoryId).ToHashSet());
            freed += (await _executor.ExecuteAsync(plan, progress: null, cancellationToken)).FreedBytes;
        }

        if (selected.Contains(TuneUpPart.ExpiredQuarantine) && _expiredSessionIds.Count > 0)
        {
            var ids = _expiredSessionIds;
            var retention = _retention;
            var now = _timeProvider.GetUtcNow();

            // The store deletes only sessions still past retention now, so nothing newer can go.
            freed += await Task.Run(() => _quarantine.PurgeExpired(ids, retention, now), cancellationToken);
        }

        if (selected.Contains(TuneUpPart.RecentFiles))
        {
            await _recentLists.ClearAsync(RecentLists, cancellationToken);
        }

        Rows.Clear();
        Refresh();
        ResultMessage = _localization.GetString("TuneUpDoneFormat", ByteSize.Format(freed));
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
