using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SynthRiderzManager.Core;
using Xunit;

namespace SynthRiderzManager.Tests
{
    public sealed class ProgressLogTests
    {
        [Fact]
        public void ProgressLog_KeepsBothProgressRowsBelowCompletedItems()
        {
            var console = new FakeConsole { WindowWidth = 40 };
            var logger = new ConsoleLogHandler(console);

            logger.ProgressLog("Downloading CDN archives: 0/2 files", 0);
            logger.ProgressLog("0 downloaded | 0 skipped | 0 failed | 0 B", 1);
            logger.RecordProgressLog("Already downloaded one.synth");
            logger.ProgressLog("Downloading CDN archives: 1/2 files", 0);
            logger.ProgressLog("1 downloaded | 0 skipped | 0 failed | 0 B", 1);
            logger.RecordProgressLog("Already downloaded two.synth");
            logger.ProgressLog("Downloading CDN archives: 2/2 files", 0);
            logger.ProgressLog("2 downloaded | 0 skipped | 0 failed | 0 B", 1);
            logger.CompleteProgressLog();

            IReadOnlyList<string> rows = console.Rows;
            int firstItem = rows.ToList().FindIndex(row => row.Contains("one.synth"));
            int secondItem = rows.ToList().FindIndex(row => row.Contains("two.synth"));
            int progress = rows.ToList().FindIndex(row => row.Contains("2/2 files"));
            int status = rows.ToList().FindIndex(row => row.Contains("2 downloaded"));

            string layout = string.Join("\n", rows.Select((row, index) => $"{index}:{row}"));
            Assert.True(firstItem >= 0, layout);
            Assert.True(secondItem > firstItem, layout);
            Assert.True(progress > secondItem, layout);
            Assert.True(status > progress, layout);
            Assert.Equal(1, rows.Count(row => row.Contains("Downloading CDN archives:")));
            Assert.Equal(1, rows.Count(row => row.Contains("downloaded |")));
        }

        [Fact]
        public void ProgressReporter_RecordsCompletedPhasesBeforeTheFinalSummary()
        {
            var console = new FakeConsole { WindowWidth = 100 };
            var logger = new ConsoleLogHandler(console);
            var progress = new ProgressReporter(logger);

            progress.Phase("Updating timestamps for 10 beatmaps...");
            progress.Detail("Scanned 10/10 | Updated 0");
            progress.Phase("Backing up SynthDB...");
            progress.Detail("Updating SynthDB timestamps: 5/10");
            progress.Phase("Saving local database...");
            progress.Complete("Downloaded 1 of 1 new beatmaps");

            IReadOnlyList<string> rows = console.Rows;
            int timestamps = rows.ToList().FindIndex(row => row.Contains("Updating timestamps for"));
            int backup = rows.ToList().FindIndex(row => row.Contains("Backing up SynthDB..."));
            int saving = rows.ToList().FindIndex(row => row.Contains("Saving local database..."));
            int final = rows.ToList().FindIndex(row => row.Contains("Downloaded 1 of 1"));

            string layout = string.Join("\n", rows.Select((row, index) => $"{index}:{row}"));
            Assert.True(timestamps >= 0, layout);
            Assert.True(backup > timestamps, layout);
            Assert.True(saving > backup, layout);
            Assert.True(final > saving, layout);
            Assert.Equal(1, rows.Count(row => row.Contains("Backing up SynthDB...")));
        }

        [Fact]
        public void VerboseRows_StartAndCompleteUseInfoPrefixesAndElapsed()
        {
            var console = new FakeConsole { WindowWidth = 100 };
            var logger = new ConsoleLogHandler(console);
            var progress = new ProgressReporter(logger, verboseRows: true);
            try
            {
                ConsoleLogHandler.DebugMode = true;
                progress.Start("Saving local database...");
                progress.Complete("Saved local database", includeElapsed: true);
            }
            finally
            {
                ConsoleLogHandler.DebugMode = false;
            }

            IReadOnlyList<string> rows = console.Rows;
            Assert.Contains(rows, row => row.Contains("[INFO] Saving local database..."));
            Assert.Contains(rows, row => row.Contains("[INFO] Saved local database") && row.Contains("s)"));
        }

