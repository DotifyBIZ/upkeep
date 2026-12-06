using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Upkeep.App.Core.Abstractions;
using Upkeep.App.Core.Logging;
using Upkeep.App.Core.Privacy;
using Upkeep.App.Core.Sessions;

namespace Upkeep.App.ViewModels;

/// <summary>One privacy switch as the page shows it.</summary>
public sealed partial class PrivacySwitchRow : ObservableObject
{
    public PrivacySwitchRow(string id, string name, string detail)
    {
        Id = id;
        Name = name;
        Detail = detail;
    }

    public string Id { get; }

    public string Name { get; }

    public string Detail { get; }

    [ObservableProperty]
    public partial bool IsOn { get; set; }

    /// <summary>Group Policy decides, so the switch would change nothing and is not shown.</summary>
    [ObservableProperty]
    public partial bool IsManagedByPolicy { get; set; }

    public bool IsSwitchVisible => !IsManagedByPolicy;

    partial void OnIsManagedByPolicyChanged(bool value) => OnPropertyChanged(nameof(IsSwitchVisible));

    /// <summary>What Narrator announces for the row.</summary>
    public override string ToString() => $"{Name}. {Detail}";
}

/// <summary>One recent list, its count, and whether it will be cleared.</summary>
public sealed partial class RecentListRow : ObservableObject
{
    public RecentListRow(RecentList list, string name, string detail, bool isChecked)
    {
        List = list;
        Name = name;
        Detail = detail;
        IsChecked = isChecked;
    }

    public RecentList List { get; }

    public string Name { get; }

    public string Detail { get; }

    [ObservableProperty]
    public partial bool IsChecked { get; set; }

    [ObservableProperty]
    public partial int Count { get; set; }

    [ObservableProperty]
    public partial string CountDisplay { get; set; } = string.Empty;

    public override string ToString() => $"{Name}, {CountDisplay}. {Detail}";
}

/// <summary>
/// The Privacy section's switches: what Windows shares, through the per-user values Settings
/// writes. Each change is journaled before it is made, so History can put it back.
/// </summary>
public sealed partial class PrivacyViewModel : ObservableObject
{
    private readonly IPrivacySettings _settings;
    private readonly IRecentListCleaner _recentLists;
    private readonly ISessionJournal _journal;
    private readonly ILocalizationService _localization;
    private readonly IAppLogger _logger;

    public PrivacyViewModel(
        IPrivacySettings settings,
        IRecentListCleaner recentLists,
        ISessionJournal journal,
        ILocalizationService localization,
        IAppLogger logger)
    {
        _settings = settings;
        _recentLists = recentLists;
        _journal = journal;
        _localization = localization;
        _logger = logger;

        foreach (var state in _settings.Read())
        {
            string key = ResourceKey(state.Switch.Id);
            Switches.Add(new PrivacySwitchRow(state.Switch.Id, localization.GetString(key), localization.GetString(key + "Detail")));
        }

        // Jump lists hold pins in the same files as recent items, so they are opt-in (ADR-0013).
        foreach (var list in Enum.GetValues<RecentList>())
        {
            RecentLists.Add(new RecentListRow(
                list,
                localization.GetString($"PrivacyRecent{list}"),
                localization.GetString($"PrivacyRecent{list}Detail"),
                isChecked: list != RecentList.JumpLists));
        }

        Load();
    }

    public ObservableCollection<PrivacySwitchRow> Switches { get; } = [];

    public ObservableCollection<RecentListRow> RecentLists { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanClear))]
    public partial bool IsClearing { get; set; }

    public bool CanClear => !IsClearing;

    /// <summary>The lists a clear would touch right now: checked and not already empty.</summary>
    public IReadOnlyList<RecentListRow> ChosenLists => [.. RecentLists.Where(row => row.IsChecked && row.Count > 0)];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusMessage))]
    public partial string? StatusMessage { get; set; }

    public bool HasStatusMessage => !string.IsNullOrEmpty(StatusMessage);

    public void Load()
    {
        var states = _settings.Read();
        foreach (var row in Switches)
        {
            var state = states.First(candidate => candidate.Switch.Id == row.Id);
            row.IsOn = state.IsOn;
            row.IsManagedByPolicy = state.IsManagedByPolicy;
        }

        // Counting reads folder listings and two registry keys; it changes nothing.
        foreach (var count in _recentLists.Scan())
        {
            var row = RecentLists.First(candidate => candidate.List == count.List);
            row.Count = count.Count;
            row.CountDisplay = _localization.GetString("PrivacyRecentCountFormat", count.Count);
        }
    }

    /// <summary>Clears what the confirmation listed. The cleaner re-derives every path itself.</summary>
    public async Task ClearRecentListsAsync(IReadOnlyList<RecentListRow> confirmed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(confirmed);
        if (confirmed.Count == 0 || IsClearing)
        {
            return;
        }

        IsClearing = true;
        try
        {
            var outcome = await _recentLists.ClearAsync([.. confirmed.Select(row => row.List)], cancellationToken);
            StatusMessage = outcome.FailedCount == 0
                ? _localization.GetString("PrivacyRecentClearedFormat", outcome.ClearedCount)
                : _localization.GetString("PrivacyRecentClearedSomeFailedFormat", outcome.ClearedCount, outcome.FailedCount);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await _logger.LogErrorAsync("Clearing recent lists failed.", ex, cancellationToken);
            StatusMessage = ex.Message;
        }
        finally
        {
            IsClearing = false;
            Load();
        }
    }

    /// <summary>One session per switch, journaled before the write and closed after (ADR-0006).</summary>
    public async Task SetAsync(PrivacySwitchRow row, bool enabled, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.IsManagedByPolicy || enabled == _settings.Read().First(state => state.Switch.Id == row.Id).IsOn)
        {
            return;
        }

        try
        {
            var entry = new SystemSettingChangedEntry(row.Id, (!enabled).ToString(), enabled.ToString());
            var session = await _journal.StartAsync(SessionKind.Privacy, cancellationToken);
            session = await _journal.AppendAsync(session, entry, cancellationToken);

            bool ok = _settings.SetEnabled(row.Id, enabled, out string? failure);
            session = await _journal.UpdateEntryAsync(
                session,
                session.Entries.Count - 1,
                entry with { Completed = ok, FailureDetail = failure },
                cancellationToken);
            await _journal.SaveAsync(session with { CompletedAt = DateTimeOffset.UtcNow }, cancellationToken);

            if (ok)
            {
                StatusMessage = null;
            }
            else
            {
                await _logger.LogErrorAsync($"Windows would not change {row.Id}: {failure}", null, cancellationToken);
                StatusMessage = _localization.GetString("PrivacyChangeRefusedFormat", row.Name);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await _logger.LogErrorAsync($"Changing {row.Id} failed.", ex, cancellationToken);
            StatusMessage = _localization.GetString("PrivacyChangeRefusedFormat", row.Name);
        }

        // Whatever happened, the switches show what Windows now has.
        Load();
    }

    /// <summary>"privacy-advertising-id" becomes "PrivacyAdvertisingId".</summary>
    public static string ResourceKey(string id) =>
        string.Concat(id.Split('-', StringSplitOptions.RemoveEmptyEntries).Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
}
