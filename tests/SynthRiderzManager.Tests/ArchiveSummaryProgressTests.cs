using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using SynthRiderzManager.Core;
using SynthRiderzManager.Downloads;
using Xunit;

namespace SynthRiderzManager.Tests
{
    public class ArchiveSummaryProgressTests
    {
        [Fact]
        public async Task Print_UpdatesScanProgressAndEndsWithTotalTime()
        {
            string root = Path.Combine(Path.GetTempPath(), "srm-summary-" + Guid.NewGuid().ToString("N"));
            string customSongs = Path.Combine(root, "CustomSongs");
            Directory.CreateDirectory(customSongs);
            string archived = Path.Combine(customSongs, "OLD_VERSIONS");
            Directory.CreateDirectory(archived);
            for (int id = 1; id <= 3; id++)
            {
                File.WriteAllBytes(Path.Combine(customSongs, $"{id}-v1.synth"), Array.Empty<byte>());
                File.WriteAllBytes(Path.Combine(archived, $"{id}-v1.synth"), Array.Empty<byte>());
            }

            try
            {
                var logger = new RecordingProgressLogger();
                var database = new LocalDatabase(logger, Path.Combine(root, "local.db"));

                await ArchiveSummary.Print(
                    customSongs,
                    database,
                    dryRun: true,
                    verbose: true,
                    new ProgressReporter(logger));

                Assert.NotEmpty(logger.ProgressMessages);
                Assert.All(logger.ProgressMessages, message => Assert.StartsWith("[summary] ", message));
                Assert.Contains(
                    logger.ProgressMessages,
                    message => message.Contains("Metadata scan:", StringComparison.Ordinal) &&
                               message.Contains("total", StringComparison.Ordinal));
                Assert.Contains(
                    logger.ProgressMessages,
                    message => message.Contains("Archive comparison scan:", StringComparison.Ordinal) &&
                               message.Contains("total", StringComparison.Ordinal));
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        [Fact]
        public async Task Print_CreatesAProgressReporterWhenNoneIsProvided()
        {
            string root = Path.Combine(Path.GetTempPath(), "srm-summary-" + Guid.NewGuid().ToString("N"));
            string customSongs = Path.Combine(root, "CustomSongs");
            Directory.CreateDirectory(customSongs);
            File.WriteAllBytes(Path.Combine(customSongs, "1-v1.synth"), Array.Empty<byte>());

            try
            {
                var logger = new RecordingProgressLogger();
                var database = new LocalDatabase(logger, Path.Combine(root, "local.db"));

                await ArchiveSummary.Print(
                    customSongs,
                    database,
                    dryRun: true,
                    verbose: true,
                    progress: null,
                    logHandler: logger);

                Assert.NotEmpty(logger.ProgressMessages);
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        private sealed class RecordingProgressLogger : ILogHandler, IInfoLogHandler, IProgressLogHandler
        {
            public List<string> ProgressMessages { get; } = new();

            public void DebugLog(string message)
            {
            }

            public void ErrorLog(string message)
            {
            }

            public void InfoLog(string message) => ProgressMessages.Add(message);

            public void ProgressLog(string message, int line)
            {
                ProgressMessages.Add(message);
            }

            public void RecordProgressLog(string message)
            {
            }

            public void CompleteProgressLog()
            {
            }
        }
    }
}