        [Fact]
        public void VerboseRows_AreSilentWithoutVerbose()
        {
            var console = new FakeConsole { WindowWidth = 100 };
            var logger = new ConsoleLogHandler(console);
            var progress = new ProgressReporter(logger, verboseRows: true);

            progress.Start("Saving local database...");
            progress.Complete("Saved local database", includeElapsed: true);

            Assert.DoesNotContain(console.Rows, row => row.Contains("Saving local database"));
            Assert.DoesNotContain(console.Rows, row => row.Contains("Saved local database"));
        }

        [Fact]
        public void NestedProgress_InnerCompletionAppearsAboveOuterFinal()
        {
            var console = new FakeConsole { WindowWidth = 120 };
            var logger = new ConsoleLogHandler(console);
            var outer = new ProgressReporter(logger);
            var inner = new ProgressReporter(logger);

            outer.Start("Checking for published beatmaps...");
            inner.Start("Requesting beatmaps...");
            inner.Detail("[WARN] Request timed out; retrying (1/3)...");
            inner.Complete("[WARN] Request succeeded after retry (1/3)");
            outer.Complete("5,518 local beatmaps | 0 new beatmaps to download");

            IReadOnlyList<string> rows = console.Rows;
            int innerDone = rows.ToList().FindIndex(
                row => row.Contains("[WARN] Request succeeded after retry"));
            int outerDone = rows.ToList().FindIndex(
                row => row.Contains("5,518 local beatmaps"));

            string layout = string.Join("\n", rows.Select((row, index) => $"{index}:{row}"));
            Assert.True(innerDone >= 0, layout);
            Assert.True(outerDone > innerDone, layout);
            Assert.DoesNotContain(rows, row => row.Contains("retrying (1/3)"));
            Assert.DoesNotContain(rows, row => row.Contains("Checking for published beatmaps"));
        }

        [Fact]
        public void NestedProgress_SupportsArbitraryDepthAndLineCounts()
        {
            var console = new FakeConsole { WindowWidth = 120 };
            var logger = new ConsoleLogHandler(console);
            var outer = new ProgressReporter(logger);
            var middle = new ProgressReporter(logger);
            var inner = new ProgressReporter(logger);

            outer.Start("Outer");
            middle.Start("Middle");
            inner.Start("Inner");
            inner.Detail("inner detail");
            inner.Complete("Inner complete");
            middle.Complete("Middle complete");
            outer.Complete("Outer complete");

            IReadOnlyList<string> rows = console.Rows;
            int innerDone = rows.ToList().FindIndex(row => row.Contains("Inner complete"));
            int middleDone = rows.ToList().FindIndex(row => row.Contains("Middle complete"));
            int outerDone = rows.ToList().FindIndex(row => row.Contains("Outer complete"));

            string layout = string.Join("\n", rows.Select((row, index) => $"{index}:{row}"));
            Assert.True(innerDone >= 0, layout);
            Assert.True(middleDone > innerDone, layout);
            Assert.True(outerDone > middleDone, layout);
            Assert.DoesNotContain(rows, row => row.Contains("inner detail"));

            var block = ((INestedProgressLogHandler)logger).BeginProgressBlock();
            block.ProgressLog("line zero", 0);
            block.ProgressLog("line four", 4);
            block.CompleteProgressLog();

            Assert.Contains(console.Rows, row => row.Contains("line zero"));
            Assert.Contains(console.Rows, row => row.Contains("line four"));
        }

        [Fact]
        public void WarningInsideProgress_DoesNotLeaveStaleStatusRows()
        {
            var console = new FakeConsole { WindowWidth = 120 };
            var logger = new ConsoleLogHandler(console);

            logger.ProgressLog("Reconciling stage files...", 0);
            logger.ProgressLog("Scanned 0 files", 1);
            logger.WarningLog("StagesCache.file_name for stage 125 may still reference Hex Tunnel.");
            logger.WarningLog("StagesCache.file_name for stage 288 may still reference PlanetsRibbon.");
            logger.WarningLog("StagesCache.file_name for stage 292 may still reference SignalRidge.");
            logger.ProgressLog("Reconciling stage files...", 0);
            logger.ProgressLog("Scanned 106 files", 1);
            logger.CompleteProgressLog();

            IReadOnlyList<string> rows = console.Rows;
            string layout = string.Join("\n", rows.Select((row, index) => $"{index}:{row}"));
            Assert.Equal(1, rows.Count(row => row.Contains("Reconciling stage files...")));
            Assert.DoesNotContain(rows, row => row.Contains("Scanned 0 files"));
            Assert.Contains(rows, row => row.Contains("Scanned 106 files"));
            Assert.Contains(rows, row => row.Contains("[WARN] StagesCache.file_name for stage 125"));
            Assert.Contains(rows, row => row.Contains("[WARN] StagesCache.file_name for stage 288"));
            Assert.Contains(rows, row => row.Contains("[WARN] StagesCache.file_name for stage 292"));
            Assert.DoesNotContain(
                rows.Take(rows.Count - 1),
                row => string.IsNullOrWhiteSpace(row));
            Assert.True(
                rows.Select(row => row.TrimEnd()).Last() == string.Empty,
                layout);
        }

