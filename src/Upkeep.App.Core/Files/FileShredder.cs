using System.Security.Cryptography;
using Upkeep.App.Core.Platform;
using Upkeep.App.Core.Sessions;

namespace Upkeep.App.Core.Files;

/// <summary>Why a chosen file won't be shredded.</summary>
public enum ShredRefusal
{
    None,

    /// <summary>Gone, or a folder: only files the person picked one by one are shredded.</summary>
    NotAFile,

    /// <summary>A link or junction; overwriting it would write through to something else.</summary>
    Link,

    /// <summary>A cloud placeholder; opening it would download it first.</summary>
    CloudOnly,

    /// <summary>Under Windows, Program Files or Upkeep's own data.</summary>
    ProtectedLocation,
}

public sealed record ShredCandidate(string Path, long SizeBytes, ShredRefusal Refusal, bool IsCloudSynced)
{
    public bool CanShred => Refusal == ShredRefusal.None;
}

/// <summary>
/// The preview. <see cref="RecoveryMayRemain"/> is true unless every drive involved is known to be
/// a spinning disk: on an SSD, wear levelling can keep old copies of the blocks that overwriting
/// never reaches (ADR-0015).
/// </summary>
public sealed record ShredPlan(IReadOnlyList<ShredCandidate> Files, bool RecoveryMayRemain)
{
    public IEnumerable<ShredCandidate> Shreddable => Files.Where(file => file.CanShred);

    public long Bytes => Shreddable.Sum(file => file.SizeBytes);
}

public sealed record ShredOutcome(string SessionId, int ShreddedCount, int FailedCount, long Bytes);

public interface IFileShredder
{
    ShredPlan Plan(IEnumerable<string> paths);

    Task<ShredOutcome> ShredAsync(ShredPlan plan, CancellationToken cancellationToken = default);
}

/// <summary>
/// Overwrites a file once with random bytes, flushes it to the disk, renames it to a random name,
/// then deletes it. Nothing goes to quarantine and nothing can be undone; the session records that
/// it happened. <see cref="ShredAsync"/> re-plans the paths it is given and acts only on files that
/// still pass, so a plan cannot carry a path the checks never saw.
/// </summary>
public sealed class FileShredder : IFileShredder
{
    // FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS: OneDrive's "online-only" files.
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;

    private const int BufferSize = 1 << 20;

    private readonly ISessionJournal _journal;
    private readonly IDriveKind _drives;
    private readonly IReadOnlyList<string> _protectedRoots;
    private readonly IReadOnlyList<string> _cloudRoots;

    public FileShredder(ISessionJournal journal, IWellKnownPaths paths, IDriveKind drives, IEnumerable<string> extraProtectedRoots, IEnumerable<string> cloudRoots)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _journal = journal;
        _drives = drives;
        _protectedRoots =
        [
            .. new[] { paths.WindowsDirectory, Path.Combine(paths.LocalAppData, "Upkeep") }.Concat(extraProtectedRoots)
                .Where(root => !string.IsNullOrWhiteSpace(root))
                .Select(Normalize),
        ];
        _cloudRoots = [.. cloudRoots.Where(root => !string.IsNullOrWhiteSpace(root)).Select(Normalize)];
    }

    public ShredPlan Plan(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);

        var files = paths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(Check)
            .DistinctBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        bool recoveryMayRemain = files
            .Where(file => file.CanShred)
            .Select(file => Path.GetPathRoot(file.Path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Any(root => root is null || _drives.IsSpinningDisk(root) != true);

        return new ShredPlan(files, recoveryMayRemain);
    }

    public async Task<ShredOutcome> ShredAsync(ShredPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var fresh = Plan(plan.Shreddable.Select(file => file.Path));
        var session = await _journal.StartAsync(SessionKind.Files, cancellationToken);
        int shredded = 0;
        int failed = 0;
        long bytes = 0;

        foreach (var file in fresh.Shreddable)
        {
            cancellationToken.ThrowIfCancellationRequested();

            session = await _journal.AppendAsync(session, new FileDeletedEntry(file.Path, file.SizeBytes), cancellationToken);
            int entryIndex = session.Entries.Count - 1;

            string? failure = await ShredOneAsync(file.Path, cancellationToken);
            if (failure is null)
            {
                shredded++;
                bytes += file.SizeBytes;
            }
            else
            {
                failed++;
            }

            session = await _journal.UpdateEntryAsync(
                session,
                entryIndex,
                new FileDeletedEntry(file.Path, file.SizeBytes) { Completed = failure is null, FailureDetail = failure },
                cancellationToken);
        }

        await _journal.SaveAsync(session with { CompletedAt = DateTimeOffset.UtcNow }, cancellationToken);
        return new ShredOutcome(session.Id, shredded, failed, bytes);
    }

    /// <summary>Returns null when the file is gone, or why it isn't.</summary>
    private static async Task<string?> ShredOneAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None, BufferSize, FileOptions.WriteThrough))
            {
                byte[] buffer = new byte[BufferSize];
                long remaining = stream.Length;
                while (remaining > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int count = (int)Math.Min(buffer.Length, remaining);
                    RandomNumberGenerator.Fill(buffer.AsSpan(0, count));
                    await stream.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
                    remaining -= count;
                }

                stream.Flush(flushToDisk: true);
            }

            // The name can say as much as the contents did.
            string directory = Path.GetDirectoryName(path) ?? string.Empty;
            string renamed = Path.Combine(directory, Guid.NewGuid().ToString("N"));
            File.Move(path, renamed);
            File.Delete(renamed);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    private ShredCandidate Check(string path)
    {
        try
        {
            // Normalised first, so "..\" can't walk a path out from under the protected check.
            if (!Path.IsPathFullyQualified(path))
            {
                return new ShredCandidate(path, 0, ShredRefusal.NotAFile, false);
            }

            string full = Path.GetFullPath(path);
            var info = new FileInfo(full);
            if (!info.Exists)
            {
                return new ShredCandidate(full, 0, ShredRefusal.NotAFile, false);
            }

            // A symbolic link or junction has a target; a OneDrive file is a reparse point too,
            // but not a link, and overwriting it overwrites the file itself.
            ShredRefusal refusal = info switch
            {
                { LinkTarget: not null } => ShredRefusal.Link,
                _ when info.Attributes.HasFlag(RecallOnDataAccess) || info.Attributes.HasFlag(FileAttributes.Offline) => ShredRefusal.CloudOnly,
                _ when IsUnder(full, _protectedRoots) => ShredRefusal.ProtectedLocation,
                _ => ShredRefusal.None,
            };

            return new ShredCandidate(full, info.Length, refusal, IsUnder(full, _cloudRoots));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return new ShredCandidate(path, 0, ShredRefusal.NotAFile, false);
        }
    }

    private static bool IsUnder(string path, IReadOnlyList<string> roots) =>
        roots.Any(root => path.StartsWith(root, StringComparison.OrdinalIgnoreCase));

    private static string Normalize(string root)
    {
        string full = Path.GetFullPath(root);
        return full.EndsWith(Path.DirectorySeparatorChar) ? full : full + Path.DirectorySeparatorChar;
    }
}
