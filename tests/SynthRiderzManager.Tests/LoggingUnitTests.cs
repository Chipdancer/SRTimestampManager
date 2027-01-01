using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using SynthRiderzManager.Core;
using Xunit;

namespace SynthRiderzManager.Tests
{
    public sealed class LoggingUnitTests
    {
        [Fact]
        public void WrapProgressMessage_HandlesNullEmptyAndNewlines()
        {
            Assert.Equal(new[] { string.Empty }, ConsoleLogHandler.WrapProgressMessage(null, 10));
            Assert.Equal(new[] { string.Empty }, ConsoleLogHandler.WrapProgressMessage(string.Empty, 10));
            Assert.Equal(
                new[] { "first", "second", "third" },
                ConsoleLogHandler.WrapProgressMessage("first\r\nsecond\nthird", 20));
            Assert.Equal(
                new[] { "first", "second", string.Empty },
                ConsoleLogHandler.WrapProgressMessage("first\nsecond\n", 20));
        }

        [Fact]
        public void WrapProgressMessage_WrapsByDisplayWidth()
        {
            Assert.Equal(
                new[] { "abc", "def" },
                ConsoleLogHandler.WrapProgressMessage("abcdef", 3));
            Assert.Equal(
                new[] { "界", "界" },
                ConsoleLogHandler.WrapProgressMessage("界界", 2));
            Assert.Equal(
                new[] { "e\u0301e\u0301" },
                ConsoleLogHandler.WrapProgressMessage("e\u0301e\u0301", 2));
        }

        [Fact]
        public void FitProgressLine_StopsAtTheWidthAndAtANewline()
        {
            Assert.Equal("abc", ConsoleLogHandler.FitProgressLine("abcdef", 3));
            Assert.Equal("abc", ConsoleLogHandler.FitProgressLine("abc\ndef", 10));
            Assert.Equal(string.Empty, ConsoleLogHandler.FitProgressLine(null, 10));
            Assert.Equal("界", ConsoleLogHandler.FitProgressLine("界界", 2));
        }

        [Fact]
        public void FitProgressLine_PreservesTheEndOfALongMessage()
        {
            const string message =
                "Loaded local library database from \"C:\\Program Files\\SynthRiders\\" +
                "SynthRiderzManager\\library.sqlite\" (0.0s)";

            string fitted = ConsoleLogHandler.FitProgressLine(message, 40);

            Assert.Contains("...", fitted);
            Assert.EndsWith("(0.0s)", fitted, StringComparison.Ordinal);
            Assert.True(ConsoleLogHandler.GetDisplayWidth(fitted) <= 40);
        }

        [Fact]
        public void PadProgressLine_AddsOnlyTheMissingWidth()
        {
            Assert.Equal("abc  ", ConsoleLogHandler.PadProgressLine("abc", 5));
            Assert.Equal("abcdef", ConsoleLogHandler.PadProgressLine("abcdef", 3));
            Assert.Equal("     ", ConsoleLogHandler.PadProgressLine(null, 5));
        }

        [Fact]
        public void GetDisplayWidth_CountsWideAndCombiningCharacters()
        {
            Assert.Equal(0, ConsoleLogHandler.GetDisplayWidth(null));
            Assert.Equal(1, ConsoleLogHandler.GetDisplayWidth("a"));
            Assert.Equal(2, ConsoleLogHandler.GetDisplayWidth("界"));
            Assert.Equal(2, ConsoleLogHandler.GetDisplayWidth("😀"));
            Assert.Equal(1, ConsoleLogHandler.GetDisplayWidth("e\u0301"));
        }