        [Fact]
        public void WarningInsideProgress_WrappedWarningsDoNotLeaveBlankRows()
        {
            var console = new FakeConsole { WindowWidth = 60 };
            var logger = new ConsoleLogHandler(console);

            logger.ProgressLog("Reconciling stage files...", 0);
            logger.ProgressLog("Scanned 0 files", 1);
            logger.WarningLog(
                "StagesCache.file_name for stage 125 may still reference Hex Tunnel by " +
                "Jaysterr (#125) (Remastered Edition).stage; SRM left the row unchanged.");
            logger.WarningLog(
                "StagesCache.file_name for stage 288 may still reference PlanetsRibbon by " +
                "spidermonkeynr1 (#288) (Remastered v2).stagedroid; SRM left the row unchanged.");
            logger.WarningLog(
                "StagesCache.file_name for stage 292 may still reference SignalRidge 1.0 by " +
                "Onkel J (#292) (Remastered v2).stagedroid; SRM left the row unchanged.");
            logger.ProgressLog("Reconciling stage files...", 0);
            logger.ProgressLog("Scanned 106 files", 1);
            logger.CompleteProgressLog();

            IReadOnlyList<string> rows = console.Rows;
            string layout = string.Join("\n", rows.Select((row, index) => $"{index}:{row}"));
            Assert.Equal(1, rows.Count(row => row.Contains("Reconciling stage files...")));
            Assert.DoesNotContain(rows, row => row.Contains("Scanned 0 files"));
            Assert.Contains(rows, row => row.Contains("Scanned 106 files"));
            Assert.DoesNotContain(
                rows.Take(rows.Count - 1),
                row => string.IsNullOrWhiteSpace(row));
        }

        [Fact]
        public void DebugMode_KeepsNestedProgressRows()
        {
            var console = new FakeConsole { WindowWidth = 120 };
            var logger = new ConsoleLogHandler(console);
            try
            {
                ConsoleLogHandler.DebugMode = true;
                var outer = new ProgressReporter(logger);
                var inner = new ProgressReporter(logger);
                outer.Start("Outer");
                inner.Start("Inner");
                inner.Detail("[WARN] Request timed out; retrying (1/3)...");
                inner.Complete("[WARN] Request succeeded after retry (1/3)");
                outer.Complete("Outer complete");
            }
            finally
            {
                ConsoleLogHandler.DebugMode = false;
            }

            IReadOnlyList<string> rows = console.Rows;
            Assert.Contains(rows, row => row.Contains("Outer"));
            Assert.Contains(rows, row => row.Contains("Inner"));
            Assert.Contains(rows, row => row.Contains("[WARN] Request timed out"));
            Assert.Contains(rows, row => row.Contains("[WARN] Request succeeded"));
            Assert.Contains(rows, row => row.Contains("Outer complete"));
        }

        [Fact]
        public void Warning_UsesTheWarnPrefixInsideAProgressBlock()
        {
            var console = new FakeConsole { WindowWidth = 120 };
            var logger = new ConsoleLogHandler(console);
            var progress = new ProgressReporter(logger);

            progress.Start("Checking");
            progress.Warning("Request timed out; retrying (1/3)...");
            progress.Complete("Check complete");

            Assert.Contains(console.Rows, row => row.Contains("[WARN] Request timed out"));
        }

