using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SQLite;
using SynthRiderzManager.Content;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using Xunit;

namespace SynthRiderzManager.Tests
{
    [Collection("FileUtils")]
    [Trait("Category", "Functional")]
    public sealed class DownloadManagerMaintenanceTests : IDisposable
    {
        private readonly string _directory;
        private readonly string _persistentDirectory;
        private readonly string _synthRoot;
        private readonly string _songsDirectory;
        private readonly string _originalContentDirectory = FileUtils.OverrideSynthCustomContentDir;
        private readonly string _originalPersistentDirectory = FileUtils.OverridePersistentFolder;
        private readonly TestLogger _logger = new();

        public DownloadManagerMaintenanceTests()
        {
            _directory = Path.Combine(Path.GetTempPath(), "srtimestamp-maintenance-" + Guid.NewGuid().ToString("N"));
            _persistentDirectory = Path.Combine(_directory, "persistent");
            _synthRoot = Path.Combine(_directory, "SynthRidersUC");
            _songsDirectory = Path.Combine(_synthRoot, "CustomSongs");
            Directory.CreateDirectory(_songsDirectory);
            Directory.CreateDirectory(_persistentDirectory);
            FileUtils.OverrideSynthCustomContentDir = _synthRoot;
            FileUtils.OverridePersistentFolder = _persistentDirectory;
        }

