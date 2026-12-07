using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Upkeep.App.Core.Platform;

/// <summary>Whether a drive is a spinning disk, which is what decides whether overwriting a file
/// reaches every copy of it.</summary>
public interface IDriveKind
{
    /// <summary>True for a spinning disk, false for an SSD, null when Windows can't say (a network
    /// share, a virtual disk, an error).</summary>
    bool? IsSpinningDisk(string driveRoot);

    /// <summary>True on the Windows drive, where System Protection keeps restore points (shadow
    /// copies) by default. Listing the shadow copies themselves needs administrator rights.</summary>
    bool MayKeepRestorePoints(string driveRoot);
}

/// <summary>
/// Asks the storage driver whether the volume's device has a seek penalty, the same property
/// Windows' own Optimize Drives uses to tell an HDD from an SSD. Needs no administrator rights.
/// </summary>
[ExcludeFromCodeCoverage(Justification = "Thin DeviceIoControl wrapper; the decisions that use it are tested against a substitute.")]
public sealed partial class DriveKind : IDriveKind
{
    private const uint IoctlStorageQueryProperty = 0x002D1400;
    private const int StorageDeviceSeekPenaltyProperty = 7;
    private const uint FileShareReadWrite = 0x3;
    private const uint OpenExisting = 3;

    public bool MayKeepRestorePoints(string driveRoot) =>
        string.Equals(driveRoot, Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)), StringComparison.OrdinalIgnoreCase);

    public bool? IsSpinningDisk(string driveRoot)
    {
        if (string.IsNullOrEmpty(driveRoot) || driveRoot.Length < 2 || driveRoot[1] != ':')
        {
            return null;
        }

        using SafeFileHandle volume = CreateFile($@"\\.\{driveRoot[0]}:", 0, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (volume.IsInvalid)
        {
            return null;
        }

        var query = new StoragePropertyQuery { PropertyId = StorageDeviceSeekPenaltyProperty, QueryType = 0 };
        bool ok = DeviceIoControl(
            volume,
            IoctlStorageQueryProperty,
            ref query,
            Marshal.SizeOf<StoragePropertyQuery>(),
            out DeviceSeekPenaltyDescriptor descriptor,
            Marshal.SizeOf<DeviceSeekPenaltyDescriptor>(),
            out _,
            IntPtr.Zero);

        return ok ? descriptor.IncursSeekPenalty != 0 : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StoragePropertyQuery
    {
        public int PropertyId;
        public int QueryType;
        public byte AdditionalParameters;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceSeekPenaltyDescriptor
    {
        public int Version;
        public int Size;
        public byte IncursSeekPenalty;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes, uint creationDisposition, uint flags, IntPtr template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(
        SafeFileHandle device,
        uint controlCode,
        ref StoragePropertyQuery input,
        int inputSize,
        out DeviceSeekPenaltyDescriptor output,
        int outputSize,
        out int bytesReturned,
        IntPtr overlapped);
}