        [Fact]
        public void WarningAndErrorRows_AlternateTheirColorPairs()
        {
            var console = new FakeConsole { WindowWidth = 120 };
            var logger = new ConsoleLogHandler(console);
            var progress = new ProgressReporter(logger);

            progress.Start("Checking");
            progress.Warning("first warning");
            progress.Warning("second warning");
            progress.Error("first error");
            progress.Error("second error");
            progress.Complete("Check complete");

            IReadOnlyList<string> rows = console.Rows;
            int firstWarning = rows.ToList().FindIndex(row => row.Contains("first warning"));
            int secondWarning = rows.ToList().FindIndex(row => row.Contains("second warning"));
            int firstError = rows.ToList().FindIndex(row => row.Contains("[ERROR] first error"));
            int secondError = rows.ToList().FindIndex(row => row.Contains("[ERROR] second error"));

            Assert.True(firstWarning >= 0 && secondWarning > firstWarning);
            Assert.True(firstError >= 0 && secondError > firstError);
            Assert.Equal(ConsoleOutput.WarningColor, console.RowColors[firstWarning]);
            Assert.Equal(ConsoleOutput.WarningAlternateColor, console.RowColors[secondWarning]);
            Assert.Equal(ConsoleOutput.ErrorColor, console.RowColors[firstError]);
            Assert.Equal(ConsoleOutput.ErrorAlternateColor, console.RowColors[secondError]);
        }

        [Fact]
        public void ProgressReporter_ErrorWritesAPermanentErrorRow()
        {
            var console = new FakeConsole { WindowWidth = 100 };
            var logger = new ConsoleLogHandler(console);
            var progress = new ProgressReporter(logger);

            progress.Start("Checking files");
            progress.Error("Failed to read map 42");
            progress.Complete("Check complete");

            int errorRow = console.Rows.ToList().FindIndex(
                row => row.Contains("[ERROR] Failed to read map 42"));
            Assert.True(errorRow >= 0);
            Assert.Equal(ConsoleOutput.ErrorColor, console.RowColors[errorRow]);
        }

        [Fact]
        public void DebugMode_AppendsProgressRowsWithoutOverwriting()
        {
            var console = new FakeConsole { WindowWidth = 80 };
            var logger = new ConsoleLogHandler(console);
            try
            {
                ConsoleLogHandler.DebugMode = true;
                logger.ProgressLog("Scanning 1/3", 0);
                logger.ProgressLog("Scanning 2/3", 0);
                logger.ProgressLog("Scanning 3/3", 0);
                logger.ProgressLog("detail", 1);
                logger.CompleteProgressLog();
            }
            finally
            {
                ConsoleLogHandler.DebugMode = false;
            }

            Assert.Contains(console.Rows, row => row.Contains("Scanning 1/3"));
            Assert.Contains(console.Rows, row => row.Contains("Scanning 2/3"));
            Assert.Contains(console.Rows, row => row.Contains("Scanning 3/3"));
            Assert.Contains(console.Rows, row => row.Contains("detail"));
        }

        [Fact]
        public void DebugMode_PrefixesLogLevelsAndAlternatesTheirShades()
        {
            var console = new FakeConsole { WindowWidth = 100 };
            var logger = new ConsoleLogHandler(console);
            try
            {
                ConsoleLogHandler.DebugMode = true;
                logger.InfoLog("info one");
                logger.InfoLog("info two");
                logger.DebugLog("debug one");
                logger.DebugLog("debug two");
                logger.WarningLog("warning");
                logger.ErrorLog("error");
                logger.ProgressLog("status", 0);
                logger.ProgressLog("detail", 1);
                logger.RecordProgressLog("event");
            }
            finally
            {
                ConsoleLogHandler.DebugMode = false;
            }

            IReadOnlyList<string> rows = console.Rows;
            Assert.Contains(rows, row => row.Contains("info one") && !row.Contains("[INFO]"));
            Assert.Contains(rows, row => row.Contains("[INFO] debug one"));
            Assert.Contains(rows, row => row.Contains("[WARN] warning"));
            Assert.Contains(rows, row => row.Contains("[ERROR] error"));
            Assert.Contains(rows, row => row.Contains("status") && !row.Contains("[INFO]"));
            Assert.Contains(rows, row => row.Contains("[INFO] detail"));
            Assert.Contains(rows, row => row.Contains("event") && !row.Contains("[INFO]"));

            Assert.Equal(ConsoleOutput.BodyColor, console.RowColors[0]);
            Assert.Equal(ConsoleColor.DarkGray, console.RowColors[1]);
        }

        [Fact]
        public void VerboseProgress_PrefixesOnlyVerboseRows()
        {
            var console = new FakeConsole { WindowWidth = 100 };
            var logger = new ConsoleLogHandler(console) { Verbose = true };

            logger.ProgressLog("status", 0);
            logger.ProgressLog("detail", 1);
            logger.DebugLog("diagnostic");
            logger.RecordProgressLog("event");
            logger.CompleteProgressLog();

            IReadOnlyList<string> rows = console.Rows;
            Assert.Contains(rows, row => row.Contains("status") && !row.Contains("[INFO]"));
            Assert.Contains(rows, row => row.Contains("[INFO] detail"));
            Assert.Contains(rows, row => row.Contains("[INFO] diagnostic"));
            Assert.Contains(rows, row => row.Contains("event") && !row.Contains("[INFO]"));
            Assert.DoesNotContain(rows, row => row.Contains("[DEBUG]"));
        }

