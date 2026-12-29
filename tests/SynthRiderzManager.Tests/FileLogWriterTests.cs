using System;
using System.IO;
using System.Linq;
using SynthRiderzManager.Core;
using Xunit;

namespace SynthRiderzManager.Tests
{
    [Collection("FileUtils")]
    public sealed class FileLogWriterTests : IDisposable
    {
        private readonly string _directory;
        private readonly string _originalLogDirectory = FileUtils.OverrideLogFolder;

        public FileLogWriterTests()
        {
            _directory = Path.Combine(Path.GetTempPath(), "srm-logs-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            FileUtils.OverrideLogFolder = _directory;
        }

        public void Dispose()
        {
            FileLogWriter.Stop();
            FileUtils.OverrideLogFolder = _originalLogDirectory;
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        [Fact]
        public void Start_CreatesATimestampedLogAndWritesLines()
        {
            DateTime startedAt = new(2026, 12, 14, 4, 58, 12);
            string path = FileLogWriter.Start(timestamp: startedAt);

            FileLogWriter.WriteLine("first line");
            FileLogWriter.Stop();

            Assert.Equal(Path.Combine(_directory, "srm-2026-12-14_045812.log"), path);
            Assert.Equal("first line" + Environment.NewLine, File.ReadAllText(path));
        }

        [Fact]
        public void Prune_RemovesLogsOlderThanThirtyDays()
        {
            DateTime now = new(2026, 12, 14, 5, 0, 0, DateTimeKind.Utc);
            for (int i = 0; i < 12; i++)
            {
                string path = Path.Combine(_directory, $"srm-old-{i:00}.log");
                File.WriteAllText(path, "old");
                File.SetLastWriteTimeUtc(path, now.AddDays(-40).AddMinutes(-i));
            }

            int removed = FileLogWriter.Prune(_directory, now);

            Assert.Equal(12, removed);
            Assert.Empty(Directory.GetFiles(_directory, "srm-*.log"));
        }

        [Fact]
        public void Prune_KeepsTheNewestTenLogs()
        {
            DateTime now = new(2026, 12, 14, 5, 0, 0, DateTimeKind.Utc);
            for (int i = 0; i < 2; i++)
            {
                string path = Path.Combine(_directory, $"srm-old-{i:00}.log");
                File.WriteAllText(path, "old");
                File.SetLastWriteTimeUtc(path, now.AddDays(-40).AddMinutes(-i));
            }
            for (int i = 0; i < 12; i++)
            {
                string path = Path.Combine(_directory, $"srm-recent-{i:00}.log");
                File.WriteAllText(path, "recent");
                File.SetLastWriteTimeUtc(path, now.AddDays(-5).AddMinutes(-i));
            }

            int removed = FileLogWriter.Prune(_directory, now);

            Assert.Equal(4, removed);
            Assert.Equal(10, Directory.GetFiles(_directory, "srm-*.log").Length);
            Assert.Equal(10, Directory.GetFiles(_directory, "srm-recent-*.log").Length);
        }

        [Fact]
        public void Start_UsesTheConfiguredLogFolder()
        {
            Assert.Equal(_directory, FileUtils.GetLogFolder());

            string path = FileLogWriter.Start(timestamp: new DateTime(2026, 12, 14, 4, 58, 12));
            FileLogWriter.Stop();

            Assert.Equal(_directory, Path.GetDirectoryName(path));
            Assert.Single(Directory.GetFiles(_directory, "srm-*.log"));
        }

        [Fact]
        public void GetLogFolder_UsesLocalApplicationDataByDefault()
        {
            string localAppData = Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData))
            {
                return;
            }

            string previous = FileUtils.OverrideLogFolder;
            try
            {
                FileUtils.OverrideLogFolder = "";
                Assert.Equal(
                    Path.Combine(localAppData, "SynthRiderzManager", "Logs"),
                    FileUtils.GetLogFolder());
            }
            finally
            {
                FileUtils.OverrideLogFolder = previous;
            }
        }
    }
}
