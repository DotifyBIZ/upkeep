namespace Upkeep.App.Core.Drivers;

/// <summary>
/// What the last driver update search this run found, shared so Home can show it without
/// searching again: a search needs the elevated helper, and opening Home never asks for that.
/// </summary>
public sealed class DriverUpdateStatus
{
    /// <summary>When a search last succeeded, or null if none has this run.</summary>
    public DateTimeOffset? CheckedAt { get; private set; }

    /// <summary>How many driver updates Windows Update offered at that search.</summary>
    public int UpdatesFound { get; private set; }

    public void Record(int updatesFound, DateTimeOffset checkedAt)
    {
        UpdatesFound = updatesFound;
        CheckedAt = checkedAt;
    }
}
