using System.Text.Json;
using Upkeep.App.Core.Platform;
using Upkeep.App.Core.Quarantine;

namespace Upkeep.App.Core.Sessions;

/// <summary>
/// The two reversible removals the shell does itself, each journaled before it happens and stamped
/// after (ADR-0006): a file into quarantine, and a key in the user's own hive exported to a backup
/// first. Shared so the uninstaller's leftovers and the privacy cleaner keep one copy of the rules.
/// </summary>
public static class JournaledRemoval
{
    private static readonly JsonSerializerOptions BackupOptions = new() { WriteIndented = true };

    public static async Task<(SessionManifest Session, bool Success, long Bytes)> QuarantineFileAsync(
        ISessionJournal journal,
        IQuarantineStore quarantine,
        SessionManifest session,
        string path,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(journal);
        ArgumentNullException.ThrowIfNull(quarantine);

        long size = TryGetSize(path);
        session = await journal.AppendAsync(session, new FileQuarantinedEntry(path, string.Empty, size), cancellationToken);
        int entryIndex = session.Entries.Count - 1;

        var result = await quarantine.QuarantineAsync(path, session.Id, cancellationToken);

        session = await journal.UpdateEntryAsync(
            session,
            entryIndex,
            new FileQuarantinedEntry(path, result.QuarantinePath ?? string.Empty, size)
            {
                Completed = result.Success,
                FailureDetail = result.FailureDetail,
            },
            cancellationToken);

        return (session, result.Success, result.Success ? size : 0);
    }

    /// <summary>
    /// Removes a key under HKCU after exporting it beside the session, so a revert has something to
    /// restore from. A key that is not there is not claimed as removed.
    /// </summary>
    public static async Task<(SessionManifest Session, bool Success)> RemoveCurrentUserKeyAsync(
        ISessionJournal journal,
        IRegistryProbe registry,
        SessionManifest session,
        string keyPath,
        string backupDirectory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(journal);
        ArgumentNullException.ThrowIfNull(registry);

        if (!registry.KeyExists(RegistryHiveName.CurrentUser, keyPath))
        {
            return (session, false);
        }

        string hive = RegistryHiveName.CurrentUser.ToString();
        string backupPath = Path.Combine(backupDirectory, $"{session.Id}-{Guid.NewGuid().ToString("N")[..8]}.regbackup.json");

        session = await journal.AppendAsync(session, new RegistryKeyRemovedEntry(hive, keyPath, backupPath), cancellationToken);
        int entryIndex = session.Entries.Count - 1;

        bool success;
        string? failure = null;

        try
        {
            Directory.CreateDirectory(backupDirectory);

            // Captured with its values and everything under it, not just its subkey names: a
            // backup that cannot put the key back would make the entry's reversible claim untrue.
            var backup = new RegistryKeyBackupService(registry).Capture(RegistryHiveName.CurrentUser, keyPath);

            if (backup is null)
            {
                // The key went away between the check and the capture; nothing to claim.
                success = false;
                failure = $"The key {keyPath} could not be read.";
            }
            else
            {
                await File.WriteAllTextAsync(backupPath, JsonSerializer.Serialize(backup, BackupOptions), cancellationToken);
                success = registry.DeleteCurrentUserKeyTree(keyPath, out failure);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            success = false;
            failure = ex.Message;
        }

        session = await journal.UpdateEntryAsync(
            session,
            entryIndex,
            new RegistryKeyRemovedEntry(hive, keyPath, backupPath) { Completed = success, FailureDetail = failure },
            cancellationToken);

        return (session, success);
    }

    private static long TryGetSize(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.Length : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }
}