        [Fact]
        public void VerboseEmptyProgress_DoesNotWriteALevelPrefix()
        {
            var console = new FakeConsole { WindowWidth = 100 };
            var logger = new ConsoleLogHandler(console) { Verbose = true };

            logger.ProgressLog("", 1);
            logger.CompleteProgressLog();

            Assert.DoesNotContain(console.Rows, row => row.Contains("[INFO]"));
            Assert.DoesNotContain(console.Rows, row => row.Contains("[DEBUG]"));
        }

        [Fact]
        public void DebugMode_PhaseTransitionsDoNotRepeatCompletedPhases()
        {
            var console = new FakeConsole { WindowWidth = 100 };
            var logger = new ConsoleLogHandler(console);
            try
            {
                ConsoleLogHandler.DebugMode = true;
                var progress = new ProgressReporter(logger);
                progress.Phase("Updating timestamps for 10 beatmaps...");
                progress.Phase("Saving local database...");
                progress.Complete("Downloaded 1 of 1 new beatmaps");
            }
            finally
            {
                ConsoleLogHandler.DebugMode = false;
            }

            Assert.Equal(
                1,
                console.Rows.Count(row => row.Contains("Updating timestamps for 10 beatmaps...")));
            Assert.Equal(
                1,
                console.Rows.Count(row => row.Contains("Saving local database...")));
            Assert.Contains(
                console.Rows,
                row => row.Contains("Downloaded 1 of 1 new beatmaps"));
        }

        [Fact]
        public void ProgressLog_SummaryRowsReplaceTheLastStatusRow()
        {
            var console = new FakeConsole { WindowWidth = 100 };
            var logger = new ConsoleLogHandler(console);

            logger.ProgressLog("Probing beatmap ID 20 of 20", 0);
            logger.ProgressLog(
                new[]
                {
                    new ProgressSegment("Installed: ", ConsoleOutput.InfoColor),
                    new ProgressSegment("1", ConsoleOutput.BodyColor),
                },
                0);
            logger.ProgressLog(
                new[]
                {
                    new ProgressSegment("Removed: ", ConsoleOutput.InfoColor),
                    new ProgressSegment("0 new / 0 existing", ConsoleOutput.BodyColor),
                },
                1);
            logger.CompleteProgressLog();

            Assert.DoesNotContain(console.Rows, row => row.Contains("Probing beatmap"));
            Assert.Contains(console.Rows, row => row.Contains("Installed: 1"));
        }

        [Fact]
        public void ProgressReporter_ResetStartsANewBlockAfterCompletion()
        {
            var console = new FakeConsole { WindowWidth = 100 };
            var logger = new ConsoleLogHandler(console);
            var progress = new ProgressReporter(logger);

            progress.Start("First operation");
            progress.Detail("first detail");
            progress.Complete("First complete");
            progress.Reset();
            progress.Start("Second operation");
            progress.Detail("second detail");
            progress.Complete("Second complete");

            IReadOnlyList<string> rows = console.Rows;
            int firstDone = rows.ToList().FindIndex(row => row.Contains("First complete"));
            int secondDone = rows.ToList().FindIndex(row => row.Contains("Second complete"));

            string layout = string.Join("\n", rows.Select((row, index) => $"{index}:{row}"));
            Assert.True(firstDone >= 0, layout);
            Assert.True(secondDone > firstDone, layout);
            Assert.Equal(1, rows.Count(row => row.Contains("First complete")));
            Assert.Equal(1, rows.Count(row => row.Contains("Second complete")));
        }

        [Fact]
        public static void ProgressLog_SingleLineBlockLeavesNoBlankRows()
        {
            var console = new FakeConsole { WindowWidth = 80 };
            var logger = new ConsoleLogHandler(console);

            logger.ProgressLog("Saving local database (5 maps)...", 0);
            logger.ProgressLog("Saved local database (5 maps) in 0.1s.", 0);
            logger.CompleteProgressLog();
            logger.ProgressLog("Next output", 0);
            logger.CompleteProgressLog();

            IReadOnlyList<string> rows = console.Rows;
            Assert.Contains("Saved local database", rows[0], StringComparison.Ordinal);
            Assert.Contains("Next output", rows[1], StringComparison.Ordinal);
        }

