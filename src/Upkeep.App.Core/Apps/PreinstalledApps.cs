namespace Upkeep.App.Core.Apps;

/// <summary>
/// Store apps Windows 11 installs for everyone, by package name (ADR-0013's Apps note). A fixed
/// list, not a guess from install dates: an app is only called "came with Windows" when it is one
/// of these. Each can be reinstalled from the Microsoft Store.
/// <para>
/// Deliberately absent: Settings, Store, Edge, Photos, Calculator, Notepad, Paint, Terminal,
/// Snipping Tool, Camera, Dev Home (now shipped as "Windows Advanced Settings", which Settings may
/// rely on) and anything the shell needs. Listing one here is not a recommendation to
/// remove it; nothing is ever selected for the person.
/// </para>
/// </summary>
public static class PreinstalledApps
{
    // ponytail: hand-kept list; extend it when a Windows release adds or renames an inbox app.
    private static readonly HashSet<string> PackageNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Clipchamp.Clipchamp",
        "Microsoft.BingNews",
        "Microsoft.BingWeather",
        "Microsoft.BingSearch",
        "Microsoft.GamingApp",
        "Microsoft.GetHelp",
        "Microsoft.Getstarted",
        "Microsoft.MicrosoftOfficeHub",
        "Microsoft.MicrosoftSolitaireCollection",
        "Microsoft.MicrosoftStickyNotes",
        "Microsoft.OutlookForWindows",
        "Microsoft.People",
        "Microsoft.PowerAutomateDesktop",
        "Microsoft.Todos",
        "Microsoft.WindowsAlarms",
        "Microsoft.WindowsFeedbackHub",
        "Microsoft.WindowsMaps",
        "Microsoft.WindowsSoundRecorder",
        "Microsoft.YourPhone",
        "Microsoft.ZuneMusic",
        "Microsoft.ZuneVideo",
        "MicrosoftCorporationII.QuickAssist",
        "MicrosoftTeams",
        "MSTeams",
    };

    public static bool IsPreinstalled(InstalledApp app)
    {
        ArgumentNullException.ThrowIfNull(app);

        if (app.Source != AppSource.Store || string.IsNullOrEmpty(app.PackageFullName))
        {
            return false;
        }

        // A full name is Name_Version_Architecture_ResourceId_PublisherId; the name comes first.
        int separator = app.PackageFullName.IndexOf('_', StringComparison.Ordinal);
        return PackageNames.Contains(separator < 0 ? app.PackageFullName : app.PackageFullName[..separator]);
    }
}
