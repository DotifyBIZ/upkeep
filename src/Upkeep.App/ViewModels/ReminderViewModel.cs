using CommunityToolkit.Mvvm.ComponentModel;
using Upkeep.App.Core.Abstractions;
using Upkeep.App.Core.Logging;
using Upkeep.App.Core.Reminders;

namespace Upkeep.App.ViewModels;

/// <summary>
/// The monthly reminder switch in Settings (ADR-0012). It shows whether the task exists in Task
/// Scheduler, not a saved preference, so a task deleted there reads as off here.
/// </summary>
public sealed partial class ReminderViewModel : ObservableObject
{
    private readonly IReminderSchedule _schedule;
    private readonly ILocalizationService _localization;
    private readonly IAppLogger _logger;
    private readonly string? _executablePath;

    public ReminderViewModel(IReminderSchedule schedule, ILocalizationService localization, IAppLogger logger)
        : this(schedule, localization, logger, Environment.ProcessPath)
    {
    }

    public ReminderViewModel(IReminderSchedule schedule, ILocalizationService localization, IAppLogger logger, string? executablePath)
    {
        _schedule = schedule;
        _localization = localization;
        _logger = logger;
        _executablePath = executablePath;
    }

    [ObservableProperty]
    public partial bool IsEnabled { get; set; }

    [ObservableProperty]
    public partial string? StatusMessage { get; set; }

    public async Task LoadAsync(CancellationToken cancellationToken) =>
        IsEnabled = await _schedule.IsScheduledAsync(cancellationToken);

    public async Task SetEnabledAsync(bool enabled, CancellationToken cancellationToken)
    {
        bool ok = enabled
            ? _executablePath is not null && await _schedule.ScheduleAsync(_executablePath, cancellationToken)
            : await _schedule.RemoveAsync(cancellationToken);

        if (ok)
        {
            StatusMessage = null;
        }
        else
        {
            await _logger.LogErrorAsync($"Task Scheduler would not {(enabled ? "add" : "remove")} the monthly reminder.", null, cancellationToken);
            StatusMessage = _localization.GetString("SettingsReminderRefused");
        }

        // Whatever happened, the switch shows what Task Scheduler now has.
        await LoadAsync(cancellationToken);
    }
}
