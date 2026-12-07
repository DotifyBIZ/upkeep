using System.Security.AccessControl;
using System.Security.Principal;
using Upkeep.App.Core.Files;
using Upkeep.App.Core.Platform;
using Upkeep.App.Core.Quarantine;
using Upkeep.App.Core.Sessions;
using Upkeep.App.Core.Tests.Fakes;

namespace Upkeep.App.Core.Tests.Files;

public sealed class FileShredderTests : IDisposable
{
    private readonly FakeWellKnownPaths _paths = new();
    private readonly string _sessions = Path.Combine(Path.GetTempPath(), $"upkeep-shred-{Guid.NewGuid():N}");
    private readonly SessionJournal _journal;
    private readonly FakeDriveKind _drives = new();

    public FileShredderTests() => _journal = new SessionJournal(_sessions);

    public void Dispose()
    {
        _paths.Dispose();
        if (Directory.Exists(_sessions))
        {
            Directory.Delete(_sessions, recursive: true);
        }
    }

    private FileShredder CreateShredder(params string[] cloudRoots) =>
        new(_journal, _paths, _drives, [], cloudRoots);

    private string UserFile(string name, string contents = "secret contents")
    {
        string path = Path.Combine(_paths.UserProfile, name);
        File.WriteAllText(path, contents);
        return path;
    }

    [Fact]
    public async Task ShredAsync_RemovesTheFileAndRecordsItAsDeleted()
    {
        string path = UserFile("tax.pdf");
        var shredder = CreateShredder();

        var outcome = await shredder.ShredAsync(shredder.Plan([path]));

        Assert.Equal(1, outcome.ShreddedCount);
        Assert.False(File.Exists(path));
        Assert.Empty(Directory.GetFiles(_paths.UserProfile));
        var entry = Assert.IsType<FileDeletedEntry>(Assert.Single(Assert.Single(await _journal.ListAsync()).Entries));
        Assert.True(entry.Completed);
    }

    [Fact]
    public void Plan_UnderWindowsOrUpkeepsOwnData_IsRefused()
    {
        string windowsFile = Path.Combine(_paths.WindowsDirectory, "win.ini");
        File.WriteAllText(windowsFile, "x");
        string ownData = Path.Combine(_paths.LocalAppData, "Upkeep", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(ownData) ?? string.Empty);
        File.WriteAllText(ownData, "x");

        var plan = CreateShredder().Plan([windowsFile, ownData]);

        Assert.All(plan.Files, file => Assert.Equal(ShredRefusal.ProtectedLocation, file.Refusal));
        Assert.Empty(plan.Shreddable);
    }

    [Fact]
    public void Plan_DotDotCannotWalkOutOfTheProtectedCheck()
    {
        string windowsFile = Path.Combine(_paths.WindowsDirectory, "win.ini");
        File.WriteAllText(windowsFile, "x");
        string sneaky = Path.Combine(_paths.UserProfile, "..", "..", "Windows", "win.ini");

        Assert.Equal(ShredRefusal.ProtectedLocation, Assert.Single(CreateShredder().Plan([sneaky]).Files).Refusal);
    }

    [Fact]
    public void Plan_FolderOrMissingOrRelative_IsNotAFile()
    {
        var plan = CreateShredder().Plan([_paths.UserProfile, Path.Combine(_paths.UserProfile, "gone.txt"), "relative.txt"]);

        Assert.All(plan.Files, file => Assert.Equal(ShredRefusal.NotAFile, file.Refusal));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(null, true)]
    public void Plan_RecoveryMayRemainUnlessTheDriveIsASpinningDisk(bool? spinning, bool expected)
    {
        _drives.Answer = spinning;

        Assert.Equal(expected, CreateShredder().Plan([UserFile("a.txt")]).RecoveryMayRemain);
    }

    [Fact]
    public void Plan_FileInASyncedFolder_IsMarkedAsSynced()
    {
        string path = UserFile("synced.txt");

        Assert.True(Assert.Single(CreateShredder(_paths.UserProfile).Plan([path]).Files).IsCloudSynced);
    }

    [Fact]
    public async Task ShredAsync_FileThatChangedIntoAProtectedOne_IsNotTouched()
    {
        // The plan is re-checked when shredding; a stale or hand-built plan can't widen it.
        string windowsFile = Path.Combine(_paths.WindowsDirectory, "win.ini");
        File.WriteAllText(windowsFile, "x");
        var forged = new ShredPlan([new ShredCandidate(windowsFile, 1, ShredRefusal.None, false)], false);

        var outcome = await CreateShredder().ShredAsync(forged);

        Assert.Equal(0, outcome.ShreddedCount);
        Assert.True(File.Exists(windowsFile));
    }

