using System;
using System.IO;
using SynthRiderzManager.Cli;
using SynthRiderzManager.Content;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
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
        public void CliArgumentErrors_NamesTheOptionAndExpectedValue()
        {
            var errors = new CliArgumentErrors();
            errors.UnknownOption("--bogus");
            errors.MissingValue("--type", "beatmap or stage");
            errors.InvalidValue("nope", "--since", "week or month");
            errors.Repeated("--ids");
            errors.Unexpected("extra");
            errors.Incompatible("--all", "--since", "choose one");
            errors.Requires("--override-policy", "--reason");

            Assert.Equal(
                new[]
                {
                    "Unknown option '--bogus'.",
                    "Option '--type' requires a value; expected beatmap or stage.",
                    "Invalid value 'nope' for '--since'; expected week or month.",
                    "Option '--ids' was specified more than once.",
                    "Unexpected argument 'extra'.",
                    "Options '--all' and '--since' cannot be used together; choose one.",
                    "Option '--override-policy' requires '--reason'.",
                },
                errors.Messages);
        }

        [Theory]
        [InlineData("install")]
        [InlineData("mirror")]
        public void CdnAll_ExpandsToEverySelectionFlag(string mode)
        {
            var errors = new CliArgumentErrors();
            string[] args = mode == "install"
                ? new[] { mode, "--all" }
                : new[] { mode, @"D:\SynthRiderzCDN", "--all" };

            Assert.True(CdnCommandOptions.TryParse(args, errors, out CdnCommandOptions? options));
            Assert.NotNull(options);
            Assert.True(options!.AllVersions);
            Assert.True(options.IncludeDrafts);
            Assert.True(options.IncludeUnpublished);
            Assert.False(errors.HasErrors);
        }

        [Fact]
        public void CdnOptions_AcceptSingleDashAliasesAndAllTypes()
        {
            var errors = new CliArgumentErrors();

            Assert.True(CdnCommandOptions.TryParse(
                new[]
                {
                    "mirror", @"D:\SynthRiderzCDN", "-type", "all", "-ids", "1-12700",
                    "-all", "-raw", "-verbose",
                },
                errors,
                out CdnCommandOptions? options));

            Assert.NotNull(options);
            Assert.True(options!.AllTypes);
            Assert.True(options.AllVersions);
            Assert.True(options.IncludeDrafts);
            Assert.True(options.IncludeUnpublished);
            Assert.True(options.Raw);
            Assert.True(options.Verbose);
            Assert.Equal(1, options.StartId);
            Assert.Equal(12700, options.EndId);
            Assert.False(errors.HasErrors);
        }

        [Fact]
        public void CdnCommandOptions_ParseLocalMirrorSourceForInstall()
        {
            var errors = new CliArgumentErrors();

            Assert.True(CdnCommandOptions.TryParse(
                new[]
                {
                    "install", @"C:\SynthRidersUC", "--type", "all",
                    "--source", @"D:\SynthRiderzCDN", "--dry-run",
                },
                errors,
                out CdnCommandOptions? options));

            Assert.NotNull(options);
            Assert.True(options!.Install);
            Assert.True(options.AllTypes);
            Assert.Equal(@"D:\SynthRiderzCDN", options.SourceDirectory);
            Assert.True(options.DryRun);
            Assert.False(errors.HasErrors);
        }

        [Fact]
        public void CdnCommandOptions_AcceptRepeatedAndCommaSeparatedTypes()
        {
            var errors = new CliArgumentErrors();

            Assert.True(CdnCommandOptions.TryParse(
                new[]
                {
                    "install", "--type", "stages,avatars", "--type", "playlists",
                },
                errors,
                out CdnCommandOptions? options));

            Assert.NotNull(options);
            Assert.Equal(
                new[] { ContentType.Stage, ContentType.Avatar, ContentType.Playlist },
                options!.ContentTypes);
            Assert.Equal(ContentType.Stage, options.ContentType);
            Assert.False(errors.HasErrors);
        }

        [Fact]
        public void CdnCommandOptions_RejectSourceForMirror()
        {
            var errors = new CliArgumentErrors();

            Assert.False(CdnCommandOptions.TryParse(
                new[]
                {
                    "mirror", @"D:\SynthRiderzCDN", "--source", @"E:\OtherMirror",
                },
                errors,
                out _));

            Assert.Contains(
                errors.Messages,
                message => message.Contains("--source is only valid with install", StringComparison.Ordinal));
        }

        [Fact]
        public void CdnBackfillOptions_ParseTwoPathsAndSelection()
        {
            var errors = new CliArgumentErrors();

            Assert.True(CdnBackfillCommandOptions.TryParse(
                new[]
                {
                    @"C:\SynthRidersUC", @"D:\SynthRiderzCDN",
                    "--type", "maps", "--dry-run", "--overwrite", "--verbose",
                },
                errors,
                out CdnBackfillCommandOptions? options));

            Assert.NotNull(options);
            Assert.Equal(@"C:\SynthRidersUC", options!.LibraryDirectory);
            Assert.Equal(@"D:\SynthRiderzCDN", options.MirrorDirectory);
            Assert.Equal(ContentType.Map, options.ContentType);
            Assert.True(options.DryRun);
            Assert.True(options.Overwrite);
            Assert.True(options.Verbose);
            Assert.False(errors.HasErrors);
        }

        [Fact]
        public void CdnBackfillOptions_DefaultToEveryType()
        {
            var errors = new CliArgumentErrors();

            Assert.True(CdnBackfillCommandOptions.TryParse(
                new[] { @"C:\SynthRidersUC", @"D:\SynthRiderzCDN", "--type", "all" },
                errors,
                out CdnBackfillCommandOptions? options));

            Assert.NotNull(options);
            Assert.Null(options!.ContentType);
            Assert.False(errors.HasErrors);
        }

        [Fact]
        public void CdnBackfillOptions_RequireASource()
        {
            var errors = new CliArgumentErrors();

            Assert.False(CdnBackfillCommandOptions.TryParse(
                new[] { @"C:\SynthRidersUC" },
                errors,
                out _));

            Assert.Contains(
                errors.Messages,
                message => message.Contains("--source", StringComparison.Ordinal));
        }

        [Fact]
        public void CdnBackfillOptions_ParseSourceFlagWithDefaultLibrary()
        {
            var errors = new CliArgumentErrors();

            Assert.True(CdnBackfillCommandOptions.TryParse(
                new[] { "--source", @"D:\SynthRiderzCDN", "--type", "stages,avatars" },
                errors,
                out CdnBackfillCommandOptions? options));

            Assert.NotNull(options);
            Assert.Null(options!.LibraryDirectory);
            Assert.Equal(@"D:\SynthRiderzCDN", options.SourceDirectory);
            Assert.Equal(
                new[] { ContentType.Stage, ContentType.Avatar },
                options.ContentTypes);
            Assert.False(errors.HasErrors);
        }

        [Fact]
        public void CdnBackfillOptions_RejectSourceAndPositionalMirror()
        {
            var errors = new CliArgumentErrors();

            Assert.False(CdnBackfillCommandOptions.TryParse(
                new[]
                {
                    @"C:\SynthRidersUC", @"D:\SynthRiderzCDN",
                    "--source", @"E:\OtherMirror",
                },
                errors,
                out _));

            Assert.Contains(
                errors.Messages,
                message => message.Contains("--source", StringComparison.Ordinal) &&
                    message.Contains("<mirror>", StringComparison.Ordinal));
        }

        [Fact]
        public void CdnCommand_RepairsPowerShellTrailingBackslashQuote()
        {
            Assert.True(CdnCommand.TryRepairWindowsQuotedArgument(
                @"C:\Program Files (x86)\Steam\steamapps\common\SynthRidersShared\Z Mirror\""  -type all --all --verbose",
                out string[] parts));

            Assert.Equal(
                new[]
                {
                    @"C:\Program Files (x86)\Steam\steamapps\common\SynthRidersShared\Z Mirror\",
                    "-type", "all", "--all", "--verbose",
                },
                parts);
        }

        [Fact]
        public void CdnCommand_RepairsDebugAfterPowerShellTrailingBackslashQuote()
        {
            Assert.True(CdnCommand.TryRepairWindowsQuotedArgument(
                @"C:\Program Files (x86)\Steam\steamapps\common\SynthRidersShared\Z Mirror\""  --type all --all --debug",
                out string[] parts));

            Assert.Equal(
                new[]
                {
                    @"C:\Program Files (x86)\Steam\steamapps\common\SynthRidersShared\Z Mirror\",
                    "--type", "all", "--all", "--debug",
                },
                parts);
        }

        [Fact]
        public void CdnCommand_RepairsPowerShellConsumedBackslashQuote()
        {
            Assert.True(CdnCommand.TryRepairWindowsQuotedArgument(
                @"C:\Program Files (x86)\Steam\steamapps\common\SynthRidersShared\Z Mirror""  -type all --all --verbose",
                out string[] parts));

            Assert.Equal(
                new[]
                {
                    @"C:\Program Files (x86)\Steam\steamapps\common\SynthRidersShared\Z Mirror",
                    "-type", "all", "--all", "--verbose",
                },
                parts);
        }

        [Fact]
        public void CdnCommand_RepairsLeadingQuotedPath()
        {
            Assert.True(CdnCommand.TryRepairWindowsQuotedArgument(
                @"""C:\Program Files (x86)\Steam\steamapps\common\SynthRidersShared\Z Mirror"" -type all",
                out string[] parts));

            Assert.Equal(
                new[]
                {
                    @"C:\Program Files (x86)\Steam\steamapps\common\SynthRidersShared\Z Mirror",
                    "-type", "all",
                },
                parts);
        }

        [Fact]
        public void CdnRaw_IsRejectedForInstall()
        {
            var errors = new CliArgumentErrors();

            Assert.False(CdnCommandOptions.TryParse(
                new[] { "install", "--raw" },
                errors,
                out _));

            Assert.Contains("--raw is only valid with mirror.", errors.Messages);
        }

        [Fact]
        public void CdnAll_IsIdempotentAndLeavesTypeAndIdsAlone()
        {
            var errors = new CliArgumentErrors();

            Assert.True(CdnCommandOptions.TryParse(
                new[]
                {
                    "mirror", @"D:\SynthRiderzCDN", "--all", "--all",
                    "--all-versions", "--include-drafts", "--include-unpublished",
                    "--type", "stages", "--ids", "10-20",
                },
                errors,
                out CdnCommandOptions? options));

            Assert.NotNull(options);
            Assert.True(options!.AllVersions);
            Assert.True(options.IncludeDrafts);
            Assert.True(options.IncludeUnpublished);
            Assert.Equal(ContentType.Stage, options.ContentType);
            Assert.Equal(10, options.StartId);
            Assert.Equal(20, options.EndId);
            Assert.False(errors.HasErrors);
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