        [Fact]
        public static void ProgressLog_CompletedLineOneLeavesNoBlankRows()
        {
            var console = new FakeConsole { WindowWidth = 80 };
            var logger = new ConsoleLogHandler(console);

            logger.ProgressLog("SynthDB song-marker update complete: 10/10 tracks | Updated 0", 0);
            logger.ProgressLog("", 1);
            logger.CompleteProgressLog();
            logger.ProgressLog("Next output", 0);
            logger.CompleteProgressLog();

            IReadOnlyList<string> rows = console.Rows;
            Assert.Contains("SynthDB song-marker update complete", rows[0], StringComparison.Ordinal);
            Assert.Contains("Next output", rows[1], StringComparison.Ordinal);
        }

        [Fact]
        public static void ProgressLog_SegmentsPreserveLabelsAndSpacing()
        {
            var console = new FakeConsole { WindowWidth = 120 };
            var logger = new ConsoleLogHandler(console);

            logger.ProgressLog(
                new[]
                {
                    new ProgressSegment("Installed: ", ConsoleOutput.InfoColor),
                    new ProgressSegment("2 ", ConsoleOutput.BodyColor),
                    new ProgressSegment("Filtered: ", ConsoleOutput.InfoColor),
                    new ProgressSegment("1", ConsoleOutput.BodyColor),
                },
                1);
            logger.CompleteProgressLog();

            Assert.Contains(console.Rows, row => row.Contains("Installed: 2 Filtered: 1"));
        }

        [Fact]
        public static void ProgressLog_SupportsThreeRows()
        {
            var console = new FakeConsole { WindowWidth = 120 };
            var logger = new ConsoleLogHandler(console);

            logger.ProgressLog("Probing beatmap ID 10 of 20", 0);
            logger.ProgressLog("Pub:1 Unpub:2 Draft:3", 1);
            logger.ProgressLog("Removed:4 new/5 existing", 2);
            logger.CompleteProgressLog();

            Assert.Contains(console.Rows, row => row.Contains("Probing beatmap ID 10 of 20"));
            Assert.Contains(console.Rows, row => row.Contains("Pub:1 Unpub:2 Draft:3"));
            Assert.Contains(console.Rows, row => row.Contains("Removed:4 new/5 existing"));
        }

        [Fact]
        public static void ProgressLog_DoesNotCrashWhenTheConsoleScrolls()
        {
            var console = new FakeConsole { WindowWidth = 80, BufferHeight = 2 };
            var logger = new ConsoleLogHandler(console);

            logger.ProgressLog("Page 1/1: 1 published beatmap", 0);
            logger.ProgressLog("5,514 local beatmaps | 1 new beatmap to download", 1);
            logger.ProgressLog("Downloading beatmaps: 0/1 | 0.0s", 2);
            logger.CompleteProgressLog();
        }

        [Fact]
        public void InfoRowLog_PrintsDownloadedBeatmapWithoutVerbose()
        {
            var console = new FakeConsole { WindowWidth = 120 };
            var logger = new ConsoleLogHandler(console);
            var progress = new ProgressReporter(logger);

            progress.Start("Downloading beatmaps...");
            progress.Event("Downloaded beatmap: ID 1 | Title: Test");
            progress.Close();

            Assert.Contains(
                console.Rows,
                row => row.Contains("Downloaded beatmap: ID 1 | Title: Test"));
        }

        [Fact]
        public void RowLog_AlternatesDownloadedBeatmapShades()
        {
            var console = new FakeConsole { WindowWidth = 120 };
            var logger = new ConsoleLogHandler(console) { Verbose = true };
            var colors = new RowColorAlternator();

            logger.ProgressLog("Downloading beatmaps: 0/2", 0);
            logger.ProgressLog("Downloaded 0 | Failed 0", 1);
            logger.RowLog("Downloaded beatmap: ID 1", colors, ConsoleOutput.SuccessColor);
            logger.RowLog("Downloaded beatmap: ID 2", colors, ConsoleOutput.SuccessColor);
            logger.CompleteProgressLog();

            int first = console.Rows.ToList().FindIndex(row => row.Contains("Downloaded beatmap: ID 1"));
            int second = console.Rows.ToList().FindIndex(row => row.Contains("Downloaded beatmap: ID 2"));
            Assert.True(first >= 0);
            Assert.True(second > first);
            Assert.Equal(ConsoleOutput.SuccessColor, console.RowColors[first]);
            Assert.Equal(ConsoleColor.DarkGreen, console.RowColors[second]);
        }

