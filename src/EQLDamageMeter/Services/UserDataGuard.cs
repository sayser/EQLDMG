using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace EQLDamageMeter.Services;

/// <summary>
/// Protects portable runtime JSON files that must survive AutoUpdater.NET zip updates.
/// Release zips must never include these files. Before an update applies, the guard
/// copies them to a temp backup; on the next launch it always restores those backups
/// over whatever the zip left behind, then deletes the backups.
/// </summary>
public static class UserDataGuard
{
    public static readonly string[] ProtectedFileNames = AppPaths.UserJsonFileNames;

    private static string GetBackupDirectory(string appDirectory, string tempRoot)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(appDirectory)).ToUpperInvariant();
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
        return Path.Combine(tempRoot, "EQDMUpdates", "UserDataBackup", key);
    }

    public static void BackupBeforeUpdate() => BackupBeforeUpdate(AppPaths.AppDirectory, Path.GetTempPath());

    internal static void BackupBeforeUpdate(string appDirectory, string tempRoot)
    {
        try
        {
            var backupDirectory = GetBackupDirectory(appDirectory, tempRoot);
            Directory.CreateDirectory(backupDirectory);
            foreach (var fileName in ProtectedFileNames)
            {
                var source = Path.Combine(appDirectory, fileName);
                if (!File.Exists(source)) continue;
                File.Copy(source, Path.Combine(backupDirectory, fileName), overwrite: true);
            }
        }
        catch (IOException)
        {
            // Best-effort protection; update should still proceed.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public static void RestoreAfterUpdateIfNeeded() =>
        RestoreAfterUpdateIfNeeded(AppPaths.AppDirectory, Path.GetTempPath());

    internal static void RestoreAfterUpdateIfNeeded(string appDirectory, string tempRoot)
    {
        try
        {
            // Legacy shared backups don't record their origin. Leave them intact;
            // restoring one into an arbitrary portable installation risks data loss.
            var backupDirectory = GetBackupDirectory(appDirectory, tempRoot);
            if (Directory.Exists(backupDirectory))
            {
                var backups = ProtectedFileNames
                    .Select(fileName => Path.Combine(backupDirectory, fileName))
                    .Where(File.Exists)
                    .ToArray();

                // Only restore when a pre-update backup actually exists. An empty backup
                // folder must not keep triggering migration side effects forever.
                if (backups.Length > 0)
                {
                    // Backups were taken from the user's live files immediately before the updater
                    // replaced the app folder. Always prefer those backups over anything the zip
                    // may have extracted (including empty/default JSON).
                    foreach (var backup in backups)
                    {
                        var destination = Path.Combine(appDirectory, Path.GetFileName(backup));
                        File.Copy(backup, destination, overwrite: true);
                    }

                    foreach (var backup in backups)
                        File.Delete(backup);
                }

                try
                {
                    if (!Directory.EnumerateFileSystemEntries(backupDirectory).Any())
                        Directory.Delete(backupDirectory);
                }
                catch (IOException)
                {
                }
            }

            MigrateFromSingleFileExtractIfNeeded(appDirectory, tempRoot);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Older single-file builds wrote user JSON into %TEMP%\.net\EQLDamageMeter\&lt;hash&gt;\
    /// because they used AppContext.BaseDirectory. Copy those files next to the exe only
    /// when the portable folder is missing them.
    /// Do not merge into an existing spelltracker.json — that re-added deleted rules
    /// (e.g. Sha's Legacy) from stale extract copies on every launch.
    /// </summary>
    private static void MigrateFromSingleFileExtractIfNeeded(string appDirectory, string tempRoot)
    {
        var extractRoot = Path.Combine(tempRoot, ".net", "EQLDamageMeter");
        if (!Directory.Exists(extractRoot)) return;

        var extractDirs = new DirectoryInfo(extractRoot).GetDirectories()
            .OrderByDescending(directory => directory.LastWriteTimeUtc)
            .ToArray();
        if (extractDirs.Length == 0) return;

        foreach (var fileName in ProtectedFileNames)
        {
            // These stores were introduced after portable paths had already been fixed.
            if (fileName is "raid_lockouts.json" or "quest_item_index.json" or "reincarnation.json") continue;
            var destination = Path.Combine(appDirectory, fileName);
            if (File.Exists(destination) && new FileInfo(destination).Length > 0)
                continue;

            foreach (var directory in extractDirs)
            {
                var source = Path.Combine(directory.FullName, fileName);
                if (!File.Exists(source) || new FileInfo(source).Length == 0) continue;
                File.Copy(source, destination, overwrite: true);
                break;
            }
        }
    }
}
