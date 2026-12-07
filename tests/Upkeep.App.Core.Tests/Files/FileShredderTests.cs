using Upkeep.App.Core.Files;
using Upkeep.App.Core.Platform;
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
}

public sealed class FakeDriveKind : IDriveKind
{
    public bool? Answer { get; set; }

    public bool? IsSpinningDisk(string driveRoot) => Answer;
}
