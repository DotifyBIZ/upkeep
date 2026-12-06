using System.Xml.Linq;
using Upkeep.App.Core.Reminders;
using Upkeep.App.Core.Sessions;
using Upkeep.App.Core.Tests.Fakes;

namespace Upkeep.App.Core.Tests.Reminders;

public class MonthlyReminderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 10, 0, 0, TimeSpan.FromHours(1));

    private static SessionManifest Session(DateTimeOffset? completedAt) => new()
    {
        Id = Guid.NewGuid().ToString("N"),
        Kind = SessionKind.Cleanup,
        StartedAt = completedAt ?? Now,
        CompletedAt = completedAt,
    };

    [Fact]
    public void IsDue_NothingEver_IsDue() => Assert.True(MonthlyReminder.IsDue([], Now));

    [Fact]
    public void IsDue_CompletedEarlierThisMonth_StaysQuiet() =>
        Assert.False(MonthlyReminder.IsDue([Session(Now.AddDays(-18))], Now));

    [Fact]
    public void IsDue_OnlyLastMonth_IsDue() =>
        Assert.True(MonthlyReminder.IsDue([Session(Now.AddDays(-25))], Now));

    [Fact]
    public void IsDue_AnUnfinishedSession_DoesNotCount() =>
        Assert.True(MonthlyReminder.IsDue([Session(null)], Now));

    [Fact]
    public void IsDue_JudgesTheMonthInLocalTime()
    {
        // 23:30 UTC on 30 November is already 1 December at UTC+1.
        var lateNovemberUtc = new DateTimeOffset(2026, 11, 30, 23, 30, 0, TimeSpan.Zero);

        Assert.False(MonthlyReminder.IsDue([Session(lateNovemberUtc)], Now));
    }

    [Fact]
    public void BuildTaskXml_RunsTheReminderOnTheTwentieth_AndEscapesThePath()
    {
        const string exe = @"C:\Users\A & B\AppData\Local\Programs\Upkeep\Upkeep.App.exe";

        var task = XDocument.Parse(ReminderSchedule.BuildTaskXml(exe));
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

        Assert.Equal(exe, task.Descendants(ns + "Command").Single().Value);
        Assert.Equal(ReminderSchedule.ReminderSwitch, task.Descendants(ns + "Arguments").Single().Value);
        Assert.Equal("20", task.Descendants(ns + "Day").Single().Value);
        Assert.Equal(12, task.Descendants(ns + "Months").Single().Elements().Count());
        Assert.Equal("LeastPrivilege", task.Descendants(ns + "RunLevel").Single().Value);
        Assert.Equal("true", task.Descendants(ns + "StartWhenAvailable").Single().Value);
    }

    [Fact]
    public async Task Schedule_CreatesFromXmlAndCleansUpTheFile()
    {
        using var paths = new FakeWellKnownPaths();
        var tools = new FakeWindowsToolRunner();
        string? xmlPath = null;
        tools.OnRun = arguments => xmlPath = arguments[4];

        Assert.True(await new ReminderSchedule(tools, paths).ScheduleAsync(@"C:\Upkeep.App.exe"));

        var (fileName, arguments) = Assert.Single(tools.Invocations);
        Assert.EndsWith(@"System32\schtasks.exe", fileName, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("/Create", arguments[0]);
        Assert.Equal(ReminderSchedule.TaskName, arguments[2]);
        Assert.False(File.Exists(xmlPath));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public async Task IsScheduled_IsTheQueryExitCode(int exitCode, bool expected)
    {
        using var paths = new FakeWellKnownPaths();
        var tools = new FakeWindowsToolRunner { Result = new(exitCode, "localized text Upkeep never reads") };

        Assert.Equal(expected, await new ReminderSchedule(tools, paths).IsScheduledAsync());
    }

    [Fact]
    public async Task Remove_AlreadyGone_StillReportsOff()
    {
        using var paths = new FakeWellKnownPaths();
        var tools = new FakeWindowsToolRunner { Result = new(1, string.Empty) };

        Assert.True(await new ReminderSchedule(tools, paths).RemoveAsync());
        Assert.Equal("/Delete", tools.Invocations[0].Arguments[0]);
    }
}