        [Fact]
        public async Task ProgressLog_SerializesConcurrentWriters()
        {
            var console = new FakeConsole { WindowWidth = 80 };
            var logger = new ConsoleLogHandler(console);

            Task[] workers = Enumerable.Range(0, 6).Select(worker => Task.Run(() =>
            {
                for (int i = 0; i < 20; i++)
                {
                    logger.ProgressLog($"Downloading CDN archives: {worker}/{i} files", 0);
                    logger.ProgressLog($"{i} downloaded | 0 skipped | 0 failed | 0 B", 1);
                    logger.RecordProgressLog($"Already downloaded beatmaps/{worker}/{i}.synth");
                }
            })).ToArray();

            await Task.WhenAll(workers);
            logger.CompleteProgressLog();

            Assert.False(console.ConcurrentAccessDetected);
            Assert.Equal(1, console.Rows.Count(row => row.Contains("Downloading CDN archives:")));
            Assert.Equal(1, console.Rows.Count(row => row.Contains("downloaded |")));
        }

        [Fact]
        public void ProgressLog_RedirectedOutputWritesOnlyTheFinalBlock()
        {
            var console = new RedirectedConsole();
            var logger = new ConsoleLogHandler(console);

            logger.ProgressLog("Prefetching metadata: 1/10 installed beatmaps", 0);
            logger.ProgressLog("Cached map metadata: 1 total", 1);
            logger.ProgressLog("Prefetching metadata: 10/10 installed beatmaps", 0);
            logger.ProgressLog("Cached map metadata: 10 total", 1);
            logger.CompleteProgressLog();

            Assert.Equal(
                new[]
                {
                    "Prefetching metadata: 10/10 installed beatmaps",
                    "Cached map metadata: 10 total",
                },
                console.Rows);
        }

        [Fact]
        public void PadProgressLine_NullMessagePadsToWidth()
        {
            Assert.Equal("     ", ConsoleLogHandler.PadProgressLine(null, 5));
        }

        [Fact]
        public void FitProgressLine_NullMessageReturnsEmpty()
        {
            Assert.Equal(string.Empty, ConsoleLogHandler.FitProgressLine(null, 10));
        }

        [Fact]
        public void WrapProgressMessage_NullMessageYieldsEmptyLine()
        {
            Assert.Equal(new[] { string.Empty }, ConsoleLogHandler.WrapProgressMessage(null, 10));
        }

        [Fact]
        public void GetDisplayWidth_NullMessageReturnsZero()
        {
            Assert.Equal(0, ConsoleLogHandler.GetDisplayWidth(null));
        }

        private sealed class RedirectedConsole : IConsoleProgressTarget
        {
            public List<string> Rows { get; } = new();
            public bool IsOutputRedirected => true;
            public int WindowWidth => 80;
            public int BufferHeight => int.MaxValue;
            public int CursorTop => 0;
            public void WriteLine() => Rows.Add(string.Empty);
            public void WriteLine(string message) => Rows.Add(message);
            public void SetCursorPosition(int left, int top) { }
            public void Write(string message, ConsoleColor color) => Rows.Add(message);
        }

        [Fact]
        public void AppendOnlyProgress_FlushesBlocksWithoutBlankRows()
        {
            var console = new FakeConsole { WindowWidth = 80 };
            var logger = new ConsoleLogHandler(console, cursorRendering: false);

            logger.ProgressLog("Reconciling avatar files...", 0);
            logger.ProgressLog("Scanned 91 files", 1);
            logger.CompleteProgressLog();
            logger.ProgressLog("Processing avatar 72/72: avatar 91...", 0);
            logger.CompleteProgressLog();

            Assert.Equal(
                new[]
                {
                    "Reconciling avatar files...",
                    "Scanned 91 files",
                    "Processing avatar 72/72: avatar 91...",
                },
                console.Rows.Where(row => !string.IsNullOrEmpty(row)));
        }

