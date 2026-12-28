using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace SynthRiderzManager.Core
{
    /// <summary>
    /// Timestamped copies of a SQLite database, retained for at least a week and at
    /// least ten runs so a bad write can be recovered after the immediate .bak copy
    /// has been overwritten.
    /// </summary>
    public static class DatabaseBackup
    {
        private const string BackupPrefix = "library-";
        private const string BackupSuffix = ".sqlite";
        private const string TimestampFormat = "yyyyMMdd-HHmmss-fff";
        private static readonly TimeSpan MinimumAge = TimeSpan.FromDays(7);
        private const int MinimumCount = 10;

        public static string? CreateIfChanged(string databasePath, ILogHandler logger)
        {
            if (string.IsNullOrWhiteSpace(databasePath) || !File.Exists(databasePath))
            {
                return null;
            }

            string backupDirectory = GetBackupDirectory(databasePath);
            try
            {
                Directory.CreateDirectory(backupDirectory);
                DateTime nowUtc = DateTime.UtcNow;
                string stamp = nowUtc.ToString(TimestampFormat, CultureInfo.InvariantCulture);
                string backupPath = Path.Combine(backupDirectory, $"{BackupPrefix}{stamp}{BackupSuffix}");
                int suffix = 1;
                while (File.Exists(backupPath))
                {
                    backupPath = Path.Combine(
                        backupDirectory,
                        $"{BackupPrefix}{stamp}-{suffix++}{BackupSuffix}");
                }

                if (!FileUtils.TryCopyFileDurable(databasePath, backupPath, logger))
                {
                    return null;
                }

                Prune(backupDirectory, nowUtc, logger);
                return backupPath;
            }
            catch (Exception e) when (
                e is IOException ||
                e is UnauthorizedAccessException ||
                e is NotSupportedException)
            {
                logger.ErrorLog($"Failed to back up local database: {e.Message}");
                return null;
            }
        }

        public static string GetBackupDirectory(string databasePath) =>
            Path.Combine(Path.GetDirectoryName(Path.GetFullPath(databasePath))!, "Backups");

        public static void Prune(string backupDirectory, DateTime nowUtc, ILogHandler logger)
        {
            if (!Directory.Exists(backupDirectory))
            {
                return;
            }

            List<(string Path, DateTime Timestamp)> backups;
            try
            {
                backups = Directory.GetFiles(
                        backupDirectory,
                        $"{BackupPrefix}*{BackupSuffix}")
                    .Select(path => (Path: path, Timestamp: ReadTimestamp(path)))
                    .Where(backup => backup.Timestamp.HasValue)
                    .Select(backup => (backup.Path, Timestamp: backup.Timestamp!.Value))
                    .OrderByDescending(backup => backup.Timestamp)
                    .ToList();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                logger.ErrorLog($"Failed to enumerate database backups: {e.Message}");
                return;
            }

            for (int index = MinimumCount; index < backups.Count; index++)
            {
                if (nowUtc - backups[index].Timestamp <= MinimumAge)
                {
                    continue;
                }

                try
                {
                    File.Delete(backups[index].Path);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    logger.ErrorLog(
                        $"Failed to remove old database backup '{Path.GetFileName(backups[index].Path)}': {e.Message}");
                }
            }
        }

        private static DateTime? ReadTimestamp(string path)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            string stamp = name.StartsWith(BackupPrefix, StringComparison.Ordinal)
                ? name[BackupPrefix.Length..]
                : name;
            if (TryParse(stamp, out DateTime parsed))
            {
                return parsed;
            }

            int suffixSeparator = stamp.LastIndexOf('-');
            if (suffixSeparator > 0 &&
                TryParse(stamp[..suffixSeparator], out parsed))
            {
                return parsed;
            }

            return null;
        }

        private static bool TryParse(string value, out DateTime timestamp) =>
            DateTime.TryParseExact(
                value,
                TimestampFormat,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out timestamp);
    }
}
