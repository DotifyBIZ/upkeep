using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace Upkeep.App.Core.Health;

/// <summary>What a physical disk says about itself, in Windows' own terms.</summary>
public enum DiskHealth
{
    Healthy,
    Warning,
    Unhealthy,
    Unknown,
}

/// <summary>One physical disk and the health status it reports.</summary>
public sealed record DiskHealthReading(string Name, DiskHealth Health);

/// <summary>The antivirus and firewall state, as Windows Security Center and Windows Firewall report it.
/// Null means Windows didn't say, which is not the same as off.</summary>
/// <param name="AntivirusOn">True when at least one registered antivirus is on.</param>
/// <param name="AntivirusUpToDate">True when an antivirus that is on has current definitions.</param>
/// <param name="FirewallOn">Whether the firewall is on for every network profile currently in use.</param>
public sealed record SecurityState(bool? AntivirusOn, bool? AntivirusUpToDate, bool? FirewallOn)
{
    public static SecurityState Unknown { get; } = new(null, null, null);
}

/// <summary>A battery's capacity now against what it was built with.</summary>
public sealed record BatteryHealth(long DesignCapacity, long FullChargeCapacity)
{
    /// <summary>Below this share of its design capacity a battery is worth a look: the point at which
    /// laptop makers commonly treat a battery as worn and due for service.</summary>
    public const double WornBelow = 0.80;

    /// <summary>Full-charge capacity as a share of design capacity, capped at 1 (new cells can read above).</summary>
    public double Fraction => DesignCapacity <= 0 ? 0 : Math.Min(1, FullChargeCapacity / (double)DesignCapacity);

    public bool IsWorn => Fraction < WornBelow;
}

/// <summary>
/// Turns what Windows reports about disks, security and batteries into values. Pure and tested;
/// <see cref="MachineHealthReader"/> only fetches the raw numbers.
/// </summary>
public static class MachineHealthInterpreter
{
    /// <summary><c>MSFT_PhysicalDisk.HealthStatus</c>: 0 healthy, 1 warning, 2 unhealthy, 5 unknown.</summary>
    public static DiskHealth FromHealthStatus(object? value) => value switch
    {
        ushort status => FromHealthStatus((int)status),
        int status => FromHealthStatus(status),
        uint status when status <= int.MaxValue => FromHealthStatus((int)status),
        _ => DiskHealth.Unknown,
    };

    private static DiskHealth FromHealthStatus(int status) => status switch
    {
        0 => DiskHealth.Healthy,
        1 => DiskHealth.Warning,
        2 => DiskHealth.Unhealthy,
        _ => DiskHealth.Unknown,
    };

    /// <summary>The worst status among the disks; a disk that can't say is not counted as healthy.</summary>
    public static DiskHealth Worst(IReadOnlyCollection<DiskHealthReading> disks)
    {
        ArgumentNullException.ThrowIfNull(disks);

        if (disks.Any(disk => disk.Health == DiskHealth.Unhealthy))
        {
            return DiskHealth.Unhealthy;
        }

        if (disks.Any(disk => disk.Health == DiskHealth.Warning))
        {
            return DiskHealth.Warning;
        }

        return disks.Count > 0 && disks.All(disk => disk.Health == DiskHealth.Healthy)
            ? DiskHealth.Healthy
            : DiskHealth.Unknown;
    }

    /// <summary>
    /// Security Center's <c>productState</c>, read by bits rather than from any display string. The
    /// second byte says whether the product is on (0x10), the low byte whether its definitions are
    /// out of date (0x10). Windows Defender on and current reads 0x061100.
    /// </summary>
    public static (bool On, bool UpToDate) ParseProductState(uint productState) =>
        (((productState >> 8) & 0x10) != 0, (productState & 0x10) == 0);

    /// <summary>Combines every registered antivirus: one that is on and current is enough.</summary>
    public static (bool? On, bool? UpToDate) Antivirus(IReadOnlyCollection<uint> productStates)
    {
        ArgumentNullException.ThrowIfNull(productStates);

        if (productStates.Count == 0)
        {
            return (null, null);
        }

        var parsed = productStates.Select(ParseProductState).ToList();
        var on = parsed.Where(state => state.On).ToList();

        return on.Count == 0 ? (false, null) : (true, on.Any(state => state.UpToDate));
    }

    /// <summary>
    /// Reads the batteries from <c>powercfg /batteryreport /xml</c>. Element names are the report's
    /// schema, not localized text; a battery with no usable capacity is left out.
    /// </summary>
    public static IReadOnlyList<BatteryHealth> ParseBatteryReport(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
        {
            return [];
        }

        XDocument document;
        try
        {
            document = XDocument.Parse(xml);
        }
        catch (XmlException)
        {
            return [];
        }

        var batteries = new List<BatteryHealth>();
        foreach (var battery in document.Descendants().Where(element => element.Name.LocalName == "Battery"))
        {
            long? design = ReadLong(battery, "DesignCapacity");
            long? full = ReadLong(battery, "FullChargeCapacity");

            if (design is > 0 && full is >= 0)
            {
                batteries.Add(new BatteryHealth(design.Value, full.Value));
            }
        }

        return batteries;
    }

    private static long? ReadLong(XElement parent, string name)
    {
        string? text = parent.Elements().FirstOrDefault(element => element.Name.LocalName == name)?.Value;
        return long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long value) ? value : null;
    }
}