        [Fact]
        public void DebugProgress_UsesWhiteStatusAndGrayDetail()
        {
            var console = new FakeConsole { WindowWidth = 80 };
            var logger = new ConsoleLogHandler(console);
            try
            {
                ConsoleLogHandler.DebugMode = true;
                logger.ProgressLog("Processing avatar 1/72: avatar 102...", 0);
                logger.ProgressLog("Scanned 0 files", 1);
            }
            finally
            {
                ConsoleLogHandler.DebugMode = false;
            }

            Assert.Equal(ConsoleOutput.ProgressColor, console.RowColors[0]);
            Assert.Equal(ConsoleOutput.ProgressDetailColor, console.RowColors[1]);
        }

        [Fact]
        public void AppendOnlyProgress_FlushesBufferedEventsAfterStatusRows()
        {
            var console = new FakeConsole { WindowWidth = 120 };
            var logger = new ConsoleLogHandler(console, cursorRendering: false) { Verbose = true };

            logger.ProgressLog("Reconciling avatar files...", 0);
            logger.ProgressLog("Scanned 0 files", 1);
            logger.DebugLog("Unmanaged avatar file <Content Root>\\Avatars\\one.vrm");
            logger.DebugLog("Unmanaged avatar file <Content Root>\\Avatars\\two.vrm");
            logger.CompleteProgressLog();

            Assert.Equal(
                new[]
                {
                    "Reconciling avatar files...",
                    "[INFO] Scanned 0 files",
                    "[INFO] Unmanaged avatar file <Content Root>\\Avatars\\one.vrm",
                    "[INFO] Unmanaged avatar file <Content Root>\\Avatars\\two.vrm",
                },
                console.Rows.Where(row => !string.IsNullOrEmpty(row)));
            Assert.Equal(ConsoleOutput.BodyColor, console.RowColors[2]);
            Assert.Equal(ConsoleColor.DarkGray, console.RowColors[3]);
        }

        private sealed class FakeConsole : IConsoleProgressTarget
        {
            private readonly List<StringBuilder> _rows = new();
            private readonly Dictionary<int, ConsoleColor> _rowColors = new();
            private int _activeWriters;
            private int _concurrentAccess;

            public bool IsOutputRedirected => false;
            public int WindowWidth { get; set; } = 80;
            public int BufferHeight { get; set; } = 1000;
            public int CursorTop { get; private set; }
            private int CursorLeft { get; set; }
            public bool ConcurrentAccessDetected => Volatile.Read(ref _concurrentAccess) != 0;
            public IReadOnlyList<string> Rows => _rows.Select(row => row.ToString()).ToArray();
            public IReadOnlyDictionary<int, ConsoleColor> RowColors => _rowColors;

            public void WriteLine()
            {
                Enter();
                try
                {
                    WriteLineCore();
                }
                finally
                {
                    Exit();
                }
            }

            public void WriteLine(string message)
            {
                Enter();
                try
                {
                    WriteCore(message);
                    WriteLineCore();
                }
                finally
                {
                    Exit();
                }
            }

            public void SetCursorPosition(int left, int top)
            {
                if (top < 0 || top >= BufferHeight)
                {
                    throw new ArgumentOutOfRangeException(nameof(top));
                }

                Enter();
                try
                {
                    CursorLeft = left;
                    CursorTop = top;
                    EnsureRow(top);
                }
                finally
                {
                    Exit();
                }
            }

            public void Write(string message, ConsoleColor color)
            {
                Enter();
                try
                {
                    _rowColors[CursorTop] = color;
                    WriteCore(message);
                }
                finally
                {
                    Exit();
                }
            }

            private void WriteCore(string message)
            {
                EnsureRow(CursorTop);
                StringBuilder row = _rows[CursorTop];
                while (row.Length < CursorLeft)
                {
                    row.Append(' ');
                }

                for (int i = 0; i < message.Length; i++)
                {
                    int position = CursorLeft + i;
                    if (position < row.Length)
                    {
                        row[position] = message[i];
                    }
                    else
                    {
                        row.Append(message[i]);
                    }
                }

                CursorLeft += message.Length;
            }

            private void WriteLineCore()
            {
                CursorLeft = 0;
                CursorTop++;
                EnsureRow(CursorTop);
            }

            private void EnsureRow(int row)
            {
                while (_rows.Count <= row)
                {
                    _rows.Add(new StringBuilder());
                }
            }

            private void Enter()
            {
                if (Interlocked.Increment(ref _activeWriters) > 1)
                {
                    Interlocked.Exchange(ref _concurrentAccess, 1);
                }

                Thread.Sleep(1);
            }

            private void Exit() => Interlocked.Decrement(ref _activeWriters);
        }
    }
}
