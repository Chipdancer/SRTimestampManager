using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SynthRiderzManager.Cli;
using SynthRiderzManager.Content;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using Xunit;

namespace SynthRiderzManager.Tests
{
    [Collection("FileUtils")]
    public sealed class CdnMirrorBackfillTests : IDisposable
    {
        private readonly string _root;
        private readonly string _library;
        private readonly string _mirror;
        private readonly TestLogger _logger = new();

        public CdnMirrorBackfillTests()
        {
            _root = Path.Combine(
                Path.GetTempPath(),
                "srtimestamp-backfill-" + Guid.NewGuid().ToString("N"));
            _library = Path.Combine(_root, "SynthRidersUC");
            _mirror = Path.Combine(_root, "mirror");
            Directory.CreateDirectory(Path.Combine(_library, "CustomSongs"));
            Directory.CreateDirectory(Path.Combine(_library, "CustomStages"));
            Directory.CreateDirectory(Path.Combine(_library, "CustomAvatars"));
            Directory.CreateDirectory(Path.Combine(_library, "CustomPlaylists"));
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        [Fact]
        public async Task BackfillAsync_CopiesMissingAssetsIntoBucketLayout()
        {
            string activeMap = Write(
                Path.Combine(_library, "CustomSongs", "123-active.synth"),
                "active");
            string oldMap = Write(
                Path.Combine(_library, "CustomSongs", "OLD_VERSIONS", "123-v1-old.synth"),
                "old");
            string stage = Write(
                Path.Combine(_library, "CustomStages", "456-stage.stage"),
                "stage");
            string avatar = Write(
                Path.Combine(_library, "CustomAvatars", "789-avatar.vrm"),
                "avatar");
            string playlist = Write(
                Path.Combine(_library, "CustomPlaylists", "101-list.playlist"),
                "playlist");
            string existing = Write(
                Path.Combine(_mirror, "beatmaps", "123", "123-active.synth"),
                "already here");

            var backfiller = new CdnMirrorBackfiller(_logger);
            CdnBackfillResult result = await backfiller.BackfillAsync(
                new CdnBackfillOptions(_library, _mirror),
                CancellationToken.None);

            Assert.True(result.Success);
            Assert.Equal(5, result.Scanned);
            Assert.Equal(5, result.Identified);
            Assert.Equal(0, result.AlreadyPresent);
            Assert.Equal(4, result.Copied);
            Assert.Equal(0, result.Failed);
            Assert.Equal(4, result.Missing.Count);
            CdnBackfillSkip skipped = Assert.Single(result.Skipped);
            Assert.Contains("target exists with different content", skipped.Reason);
            Assert.Equal("already here", File.ReadAllText(existing));
            Assert.Equal("active", File.ReadAllText(activeMap));
            Assert.Equal("old", File.ReadAllText(Path.Combine(
                _mirror,
                "beatmaps",
                "123",
                "123-v1-old.synth")));
            Assert.Equal("stage", File.ReadAllText(Path.Combine(
                _mirror,
                "models",
                "stages",
                "456",
                "456-stage.stage")));
            Assert.Equal("avatar", File.ReadAllText(Path.Combine(
                _mirror,
                "models",
                "avatars",
                "789",
                "789-avatar.vrm")));
            Assert.Equal("playlist", File.ReadAllText(Path.Combine(
                _mirror,
                "playlists",
                "101",
                "101-list.playlist")));
            Assert.Equal("old", File.ReadAllText(oldMap));
            Assert.Equal("stage", File.ReadAllText(stage));
            Assert.Equal("avatar", File.ReadAllText(avatar));
            Assert.Equal("playlist", File.ReadAllText(playlist));
        }

        [Fact]
        public async Task BackfillAsync_UsesMapMetadataIdForRenamedFile()
        {
            string mapPath = Path.Combine(_library, "CustomSongs", "renamed.synth");
            using (var archive = ZipFile.Open(mapPath, ZipArchiveMode.Create))
            {
                ZipArchiveEntry metadata = archive.CreateEntry("synthriderz.meta.json");
                using var writer = new StreamWriter(metadata.Open());
                writer.Write("{\"id\":321,\"hash\":\"abc\"}");
            }

            var backfiller = new CdnMirrorBackfiller(_logger);
            CdnBackfillResult result = await backfiller.BackfillAsync(
                new CdnBackfillOptions(_library, _mirror, ContentType.Map),
                CancellationToken.None);

            Assert.True(result.Success);
            Assert.Equal(1, result.Copied);
            Assert.True(File.Exists(Path.Combine(
                _mirror,
                "beatmaps",
                "321",
                "renamed.synth")));
        }

        [Fact]
        public async Task BackfillAsync_RejectsMirrorInsideContentFolder()
        {
            var backfiller = new CdnMirrorBackfiller(_logger);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                backfiller.BackfillAsync(
                    new CdnBackfillOptions(
                        _library,
                        Path.Combine(_library, "CustomSongs", "mirror")),
                    CancellationToken.None));
        }