    [Fact]
    public void Plan_OnADriveThatKeepsRestorePoints_RecoveryMayRemainEvenOnASpinningDisk()
    {
        _drives.Answer = true;
        _drives.KeepsRestorePoints = true;

        Assert.True(CreateShredder().Plan([UserFile("a.txt")]).RecoveryMayRemain);
    }

    [Fact]
    public void Plan_InsideADrivesQuarantineFolder_IsRefused()
    {
        string root = Path.GetPathRoot(_paths.UserProfile) ?? string.Empty;
        string quarantine = Path.Combine(root, QuarantineStore.VolumeFolderName);
        bool existed = Directory.Exists(quarantine);
        string session = Path.Combine(quarantine, $"test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(session);
        try
        {
            string file = Path.Combine(session, "kept.txt");
            File.WriteAllText(file, "x");

            Assert.Equal(ShredRefusal.ProtectedLocation, Assert.Single(CreateShredder().Plan([file]).Files).Refusal);
        }
        finally
        {
            Directory.Delete(existed ? session : quarantine, recursive: true);
        }
    }

    [Fact]
    public void Plan_ThroughAJunctionInAFolderAbove_IsRefusedAsALink()
    {
        string ownData = Path.Combine(_paths.LocalAppData, "Upkeep");
        Directory.CreateDirectory(ownData);
        File.WriteAllText(Path.Combine(ownData, "settings.json"), "x");
        string junction = Path.Combine(_paths.UserProfile, "data");
        using (var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junction}\" \"{ownData}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true }))
        {
            mklink?.WaitForExit();
        }

        Assert.Equal(ShredRefusal.Link, Assert.Single(CreateShredder().Plan([Path.Combine(junction, "settings.json")]).Files).Refusal);
        Directory.Delete(junction);
    }

    [Fact]
    public async Task ShredAsync_OverwrittenButNotRemovable_IsReportedApartWithWhereItWasLeft()
    {
        // Renaming needs DELETE on the file or delete-child on its folder; both are denied.
        string folder = Directory.CreateDirectory(Path.Combine(_paths.UserProfile, "locked")).FullName;
        string path = Path.Combine(folder, "stuck.txt");
        File.WriteAllText(path, "secret contents");
        var user = WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("No user SID.");
        var fileDeny = new FileSystemAccessRule(user, FileSystemRights.Delete, AccessControlType.Deny);
        var folderDeny = new FileSystemAccessRule(user, FileSystemRights.DeleteSubdirectoriesAndFiles, AccessControlType.Deny);
        SetRule(new FileInfo(path), fileDeny, add: true);
        SetRule(new DirectoryInfo(folder), folderDeny, add: true);
        try
        {
            var shredder = CreateShredder();
            var outcome = await shredder.ShredAsync(shredder.Plan([path]));

            Assert.Equal(1, outcome.OverwrittenCount);
            Assert.Equal(0, outcome.FailedCount);
            Assert.NotEqual("secret contents", File.ReadAllText(path));
            var entry = Assert.IsType<FileDeletedEntry>(Assert.Single(Assert.Single(await _journal.ListAsync()).Entries));
            Assert.False(entry.Completed);
            Assert.StartsWith(path, entry.FailureDetail, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            SetRule(new DirectoryInfo(folder), folderDeny, add: false);
            SetRule(new FileInfo(path), fileDeny, add: false);
        }
    }

    private static void SetRule(FileSystemInfo item, FileSystemAccessRule rule, bool add)
    {
        FileSystemSecurity security = item is FileInfo file ? file.GetAccessControl() : ((DirectoryInfo)item).GetAccessControl();
        if (add)
        {
            security.AddAccessRule(rule);
        }
        else
        {
            security.RemoveAccessRule(rule);
        }

        if (item is FileInfo asFile)
        {
            asFile.SetAccessControl((FileSecurity)security);
        }
        else
        {
            ((DirectoryInfo)item).SetAccessControl((DirectorySecurity)security);
        }
    }
}

public sealed class FakeDriveKind : IDriveKind
{
    public bool? Answer { get; set; }

    public bool KeepsRestorePoints { get; set; }

    public bool? IsSpinningDisk(string driveRoot) => Answer;

    public bool MayKeepRestorePoints(string driveRoot) => KeepsRestorePoints;
}
