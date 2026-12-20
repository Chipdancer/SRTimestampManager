using System;
using System.IO;
using SRTimestampLib;
using SynthRiderzManager;
using Xunit;

namespace SRTimestampLib.Tests
{
    [Collection("FileUtils")]
    public sealed class CliArgumentTests
    {
        [Fact]
        public void NormalizeArguments_MovesLeadingDirectoryAfterCommand()
        {
            string[] result = Program.NormalizeArguments(
                new[] { @"C:\SynthRidersUC", "download", "--last-month" });

            Assert.Equal(
                new[] { "download", @"C:\SynthRidersUC", "--last-month" },
                result);
        }

        [Fact]
        public void NormalizeArguments_LeavesDocumentedOrderUnchanged()
        {
            string[] arguments = { "download", @"C:\SynthRidersUC", "--last-month" };

            Assert.Same(arguments, Program.NormalizeArguments(arguments));
        }

        [Fact]
        public void NormalizeArguments_LeavesUnknownSingleArgumentUnchanged()
        {
            string[] arguments = { "not-a-command" };

            Assert.Same(arguments, Program.NormalizeArguments(arguments));
        }


        [Fact]
        public void ContentRootResolver_FindsModernRootsAndAcceptsCustomSongs()
        {
            string parent = Path.Combine(
                Path.GetTempPath(),
                "srtimestamp-root-" + Guid.NewGuid().ToString("N"));
            string contentRoot = Path.Combine(parent, "SynthRidersUC");
            string customSongs = Path.Combine(contentRoot, "CustomSongs");
            string legacyRoot = Path.Combine(parent, "LegacyContent");
            string legacyCustomSongs = Path.Combine(legacyRoot, "CustomSongs");
            Directory.CreateDirectory(customSongs);
            Directory.CreateDirectory(legacyCustomSongs);
            try
            {
                Assert.Equal(contentRoot, ContentRootResolver.Resolve(parent));
                Assert.Equal(contentRoot, ContentRootResolver.Resolve(contentRoot));
                Assert.Equal(contentRoot, ContentRootResolver.Resolve(customSongs));
                Assert.Equal(legacyRoot, ContentRootResolver.Resolve(legacyRoot));
                Assert.Equal(legacyRoot, ContentRootResolver.Resolve(legacyCustomSongs));
            }
            finally
            {
                Directory.Delete(parent, recursive: true);
            }
        }

        [Fact]
        public void ApplyLeadingLibraryRoot_RemovesADirectoryAndSelectsTheModernRoot()
        {
            string parent = Path.Combine(
                Path.GetTempPath(),
                "srtimestamp-cli-" + Guid.NewGuid().ToString("N"));
            string contentRoot = Path.Combine(parent, "SynthRidersUC");
            Directory.CreateDirectory(Path.Combine(contentRoot, "CustomSongs"));
            string original = FileUtils.OverrideSynthCustomContentDir;
            try
            {
                string[] result = Program.ApplyLeadingLibraryRoot(
                    new[] { parent, "cdn", "--install" });

                Assert.Equal(new[] { "cdn", "--install" }, result);
                Assert.Equal(contentRoot, FileUtils.OverrideSynthCustomContentDir);
            }
            finally
            {
                FileUtils.OverrideSynthCustomContentDir = original;
                Directory.Delete(parent, recursive: true);
            }
        }

        [Fact]
        public void ApplyLeadingLibraryRoot_LeavesANonDirectoryUnchanged()
        {
            string[] arguments = { "not-a-directory", "cdn", "--install" };

            Assert.Same(arguments, Program.ApplyLeadingLibraryRoot(arguments));
        }
    }
}
