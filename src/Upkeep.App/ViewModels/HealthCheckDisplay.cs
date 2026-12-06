namespace Upkeep.App.ViewModels;

/// <summary>How one of Home's checks stands.</summary>
public enum HealthStatus
{
    Good,
    Attention,

    /// <summary>Upkeep doesn't know yet, and says so rather than guessing.</summary>
    NotChecked,
}

/// <summary>One row of Home's checks: what was looked at, what it showed, and where to act on it.</summary>
/// <param name="ActionTarget">The section the action opens: Files, Cleanup, Startup or Drivers.</param>
public sealed record HealthCheckDisplay(
    string Name,
    string Detail,
    HealthStatus Status,
    string StatusLabel,
    string? ActionLabel = null,
    string? ActionTarget = null)
{
    public bool IsGood => Status == HealthStatus.Good;

    public bool IsAttention => Status == HealthStatus.Attention;

    public bool IsNotChecked => Status == HealthStatus.NotChecked;

    public bool HasAction => ActionLabel is not null;

    /// <summary>What Narrator announces for the row; a list names its rows by their ToString.</summary>
    public override string ToString() => $"{Name}: {StatusLabel}. {Detail}";
}
