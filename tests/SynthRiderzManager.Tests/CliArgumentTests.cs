using System;
using System.IO;
using SynthRiderzManager.Cli;
using SynthRiderzManager.Content;
using SynthRiderzManager.Core;
using Xunit;

namespace SynthRiderzManager.Tests
{
    [Collection("FileUtils")]
    public sealed class CliArgumentTests
    {
        [Fact]
        public void NormalizeArguments_MovesALeadingDirectoryToTheEnd()
        {
            string directory = Path.Combine(
                Path.GetTempPath(),
                "srtimestamp-cli-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                Assert.Equal(
                    new[] { "download", "--since", "week", directory },
                    Program.NormalizeArguments(new[] { directory, "download", "--since", "week" }));
                Assert.Equal(
                    new[] { "cdn", "install", directory },
                    Program.NormalizeArguments(new[] { directory, "cdn", "install" }));
                Assert.Equal(
                    new[] { "report", "mapper", "ExtremeCalibre", directory },
                    Program.NormalizeArguments(
                        new[] { directory + "\"", "report", "mapper", "ExtremeCalibre" }));
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        [Fact]
        public void NormalizeArguments_LeavesCommandFirstArgumentsUnchanged()
        {
            string[] arguments = { "download", @"C:\SynthRidersUC", "--since", "week" };

            Assert.Same(arguments, Program.NormalizeArguments(arguments));
        }

        [Theory]
        [InlineData("42", 42, 42)]
        [InlineData("100-500", 100, 500)]
        [InlineData("100-", 100, null)]
        [InlineData("-500", 1, 500)]
        public void IdRange_ParsesSingleRangesAndOpenEnds(string text, int start, int? end)
        {
            Assert.True(IdRange.TryParse(text, out int parsedStart, out int? parsedEnd));
            Assert.Equal(start, parsedStart);
            Assert.Equal(end, parsedEnd);
        }

        [Theory]
        [InlineData("")]
        [InlineData("0")]
        [InlineData("500-100")]
        [InlineData("abc")]
        [InlineData("1-abc")]
        public void IdRange_RejectsInvalidRanges(string text)
        {
            Assert.False(IdRange.TryParse(text, out _, out _));
        }

        [Fact]
        public void ContentRootResolver_FindsModernRootsAndAcceptsCustomSongs()
        {
            string parent = Path.Combine(
                Path.GetTempPath(),
                "srtimestamp-root-" + Guid.NewGuid().ToString("N"));
            string contentRoot = Path.Combine(parent, "SynthRidersUC");
            string customSongs = Path.Combine(contentRoot, "CustomSongs");
            string classicRoot = Path.Combine(parent, "ClassicContent");
            string classicCustomSongs = Path.Combine(classicRoot, "CustomSongs");
            Directory.CreateDirectory(customSongs);
            Directory.CreateDirectory(classicCustomSongs);
            try
            {
                Assert.Equal(contentRoot, ContentRootResolver.Resolve(parent));
                Assert.Equal(contentRoot, ContentRootResolver.Resolve(contentRoot));
                Assert.Equal(contentRoot, ContentRootResolver.Resolve(customSongs));
                Assert.Equal(classicRoot, ContentRootResolver.Resolve(classicRoot));
                Assert.Equal(classicRoot, ContentRootResolver.Resolve(classicCustomSongs));
            }
            finally
            {
                Directory.Delete(parent, recursive: true);
            }
        }
    }
}