        [Fact]
        public async Task BackfillAsync_DryRunWritesNothing()
        {
            Write(
                Path.Combine(_library, "CustomSongs", "123-map.synth"),
                "map");

            var backfiller = new CdnMirrorBackfiller(_logger);
            CdnBackfillResult result = await backfiller.BackfillAsync(
                new CdnBackfillOptions(_library, _mirror, DryRun: true),
                CancellationToken.None);

            Assert.True(result.Success);
            Assert.Single(result.Missing);
            Assert.Equal(0, result.Copied);
            Assert.False(Directory.Exists(_mirror));
            Assert.DoesNotContain(
                _logger.DebugMessages,
                message => message.Contains("Would copy", StringComparison.Ordinal));
        }

        [Fact]
        public async Task BackfillAsync_OverwritesOnlyWhenRequested()
        {
            Write(
                Path.Combine(_library, "CustomSongs", "123-map.synth"),
                "new");
            string target = Write(
                Path.Combine(_mirror, "beatmaps", "123", "123-map.synth"),
                "old");

            var backfiller = new CdnMirrorBackfiller(_logger);
            CdnBackfillResult skipped = await backfiller.BackfillAsync(
                new CdnBackfillOptions(_library, _mirror, ContentType.Map),
                CancellationToken.None);

            Assert.Equal(0, skipped.Copied);
            Assert.Equal(0, skipped.AlreadyPresent);
            CdnBackfillSkip skip = Assert.Single(skipped.Skipped);
            Assert.Contains("target exists with different content", skip.Reason);
            Assert.Equal("old", File.ReadAllText(target));

            CdnBackfillResult overwritten = await backfiller.BackfillAsync(
                new CdnBackfillOptions(
                    _library,
                    _mirror,
                    ContentType.Map,
                    Overwrite: true),
                CancellationToken.None);

            Assert.Equal(1, overwritten.Copied);
            Assert.Equal("new", File.ReadAllText(target));
        }

        [Fact]
        public async Task BackfillAsync_RecognizesIdenticalContentUnderAnotherName()
        {
            Write(
                Path.Combine(_library, "CustomStages", "456-stage.stage"),
                "stage");
            string renamed = Write(
                Path.Combine(_mirror, "models", "stages", "456", "renamed.stage"),
                "stage");

            var backfiller = new CdnMirrorBackfiller(_logger);
            CdnBackfillResult result = await backfiller.BackfillAsync(
                new CdnBackfillOptions(_library, _mirror, ContentType.Stage),
                CancellationToken.None);

            Assert.Equal(0, result.Copied);
            Assert.Equal(1, result.AlreadyPresent);
            CdnBackfillSkip skip = Assert.Single(result.Skipped);
            Assert.Contains("same content as renamed.stage", skip.Reason);
            Assert.False(File.Exists(Path.Combine(
                _mirror,
                "models",
                "stages",
                "456",
                "456-stage.stage")));
            Assert.Equal("stage", File.ReadAllText(renamed));
        }

