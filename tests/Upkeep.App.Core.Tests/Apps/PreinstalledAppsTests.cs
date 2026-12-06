using Upkeep.App.Core.Apps;

namespace Upkeep.App.Core.Tests.Apps;

public class PreinstalledAppsTests
{
    private static InstalledApp App(AppSource source, string? packageFullName) => new()
    {
        Id = packageFullName ?? "id",
        DisplayName = "App",
        Source = source,
        Scope = AppScope.CurrentUser,
        PackageFullName = packageFullName,
    };

    [Theory]
    [InlineData("Clipchamp.Clipchamp_4.2.10120.0_neutral__yxz26nhyzhsrt", true)]
    [InlineData("microsoft.bingnews_4.55.62231.0_x64__8wekyb3d8bbwe", true)]
    [InlineData("Microsoft.WindowsStore_22510.1401.5.0_x64__8wekyb3d8bbwe", false)]
    [InlineData("Microsoft.Windows.Photos_2025.11050.21001.0_x64__8wekyb3d8bbwe", false)]
    [InlineData("Spotify.Spotify_1.2.0.0_x86__zpdnekdrzrea0", false)]
    [InlineData("Microsoft.Todos", true)]
    public void IsPreinstalled_ByPackageName(string fullName, bool expected) =>
        Assert.Equal(expected, PreinstalledApps.IsPreinstalled(App(AppSource.Store, fullName)));

    [Fact]
    public void IsPreinstalled_DesktopOrNoPackage_IsNot()
    {
        Assert.False(PreinstalledApps.IsPreinstalled(App(AppSource.Desktop, "Clipchamp.Clipchamp_1_x64__a")));
        Assert.False(PreinstalledApps.IsPreinstalled(App(AppSource.Store, null)));
    }
}
