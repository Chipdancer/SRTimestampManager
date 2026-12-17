using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using SRTimestampLib;
using Xunit;

namespace SRTimestampLib.Tests
{
    public sealed class LoggingUnitTests
    {
        [Fact]
        public void WrapProgressMessage_HandlesNullEmptyAndNewlines()
        {
            Assert.Equal(new[] { string.Empty }, SRLogHandler.WrapProgressMessage(null, 10));
            Assert.Equal(new[] { string.Empty }, SRLogHandler.WrapProgressMessage(string.Empty, 10));
            Assert.Equal(
                new[] { "first", "second", "third" },
                SRLogHandler.WrapProgressMessage("first\r\nsecond\nthird", 20));
            Assert.Equal(
                new[] { "first", "second", string.Empty },
                SRLogHandler.WrapProgressMessage("first\nsecond\n", 20));
        }

        [Fact]
        public void WrapProgressMessage_WrapsByDisplayWidth()
        {
            Assert.Equal(
                new[] { "abc", "def" },
                SRLogHandler.WrapProgressMessage("abcdef", 3));
            Assert.Equal(
                new[] { "界", "界" },
                SRLogHandler.WrapProgressMessage("界界", 2));
            Assert.Equal(
                new[] { "e\u0301e\u0301" },
                SRLogHandler.WrapProgressMessage("e\u0301e\u0301", 2));
        }

        [Fact]
        public void FitProgressLine_StopsAtTheWidthAndAtANewline()
        {
            Assert.Equal("abc", SRLogHandler.FitProgressLine("abcdef", 3));
            Assert.Equal("abc", SRLogHandler.FitProgressLine("abc\ndef", 10));
            Assert.Equal(string.Empty, SRLogHandler.FitProgressLine(null, 10));
            Assert.Equal("界", SRLogHandler.FitProgressLine("界界", 2));
        }

        [Fact]
        public void PadProgressLine_AddsOnlyTheMissingWidth()
        {
            Assert.Equal("abc  ", SRLogHandler.PadProgressLine("abc", 5));
            Assert.Equal("abcdef", SRLogHandler.PadProgressLine("abcdef", 3));
            Assert.Equal("     ", SRLogHandler.PadProgressLine(null, 5));
        }

        [Fact]
        public void GetDisplayWidth_CountsWideAndCombiningCharacters()
        {
            Assert.Equal(0, SRLogHandler.GetDisplayWidth(null));
            Assert.Equal(1, SRLogHandler.GetDisplayWidth("a"));
            Assert.Equal(2, SRLogHandler.GetDisplayWidth("界"));
            Assert.Equal(2, SRLogHandler.GetDisplayWidth("😀"));
            Assert.Equal(1, SRLogHandler.GetDisplayWidth("e\u0301"));
        }

        [Fact]
        public void SRLogHandler_WritesAllLogKindsWhenOutputIsRedirected()
        {
            var logger = new SRLogHandler { Verbose = true };

            logger.DebugLog("debug");
            logger.ErrorLog("error");
            logger.WarningLog("warning");
            logger.ProgressLog("progress zero", 0);
            logger.ProgressLog("progress one", 1);
            logger.RecordProgressLog("recorded");
            logger.CompleteProgressLog();
        }

        [Fact]
        public void SRLogHandler_SuppressesDebugMessagesWhenNotVerbose()
        {
            var logger = new SRLogHandler { Verbose = false };

            logger.DebugLog("debug");
            logger.ErrorLog("error");
            logger.WarningLog("warning");
            logger.CompleteProgressLog();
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