        [Fact]
        public async Task BackfillAsync_DoesNotRewriteIdenticalTargetWithOverwrite()
        {
            Write(
                Path.Combine(_library, "CustomStages", "456-stage.stage"),
                "stage");
            string target = Write(
                Path.Combine(_mirror, "models", "stages", "456", "456-stage.stage"),
                "stage");
            DateTime stamp = new(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(target, stamp);

            var backfiller = new CdnMirrorBackfiller(_logger);
            CdnBackfillResult result = await backfiller.BackfillAsync(
                new CdnBackfillOptions(
                    _library,
                    _mirror,
                    ContentType.Stage,
                    Overwrite: true),
                CancellationToken.None);

            Assert.Equal(0, result.Copied);
            Assert.Equal(1, result.AlreadyPresent);
            Assert.Equal(stamp, File.GetLastWriteTimeUtc(target));
        }

        [Fact]
        public async Task BackfillAsync_TypeFilterScansOnlyThatType()
        {
            Write(Path.Combine(_library, "CustomSongs", "123-map.synth"), "map");
            Write(Path.Combine(_library, "CustomStages", "456-stage.stage"), "stage");

            var backfiller = new CdnMirrorBackfiller(_logger);
            CdnBackfillResult result = await backfiller.BackfillAsync(
                new CdnBackfillOptions(_library, _mirror, ContentType.Stage),
                CancellationToken.None);

            Assert.Equal(1, result.Scanned);
            Assert.Equal(1, result.Copied);
            Assert.False(File.Exists(Path.Combine(_mirror, "beatmaps", "123", "123-map.synth")));
            Assert.True(File.Exists(Path.Combine(
                _mirror,
                "models",
                "stages",
                "456",
                "456-stage.stage")));
        }

        [Fact]
        public async Task BackfillAsync_UsesLibraryDatabaseIdAndApiFilename()
        {
            string avatarPath = Write(
                Path.Combine(_library, "CustomAvatars", "renamed.vrm"),
                "avatar");
            string previousRoot = FileUtils.OverrideSynthCustomContentDir;
            string previousState = FileUtils.OverridePersistentFolder;
            FileUtils.OverrideSynthCustomContentDir = _library;
            FileUtils.OverridePersistentFolder = Path.Combine(_root, "state");
            CdnBackfillResult result;
            try
            {
                var database = new LocalDatabase(_logger);
                await database.Load();
                Assert.True(database.RecordContentFile(new ContentFileRecord
                {
                    ContentKey = DownloadPolicy.FormatContentKey(ContentType.Avatar, 789),
                    ContentType = ContentType.Avatar,
                    ContentId = 789,
                    FilePath = avatarPath,
                    IsPrimary = true,
                    FirstSeenAtUtc = DateTime.UtcNow,
                    LastSeenAtUtc = DateTime.UtcNow,
                }));
                database.RecordContentMetadata(new ContentMetadataSnapshot
                {
                    ContentKey = DownloadPolicy.FormatContentKey(ContentType.Avatar, 789),
                    ContentType = ContentType.Avatar,
                    SiteId = 789,
                    FilenameOriginal = "canonical.vrm",
                    FetchedAtUtc = DateTime.UtcNow,
                });
                Assert.True(await database.Save(force: true));

                var backfiller = new CdnMirrorBackfiller(_logger);
                result = await backfiller.BackfillAsync(
                    new CdnBackfillOptions(_library, _mirror, ContentType.Avatar),
                    CancellationToken.None);
            }
            finally
            {
                FileUtils.OverrideSynthCustomContentDir = previousRoot;
                FileUtils.OverridePersistentFolder = previousState;
            }

            Assert.True(result.Success);
            Assert.Equal(1, result.Copied);
            Assert.True(File.Exists(Path.Combine(
                _mirror,
                "models",
                "avatars",
                "789",
                "789-canonical.vrm")));
        }

        [Fact]
        public void BuildSections_GroupsRootsAndListsOnlyRelativeFileRows()
        {
            string library = Path.Combine(_root, "library");
            string mirror = Path.Combine(_root, "mirror-output");
            var missing = new[]
            {
                new CdnBackfillItem(
                    ContentType.Map,
                    10056,
                    Path.Combine(
                        library,
                        "CustomSongs",
                        "10056-Sia-Solsbury-Hill-R432-foroculusquest.synth"),
                    Path.Combine(
                        mirror,
                        "beatmaps",
                        "10056",
                        "10056-Sia-Solsbury-Hill-R432-foroculusquest.synth"),
                    10),
                new CdnBackfillItem(
                    ContentType.Map,
                    321,
                    Path.Combine(library, "CustomSongs", "renamed.synth"),
                    Path.Combine(mirror, "beatmaps", "321", "321-canonical.synth"),
                    10),
                new CdnBackfillItem(
                    ContentType.Stage,
                    456,
                    Path.Combine(library, "CustomStages", "456-stage.stage"),
                    Path.Combine(mirror, "models", "stages", "456", "456-stage.stage"),
                    10),
            };
            var result = new CdnBackfillResult(
                true,
                3,
                3,
                0,
                0,
                0,
                0,
                missing,
                Array.Empty<CdnBackfillSkip>());

            var sections = CdnBackfillCommand.BuildSections(result, library, mirror);

            Assert.Equal(2, sections.Count);
            CdnBackfillSectionDisplay songs = Assert.Single(
                sections,
                section => section.Title == "Custom songs");
            Assert.Equal(Path.Combine(library, "CustomSongs"), songs.SourceRoot);
            Assert.Equal(Path.Combine(mirror, "beatmaps"), songs.DestinationRoot);
            Assert.Equal(
                new[]
                {
                    "10056-Sia-Solsbury-Hill-R432-foroculusquest.synth",
                    $"renamed.synth -> {Path.Combine("321", "321-canonical.synth")}",
                },
                songs.Rows);
            CdnBackfillSectionDisplay stages = Assert.Single(
                sections,
                section => section.Title == "Custom stages");
            Assert.Equal(Path.Combine(library, "CustomStages"), stages.SourceRoot);
            Assert.Equal(Path.Combine(mirror, "models", "stages"), stages.DestinationRoot);
            Assert.Equal(new[] { "456-stage.stage" }, stages.Rows);
        }

        [Fact]
        public async Task BackfillAsync_SkipsFilesWithoutAZId()
        {
            Write(Path.Combine(_library, "CustomAvatars", "avatar.vrm"), "avatar");

            var backfiller = new CdnMirrorBackfiller(_logger);
            CdnBackfillResult result = await backfiller.BackfillAsync(
                new CdnBackfillOptions(_library, _mirror, ContentType.Avatar),
                CancellationToken.None);

            Assert.True(result.Success);
            Assert.Equal(1, result.Scanned);
            Assert.Equal(0, result.Copied);
            CdnBackfillSkip skipped = Assert.Single(result.Skipped);
            Assert.Equal(
                Path.Combine(_library, "CustomAvatars", "avatar.vrm"),
                skipped.SourcePath);
            Assert.Equal("missing a Z ID", skipped.Reason);
            Assert.False(Directory.Exists(_mirror));
        }

        [Fact]
        public void BuildSkippedSection_ListsRelativePathsWithReasons()
        {
            string library = Path.Combine(_root, "library");
            var skipped = new[]
            {
                new CdnBackfillSkip(
                    Path.Combine(library, "CustomSongs", "DRAFT-XXXX-v1-Song.synth"),
                    "missing a Z ID"),
                new CdnBackfillSkip(
                    Path.Combine(library, "CustomSongs", "OLD_DRAFTS", "copy.synth"),
                    "duplicate target"),
            };
            var result = new CdnBackfillResult(
                true,
                2,
                0,
                0,
                0,
                0,
                0,
                Array.Empty<CdnBackfillItem>(),
                skipped);

            CdnBackfillSectionDisplay? section = CdnBackfillCommand.BuildSkippedSection(result, library);

            Assert.NotNull(section);
            Assert.Equal("Skipped assets", section!.Title);
            Assert.Equal(library, section.SourceRoot);
            Assert.Equal(string.Empty, section.DestinationRoot);
            Assert.Equal(
                new[]
                {
                    $"{Path.Combine("CustomSongs", "DRAFT-XXXX-v1-Song.synth")} (missing a Z ID)",
                    $"{Path.Combine("CustomSongs", "OLD_DRAFTS", "copy.synth")} (duplicate target)",
                },
                section.Rows);
        }

        private static string Write(string path, string contents)
        {
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            File.WriteAllText(path, contents);
            return path;
        }
    }
}
