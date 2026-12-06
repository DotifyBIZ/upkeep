using System.Xml.Linq;
using Upkeep.App.Core.Platform;
using Upkeep.App.Core.Sessions;

namespace Upkeep.App.Core.Reminders;

/// <summary>Whether this month's reminder should speak (ADR-0012).</summary>
public static class MonthlyReminder
{
    /// <summary>
    /// Due only when nothing completed in the calendar month <paramref name="now"/> falls in. Months,
    /// never days: someone who ran Upkeep on the 2nd is not nagged on the 20th.
    /// </summary>
    public static bool IsDue(IEnumerable<SessionManifest> sessions, DateTimeOffset now) =>
        !sessions.Any(session =>
            session.CompletedAt is DateTimeOffset completed
            && completed.ToOffset(now.Offset) is var local
            && local.Year == now.Year
            && local.Month == now.Month);
}

/// <summary>The scheduled task that runs the reminder.</summary>
public interface IReminderSchedule
{
    Task<bool> IsScheduledAsync(CancellationToken cancellationToken = default);

    Task<bool> ScheduleAsync(string executablePath, CancellationToken cancellationToken = default);

    Task<bool> RemoveAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Registers the reminder with Task Scheduler through <c>schtasks</c>, judged by exit code only:
/// its output is localized.
/// </summary>
public sealed class ReminderSchedule : IReminderSchedule
{
    public const string TaskName = "Upkeep monthly reminder";
    public const string ReminderSwitch = "--reminder";
    public const int DayOfMonth = 20;

    private static readonly XNamespace Task = "http://schemas.microsoft.com/windows/2004/02/mit/task";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private static readonly string[] Months =
        ["January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"];

    private readonly IWindowsToolRunner _tools;
    private readonly string _schtasks;

    public ReminderSchedule(IWindowsToolRunner tools, IWellKnownPaths paths)
    {
        _tools = tools;
        _schtasks = Path.Combine(paths.WindowsDirectory, "System32", "schtasks.exe");
    }

    public async Task<bool> IsScheduledAsync(CancellationToken cancellationToken = default) =>
        (await _tools.RunAsync(_schtasks, ["/Query", "/TN", TaskName], Timeout, cancellationToken)).Succeeded;

    public async Task<bool> ScheduleAsync(string executablePath, CancellationToken cancellationToken = default)
    {
        string file = Path.Combine(Path.GetTempPath(), $"upkeep-reminder-{Guid.NewGuid():N}.xml");
        try
        {
            // schtasks reads the file as UTF-16, which is what the declaration in it says.
            await File.WriteAllTextAsync(file, BuildTaskXml(executablePath), System.Text.Encoding.Unicode, cancellationToken);
            return (await _tools.RunAsync(_schtasks, ["/Create", "/TN", TaskName, "/XML", file, "/F"], Timeout, cancellationToken)).Succeeded;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>Deleted, or already gone: either way the switch is now truthfully off.</summary>
    public async Task<bool> RemoveAsync(CancellationToken cancellationToken = default)
    {
        await _tools.RunAsync(_schtasks, ["/Delete", "/TN", TaskName, "/F"], Timeout, cancellationToken);
        return !await IsScheduledAsync(cancellationToken);
    }

    /// <summary>
    /// The 20th of every month at 10:00, caught up at the next sign-in if the PC was off, run as the
    /// person themselves without elevation, never on battery terms that would skip it.
    /// </summary>
    public static string BuildTaskXml(string executablePath)
    {
        var document = new XDocument(
            new XDeclaration("1.0", "UTF-16", null),
            new XElement(Task + "Task",
                new XAttribute("version", "1.2"),
                new XElement(Task + "RegistrationInfo",
                    new XElement(Task + "Description", "Reminds you once a month to run Upkeep, unless you already have.")),
                new XElement(Task + "Triggers",
                    new XElement(Task + "CalendarTrigger",
                        new XElement(Task + "StartBoundary", "2026-01-20T10:00:00"),
                        new XElement(Task + "ScheduleByMonth",
                            new XElement(Task + "DaysOfMonth", new XElement(Task + "Day", DayOfMonth)),
                            new XElement(Task + "Months", Months.Select(month => new XElement(Task + month)))))),
                new XElement(Task + "Principals",
                    new XElement(Task + "Principal",
                        new XAttribute("id", "Author"),
                        new XElement(Task + "LogonType", "InteractiveToken"),
                        new XElement(Task + "RunLevel", "LeastPrivilege"))),
                new XElement(Task + "Settings",
                    new XElement(Task + "StartWhenAvailable", "true"),
                    new XElement(Task + "DisallowStartIfOnBatteries", "false"),
                    new XElement(Task + "StopIfGoingOnBatteries", "false"),
                    new XElement(Task + "ExecutionTimeLimit", "PT5M")),
                new XElement(Task + "Actions",
                    new XAttribute("Context", "Author"),
                    new XElement(Task + "Exec",
                        new XElement(Task + "Command", executablePath),
                        new XElement(Task + "Arguments", ReminderSwitch)))));

        return document.Declaration + Environment.NewLine + document.ToString();
    }
}
