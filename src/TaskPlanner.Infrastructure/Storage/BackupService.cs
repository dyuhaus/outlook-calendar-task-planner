using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace TaskPlanner.Infrastructure.Storage
{
    /// <summary>Copies of tasks.json and settings.json (SPEC section 13). Never tokens or logs.</summary>
    public sealed class BackupEntry
    {
        public BackupEntry(string folder, string name, DateTime savedUtc)
        {
            Folder = folder;
            Name = name;
            SavedUtc = savedUtc;
        }

        public string Folder { get; }
        public string Name { get; }
        public DateTime SavedUtc { get; }
    }

    public static class BackupService
    {
        /// <summary>Taken by the installer before an upgrade. Returns the backup folder, or null when there was nothing to back up.</summary>
        public static string? CreatePreUpgradeBackup(AppPaths paths, string installedVersion, DateTime nowUtc)
        {
            var files = new[] { paths.SettingsFile, paths.TasksFile }.Where(File.Exists).ToList();
            if (files.Count == 0)
            {
                return null;
            }

            var folder = Path.Combine(paths.BackupsDirectory, "pre-upgrade-" + Safe(installedVersion) + "-" + nowUtc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture));
            Directory.CreateDirectory(folder);
            foreach (var file in files)
            {
                File.Copy(file, Path.Combine(folder, Path.GetFileName(file)), true);
            }

            return folder;
        }

        public const int DailyKept = 7;
        public const string DailyPrefix = "daily-";
        public const string PreUpgradePrefix = "pre-upgrade-";
        public const string PreRestorePrefix = "pre-restore-";

        /// <summary>
        /// The first run of each day (SPEC section 13): a consistent copy of tasks.json and settings.json under
        /// backups\daily-yyyyMMdd. The last 7 are kept; older pre-upgrade copies go once a newer version has made its first
        /// daily copy (it works). Returns the folder made, or null when today's copy exists or there is nothing to copy.
        /// </summary>
        public static string? CreateDailyBackup(AppPaths paths, DateTime todayLocal)
        {
            var folder = Path.Combine(paths.BackupsDirectory, DailyPrefix + todayLocal.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
            if (Directory.Exists(folder))
            {
                return null;
            }

            if (!CopyInto(paths, folder))
            {
                return null;
            }

            Rotate(paths);
            return folder;
        }

        /// <summary>Settings › Backup › "Save a copy to a folder": a copy in a folder the user chose, such as OneDrive for Business.</summary>
        public static string SaveCopyTo(AppPaths paths, string targetDirectory, DateTime nowLocal)
        {
            var folder = Path.Combine(targetDirectory, "TaskPlanner-backup-" + nowLocal.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
            if (!CopyInto(paths, folder))
            {
                throw new IOException("There is nothing to back up yet.");
            }

            return folder;
        }

        /// <summary>Backups in the app's folder, newest first.</summary>
        public static IReadOnlyList<BackupEntry> List(AppPaths paths)
        {
            if (!Directory.Exists(paths.BackupsDirectory))
            {
                return Array.Empty<BackupEntry>();
            }

            return Directory.GetDirectories(paths.BackupsDirectory)
                .Select(d => new BackupEntry(d, Path.GetFileName(d), File.Exists(Path.Combine(d, "tasks.json")) ? File.GetLastWriteTimeUtc(Path.Combine(d, "tasks.json")) : Directory.GetLastWriteTimeUtc(d)))
                .Where(e => File.Exists(Path.Combine(e.Folder, "tasks.json")))
                .OrderByDescending(e => e.SavedUtc)
                .ToList();
        }

        /// <summary>
        /// Loads a backup's tasks.json and settings.json for restore (SPEC section 13). Refuses a newer format (NewerDataFormatException)
        /// or a damaged file (DataFileCorruptException). Writes nothing.
        /// </summary>
        public static (TasksFile Tasks, AppSettings? Settings) Load(string folder)
        {
            var tasks = JsonFileStore.Load<TasksFile>(Path.Combine(folder, "tasks.json")) ?? throw new DataFileCorruptException("The backup has no tasks.json.", null);
            TasksFile.Sanitize(tasks);
            var settings = JsonFileStore.Load<AppSettings>(Path.Combine(folder, "settings.json"));
            return (tasks, settings);
        }

        /// <summary>Before a restore: a copy of the current files, so the restore itself can be undone.</summary>
        public static string? CreatePreRestoreBackup(AppPaths paths, DateTime nowUtc)
        {
            var folder = Path.Combine(paths.BackupsDirectory, PreRestorePrefix + nowUtc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture));
            return CopyInto(paths, folder) ? folder : null;
        }

        /// <summary>Copies the two data files into a new folder, through a temporary folder so a half copy is never left under the final name.</summary>
        private static bool CopyInto(AppPaths paths, string folder)
        {
            var files = new[] { paths.SettingsFile, paths.TasksFile }.Where(File.Exists).ToList();
            if (files.Count == 0)
            {
                return false;
            }

            var parent = Path.GetDirectoryName(Path.GetFullPath(folder))!;
            Directory.CreateDirectory(parent);
            var temp = Path.Combine(parent, "." + Path.GetFileName(folder) + "." + Guid.NewGuid().ToString("N") + ".tmp");
            Directory.CreateDirectory(temp);
            try
            {
                foreach (var file in files)
                {
                    File.Copy(file, Path.Combine(temp, Path.GetFileName(file)), true);
                }

                Directory.Move(temp, folder);
            }
            catch
            {
                try
                {
                    Directory.Delete(temp, true);
                }
                catch (IOException)
                {
                }

                throw;
            }

            return true;
        }

        private static void Rotate(AppPaths paths)
        {
            var all = Directory.GetDirectories(paths.BackupsDirectory).Select(Path.GetFileName).Where(n => n != null).Select(n => n!).ToList();
            foreach (var old in all.Where(n => n.StartsWith(DailyPrefix, StringComparison.Ordinal)).OrderByDescending(n => n, StringComparer.Ordinal).Skip(DailyKept))
            {
                Directory.Delete(Path.Combine(paths.BackupsDirectory, old), true);
            }

            // The newest pre-upgrade copy stays until this version has made a daily copy; older ones go.
            foreach (var old in all.Where(n => n.StartsWith(PreUpgradePrefix, StringComparison.Ordinal)).OrderByDescending(n => Directory.GetCreationTimeUtc(Path.Combine(paths.BackupsDirectory, n))).Skip(1))
            {
                Directory.Delete(Path.Combine(paths.BackupsDirectory, old), true);
            }

            foreach (var old in all.Where(n => n.StartsWith(PreRestorePrefix, StringComparison.Ordinal)).OrderByDescending(n => n, StringComparer.Ordinal).Skip(3))
            {
                Directory.Delete(Path.Combine(paths.BackupsDirectory, old), true);
            }
        }

        private static string Safe(string? version)
        {
            var sb = new StringBuilder();
            foreach (var c in version ?? "unknown")
            {
                sb.Append(char.IsLetterOrDigit(c) || c == '.' || c == '-' ? c : '_');
            }

            return sb.Length == 0 ? "unknown" : sb.ToString();
        }
    }
}
