using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using Upkeep.App.Core.Platform;

namespace Upkeep.App.Core.Health;

/// <summary>Reads what Windows reports about disks, security and the battery. Nothing here needs
/// administrator rights, so Home can read it on every visit without a prompt.</summary>
public interface IMachineHealthReader
{
    Task<IReadOnlyList<DiskHealthReading>> ReadDisksAsync(CancellationToken cancellationToken = default);

    Task<SecurityState> ReadSecurityAsync(CancellationToken cancellationToken = default);

    /// <summary>The battery's health, or null on a PC without one. Read once per run: the report
    /// takes a second or two to build, and capacity doesn't change while Upkeep is open.</summary>
    Task<BatteryHealth?> ReadBatteryAsync(CancellationToken cancellationToken = default);
}

/// <inheritdoc />
[ExcludeFromCodeCoverage(Justification = "Fetches raw values from WMI, Windows Firewall's COM API and powercfg; what they mean is MachineHealthInterpreter, which is tested.")]
public sealed class MachineHealthReader : IMachineHealthReader
{
    private const string StorageScope = @"root\Microsoft\Windows\Storage";
    private const string SecurityCenterScope = @"root\SecurityCenter2";

    private readonly IWindowsToolRunner _tools;
    private readonly IWellKnownPaths _paths;
    /// <summary>Windows Firewall's profile bits: domain, private, public.</summary>
    private static readonly int[] FirewallProfiles = [1, 2, 4];

    private readonly Lock _batteryLock = new();
    private Task<BatteryHealth?>? _battery;

    public MachineHealthReader(IWindowsToolRunner tools, IWellKnownPaths paths)
    {
        _tools = tools;
        _paths = paths;
    }

    public Task<IReadOnlyList<DiskHealthReading>> ReadDisksAsync(CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<DiskHealthReading>>(
            () =>
            {
                var disks = new List<DiskHealthReading>();
                try
                {
                    using var searcher = new ManagementObjectSearcher(StorageScope, "SELECT FriendlyName, HealthStatus FROM MSFT_PhysicalDisk");
                    using var results = searcher.Get();
                    foreach (ManagementObject disk in results.Cast<ManagementObject>())
                    {
                        using (disk)
                        {
                            disks.Add(new DiskHealthReading(
                                (disk["FriendlyName"] as string)?.Trim() ?? string.Empty,
                                MachineHealthInterpreter.FromHealthStatus(disk["HealthStatus"])));
                        }
                    }
                }
                catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
                {
                    // No storage provider answering means "unknown", which the check says as such.
                    return [];
                }

                return disks;
            },
            cancellationToken);

    public Task<SecurityState> ReadSecurityAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            var antivirus = MachineHealthInterpreter.Antivirus(ReadProductStates());
            return new SecurityState(antivirus.On, antivirus.UpToDate, ReadFirewall());
        }, cancellationToken);

    public Task<BatteryHealth?> ReadBatteryAsync(CancellationToken cancellationToken = default)
    {
        // One read shared by every caller, and never cancelled itself: a page left mid-read stops
        // waiting for it, but the next visit gets the finished answer instead of a cancelled one.
        lock (_batteryLock)
        {
            _battery ??= ReadBatteryOnceAsync();
        }

        return _battery.WaitAsync(cancellationToken);
    }

    private static List<uint> ReadProductStates()
    {
        var states = new List<uint>();
        try
        {
            using var searcher = new ManagementObjectSearcher(SecurityCenterScope, "SELECT productState FROM AntiVirusProduct");
            using var results = searcher.Get();
            foreach (ManagementObject product in results.Cast<ManagementObject>())
            {
                using (product)
                {
                    if (product["productState"] is uint state)
                    {
                        states.Add(state);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
        {
            // Security Center isn't there (Windows Server, a stripped image): unknown, not off.
        }

        return states;
    }

    /// <summary>Windows Firewall's own state for the network profiles in use right now
    /// (1 domain, 2 private, 4 public), through its documented INetFwPolicy2 COM interface.</summary>
    private static bool? ReadFirewall()
    {
        if (Type.GetTypeFromProgID("HNetCfg.FwPolicy2") is not Type policyType)
        {
            return null;
        }

        object? policy = null;
        try
        {
            policy = Activator.CreateInstance(policyType);
            if (policy is null
                || policyType.InvokeMember("CurrentProfileTypes", BindingFlags.GetProperty, null, policy, null, CultureInfo.InvariantCulture) is not int current
                || current == 0)
            {
                return null;
            }

            foreach (int profile in FirewallProfiles.Where(profile => (current & profile) != 0))
            {
                if (policyType.InvokeMember("FirewallEnabled", BindingFlags.GetProperty, null, policy, [profile], CultureInfo.InvariantCulture) is not bool enabled)
                {
                    return null;
                }

                if (!enabled)
                {
                    return false;
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is COMException or TargetInvocationException or UnauthorizedAccessException or MissingMethodException)
        {
            return null;
        }
        finally
        {
            if (policy is not null && Marshal.IsComObject(policy))
            {
                Marshal.ReleaseComObject(policy);
            }
        }
    }

    private async Task<BatteryHealth?> ReadBatteryOnceAsync()
    {
        if (!await Task.Run(HasBattery))
        {
            return null;
        }

        // A folder of Upkeep's own, so the report can't be swapped for another file between
        // powercfg writing it and this reading it.
        string folder;
        try
        {
            folder = Directory.CreateTempSubdirectory("upkeep-battery-").FullName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        string report = Path.Combine(folder, "battery.xml");
        try
        {
            var result = await _tools.RunAsync(
                Path.Combine(_paths.WindowsDirectory, "System32", "powercfg.exe"),
                ["/batteryreport", "/xml", "/output", report],
                TimeSpan.FromSeconds(30));

            if (result.ExitCode != 0 || !File.Exists(report))
            {
                return null;
            }

            var batteries = MachineHealthInterpreter.ParseBatteryReport(await File.ReadAllTextAsync(report));
            return batteries.Count == 0
                ? null
                : new BatteryHealth(batteries.Sum(battery => battery.DesignCapacity), batteries.Sum(battery => battery.FullChargeCapacity));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or OperationCanceledException)
        {
            // powercfg missing, timing out or refusing: the battery check is left out, as on a desktop.
            return null;
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A temp folder left behind is harmless; Windows' own cleanup takes it.
            }
        }
    }

    private static bool HasBattery()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT DeviceID FROM Win32_Battery");
            using var results = searcher.Get();
            return results.Count > 0;
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