        [Fact]
        public static void ProgressReporterRecordsCancellationContext()
        {
            CancellationContext.Reset();
            try
            {
                var logger = new RecordingLogger();
                using var operation = new ProgressReporter(logger);
                operation.Start("Downloading CDN archives...");
                operation.Status("Downloading CDN archives: 2/5 files");
                operation.Detail("3 downloaded | 1 skipped");
                CancellationContext.SetItem("maps/42/song.synth (song.synth)");

                CancellationDetails details = CancellationContext.GetDetails();

                Assert.Equal("Downloading CDN archives...", details.Phase);
                Assert.Equal("Downloading CDN archives: 2/5 files", details.Status);
                Assert.Equal("3 downloaded | 1 skipped", details.Detail);
                Assert.Equal("maps/42/song.synth (song.synth)", details.Item);
            }
            finally
            {
                CancellationContext.Reset();
            }
        }

        [Fact]
        public void VerboseModeEnablesVerboseLoggingForEveryLogger()
        {
            try
            {
                ConsoleLogHandler.VerboseMode = true;
                var logger = new ConsoleLogHandler { Verbose = false };

                Assert.True(logger.Verbose);
                Assert.True(ConsoleLogHandler.DebugMode || logger.Verbose);
            }
            finally
            {
                ConsoleLogHandler.VerboseMode = false;
            }
        }

        [Fact]
        public static void GetLogColor_ColorsTheInstalledScanSummaryAsSuccess()
        {
            Assert.Equal(
                ConsoleOutput.SuccessColor,
                ConsoleOutput.GetLogColor(
                    "Installed beatmap scan complete: 10/10 files | 10 indexed, 0 added"));
        }

        [Fact]
        public static void ConsoleLogHandler_WritesAllLogKindsWhenOutputIsRedirected()
        {
            var logger = new ConsoleLogHandler { Verbose = true };

            logger.DebugLog("debug");
            logger.ErrorLog("error");
            logger.WarningLog("warning");
            logger.ProgressLog("progress zero", 0);
            logger.ProgressLog("progress one", 1);
            logger.RecordProgressLog("recorded");
            logger.CompleteProgressLog();
        }

        [Fact]
        public static void ProgressReporter_QuickCompletionWritesOnlyTheCompletion()
        {
            var logger = new RecordingLogger();
            using (var operation = new ProgressReporter(logger))
            {
                operation.Complete("Removed 0 database entries in 0.0s.");
            }

            Assert.Equal(new[] { "Removed 0 database entries in 0.0s." }, logger.Messages);
        }

        [Fact]
        public static void ConsoleLogHandler_SuppressesDebugMessagesWhenNotVerbose()
        {
            var logger = new ConsoleLogHandler { Verbose = false };

            logger.DebugLog("debug");
            logger.ErrorLog("error");
            logger.WarningLog("warning");
            logger.CompleteProgressLog();
        }

        private sealed class RecordingLogger : ILogHandler, IInfoLogHandler, IProgressLogHandler
        {
            public List<string> Messages { get; } = new();

            public void DebugLog(string message) => Messages.Add(message);
            public void ErrorLog(string message) => Messages.Add(message);
            public void InfoLog(string message) => Messages.Add(message);
            public void RecordProgressLog(string message) => Messages.Add(message);
            public void CompleteProgressLog() { }

            public void ProgressLog(string message, int line)
            {
                if (!string.IsNullOrEmpty(message))
                {
                    Messages.Add(message);
                }
            }
        }

        [Fact]
        public void ConsoleCancellationScope_CancelsOnceAndDisposes()
        {
            using var scope = ConsoleCancellationScope.Create();
            MethodInfo handler = typeof(ConsoleCancellationScope).GetMethod(
                "OnCancelKeyPress",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            var args = (ConsoleCancelEventArgs)RuntimeHelpers.GetUninitializedObject(
                typeof(ConsoleCancelEventArgs));

            handler.Invoke(scope, new object?[] { null, args });

            Assert.True(args.Cancel);
            Assert.True(scope.Token.IsCancellationRequested);

            handler.Invoke(scope, new object?[] { null, args });
            Assert.True(args.Cancel);
        }
    }
}
