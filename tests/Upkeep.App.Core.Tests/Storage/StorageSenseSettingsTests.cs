using Upkeep.App.Core.Platform;
using Upkeep.App.Core.Storage;
using Upkeep.App.Core.Tests.Fakes;

namespace Upkeep.App.Core.Tests.Storage;

public class StorageSenseSettingsTests
{
    private readonly FakeRegistryProbe _registry = new();

    private StorageSenseSettings Create() => new(_registry);

    private void GiveUserValue(string name, int value) =>
        _registry.AddValue(RegistryHiveName.CurrentUser, StorageSenseSettings.PolicyKeyPath, name, value);

    [Fact]
    public void Read_NeverConfigured_IsOffAndUnmanaged()
    {
        Assert.Equal(new StorageSenseState(false, null, false), Create().Read());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(30)]
    public void Read_OnWithAKnownCadence(int cadence)
    {
        GiveUserValue(StorageSenseSettings.EnabledValueName, 1);
        GiveUserValue(StorageSenseSettings.CadenceValueName, cadence);

        Assert.Equal(new StorageSenseState(true, cadence, false), Create().Read());
    }

    [Fact]
    public void Read_CadenceSettingsNeverOffers_IsNotDescribed()
    {
        GiveUserValue(StorageSenseSettings.CadenceValueName, 13);

        Assert.Null(Create().Read().CadenceDays);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    public void Read_GroupPolicyWinsOverTheUsersSwitch(int policy, bool expected)
    {
        GiveUserValue(StorageSenseSettings.EnabledValueName, expected ? 0 : 1);
        _registry.AddValue(RegistryHiveName.LocalMachine, StorageSenseSettings.GroupPolicyKeyPath, StorageSenseSettings.GroupPolicyValueName, policy);

        var state = Create().Read();

        Assert.Equal(expected, state.Enabled);
        Assert.True(state.IsManagedByPolicy);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SetEnabled_WritesTheValueSettingsWrites(bool enabled)
    {
        var settings = Create();

        Assert.True(settings.SetEnabled(enabled, out string? failure));
        Assert.Null(failure);
        Assert.Equal(enabled, settings.Read().Enabled);
    }

    [Fact]
    public void SetEnabled_SetByGroupPolicy_RefusesRatherThanPretend()
    {
        _registry.AddValue(RegistryHiveName.LocalMachine, StorageSenseSettings.GroupPolicyKeyPath, StorageSenseSettings.GroupPolicyValueName, 0);

        Assert.False(Create().SetEnabled(true, out string? failure));
        Assert.NotNull(failure);
        Assert.Null(_registry.GetInt32Value(RegistryHiveName.CurrentUser, StorageSenseSettings.PolicyKeyPath, StorageSenseSettings.EnabledValueName));
    }

    [Fact]
    public void SetEnabled_RegistryRefuses_ReportsWhy()
    {
        _registry.Unwritable.Add(StorageSenseSettings.PolicyKeyPath);

        Assert.False(Create().SetEnabled(true, out string? failure));
        Assert.NotNull(failure);
    }
}
