using System.Diagnostics.CodeAnalysis;
using System.Security;
using Microsoft.Win32;
using Upkeep.App.Core.Logging;
using Upkeep.App.Core.Platform;
using Upkeep.App.Core.Reminders;
using Upkeep.App.Core.Sessions;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace Upkeep.App.Services;

/// <summary>
/// The two windowless faces of the exe for the monthly reminder (ADR-0012): <c>--reminder</c>, run
/// by Task Scheduler, and <c>--remove-reminder</c>, run by the uninstaller. Neither starts WinUI.
/// <para>
/// The notification is Windows' own toast API under an app id registered in the user's hive, which
/// works without package identity. The Windows App SDK's notification manager was tried first and
/// fails in a self-contained unpackaged app (0x8007007E from <c>Register</c>).
/// </para>
/// </summary>
[ExcludeFromCodeCoverage(Justification = "Process entry and Windows notification plumbing; the decision is MonthlyReminder.IsDue, tested in Core.")]
public static class MonthlyReminderEntry
{
    public const string RemoveSwitch = "--remove-reminder";

    /// <summary>The app id notifications are shown under. Registered on first use, removed on uninstall.</summary>
    public const string AppUserModelId = "Dotify.Upkeep";

    private const string AppIdKeyPath = @"Software\Classes\AppUserModelId\" + AppUserModelId;

    public static int Remind() => RemindAsync().GetAwaiter().GetResult();

    public static int Remove() => RemoveAsync().GetAwaiter().GetResult();

    private static async Task<int> RemindAsync()
    {
        using var logger = new FileAppLogger();
        try
        {
            using var journal = new SessionJournal();
            if (!MonthlyReminder.IsDue(await journal.ListAsync(), DateTimeOffset.Now))
            {
                return 0;
            }

            var localization = new LocalizationService(StartupLanguage.Resolve());
            using (var key = Registry.CurrentUser.CreateSubKey(AppIdKeyPath))
            {
                key.SetValue("DisplayName", "Upkeep");
                key.SetValue("IconUri", Path.Combine(AppContext.BaseDirectory, "Assets", "Logo.png"));
            }

            var toast = new XmlDocument();
            toast.LoadXml(
                "<toast><visual><binding template=\"ToastGeneric\">"
                + $"<text>{SecurityElement.Escape(localization.GetString("ReminderNotificationTitle"))}</text>"
                + $"<text>{SecurityElement.Escape(localization.GetString("ReminderNotificationBody"))}</text>"
                + "</binding></visual></toast>");
            ToastNotificationManager.CreateToastNotifier(AppUserModelId).Show(new ToastNotification(toast));
            return 0;
        }
        catch (Exception ex)
        {
            await logger.LogErrorAsync("The monthly reminder could not run.", ex);
            return 1;
        }
    }

    private static async Task<int> RemoveAsync()
    {
        using var logger = new FileAppLogger();
        try
        {
            await new ReminderSchedule(new WindowsToolRunner(), new WellKnownPaths()).RemoveAsync();
            Registry.CurrentUser.DeleteSubKeyTree(AppIdKeyPath, throwOnMissingSubKey: false);
            return 0;
        }
        catch (Exception ex)
        {
            await logger.LogErrorAsync("Removing the monthly reminder failed.", ex);
            return 1;
        }
    }
}
