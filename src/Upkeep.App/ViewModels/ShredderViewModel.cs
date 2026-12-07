using CommunityToolkit.Mvvm.ComponentModel;
using Upkeep.App.Core.Abstractions;
using Upkeep.App.Core.Files;
using Upkeep.App.Core.Formatting;

namespace Upkeep.App.ViewModels;

/// <summary>One line of the shredder's preview.</summary>
public sealed record ShredRow(string Name, string Detail, bool CanShred, bool IsCloudSynced);

/// <summary>
/// Files › Shredder (ADR-0015): the person picks files, sees each one with what will or won't
/// happen to it, and only then shreds. Shredding can't be undone, and on anything but a spinning
/// disk the preview says recovery may still be possible.
/// </summary>
public sealed partial class ShredderViewModel : ObservableObject
{
    private readonly IFileShredder _shredder;
    private readonly IFilePickerService _picker;
    private readonly ILocalizationService _localization;

    public ShredderViewModel(IFileShredder shredder, IFilePickerService picker, ILocalizationService localization)
    {
        _shredder = shredder;
        _picker = picker;
        _localization = localization;
    }

    public ShredPlan? Plan { get; private set; }

    public IReadOnlyList<ShredRow> Rows { get; private set; } = [];

    public bool CanShred => Plan?.Shreddable.Any() == true;

    public bool RecoveryMayRemain => Plan?.RecoveryMayRemain == true;

    public bool AnyCloudSynced => Plan?.Shreddable.Any(file => file.IsCloudSynced) == true;

    public string Title => _localization.GetString("ShredderConfirmTitleFormat", Plan?.Shreddable.Count() ?? 0);

    [ObservableProperty]
    public partial string? ResultMessage { get; set; }

    /// <summary>Opens the picker and builds the preview. False when nothing was picked.</summary>
    public async Task<bool> ChooseAsync(CancellationToken cancellationToken)
    {
        var paths = await _picker.PickFilesAsync(cancellationToken);
        if (paths.Count == 0)
        {
            return false;
        }

        Prepare(paths);
        return true;
    }

    public void Prepare(IEnumerable<string> paths)
    {
        Plan = _shredder.Plan(paths);
        Rows =
        [
            .. Plan.Files.Select(file => new ShredRow(
                Path.GetFileName(file.Path),
                file.CanShred ? ByteSize.Format(file.SizeBytes) : _localization.GetString($"ShredderRefused{file.Refusal}"),
                file.CanShred,
                file.IsCloudSynced)),
        ];
        ResultMessage = null;
    }

    public async Task ShredAsync(CancellationToken cancellationToken)
    {
        if (Plan is null)
        {
            return;
        }

        var outcome = await _shredder.ShredAsync(Plan, cancellationToken);
        string?[] parts =
        [
            _localization.GetString("ShredderDoneFormat", outcome.ShreddedCount),
            outcome.FailedCount > 0 ? _localization.GetString("ShredderUnchangedFormat", outcome.FailedCount) : null,
            outcome.OverwrittenCount > 0 ? _localization.GetString("ShredderOverwrittenOnlyFormat", outcome.OverwrittenCount) : null,
        ];
        ResultMessage = string.Join(" · ", parts.OfType<string>());
        Plan = null;
        Rows = [];
    }
}
