using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using Xunit;

namespace SynthRiderzManager.Tests
{
    [Collection("FileUtils")]
    public sealed class DatabaseBackupTests : IDisposable
    {
        private readonly string _directory = Path.Combine(
            Path.GetTempPath(),
            "srtimestamp-backup-" + Guid.NewGuid().ToString("N"));
        private readonly TestLogger _logger = new();

        public DatabaseBackupTests()
        {
            Directory.CreateDirectory(_directory);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        [Fact]
        public void CreateIfChanged_WritesTimestampedCopyUnderBackups()
        {
            string databasePath = Path.Combine(_directory, "library.sqlite");
            File.WriteAllText(databasePath, "database");

            string? backupPath = DatabaseBackup.CreateIfChanged(databasePath, _logger);

            Assert.NotNull(backupPath);
            Assert.Equal(
                Path.Combine(_directory, "Backups"),
                Path.GetDirectoryName(backupPath));
            Assert.Equal("database", File.ReadAllText(backupPath!));
        }

        [Fact]
        public void Prune_KeepsTheNewestTenEvenWhenTheyAreOlderThanAWeek()
        {
            string backupDirectory = Path.Combine(_directory, "Backups");
            Directory.CreateDirectory(backupDirectory);
            DateTime now = new(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);
            for (int index = 0; index < 12; index++)
            {
                CreateBackup(backupDirectory, now.AddDays(-30 - index));
            }

            DatabaseBackup.Prune(backupDirectory, now, _logger);

            Assert.Equal(10, Directory.GetFiles(backupDirectory).Length);
        }

        [Fact]
        public void Prune_KeepsRecentBackupsOutsideTheNewestTen()
        {
            string backupDirectory = Path.Combine(_directory, "Backups");
            Directory.CreateDirectory(backupDirectory);
            DateTime now = new(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);
            var recent = Enumerable.Range(0, 10)
                .Select(index => CreateBackup(backupDirectory, now.AddDays(-1).AddMinutes(-index)))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < 12; index++)
            {
                CreateBackup(backupDirectory, now.AddDays(-30 - index));
            }

            DatabaseBackup.Prune(backupDirectory, now, _logger);

            Assert.Equal(
                recent.OrderBy(path => path, StringComparer.OrdinalIgnoreCase),
                Directory.GetFiles(backupDirectory)
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase));
        }

        [Fact]
        public void Prune_RemovesOldBackupsOutsideTheNewestTen()
        {
            string backupDirectory = Path.Combine(_directory, "Backups");
            Directory.CreateDirectory(backupDirectory);
            DateTime now = new(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);
            for (int index = 0; index < 15; index++)
            {
                CreateBackup(backupDirectory, now.AddDays(-30 - index));
            }

            DatabaseBackup.Prune(backupDirectory, now, _logger);

            string[] remaining = Directory.GetFiles(backupDirectory)
                .OrderByDescending(Path.GetFileName)
                .ToArray();
            Assert.Equal(10, remaining.Length);
            string oldestKept = Path.GetFileName(remaining[^1]);
            Assert.Equal(
                $"library-{now.AddDays(-39):yyyyMMdd-HHmmss-fff}.sqlite",
                oldestKept);
        }

        [Fact]
        public async Task LocalDatabaseSave_CreatesOneBackupPerExecution()
        {
            string databasePath = Path.Combine(_directory, "library.sqlite");
            var first = new LocalDatabase(_logger, databasePath);
            first.TryAddMap(new MapMetadata(1, "hash-1", Path.Combine(_directory, "one.synth")), _logger);
            Assert.True(await first.Save());

            var second = new LocalDatabase(_logger, databasePath);
            second.TryAddMap(new MapMetadata(2, "hash-2", Path.Combine(_directory, "two.synth")), _logger);
            Assert.True(await second.Save());
            Assert.True(await second.Save());

            string backupDirectory = DatabaseBackup.GetBackupDirectory(databasePath);
            Assert.Single(Directory.GetFiles(backupDirectory, "library-*.sqlite"));
        }

        private static string CreateBackup(string directory, DateTime timestampUtc)
        {
            string stamp = timestampUtc.ToString(
                "yyyyMMdd-HHmmss-fff",
                System.Globalization.CultureInfo.InvariantCulture);
            string path = Path.Combine(directory, $"library-{stamp}.sqlite");
            File.WriteAllText(path, "backup");
            return path;
        }
    }
}
