using Upkeep.App.Core.Platform;

namespace Upkeep.App.Core.Storage;

/// <summary>How Windows' own automatic cleanup is set up for this user.</summary>
/// <param name="Enabled">Whether Storage Sense runs.</param>
/// <param name="CadenceDays">How often it runs: 1, 7 or 30 days, or 0 for "when disk space is low".
/// Null when Windows has never written it, which Settings shows as "when disk space is low".</param>
/// <param name="IsManagedByPolicy">Group Policy decides, so the user's switch does nothing and is not offered.</param>
public sealed record StorageSenseState(bool Enabled, int? CadenceDays, bool IsManagedByPolicy);

/// <summary>Reads and switches Storage Sense through the values Settings itself writes.</summary>
public interface IStorageSenseSettings
{
    StorageSenseState Read();

    bool SetEnabled(bool enabled, out string? failure);
}

/// <summary>The id a Storage Sense change is journaled under. On-disk data: never rename it.</summary>
public static class StorageSenseSettingIds
{
    public const string Enabled = "storage-sense";
}

/// <summary>
/// Storage Sense, switched the way Settings &gt; System &gt; Storage switches it: the user's own
/// <c>StoragePolicy</c> values. Windows does the cleaning; Upkeep only turns its own tool on or off.
/// </summary>
public sealed class StorageSenseSettings : IStorageSenseSettings
{
    public const string PolicyKeyPath = @"Software\Microsoft\Windows\CurrentVersion\StorageSense\Parameters\StoragePolicy";
    public const string EnabledValueName = "01";
    public const string CadenceValueName = "2048";

    /// <summary>Group Policy's switch, which wins over the user's when it is set: 1 on, 0 off.</summary>
    public const string GroupPolicyKeyPath = @"SOFTWARE\Policies\Microsoft\Windows\StorageSense";
    public const string GroupPolicyValueName = "AllowStorageSenseGlobal";

    private readonly IRegistryProbe _registry;

    public StorageSenseSettings(IRegistryProbe registry) => _registry = registry;

    public StorageSenseState Read()
    {
        int? policy = _registry.GetInt32Value(RegistryHiveName.LocalMachine, GroupPolicyKeyPath, GroupPolicyValueName);
        int? cadence = _registry.GetInt32Value(RegistryHiveName.CurrentUser, PolicyKeyPath, CadenceValueName);

        bool enabled = policy is int forced
            ? forced == 1
            : _registry.GetInt32Value(RegistryHiveName.CurrentUser, PolicyKeyPath, EnabledValueName) == 1;

        // Anything other than the four cadences Settings offers is not one Upkeep can describe.
        int? knownCadence = cadence is 0 or 1 or 7 or 30 ? cadence : null;

        return new StorageSenseState(enabled, knownCadence, policy is not null);
    }

    public bool SetEnabled(bool enabled, out string? failure)
    {
        if (Read().IsManagedByPolicy)
        {
            // Writing the user's value would change nothing Windows looks at, and claim otherwise.
            failure = "Storage Sense is set by Group Policy on this PC.";
            return false;
        }

        return _registry.SetCurrentUserValue(
            PolicyKeyPath,
            new RegistryValueSnapshot(EnabledValueName, "DWord", Number: enabled ? 1 : 0),
            out failure);
    }
}
