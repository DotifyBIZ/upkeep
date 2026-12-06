using Upkeep.App.Core.Health;

namespace Upkeep.App.Core.Tests.Health;

public class MachineHealthInterpreterTests
{
    [Theory]
    [InlineData((ushort)0, DiskHealth.Healthy)]
    [InlineData((ushort)1, DiskHealth.Warning)]
    [InlineData((ushort)2, DiskHealth.Unhealthy)]
    [InlineData((ushort)5, DiskHealth.Unknown)]
    [InlineData((ushort)99, DiskHealth.Unknown)]
    public void FromHealthStatus_MapsWindowsOwnCodes(ushort status, DiskHealth expected) =>
        Assert.Equal(expected, MachineHealthInterpreter.FromHealthStatus(status));

    [Fact]
    public void FromHealthStatus_OtherIntegerShapesAndJunk()
    {
        Assert.Equal(DiskHealth.Warning, MachineHealthInterpreter.FromHealthStatus(1));
        Assert.Equal(DiskHealth.Unhealthy, MachineHealthInterpreter.FromHealthStatus(2u));
        Assert.Equal(DiskHealth.Unknown, MachineHealthInterpreter.FromHealthStatus(uint.MaxValue));
        Assert.Equal(DiskHealth.Unknown, MachineHealthInterpreter.FromHealthStatus("Healthy"));
        Assert.Equal(DiskHealth.Unknown, MachineHealthInterpreter.FromHealthStatus(null));
    }

    [Fact]
    public void Worst_PicksTheMostSeriousDisk()
    {
        Assert.Equal(DiskHealth.Unhealthy, MachineHealthInterpreter.Worst([Disk(DiskHealth.Warning), Disk(DiskHealth.Unhealthy)]));
        Assert.Equal(DiskHealth.Warning, MachineHealthInterpreter.Worst([Disk(DiskHealth.Healthy), Disk(DiskHealth.Warning)]));
        Assert.Equal(DiskHealth.Healthy, MachineHealthInterpreter.Worst([Disk(DiskHealth.Healthy), Disk(DiskHealth.Healthy)]));
    }

    [Fact]
    public void Worst_ADiskThatCannotSay_IsNotCalledHealthy()
    {
        Assert.Equal(DiskHealth.Unknown, MachineHealthInterpreter.Worst([Disk(DiskHealth.Healthy), Disk(DiskHealth.Unknown)]));
        Assert.Equal(DiskHealth.Unknown, MachineHealthInterpreter.Worst([]));
    }

    [Theory]
    [InlineData(0x061100u, true, true)] // Windows Defender, on and current
    [InlineData(0x060100u, false, true)] // off
    [InlineData(0x061110u, true, false)] // on, definitions out of date
    [InlineData(0x041000u, true, true)] // a third-party product, on and current
    public void ParseProductState_ReadsTheBits(uint state, bool on, bool upToDate) =>
        Assert.Equal((on, upToDate), MachineHealthInterpreter.ParseProductState(state));

    [Fact]
    public void Antivirus_NoneRegistered_IsUnknownNotOff() =>
        Assert.Equal(((bool?)null, (bool?)null), MachineHealthInterpreter.Antivirus([]));

    [Fact]
    public void Antivirus_OneOnAndCurrent_IsEnough() =>
        Assert.Equal(((bool?)true, (bool?)true), MachineHealthInterpreter.Antivirus([0x060100u, 0x061100u]));

    [Fact]
    public void Antivirus_AllOff_SaysOffWithNothingAboutDefinitions() =>
        Assert.Equal(((bool?)false, (bool?)null), MachineHealthInterpreter.Antivirus([0x060100u]));

    [Fact]
    public void Antivirus_OnButStale_SaysSo() =>
        Assert.Equal(((bool?)true, (bool?)false), MachineHealthInterpreter.Antivirus([0x061110u]));

    private const string Report = """
        <?xml version="1.0" encoding="utf-8"?>
        <BatteryReport xmlns="http://schemas.microsoft.com/battery/2012">
          <Batteries>
            <Battery>
              <Id>SurfaceBattery</Id>
              <DesignCapacity>47700</DesignCapacity>
              <FullChargeCapacity>38510</FullChargeCapacity>
              <CycleCount>256</CycleCount>
            </Battery>
          </Batteries>
          <RuntimeEstimates>
            <DesignCapacity><Capacity>47700</Capacity></DesignCapacity>
          </RuntimeEstimates>
        </BatteryReport>
        """;

    [Fact]
    public void ParseBatteryReport_ReadsTheBatteryByElementName()
    {
        var battery = Assert.Single(MachineHealthInterpreter.ParseBatteryReport(Report));

        Assert.Equal(new BatteryHealth(47700, 38510), battery);
        Assert.Equal(0.807, battery.Fraction, 3);
        Assert.False(battery.IsWorn);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not xml")]
    [InlineData("<BatteryReport><Batteries /></BatteryReport>")]
    [InlineData("<BatteryReport><Batteries><Battery><DesignCapacity>0</DesignCapacity><FullChargeCapacity>10</FullChargeCapacity></Battery></Batteries></BatteryReport>")]
    [InlineData("<BatteryReport><Batteries><Battery><DesignCapacity>abc</DesignCapacity></Battery></Batteries></BatteryReport>")]
    public void ParseBatteryReport_NothingUsable_IsEmpty(string xml) =>
        Assert.Empty(MachineHealthInterpreter.ParseBatteryReport(xml));

    [Theory]
    [InlineData(1000, 790, true)]
    [InlineData(1000, 800, false)]
    [InlineData(1000, 1050, false)]
    public void BatteryHealth_IsWornBelowEightyPercent(long design, long full, bool worn)
    {
        var battery = new BatteryHealth(design, full);

        Assert.Equal(worn, battery.IsWorn);
        Assert.InRange(battery.Fraction, 0, 1);
    }

    [Fact]
    public void BatteryHealth_NoDesignCapacity_ReadsAsZero() =>
        Assert.Equal(0, new BatteryHealth(0, 100).Fraction);

    private static DiskHealthReading Disk(DiskHealth health) => new("Disk", health);
}
