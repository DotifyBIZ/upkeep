using CommunityToolkit.Mvvm.ComponentModel;
using Upkeep.App.Core.Abstractions;
using Upkeep.App.Core.Logging;
using Upkeep.App.Core.Sessions;
using Upkeep.App.Core.Storage;

namespace Upkeep.App.ViewModels;

/// <summary>
/// The Storage Sense switch on the Cleanup page. Windows does the cleaning on its own schedule;
/// Upkeep only turns Windows' tool on or off, journaled so History can put it back.
/// </summary>
public sealed partial class StorageSenseViewModel : ObservableObject
{
    private readonly IStorageSenseSettings _settings;
    private readonly ISessionJournal _journal;
    private readonly ILocalizationService _localization;
    private readonly IAppLogger _logger;

    public StorageSenseViewModel(
        IStorageSenseSettings settings,
        ISessionJournal journal,
        ILocalizationService localization,
        IAppLogger logger)
    {
        _settings = settings;
        _journal = journal;
        _localization = localization;
        _logger = logger;
        Load();
    }

    [ObservableProperty]
    public partial bool IsEnabled { get; set; }

    /// <summary>Group Policy decides, so the switch would change nothing and is not shown.</summary>
    [ObservableProperty]
    public partial bool IsManagedByPolicy { get; set; }

    [ObservableProperty]
    public partial string Detail { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? StatusMessage { get; set; }

    public bool IsSwitchVisible => !IsManagedByPolicy;

    partial void OnIsManagedByPolicyChanged(bool value) => OnPropertyChanged(nameof(IsSwitchVisible));

    public void Load()
    {
        var state = _settings.Read();
        IsEnabled = state.Enabled;
        IsManagedByPolicy = state.IsManagedByPolicy;
        Detail = DetailFor(state);
    }

    /// <summary>
    /// One session per switch: journaled before the write, stamped with how it went, and closed,
    /// so History shows it at once and a revert finds it completed (ADR-0006).
    /// </summary>
    public async Task SetEnabledAsync(bool enabled, CancellationToken cancellationToken)
    {
        if (enabled == _settings.Read().Enabled)
        {
            return;
        }

        try
        {
            var entry = new SystemSettingChangedEntry(StorageSenseSettingIds.Enabled, (!enabled).ToString(), enabled.ToString());
            var session = await _journal.StartAsync(SessionKind.Cleanup, cancellationToken);
            session = await _journal.AppendAsync(session, entry, cancellationToken);

            bool ok = _settings.SetEnabled(enabled, out string? failure);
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
                await _logger.LogErrorAsync($"Windows would not switch Storage Sense: {failure}", null, cancellationToken);
                StatusMessage = _localization.GetString("CleanupStorageSenseRefused");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await _logger.LogErrorAsync("Switching Storage Sense failed.", ex, cancellationToken);
            StatusMessage = _localization.GetString("CleanupStorageSenseRefused");
        }

        // Whatever happened, the switch shows what Windows now has.
        Load();
    }

    private string DetailFor(StorageSenseState state)
    {
        if (state.IsManagedByPolicy)
        {
            return _localization.GetString(state.Enabled ? "CleanupStorageSensePolicyOn" : "CleanupStorageSensePolicyOff");
        }

        if (!state.Enabled)
        {
            return _localization.GetString("CleanupStorageSenseOff");
        }

        return _localization.GetString(state.CadenceDays switch
        {
            1 => "CleanupStorageSenseDaily",
            7 => "CleanupStorageSenseWeekly",
            30 => "CleanupStorageSenseMonthly",
            _ => "CleanupStorageSenseLowSpace",
        });
    }
}
