using System;
using Xunit;

namespace SRTimestampLib.Tests
{
    public class ConsoleOutputTests
    {
        [Theory]
        [InlineData("ERROR: could not write file", ConsoleColor.Red)]
        [InlineData("Failed to move file", ConsoleColor.Red)]
        [InlineData("Invalid timestamp", ConsoleColor.Red)]
        [InlineData("Warning: duplicate map", ConsoleColor.Yellow)]
        [InlineData("Would move 3 files", ConsoleColor.Yellow)]
        [InlineData("Dry run: no changes", ConsoleColor.Yellow)]
        [InlineData("Downloaded 12 maps", ConsoleColor.Green)]
        [InlineData("Downloads complete.", ConsoleColor.Green)]
        [InlineData("Scanned 5,521 current beatmaps.", ConsoleColor.Green)]
        [InlineData("Summary complete", ConsoleColor.Green)]
        [InlineData("Loading database", ConsoleColor.Cyan)]
        [InlineData("Scanning installed maps", ConsoleColor.Cyan)]
        [InlineData("Content root: C:\\SynthRidersUC", ConsoleColor.Cyan)]
        [InlineData("Beatmaps no longer available on the site: 484 (CustomSongs\\)", ConsoleColor.Yellow)]
        [InlineData("No cached mapper history.", ConsoleColor.Yellow)]
        [InlineData("Recheck of map 5 failed", ConsoleColor.Red)]
        [InlineData("Everything is fine", ConsoleColor.Gray)]
        public void GetLogColor_MapsMessagesToSeverityColors(string message, ConsoleColor expected)
        {
            Assert.Equal(expected, ConsoleOutput.GetLogColor(message));
        }

        [Fact]
        public void GetLogColor_IgnoresTheSummaryPrefixAndCase()
        {
            Assert.Equal(ConsoleColor.Green, ConsoleOutput.GetLogColor("[summary] downloaded 2 maps"));
            Assert.Equal(ConsoleColor.Red, ConsoleOutput.GetLogColor("  error: missing file"));
        }
    }
}
