using Upkeep.App.Core.Platform;

namespace Upkeep.App.Core.Privacy;

/// <summary>
/// One of the switches on Settings &gt; Privacy &amp; security &gt; General (plus tailored
/// experiences), described by the per-user values Settings itself writes.
/// </summary>
/// <param name="Id">The id a change is journaled under. On-disk data: never rename it.</param>
/// <param name="KeyPath">Under HKCU.</param>
/// <param name="ValueNames">Every value Settings writes for this switch; all are written together.</param>
/// <param name="OneMeansOn">False for the opt-out values, where 1 means the switch is off.</param>
/// <param name="MissingMeansOn">How Windows reads a value it has never written.</param>
/// <param name="PolicyHive">Where a Group Policy that forces the switch off lives, if one exists.</param>
public sealed record PrivacySwitch(
    string Id,
    string KeyPath,
    IReadOnlyList<string> ValueNames,
    bool OneMeansOn,
    bool MissingMeansOn,
    RegistryHiveName? PolicyHive = null,
    string? PolicyKeyPath = null,
    string? PolicyValueName = null);

/// <summary>A switch as it stands now.</summary>
/// <param name="IsManagedByPolicy">Group Policy has forced it off, so the switch is not offered.</param>
public sealed record PrivacySwitchState(PrivacySwitch Switch, bool IsOn, bool IsManagedByPolicy);

public interface IPrivacySettings
{
    IReadOnlyList<PrivacySwitchState> Read();

    bool SetEnabled(string id, bool enabled, out string? failure);
}

/// <summary>Reads and writes the privacy switches. All per-user: no elevation.</summary>
public sealed class PrivacySettings : IPrivacySettings
{
    public const string AdvertisingId = "privacy-advertising-id";
    public const string TailoredExperiences = "privacy-tailored-experiences";
    public const string SuggestedContent = "privacy-suggested-content";
    public const string LanguageList = "privacy-language-list";
    public const string TrackAppLaunches = "privacy-track-app-launches";

    public static readonly IReadOnlyList<PrivacySwitch> Switches =
    [
        new(AdvertisingId, @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", ["Enabled"], OneMeansOn: true, MissingMeansOn: true,
            RegistryHiveName.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\AdvertisingInfo", "DisabledByGroupPolicy"),
        new(TailoredExperiences, @"Software\Microsoft\Windows\CurrentVersion\Privacy", ["TailoredExperiencesWithDiagnosticDataEnabled"], OneMeansOn: true, MissingMeansOn: true,
            RegistryHiveName.CurrentUser, @"SOFTWARE\Policies\Microsoft\Windows\CloudContent", "DisableTailoredExperiencesWithDiagnosticData"),
        new(SuggestedContent, @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager",
            ["SubscribedContent-338393Enabled", "SubscribedContent-353694Enabled", "SubscribedContent-353696Enabled"], OneMeansOn: true, MissingMeansOn: true),
        new(LanguageList, @"Control Panel\International\User Profile", ["HttpAcceptLanguageOptOut"], OneMeansOn: false, MissingMeansOn: true),
        new(TrackAppLaunches, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", ["Start_TrackProgs"], OneMeansOn: true, MissingMeansOn: true),
    ];

    private readonly IRegistryProbe _registry;

    public PrivacySettings(IRegistryProbe registry) => _registry = registry;

    public IReadOnlyList<PrivacySwitchState> Read() => [.. Switches.Select(ReadOne)];

    public bool SetEnabled(string id, bool enabled, out string? failure)
    {
        var known = Switches.FirstOrDefault(candidate => candidate.Id == id);
        if (known is null)
        {
            failure = $"Unknown privacy setting {id}.";
            return false;
        }

        if (ReadOne(known).IsManagedByPolicy)
        {
            // The user's value would change nothing Windows looks at, and claim otherwise.
            failure = "This setting is set by Group Policy on this PC.";
            return false;
        }

        int value = enabled == known.OneMeansOn ? 1 : 0;
        foreach (string name in known.ValueNames)
        {
            if (!_registry.SetCurrentUserValue(known.KeyPath, new RegistryValueSnapshot(name, "DWord", Number: value), out failure))
            {
                return false;
            }
        }

        failure = null;
        return true;
    }

    private PrivacySwitchState ReadOne(PrivacySwitch known)
    {
        bool managed = known.PolicyHive is RegistryHiveName hive
            && known.PolicyKeyPath is not null
            && known.PolicyValueName is not null
            && _registry.GetInt32Value(hive, known.PolicyKeyPath, known.PolicyValueName) == 1;

        // Several values: on if any reads on, the way Settings shows its one switch for them.
        bool on = !managed && known.ValueNames.Any(name =>
            _registry.GetInt32Value(RegistryHiveName.CurrentUser, known.KeyPath, name) is int value
                ? (value == 1) == known.OneMeansOn
                : known.MissingMeansOn);

        return new PrivacySwitchState(known, on, managed);
    }
}