        public void Dispose()
        {
            FileUtils.OverrideSynthCustomContentDir = _originalContentDirectory;
            FileUtils.OverridePersistentFolder = _originalPersistentDirectory;
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        [Fact]
        public async Task RemoveDownloadedDraftDuplicates_ArchivesThenDeletes()
        {
            string archivedDraft = CreateMap("DRAFT-10-v1-song.synth", 10, "hash-10");
            var manager = CreateManager();
            manager.Purge = true;
            manager.customFileManager.db.TryAddMap(
                new MapMetadata(10, "hash-10", archivedDraft),
                _logger);

            int archived = await manager.RemoveDownloadedDraftDuplicates(
                new[] { Duplicate(10, "hash-10", "DRAFT-10-v1-song.synth") },
                archiveInsteadOfDeleting: true);

            Assert.Equal(1, archived);
            Assert.False(File.Exists(archivedDraft));
            Assert.True(File.Exists(Path.Combine(_songsDirectory, "OLD_DRAFTS", "DRAFT-10-v1-song.synth")));

            string deletedDraft = CreateMap("DRAFT-11-v1-other.synth", 11, "hash-11");
            manager.customFileManager.db.TryAddMap(
                new MapMetadata(11, "hash-11", deletedDraft),
                _logger);

            int deleted = await manager.RemoveDownloadedDraftDuplicates(
                new[] { Duplicate(11, "hash-11", "DRAFT-11-v1-other.synth") },
                archiveInsteadOfDeleting: false);

            Assert.Equal(1, deleted);
            Assert.False(File.Exists(deletedDraft));
        }

        [Fact]
        public async Task RemoveDownloadedDraftDuplicates_DryRunAndMissingHashDoNothing()
        {
            string draft = CreateMap("DRAFT-12-v1-song.synth", 12, "hash-12");
            var manager = CreateManager();
            manager.customFileManager.DryRun = true;
            manager.customFileManager.db.TryAddMap(new MapMetadata(12, "hash-12", draft), _logger);

            int dryRun = await manager.RemoveDownloadedDraftDuplicates(
                new[] { Duplicate(12, "hash-12", "DRAFT-12-v1-song.synth") },
                archiveInsteadOfDeleting: true);
            int missing = await manager.RemoveDownloadedDraftDuplicates(
                new[] { Duplicate(99, "missing", "DRAFT-99-v1-missing.synth") },
                archiveInsteadOfDeleting: true);

            Assert.Equal(0, dryRun);
            Assert.Equal(0, missing);
            Assert.True(File.Exists(draft));
            Assert.Contains(_logger.DebugMessages, message => message.Contains("would move to OLD_DRAFTS"));
        }

        [Fact]
        public async Task SyncUnpublishedCopies_CopiesAndRemovesPublishedCopies()
        {
            string mapPath = CreateMap("42-song.synth", 42, "hash-42");
            var manager = CreateManager();
            manager.Purge = true;
            manager.customFileManager.db.TryAddMap(new MapMetadata(42, "hash-42", mapPath), _logger);
            var unpublished = new MapItem
            {
                id = 42,
                hash = "hash-42",
                filename = "42-song.synth",
                published = false
            };

            await manager.SyncUnpublishedCopies(new[] { unpublished });

            string copyPath = Path.Combine(_songsDirectory, "UNPUBLISHED", "42-song.synth");
            Assert.True(File.Exists(copyPath));

            unpublished.published = true;
            await manager.SyncUnpublishedCopies(new[] { unpublished });

            Assert.False(File.Exists(copyPath));
        }

        [Fact]
        public async Task SyncUnpublishedCopies_KeepsBackupWhenActiveFileMissing()
        {
            var manager = CreateManager();
            string backupDirectory = Path.Combine(_songsDirectory, ArchiveFolders.Unpublished);
            Directory.CreateDirectory(backupDirectory);
            string backupPath = Path.Combine(backupDirectory, "42-song.synth");
            await File.WriteAllTextAsync(backupPath, "backup");

            await manager.SyncUnpublishedCopies(new[]
            {
                new MapItem { id = 42, hash = "hash-42", filename = "42-song.synth", published = false },
            });

            Assert.True(File.Exists(backupPath));
        }

        [Fact]
        public async Task SyncUnpublishedCopies_DoesNotReportAnExpectedBackupAsRetained()
        {
            string mapPath = CreateMap("42-song.synth", 42, "hash-42");
            var manager = CreateManager();
            manager.customFileManager.db.TryAddMap(new MapMetadata(42, "hash-42", mapPath), _logger);
            var unpublished = new MapItem
            {
                id = 42,
                hash = "hash-42",
                filename = "42-song.synth",
                title = "Song",
                artist = "Artist",
                mapper = "Mapper",
                published = false,
            };
            var published = new MapItem
            {
                id = 43,
                hash = "hash-43",
                filename = "43-song.synth",
                title = "Song",
                artist = "Artist",
                mapper = "Mapper",
                published = true,
            };

            await manager.SyncUnpublishedCopies(new[] { unpublished, published });

            Assert.True(File.Exists(
                Path.Combine(_songsDirectory, ArchiveFolders.Unpublished, "42-song.synth")));
            Assert.DoesNotContain(
                _logger.DebugMessages,
                message => message.Contains("Keeping backup copy for beatmap 42"));
        }

        [Fact]
        public async Task SyncUnpublishedCopies_DryRunPreviewsWithoutCopying()
        {
            string mapPath = CreateMap("43-song.synth", 43, "hash-43");
            var manager = CreateManager();
            manager.customFileManager.DryRun = true;
            manager.customFileManager.db.TryAddMap(new MapMetadata(43, "hash-43", mapPath), _logger);

            await manager.SyncUnpublishedCopies(new[]
            {
                new MapItem
                {
                    id = 43,
                    hash = "hash-43",
                    filename = "43-song.synth",
                    published = false
                }
            });

            Assert.False(File.Exists(Path.Combine(_songsDirectory, "UNPUBLISHED", "43-song.synth")));
            Assert.Contains(_logger.DebugMessages, message => message.Contains("would copy or update unpublished map"));
        }

        [Fact]
        public async Task RefreshCachedUnpublishedMapStatuses_RechecksOnlyUncachedIds()
        {
            string mapPath = CreateMap("44-song.synth", 44, "hash-44");
            using var server = new TestHttpServer();
            server.Enqueue(200, "{\"id\":44,\"published\":true,\"hash\":\"hash-44\",\"filename\":\"44-song.synth\"}");
            var manager = CreateManager(server.BaseUrl + "beatmaps");
            manager.customFileManager.db.TryAddMap(new MapMetadata(44, "hash-44", mapPath), _logger);
            manager.customFileManager.db.SetApiMapStatus(
                mapPath,
                published: false,
                beatSaberConvert: false,
                automapper: false);

            await manager.RefreshCachedUnpublishedMapStatuses(CancellationToken.None);

            Assert.Equal(1, server.RequestCount);
            Assert.Contains(_logger.DebugMessages, message => message.Contains("Rechecked publication status"));
        }

        [Fact]
        public async Task ResolveDuplicateHashConflicts_ArchivesTheUnavailableCopy()
        {
            string firstPath = CreateMap("one.synth", 1, "same-hash");
            string secondPath = CreateMap("two.synth", 2, "same-hash");
            using var server = new TestHttpServer();
            server.Enqueue(404, "missing");
            server.Enqueue(200, "{\"id\":2,\"published\":true,\"hash\":\"same-hash\",\"filename\":\"two.synth\"}");
            var manager = CreateManager(server.BaseUrl + "beatmaps");
            manager.customFileManager.db.TryAddMap(new MapMetadata(1, "same-hash", firstPath), _logger);
            manager.customFileManager.db.TryAddMap(new MapMetadata(2, "same-hash", secondPath), _logger);

            await manager.ResolveDuplicateHashConflicts(CancellationToken.None);

            Assert.False(File.Exists(firstPath));
            Assert.True(File.Exists(Path.Combine(_songsDirectory, "OLD_VERSIONS", "one.synth")));
            Assert.True(File.Exists(secondPath));
            Assert.Equal(2, manager.customFileManager.db.GetFromHash("same-hash")!.id);
            Assert.Equal(2, server.RequestCount);
        }

        [Fact]
        public void ReclassifyRepublishedRemovedMaps_MovesRemovedCopyToOldVersions()
        {
            string oldPath = CreateMap("1-v1-old.synth", 1, "shared-hash");
            string removedDirectory = Path.Combine(_songsDirectory, "REMOVED");
            Directory.CreateDirectory(removedDirectory);
            string removedPath = Path.Combine(removedDirectory, "1-v1-old.synth");
            File.Move(oldPath, removedPath);
            var manager = CreateManager();
            manager.customFileManager.db.RecordContentMetadata(new ContentMetadataSnapshot
            {
                ContentKey = DownloadPolicy.FormatContentKey(ContentType.Map, 2),
                ContentType = ContentType.Map,
                SiteId = 2,
                SiteHash = "shared-hash",
                Published = true,
                Filename = "2-v1-new.synth",
                FetchedAtUtc = DateTime.UtcNow,
            });

            int moved = manager.ReclassifyRepublishedRemovedMaps();

            Assert.Equal(1, moved);
            Assert.False(File.Exists(removedPath));
            Assert.True(File.Exists(
                Path.Combine(_songsDirectory, "OLD_VERSIONS", "1-v1-old.synth")));
        }

        [Fact]
        public void ReclassifyRepublishedRemovedMaps_MovesActiveCopyToOldVersions()
        {
            string activePath = CreateMap("1-v1-old.synth", 1, "shared-hash");
            string replacementPath = CreateMap("2-v1-new.synth", 2, "shared-hash");
            string removedDirectory = Path.Combine(_songsDirectory, "REMOVED");
            Directory.CreateDirectory(removedDirectory);
            string removedPath = Path.Combine(removedDirectory, "1-v1-old.synth");
            File.Copy(activePath, removedPath);
            var manager = CreateManager();
            manager.customFileManager.db.TryAddMap(
                new MapMetadata(1, "shared-hash", activePath),
                _logger);
            manager.customFileManager.db.RecordContentMetadata(new ContentMetadataSnapshot
            {
                ContentKey = DownloadPolicy.FormatContentKey(ContentType.Map, 2),
                ContentType = ContentType.Map,
                SiteId = 2,
                SiteHash = "shared-hash",
                Published = true,
                Filename = "2-v1-new.synth",
                FetchedAtUtc = DateTime.UtcNow,
            });

            int moved = manager.ReclassifyRepublishedRemovedMaps();

            Assert.Equal(2, moved);
            Assert.False(File.Exists(activePath));
            Assert.False(File.Exists(removedPath));
            string archivedPath = Path.Combine(_songsDirectory, "OLD_VERSIONS", "1-v1-old.synth");
            Assert.True(File.Exists(archivedPath));
            Assert.Single(Directory.GetFiles(Path.Combine(_songsDirectory, "OLD_VERSIONS"), "*.synth"));
            Assert.True(File.Exists(replacementPath));
            Assert.Null(manager.customFileManager.db.GetFromPath(activePath));

            manager.RemoveIdenticalArchivedVersions();

            Assert.True(File.Exists(archivedPath));
            Assert.True(File.Exists(replacementPath));
        }

        [Fact]
        public void ReclassifyRepublishedRemovedMaps_AlternatesBulkRowColors()
        {
            string activePath = CreateMap("1-v1-old.synth", 1, "shared-hash");
            CreateMap("2-v1-new.synth", 2, "shared-hash");
            string removedDirectory = Path.Combine(_songsDirectory, "REMOVED");
            Directory.CreateDirectory(removedDirectory);
            File.Copy(activePath, Path.Combine(removedDirectory, "1-v1-old.synth"));
            var logger = new RowRecordingLogger();
            var manager = CreateManager(logger: logger);
            manager.customFileManager.db.TryAddMap(
                new MapMetadata(1, "shared-hash", activePath),
                logger);
            manager.customFileManager.db.RecordContentMetadata(new ContentMetadataSnapshot
            {
                ContentKey = DownloadPolicy.FormatContentKey(ContentType.Map, 2),
                ContentType = ContentType.Map,
                SiteId = 2,
                SiteHash = "shared-hash",
                Published = true,
                Filename = "2-v1-new.synth",
                FetchedAtUtc = DateTime.UtcNow,
            });

            manager.ReclassifyRepublishedRemovedMaps();

            Assert.True(logger.Rows.Count >= 2, string.Join("; ", logger.Rows));
            Assert.Equal(logger.Rows.Count, logger.Colors.Count);
            for (int index = 1; index < logger.Colors.Count; index++)
            {
                Assert.NotEqual(logger.Colors[index - 1], logger.Colors[index]);
            }
        }

        [Fact]
        public void ReclassifyRepublishedRemovedMaps_ArchivesActiveCopyWithoutRemovedFile()
        {
            string activePath = CreateMap("1-v1-old.synth", 1, "shared-hash");
            string replacementPath = CreateMap("2-v1-new.synth", 2, "shared-hash");
            var manager = CreateManager();
            manager.customFileManager.db.TryAddMap(
                new MapMetadata(1, "shared-hash", activePath),
                _logger);
            manager.customFileManager.db.RecordContentMetadata(new ContentMetadataSnapshot
            {
                ContentKey = DownloadPolicy.FormatContentKey(ContentType.Map, 2),
                ContentType = ContentType.Map,
                SiteId = 2,
                SiteHash = "shared-hash",
                Published = true,
                Filename = "2-v1-new.synth",
                FetchedAtUtc = DateTime.UtcNow,
            });

            int moved = manager.ReclassifyRepublishedRemovedMaps();

            Assert.Equal(1, moved);
            Assert.False(File.Exists(activePath));
            Assert.True(File.Exists(
                Path.Combine(_songsDirectory, "OLD_VERSIONS", "1-v1-old.synth")));
            Assert.True(File.Exists(replacementPath));
        }

        [Fact]
        public async Task DownloadBeatmapsByIdWalk_ArchivesRepublishedMapAsOldVersion()
        {
            string oldPath = CreateMap("1-v1-old.synth", 1, "shared-hash");
            using var server = new TestHttpServer();
            server.Enqueue(404, "missing");
            var manager = CreateManager(downloadUrl: server.BaseUrl + "download");
            manager.customFileManager.db.TryAddMap(
                new MapMetadata(1, "shared-hash", oldPath),
                _logger);
            manager.customFileManager.db.RecordContentMetadata(new ContentMetadataSnapshot
            {
                ContentKey = DownloadPolicy.FormatContentKey(ContentType.Map, 2),
                ContentType = ContentType.Map,
                SiteId = 2,
                SiteHash = "shared-hash",
                Published = true,
                Filename = "2-v1-new.synth",
                FetchedAtUtc = DateTime.UtcNow,
            });

            DownloadResult result = await manager.DownloadBeatmapsByIdWalk(
                1,
                1,
                2,
                CancellationToken.None);

            Assert.True(result.Success);
            Assert.False(File.Exists(oldPath));
            Assert.True(File.Exists(
                Path.Combine(_songsDirectory, "OLD_VERSIONS", "1-v1-old.synth")));
            Assert.False(Directory.Exists(Path.Combine(_songsDirectory, "REMOVED")));
            Assert.Contains(
                _logger.DebugMessages,
                message => message.Contains("republished as ID 2", StringComparison.Ordinal));
        }

        [Fact]
        public async Task ResolveDuplicateHashConflicts_ArchivesOlderAvailableCopy()
        {
            string firstPath = CreateMap("one.synth", 1, "same-hash");
            string secondPath = CreateMap("two.synth", 2, "same-hash");
            using var server = new TestHttpServer();
            server.Enqueue(
                200,
                "{\"id\":1,\"published\":true,\"hash\":\"same-hash\",\"filename\":\"one.synth\"," +
                "\"published_at\":\"2020-01-01T00:00:00Z\"}");
            server.Enqueue(
                200,
                "{\"id\":2,\"published\":true,\"hash\":\"same-hash\",\"filename\":\"two.synth\"," +
                "\"published_at\":\"2021-01-01T00:00:00Z\"}");
            var manager = CreateManager(server.BaseUrl + "beatmaps");
            manager.customFileManager.db.TryAddMap(new MapMetadata(1, "same-hash", firstPath), _logger);
            manager.customFileManager.db.TryAddMap(new MapMetadata(2, "same-hash", secondPath), _logger);

            await manager.ResolveDuplicateHashConflicts(CancellationToken.None);

            Assert.False(File.Exists(firstPath));
            Assert.True(File.Exists(Path.Combine(_songsDirectory, "OLD_VERSIONS", "one.synth")));
            Assert.True(File.Exists(secondPath));
            Assert.Equal(2, manager.customFileManager.db.GetFromHash("same-hash")!.id);
            Assert.Equal(2, server.RequestCount);
        }

        [Fact]
        public async Task ResolveDuplicateHashConflicts_KeepsBothWhenPublicationDatesAreMissing()
        {
            string firstPath = CreateMap("one.synth", 1, "same-hash");
            string secondPath = CreateMap("two.synth", 2, "same-hash");
            using var server = new TestHttpServer();
            server.Enqueue(200, "{\"id\":1,\"published\":true,\"hash\":\"same-hash\",\"filename\":\"one.synth\"}");
            server.Enqueue(200, "{\"id\":2,\"published\":true,\"hash\":\"same-hash\",\"filename\":\"two.synth\"}");
            var manager = CreateManager(server.BaseUrl + "beatmaps");
            manager.customFileManager.db.TryAddMap(new MapMetadata(1, "same-hash", firstPath), _logger);
            manager.customFileManager.db.TryAddMap(new MapMetadata(2, "same-hash", secondPath), _logger);

            await manager.ResolveDuplicateHashConflicts(CancellationToken.None);

            Assert.True(File.Exists(firstPath));
            Assert.True(File.Exists(secondPath));
            Assert.False(Directory.Exists(Path.Combine(_songsDirectory, "OLD_VERSIONS")));
            Assert.Equal(2, manager.customFileManager.db.GetFromHashAll("same-hash").Count);
            Assert.Equal(2, server.RequestCount);
        }

        [Fact]
        public async Task ArchiveSupersededInstalledVersions_MovesOldVersionsAndKeepsCurrent()
        {
            string oldPath = CreateMap("1-v1-song.synth", 1, "old-hash");
            string currentPath = CreateMap("1-v2-song.synth", 1, "new-hash");
            var manager = CreateManager();
            manager.customFileManager.db.TryAddMap(new MapMetadata(1, "old-hash", oldPath), _logger);
            manager.customFileManager.db.TryAddMap(new MapMetadata(1, "new-hash", currentPath), _logger);

            await manager.ArchiveSupersededInstalledVersions(new[]
            {
                new MapItem { id = 1, hash = "new-hash", filename = "1-v2-song.synth", published = true },
            });

            Assert.False(File.Exists(oldPath));
            Assert.True(File.Exists(currentPath));
            Assert.True(File.Exists(Path.Combine(_songsDirectory, "OLD_VERSIONS", "1-v1-song.synth")));
            Assert.Null(manager.customFileManager.db.GetFromPath(oldPath));
            Assert.NotNull(manager.customFileManager.db.GetFromPath(currentPath));
            Assert.Contains(
                manager.customFileManager.db.GetMapVersions("map:1"),
                version => version.FolderState == "OLD_VERSIONS" &&
                    version.FileName == "1-v1-song.synth" &&
                    !version.IsActive);
        }

        [Fact]
        public async Task ArchiveDraftsWithPublishedVersions_MovesOlderDraft()
        {
            string draftPath = CreateMap("DRAFT-1-v1-song.synth", 1, "draft-hash");
            string publishedPath = CreateMap("1-v2-song.synth", 1, "published-hash");
            File.SetLastWriteTimeUtc(draftPath, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(publishedPath, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            var manager = CreateManager();
            manager.customFileManager.db.TryAddMap(new MapMetadata(1, "draft-hash", draftPath), _logger);
            manager.customFileManager.db.TryAddMap(new MapMetadata(1, "published-hash", publishedPath), _logger);
            manager.customFileManager.db.SetApiMapStatus(
                publishedPath,
                published: true,
                beatSaberConvert: false,
                automapper: false);

            await manager.ArchiveDraftsWithPublishedVersions();

            Assert.False(File.Exists(draftPath));
            Assert.True(File.Exists(publishedPath));
            Assert.True(File.Exists(Path.Combine(
                _songsDirectory,
                ArchiveFolders.OldDrafts,
                "DRAFT-1-v1-song.synth")));
        }

        [Fact]
        public async Task ArchiveDraftsWithPublishedVersions_KeepsNewerDraft()
        {
            string draftPath = CreateMap("DRAFT-1-v2-song.synth", 1, "draft-hash");
            string publishedPath = CreateMap("1-v1-song.synth", 1, "published-hash");
            File.SetLastWriteTimeUtc(draftPath, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(publishedPath, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            var manager = CreateManager();
            manager.customFileManager.db.TryAddMap(new MapMetadata(1, "draft-hash", draftPath), _logger);
            manager.customFileManager.db.TryAddMap(new MapMetadata(1, "published-hash", publishedPath), _logger);
            manager.customFileManager.db.SetApiMapStatus(
                publishedPath,
                published: true,
                beatSaberConvert: false,
                automapper: false);

            await manager.ArchiveDraftsWithPublishedVersions();

            Assert.True(File.Exists(draftPath));
            Assert.True(File.Exists(publishedPath));
            Assert.False(Directory.Exists(Path.Combine(_songsDirectory, ArchiveFolders.OldDrafts)));
        }

        [Fact]
        public async Task ArchiveSupersededInstalledVersions_MovesOldDraftToOldDrafts()
        {
            string oldDraftPath = CreateMap("DRAFT-1-v1-song.synth", 1, "old-hash");
            string currentPath = CreateMap("1-v2-song.synth", 1, "new-hash");
            var manager = CreateManager();
            manager.customFileManager.db.TryAddMap(new MapMetadata(1, "old-hash", oldDraftPath), _logger);
            manager.customFileManager.db.TryAddMap(new MapMetadata(1, "new-hash", currentPath), _logger);

            await manager.ArchiveSupersededInstalledVersions(new[]
            {
                new MapItem { id = 1, hash = "new-hash", filename = "1-v2-song.synth", published = true },
            });

            Assert.False(File.Exists(oldDraftPath));
            Assert.True(File.Exists(currentPath));
            Assert.True(File.Exists(Path.Combine(
                _songsDirectory,
                ArchiveFolders.OldDrafts,
                "DRAFT-1-v1-song.synth")));
            Assert.False(Directory.Exists(Path.Combine(_songsDirectory, ArchiveFolders.OldVersions)));
        }

        [Fact]
        public async Task ArchiveSupersededInstalledVersions_KeepsNewerDraft()
        {
            string draftPath = CreateMap("DRAFT-1-v11-song.synth", 1, "draft-hash");
            string currentPath = CreateMap("1-v2-song.synth", 1, "published-hash");
            File.SetLastWriteTimeUtc(draftPath, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            var manager = CreateManager();
            manager.customFileManager.db.TryAddMap(new MapMetadata(1, "draft-hash", draftPath), _logger);
            manager.customFileManager.db.TryAddMap(new MapMetadata(1, "published-hash", currentPath), _logger);

            await manager.ArchiveSupersededInstalledVersions(new[]
            {
                new MapItem
                {
                    id = 1,
                    hash = "published-hash",
                    filename = "1-v2-song.synth",
                    published = true,
                    published_at = "2024-01-01T00:00:00Z",
                },
            });

            Assert.True(File.Exists(draftPath));
            Assert.True(File.Exists(currentPath));
            Assert.False(Directory.Exists(Path.Combine(_songsDirectory, ArchiveFolders.OldDrafts)));
        }

        [Fact]
        public async Task ArchiveSupersededInstalledVersions_IgnoresAlreadyArchivedCopies()
        {
            string currentPath = CreateMap("1-v2-song.synth", 1, "new-hash");
            string archivedSource = CreateMap("1-v1-song.synth", 1, "old-hash");
            string archiveDirectory = Path.Combine(_songsDirectory, "OLD_VERSIONS");
            Directory.CreateDirectory(archiveDirectory);
            string archivedPath = Path.Combine(archiveDirectory, "1-v1-song.synth");
            File.Move(archivedSource, archivedPath);
            var manager = CreateManager();
            manager.customFileManager.db.TryAddMap(new MapMetadata(1, "old-hash", archivedPath), _logger);
            manager.customFileManager.db.TryAddMap(new MapMetadata(1, "new-hash", currentPath), _logger);

            await manager.ArchiveSupersededInstalledVersions(new[]
            {
                new MapItem { id = 1, hash = "new-hash", filename = "1-v2-song.synth", published = true },
            });

            Assert.True(File.Exists(archivedPath));
            Assert.True(File.Exists(currentPath));
            Assert.DoesNotContain(
                _logger.ErrorMessages,
                message => message.Contains("Refusing to archive", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public async Task RemoveIdenticalMapCopies_DeletesOnlyByteIdenticalSameIdCopies()
        {
            string canonical = CreateMap("DRAFT-12639-v2-song.synth", 12639, "hash-12639");
            string hashSuffixed = Path.Combine(
                _songsDirectory,
                "DRAFT-12639-v2-song-d6ab61adce784399a285bc3b52b24730.synth");
            File.Copy(canonical, hashSuffixed);
            string different = CreateMap("DRAFT-12639-v2-other.synth", 12639, "other-hash");

            var manager = CreateManager();
            manager.Purge = true;
            manager.customFileManager.db.TryAddMap(
                new MapMetadata(12639, "hash-12639", canonical),
                _logger);

            int removed = await manager.RemoveIdenticalMapCopies();

            Assert.Equal(1, removed);
            Assert.True(File.Exists(canonical));
            Assert.False(File.Exists(hashSuffixed));
            Assert.True(File.Exists(different));
        }

        [Fact]
        public async Task RemoveIdenticalMapCopies_DeletesDuplicatesInsideOldDrafts()
        {
            string source = CreateMap("DRAFT-12639-v2-song.synth", 12639, "hash-12639");
            string archiveDirectory = Path.Combine(_songsDirectory, "OLD_DRAFTS");
            Directory.CreateDirectory(archiveDirectory);
            string canonical = Path.Combine(archiveDirectory, "DRAFT-12639-v2-song.synth");
            File.Move(source, canonical);
            string hashSuffixed = Path.Combine(
                archiveDirectory,
                "DRAFT-12639-v2-song-d6ab61adce784399a285bc3b52b24730.synth");
            File.Copy(canonical, hashSuffixed);

            string otherSource = CreateMap("DRAFT-99-v1-other.synth", 99, "hash-99");
            string otherArchive = Path.Combine(archiveDirectory, "DRAFT-99-v1-other.synth");
            File.Move(otherSource, otherArchive);

            var manager = CreateManager();
            manager.Purge = true;
            manager.customFileManager.db.TryAddMap(
                new MapMetadata(12639, "hash-12639", hashSuffixed),
                _logger);
            manager.customFileManager.db.TryAddMap(
                new MapMetadata(99, "hash-99", otherArchive),
                _logger);

            int removed = await manager.RemoveIdenticalMapCopies();

            Assert.Equal(1, removed);
            Assert.True(File.Exists(canonical));
            Assert.False(File.Exists(hashSuffixed));
            Assert.NotNull(manager.customFileManager.db.GetFromPath(canonical));
            Assert.Null(manager.customFileManager.db.GetFromPath(hashSuffixed));
            Assert.NotNull(manager.customFileManager.db.GetFromPath(otherArchive));
            string displayDirectory = Path.Combine("CustomSongs", "OLD_DRAFTS");
            Assert.Contains(
                _logger.DebugMessages,
                message => message.Contains(
                    $"Checking {displayDirectory} for identical duplicate maps...",
                    StringComparison.Ordinal));
            Assert.Contains(
                _logger.DebugMessages,
                message => message.Contains(
                    "Removed identical duplicate DRAFT-12639-v2-song-d6ab61adce784399a285bc3b52b24730.synth; " +
                    "kept DRAFT-12639-v2-song.synth.",
                    StringComparison.Ordinal));
            Assert.DoesNotContain(
                _logger.DebugMessages,
                message => message.Contains("Removed identical duplicate") &&
                    message.Contains(archiveDirectory, StringComparison.Ordinal));
        }

        [Fact]
        public async Task RemoveIdenticalMapCopies_MovesDatabaseEntryToKeptFile()
        {
            string canonical = CreateMap("7-v2-song.synth", 7, "hash-7");
            string hashSuffixed = Path.Combine(
                _songsDirectory,
                "7-v2-song-fedcba9876543210fedcba9876543210.synth");
            File.Copy(canonical, hashSuffixed);

            var manager = CreateManager();
            manager.Purge = true;
            manager.customFileManager.db.TryAddMap(
                new MapMetadata(7, "hash-7", hashSuffixed),
                _logger);

            int removed = await manager.RemoveIdenticalMapCopies();

            Assert.Equal(1, removed);
            Assert.True(File.Exists(canonical));
            Assert.False(File.Exists(hashSuffixed));
            Assert.NotNull(manager.customFileManager.db.GetFromPath(canonical));
            Assert.Null(manager.customFileManager.db.GetFromPath(hashSuffixed));
        }

        [Fact]
        public async Task RemoveIdenticalMapCopies_KeepsFilesWithoutPurge()
        {
            string canonical = CreateMap("42-v2-song.synth", 42, "hash-42");
            string hashSuffixed = Path.Combine(
                _songsDirectory,
                "42-v2-song-0123456789abcdef0123456789abcdef.synth");
            File.Copy(canonical, hashSuffixed);
            var manager = CreateManager();

            int removed = await manager.RemoveIdenticalMapCopies();

            Assert.Equal(0, removed);
            Assert.True(File.Exists(canonical));
            Assert.True(File.Exists(hashSuffixed));
            Assert.Contains(
                _logger.DebugMessages,
                message => message.Contains("pass --purge", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public async Task RemoveIdenticalMapCopies_DryRunKeepsFiles()
        {
            string canonical = CreateMap("42-v2-song.synth", 42, "hash-42");
            string hashSuffixed = Path.Combine(
                _songsDirectory,
                "42-v2-song-0123456789abcdef0123456789abcdef.synth");
            File.Copy(canonical, hashSuffixed);
            var manager = CreateManager();
            manager.customFileManager.DryRun = true;

            int removed = await manager.RemoveIdenticalMapCopies();

            Assert.Equal(0, removed);
            Assert.True(File.Exists(canonical));
            Assert.True(File.Exists(hashSuffixed));
            Assert.Contains(
                _logger.DebugMessages,
                message => message.Contains("would remove identical duplicate"));
        }

        [Fact]
        public async Task RemoveIdenticalArchivedVersions_DeletesOnlyByteIdenticalCopies()
        {
            string activePath = CreateMap("42-song.synth", 42, "hash-42");
            string archiveDirectory = Path.Combine(_songsDirectory, "OLD_VERSIONS");
            Directory.CreateDirectory(archiveDirectory);
            string identicalPath = Path.Combine(archiveDirectory, "42-song.synth");
            File.Copy(activePath, identicalPath);
            string differentPath = Path.Combine(archiveDirectory, "other.synth");
            await File.WriteAllTextAsync(differentPath, "not the same map");

            var manager = CreateManager();
            manager.Purge = true;
            manager.RemoveIdenticalArchivedVersions();

            Assert.False(File.Exists(identicalPath));
            Assert.True(File.Exists(differentPath));
            Assert.True(File.Exists(activePath));
        }

        [Fact]
        public async Task DownloadBeatmapsByIdWalk_LeavesOldVersionsForManualCopy()
        {
            string oldPath = CreateMap("1-v1-old.synth", 1, "old-hash");
            string currentPath = CreateMap("1-v2-current.synth", 1, "current-hash");
            using var server = new TestHttpServer();
            server.Enqueue(
                200,
                "{\"id\":1,\"published\":true,\"hash\":\"current-hash\"," +
                "\"filename\":\"1-v2-current.synth\"}");
            var manager = CreateManager(mapPageUrl: server.BaseUrl + "beatmaps");
            manager.customFileManager.db.TryAddMap(new MapMetadata(1, "old-hash", oldPath), _logger);
            manager.customFileManager.db.TryAddMap(new MapMetadata(1, "current-hash", currentPath), _logger);

            DownloadResult result = await manager.DownloadBeatmapsByIdWalk(
                1,
                1,
                1,
                CancellationToken.None);

            Assert.True(result.Success);
            Assert.True(File.Exists(oldPath));
            Assert.True(File.Exists(currentPath));
            Assert.False(Directory.Exists(Path.Combine(_songsDirectory, ArchiveFolders.OldVersions)));
        }

        [Fact]
        public async Task DownloadBeatmapsByIdWalk_CachesConfirmedMissingIds()
        {
            using var server = new TestHttpServer();
            server.Enqueue(404, "missing");
            var manager = CreateManager(downloadUrl: server.BaseUrl + "download");

            DownloadResult first = await manager.DownloadBeatmapsByIdWalk(
                1,
                1,
                1,
                CancellationToken.None);

            Assert.True(first.Success);
            Assert.Equal(1, server.RequestCount);

            var secondManager = CreateManager(downloadUrl: server.BaseUrl + "download");
            await secondManager.customFileManager.db.Load();
            DownloadResult second = await secondManager.DownloadBeatmapsByIdWalk(
                1,
                1,
                1,
                CancellationToken.None);

            Assert.True(second.Success);
            Assert.Equal(1, server.RequestCount);
            Assert.Contains(_logger.DebugMessages, message => message.Contains("1 cached"));
        }


        [Fact]
        public async Task DownloadBeatmapsByIdWalk_MarksAnInstalledMapMissing()
        {
            using var server = new TestHttpServer();
            server.Enqueue(404, "missing");
            string mapPath = CreateMap("4998-song.synth", 4998, "hash-4998");
            var manager = CreateManager(mapPageUrl: server.BaseUrl + "beatmaps");
            manager.customFileManager.db.TryAddMap(
                new MapMetadata(4998, "hash-4998", mapPath),
                _logger);

            DownloadResult result = await manager.DownloadBeatmapsByIdWalk(
                4998,
                4998,
                4998,
                CancellationToken.None);

            Assert.True(result.Success);
            Assert.True(manager.customFileManager.db.IsApiMapConfirmedMissing(4998));
            Assert.True(manager.customFileManager.db.IsContentRemoved(ContentType.Map, 4998));
            Assert.True(File.Exists(mapPath));
            Assert.True(File.Exists(Path.Combine(_songsDirectory, "REMOVED", "4998-song.synth")));
        }

        [Fact]
        public async Task GetMapAvailability_SkipsCachedMissingIds()
        {
            var manager = CreateManager();
            manager.customFileManager.db.SetApiMapAvailability(42, false);

            var availability = await manager.GetMapAvailability(new[] { 42 });

            Assert.False(availability[42]);
            Assert.Contains(
                _logger.DebugMessages,
                message => message.Contains("Confirmed missing beatmap ID 42") &&
                           message.Contains("local=none"));
            Assert.Contains(
                _logger.DebugMessages,
                message => message.Contains("already confirmed missing"));
        }

        [Fact]
        public async Task DownloadBeatmapsByIdWalk_TombstonesAConfirmedRemoval()
        {
            using var server = new TestHttpServer();
            server.Enqueue(404, "missing");
            var manager = CreateManager(downloadUrl: server.BaseUrl + "download");
            manager.customFileManager.db.SetApiMapAvailability(1, true);

            DownloadResult first = await manager.DownloadBeatmapsByIdWalk(
                1,
                1,
                1,
                CancellationToken.None);

            Assert.True(first.Success);
            Assert.Equal(1, server.RequestCount);
            Assert.True(manager.customFileManager.db.IsContentRemoved(ContentType.Map, 1));

            DownloadResult second = await manager.DownloadBeatmapsByIdWalk(
                1,
                1,
                1,
                CancellationToken.None);

            Assert.True(second.Success);
            Assert.Equal(1, server.RequestCount);
            Assert.Contains(_logger.DebugMessages, message => message.Contains("Removed: 1"));
        }

        private SynthriderzDownloadManager CreateManager(
            string? mapPageUrl = null,
            string? downloadUrl = null,
            ILogHandler? logger = null)
        {
            logger ??= _logger;
            return new TestDownloadManager(
                logger,
                new CustomFileManager(logger),
                mapPageUrl,
                downloadUrl);
        }

        private string CreateMap(string fileName, int id, string hash)
        {
            string path = Path.Combine(_songsDirectory, fileName);
            using var archive = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create);
            var metadata = archive.CreateEntry("synthriderz.meta.json");
            using (var writer = new StreamWriter(metadata.Open()))
            {
                writer.Write($"{{\"id\":{id},\"hash\":\"{hash}\"}}");
            }

            var beatmap = archive.CreateEntry("beatmap.meta.json");
            using (var writer = new StreamWriter(beatmap.Open()))
            {
                writer.Write("{\"Name\":\"Song\"}");
            }

            return path;
        }

        private static (MapItem Draft, MapItem Published) Duplicate(int id, string hash, string fileName) =>
            (new MapItem { id = id, hash = hash, filename = fileName },
             new MapItem { id = id + 100, hash = "published-hash", filename = "published.synth" });

        private sealed class RowRecordingLogger : ILogHandler, IRowLogHandler
        {
            public List<string> Rows { get; } = new();
            public List<string> DebugMessages { get; } = new();
            public List<ConsoleColor> Colors { get; } = new();

            public void DebugLog(string message) => DebugMessages.Add(message);

            public void ErrorLog(string message) => DebugMessages.Add("ERROR: " + message);

            public void RowLog(
                string message,
                RowColorAlternator alternator,
                ConsoleColor baseColor = ConsoleOutput.BodyColor)
            {
                Rows.Add(message);
                Colors.Add(alternator.Next(baseColor));
            }
        }

        private sealed class TestDownloadManager : SynthriderzDownloadManager
        {
            private readonly string? _mapPageUrl;
            private readonly string? _downloadUrl;

            public TestDownloadManager(
                ILogHandler logger,
                CustomFileManager customFileManager,
                string? mapPageUrl,
                string? downloadUrl)
                : base(logger, customFileManager)
            {
                _mapPageUrl = mapPageUrl;
                _downloadUrl = downloadUrl;
            }

            public override string MapPageUrl => _mapPageUrl ?? base.MapPageUrl;

            public override string GetDownloadUrl(int id) => _downloadUrl ?? base.GetDownloadUrl(id);
        }
    }
}
