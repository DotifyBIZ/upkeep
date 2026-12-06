using Upkeep.App.Core.Platform;
using Upkeep.App.Core.Privacy;
using Upkeep.App.Core.Tests.Fakes;

namespace Upkeep.App.Core.Tests.Privacy;

public class PrivacySettingsTests
{
    private readonly FakeRegistryProbe _registry = new();

    private PrivacySettings Create() => new(_registry);

    private static PrivacySwitch Known(string id) => PrivacySettings.Switches.Single(item => item.Id == id);

    private PrivacySwitchState Read(string id) => Create().Read().Single(state => state.Switch.Id == id);

    [Fact]
    public void Read_NeverWritten_ReadsAsWindowsDefaultOn() =>
        Assert.All(Create().Read(), state => Assert.True(state.IsOn));

    [Fact]
    public void Read_AdvertisingIdZero_IsOff()
    {
        var known = Known(PrivacySettings.AdvertisingId);
        _registry.AddValue(RegistryHiveName.CurrentUser, known.KeyPath, known.ValueNames[0], 0);

        Assert.False(Read(PrivacySettings.AdvertisingId).IsOn);
    }

    [Fact]
    public void Read_LanguageListOptOutOne_IsOff()
    {
        var known = Known(PrivacySettings.LanguageList);
        _registry.AddValue(RegistryHiveName.CurrentUser, known.KeyPath, known.ValueNames[0], 1);

        Assert.False(Read(PrivacySettings.LanguageList).IsOn);
    }

    [Fact]
    public void Set_LanguageListOff_WritesTheOptOut()
    {
        var known = Known(PrivacySettings.LanguageList);

        Assert.True(Create().SetEnabled(PrivacySettings.LanguageList, false, out _));

        Assert.Equal(1, _registry.GetInt32Value(RegistryHiveName.CurrentUser, known.KeyPath, known.ValueNames[0]));
    }

    [Fact]
    public void Set_SuggestedContentOff_WritesEveryValueSettingsWrites()
    {
        var known = Known(PrivacySettings.SuggestedContent);

        Assert.True(Create().SetEnabled(PrivacySettings.SuggestedContent, false, out _));

        Assert.All(known.ValueNames, name => Assert.Equal(0, _registry.GetInt32Value(RegistryHiveName.CurrentUser, known.KeyPath, name)));
        Assert.False(Read(PrivacySettings.SuggestedContent).IsOn);
    }

    [Fact]
    public void Policy_ForcesOff_AndRefusesTheSwitch()
    {
        var known = Known(PrivacySettings.AdvertisingId);
        _registry.AddValue(RegistryHiveName.LocalMachine, Assert.IsType<string>(known.PolicyKeyPath), Assert.IsType<string>(known.PolicyValueName), 1);

        var state = Read(PrivacySettings.AdvertisingId);
        Assert.True(state.IsManagedByPolicy);
        Assert.False(state.IsOn);

        Assert.False(Create().SetEnabled(PrivacySettings.AdvertisingId, true, out string? failure));
        Assert.NotNull(failure);
        Assert.Null(_registry.GetInt32Value(RegistryHiveName.CurrentUser, known.KeyPath, known.ValueNames[0]));
    }

    [Fact]
    public void Set_UnknownId_IsRefused() =>
        Assert.False(Create().SetEnabled("privacy-something-else", true, out _));

    [Fact]
    public void Set_RegistryRefuses_ReportsWhy()
    {
        _registry.Unwritable.Add(Known(PrivacySettings.TrackAppLaunches).KeyPath);

        Assert.False(Create().SetEnabled(PrivacySettings.TrackAppLaunches, false, out string? failure));
        Assert.NotNull(failure);
    }
}
