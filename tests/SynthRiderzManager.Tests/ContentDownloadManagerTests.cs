using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SynthRiderzManager.Content;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using Xunit;

namespace SynthRiderzManager.Tests
{
    [Collection("FileUtils")]
    [Trait("Category", "Network")]
    public sealed class ContentDownloadManagerTests : IDisposable
    {
        private readonly string _directory;
        private readonly string _persistentDirectory;
        private readonly string _contentRoot;
        private readonly string _originalContentDirectory = FileUtils.OverrideSynthCustomContentDir;
        private readonly string _originalPersistentDirectory = FileUtils.OverridePersistentFolder;
        private readonly TestLogger _logger = new();

        public ContentDownloadManagerTests()
        {
            _directory = Path.Combine(Path.GetTempPath(), "srtimestamp-content-" + Guid.NewGuid().ToString("N"));
            _persistentDirectory = Path.Combine(_directory, "persistent");
            _contentRoot = Path.Combine(_directory, "SynthRidersUC");
            Directory.CreateDirectory(Path.Combine(_contentRoot, "CustomSongs"));
            Directory.CreateDirectory(_persistentDirectory);
            FileUtils.OverrideSynthCustomContentDir = _contentRoot;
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
        public async Task DownloadAsync_StageDownloadsPublishedItemsAndSkipsUnpublished()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, """
                [
                  {"id":1,"published":true,"filename_original":"stage-one.stage","download_url":"/api/models/stages/1/download"},
                  {"id":2,"published":false,"filename_original":"stage-two.stage","download_url":"/api/models/stages/2/download"}
                ]
                """);
            server.Enqueue(200, "stage payload");
            var manager = CreateManager(server);

            ContentDownloadResult result = await manager.DownloadAsync(
                ContentType.Stage,
                includeUnpublished: false,
                dryRun: false,
                CancellationToken.None);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(1, result.Found);
            Assert.Equal(1, result.Downloaded);
            Assert.Equal(1, result.Skipped);
            Assert.Equal("stage payload", await File.ReadAllTextAsync(
                Path.Combine(FileUtils.CustomStagesPath, "stage-one (#1) (Remastered v2).stage")));
        }

        [Fact]
        public async Task DownloadAsync_SkipsLegacyQuestStageOnModernRoot()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, """
                [{"id":1,"published":true,"filename_original":"legacy.stagequest","download_url":"/api/models/stages/1/download"}]
                """);
            server.Enqueue(200, "legacy stage payload");
            var manager = CreateManager(server);

            ContentDownloadResult result = await manager.DownloadAsync(
                ContentType.Stage,
                includeUnpublished: false,
                dryRun: false,
                CancellationToken.None);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(0, result.Downloaded);
            Assert.Equal(1, result.LegacySkipped);
            Assert.False(File.Exists(Path.Combine(FileUtils.CustomStagesPath, "legacy.stagequest")));
        }

        [Fact]
        public async Task DownloadAsync_SkipsStagesMarkedLegacyByTheApi()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, """
                [{"id":2,"published":true,"legacy":true,"filename_original":"stage-two.stage","download_url":"/api/models/stages/2/download"}]
                """);
            var manager = CreateManager(server);

            ContentDownloadResult result = await manager.DownloadAsync(
                ContentType.Stage,
                includeUnpublished: false,
                dryRun: false,
                CancellationToken.None);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(0, result.Downloaded);
            Assert.Equal(1, result.LegacySkipped);
        }

        [Fact]
        public async Task DownloadAsync_RecordsVoteHistoryInTheSharedCache()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, """
                [{"id":5,"version":2,"hash":"stage-hash","published":true,"upvote_count":12,"downvote_count":3,"vote_diff":9,"download_count":44,"rating":"0.75","filename_original":"stage-five.stage","download_url":"/api/models/stages/5/download"}]
                """);
            server.Enqueue(200, "stage payload");
            var database = new LocalDatabase(_logger);
            var manager = new ContentDownloadManager(
                _logger,
                new ContentApiSource(server.BaseUrl),
                database: database);

            ContentDownloadResult result = await manager.DownloadAsync(
                ContentType.Stage,
                includeUnpublished: false,
                dryRun: false,
                CancellationToken.None);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Contains(
                _logger.DebugMessages,
                message => message.StartsWith("Content Reconciliation:", StringComparison.Ordinal));
            VoteIdentity identity = Assert.Single(database.GetVoteIdentitiesCopy("stage:5"));
            Assert.Equal(2, identity.SiteVersion);
            VoteHistoryBucket bucket = Assert.Single(database.GetVoteHistoryCopy("stage:5"));
            Assert.Equal(12, bucket.UpvoteCount);
            Assert.Equal(3, bucket.DownvoteCount);
            Assert.Equal(44, bucket.DownloadCount);
        }

        [Fact]
        public async Task DownloadAsync_AllIncludesUnpublishedItems()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, """
                [{"id":3,"published":false,"filename_original":"stage-three.stage","download_url":"/api/models/stages/3/download"}]
                """);
            server.Enqueue(200, "payload");
            var manager = CreateManager(server);

            ContentDownloadResult result = await manager.DownloadAsync(
                ContentType.Stage,
                includeUnpublished: true,
                dryRun: false,
                CancellationToken.None);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(1, result.Found);
            Assert.Equal(1, result.Downloaded);
            Assert.True(File.Exists(Path.Combine(FileUtils.CustomStagesPath, "stage-three (#3) (Remastered v2).stage")));
        }

        [Fact]
        public async Task DownloadAsync_AvatarUsesTheClassicFolderWhenItExists()
        {
            Directory.CreateDirectory(Path.Combine(_contentRoot, "Avatars"));
            using var server = new TestHttpServer();
            server.Enqueue(200, """
                [{"id":4,"published":true,"filename_original":"avatar.vrm","download_url":"/api/models/avatars/4/download"}]
                """);
            server.Enqueue(200, "vrm");
            var manager = CreateManager(server);

            ContentDownloadResult result = await manager.DownloadAsync(
                ContentType.Avatar,
                includeUnpublished: false,
                dryRun: false,
                CancellationToken.None);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.True(File.Exists(Path.Combine(_contentRoot, "Avatars", "4-avatar.vrm")));
            Assert.False(Directory.Exists(Path.Combine(_contentRoot, "CustomAvatars")));
        }

        [Fact]
        public async Task DownloadAsync_PlaylistUsesThePlaylistFolder()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, """
                [{"id":5,"published":true,"filename_original":"mix.playlist","download_url":"/api/playlists/5/download"}]
                """);
            server.Enqueue(200, "{}");
            var manager = CreateManager(server);

            ContentDownloadResult result = await manager.DownloadAsync(
                ContentType.Playlist,
                includeUnpublished: false,
                dryRun: false,
                CancellationToken.None);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.True(File.Exists(Path.Combine(FileUtils.CustomPlaylistsPath, "5-mix.playlist")));
        }


        [Fact]
        public async Task DownloadAsync_UsesTheResponseFilenameForStages()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, """
                [{"id":8,"published":true,"filename_original":null,"download_url":"/api/models/stages/8/download"}]
                """);
            server.EnqueueWithFileName(200, "stage", "epic%20twilight.stage");
            var manager = CreateManager(server);

            ContentDownloadResult result = await manager.DownloadAsync(
                ContentType.Stage,
                includeUnpublished: false,
                dryRun: false,
                CancellationToken.None);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.True(File.Exists(Path.Combine(FileUtils.CustomStagesPath, "epic twilight (#8) (Remastered v2).stage")));
        }

        [Fact]
        public async Task DownloadAsync_ReportsProgressForEachItem()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, """
                [
                  {"id":41,"published":true,"filename_original":"first.stage","download_url":"/api/models/stages/41/download"},
                  {"id":42,"published":true,"filename_original":"second.stage","download_url":"/api/models/stages/42/download"}
                ]
                """);
            server.Enqueue(200, "first");
            server.Enqueue(200, "second");
            var logger = new ProgressRecordingLogger();
            var manager = new ContentDownloadManager(
                logger,
                new ContentApiSource(server.BaseUrl));

            ContentDownloadResult result = await manager.DownloadAsync(
                ContentType.Stage,
                includeUnpublished: false,
                dryRun: false,
                CancellationToken.None);

            Assert.True(result.Success);
            Assert.Contains(logger.ProgressMessages, message => message.Contains("1/2: stage 41"));
            Assert.Contains(logger.ProgressMessages, message => message.Contains("2/2: stage 42"));
            Assert.Contains(
                logger.ProgressMessages,
                message => message.Contains("Downloaded stage 41") &&
                    message.Contains("first (#41)"));
            Assert.Contains(
                logger.ProgressMessages,
                message => message.Contains("Downloaded stage 42") &&
                    message.Contains("second (#42)"));
            Assert.Contains(
                logger.ProgressMessages,
                message => message == "Processed 2/2 stage items.");
        }

        [Fact]
        public async Task DownloadAsync_NormalizesPlaylistNameEvenWhenResponseNameHasInvalidCharacters()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, """
                [{"id":3134,"name":"HOLY S***!","published":true,"download_url":"/api/playlists/3134/download"}]
                """);
            server.EnqueueWithFileName(200, "{}", "HOLY%20S***!.playlist");
            var manager = CreateManager(server);

            ContentDownloadResult result = await manager.DownloadAsync(
                ContentType.Playlist,
                includeUnpublished: false,
                dryRun: false,
                CancellationToken.None);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(1, result.Downloaded);
            Assert.True(File.Exists(Path.Combine(
                FileUtils.CustomPlaylistsPath,
                "3134-HOLY-S.playlist")));
        }

        [Fact]
        public async Task DownloadAsync_DryRunPlansWithoutWritingOrDownloading()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, """
                [{"id":6,"published":true,"filename_original":"dry.stage","download_url":"/api/models/stages/6/download"}]
                """);
            var manager = CreateManager(server);

            ContentDownloadResult result = await manager.DownloadAsync(
                ContentType.Stage,
                includeUnpublished: false,
                dryRun: true,
                CancellationToken.None);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(1, result.Planned);
            Assert.Equal(0, result.Downloaded);
            Assert.Equal(1, server.RequestCount);
            Assert.False(File.Exists(Path.Combine(FileUtils.CustomStagesPath, "dry.stage")));
        }

        [Fact]
        public async Task DownloadAsync_RejectsUnsupportedFilenames()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, """
                [{"id":7,"published":true,"filename_original":"payload.exe","download_url":"/api/models/stages/7/download"}]
                """);
            server.Enqueue(200, "bad");
            var manager = CreateManager(server);

            ContentDownloadResult result = await manager.DownloadAsync(
                ContentType.Stage,
                includeUnpublished: false,
                dryRun: false,
                CancellationToken.None);

            Assert.False(result.Success);
            Assert.Equal(1, result.Failed);
            Assert.Empty(Directory.Exists(FileUtils.CustomStagesPath)
                ? Directory.GetFiles(FileUtils.CustomStagesPath)
                : Array.Empty<string>());
        }

        [Fact]
        public async Task DownloadAsync_ReturnsFailureWhenTheListingFails()
        {
            using var server = new TestHttpServer();
            server.Enqueue(404, "missing");
            var manager = CreateManager(server);

            ContentDownloadResult result = await manager.DownloadAsync(
                ContentType.Stage,
                includeUnpublished: false,
                dryRun: false,
                CancellationToken.None);

            Assert.False(result.Success);
            Assert.Equal(1, result.Failed);
        }


        [Fact]
        public async Task DownloadAsync_SkipsBlockedUploaders()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, """
                [{"id":10,"published":true,"filename_original":"blocked.stage","download_url":"/api/models/stages/10/download","user":{"id":7,"username":"uploader"}}]
                """);
            var settings = new DownloadPolicySettings();
            settings.BlockedUploaders.Add(new UploaderBlockEntry { UserId = 7 });
            var manager = new ContentDownloadManager(
                _logger,
                new ContentApiSource(server.BaseUrl),
                new DownloadPolicy(settings));

            ContentDownloadResult result = await manager.DownloadAsync(
                ContentType.Stage,
                includeUnpublished: false,
                dryRun: false,
                CancellationToken.None);

            Assert.True(result.Success);
            Assert.Equal(1, result.PolicySkipped);
            Assert.Equal(0, result.Downloaded);
            Assert.Equal(1, server.RequestCount);
            Assert.Contains(_logger.WarningMessages, message => message.Contains("Skipped by policy"));
        }

        [Fact]
        public async Task DownloadAsync_BypassPolicyReportsAndDownloads()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, """
                [{"id":11,"published":true,"filename_original":"blocked.stage","download_url":"/api/models/stages/11/download","user":{"id":7,"username":"uploader"}}]
                """);
            server.Enqueue(200, "stage");
            var settings = new DownloadPolicySettings();
            settings.BlockedUploaders.Add(new UploaderBlockEntry { UserId = 7 });
            var manager = new ContentDownloadManager(
                _logger,
                new ContentApiSource(server.BaseUrl),
                new DownloadPolicy(settings));

            ContentDownloadResult result = await manager.DownloadAsync(
                ContentType.Stage,
                includeUnpublished: false,
                dryRun: false,
                CancellationToken.None,
                bypassPolicy: true);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(1, result.Downloaded);
            Assert.Contains(_logger.WarningMessages, message => message.Contains("Would have failed policy"));
        }


        [Fact]
        public async Task DownloadAsync_SkipsDraftsUnlessUnpublishedAreIncluded()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, """
                [
                  {"id":20,"published":true,"is_draft":true,"filename_original":"draft.stage","download_url":"/api/models/stages/20/download"},
                  {"id":21,"published":true,"filename_original":"published.stage","download_url":"/api/models/stages/21/download"}
                ]
                """);
            server.Enqueue(200, "published payload");
            var manager = CreateManager(server);

            ContentDownloadResult result = await manager.DownloadAsync(
                ContentType.Stage,
                includeUnpublished: false,
                dryRun: false,
                CancellationToken.None);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(1, result.Found);
            Assert.Equal(1, result.Downloaded);
            Assert.Equal(1, result.Skipped);
            Assert.False(File.Exists(Path.Combine(FileUtils.CustomStagesPath, "draft (#20) (Remastered v2).stage")));
            Assert.True(File.Exists(Path.Combine(FileUtils.CustomStagesPath, "published (#21) (Remastered v2).stage")));
        }

        [Fact]
        public async Task DownloadAsync_RecordsMd5LengthAndFileWriteTime()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, """
                [{"id":9,"published":true,"filename_original":"stage-nine.stage","download_url":"/api/models/stages/9/download"}]
                """);
            server.Enqueue(200, "stage payload");
            var database = new LocalDatabase(_logger);
            var manager = new ContentDownloadManager(
                _logger,
                new ContentApiSource(server.BaseUrl),
                database: database);

            ContentDownloadResult result = await manager.DownloadAsync(
                ContentType.Stage,
                includeUnpublished: false,
                dryRun: false,
                CancellationToken.None);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            ContentFileRecord record = Assert.Single(
                database.GetContentFilesCopy(ContentType.Stage, 9));
            Assert.Equal("ea95ebf131ebfc58874335112cfa5679", record.Md5);
            Assert.Equal(13, record.Length);
            Assert.Equal(File.GetLastWriteTimeUtc(record.FilePath).Ticks, record.LastWriteTimeUtcTicks);
            Assert.Equal(record.Md5, database.GetCachedContentFileMd5(record.FilePath));
        }

        [Fact]
        public async Task DownloadAsync_UpdateExistingTimestampsRefreshesInstalledStage()
        {
            Directory.CreateDirectory(FileUtils.CustomStagesPath);
            string stagePath = Path.Combine(FileUtils.CustomStagesPath, "stage-existing.stage");
            await File.WriteAllTextAsync(stagePath, "stage payload");
            var database = new LocalDatabase(_logger);
            database.RecordContentFile(new ContentFileRecord
            {
                ContentKey = DownloadPolicy.FormatContentKey(ContentType.Stage, 77),
                ContentType = ContentType.Stage,
                ContentId = 77,
                FilePath = stagePath,
                Sha256 = "existing",
                Length = 13,
                Status = "installed",
                IsPrimary = true,
                FirstSeenAtUtc = DateTime.UtcNow,
                LastSeenAtUtc = DateTime.UtcNow,
            });

            using var server = new TestHttpServer();
            server.Enqueue(200, """
                [{"id":77,"published":false,"published_at":"2023-07-06T15:20:40Z","filename_original":"stage-existing.stage","download_url":"/api/models/stages/77/download"}]
                """);
            var manager = new ContentDownloadManager(
                _logger,
                new ContentApiSource(server.BaseUrl),
                database: database);

            ContentDownloadResult result = await manager.DownloadAsync(
                ContentType.Stage,
                includeUnpublished: false,
                dryRun: false,
                CancellationToken.None,
                updateExistingTimestamps: true);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(0, result.Downloaded);
            Assert.Equal(1, result.Refreshed);
            DateTime expected = new(2023, 7, 6, 15, 20, 40, DateTimeKind.Utc);
            Assert.True(FileUtils.TryGetDateModifiedUtc(stagePath, _logger, out DateTime actual));
            Assert.Equal(expected, actual);
            ContentFileRecord refreshed = Assert.Single(database.GetContentFilesCopy(ContentType.Stage, 77));
            Assert.Equal(TimestampStates.Applied, refreshed.Timestamp?.State);
            Assert.Equal(expected, refreshed.Timestamp?.DesiredTimestampUtc);
        }

        [Fact]
        public async Task DownloadAsync_RecordsTheDownloadedFileInTheLocalLibrary()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, """
                [{"id":30,"published":true,"filename_original":"stage-thirty.stage","download_url":"/api/models/stages/30/download"}]
                """);
            server.Enqueue(200, "stage thirty payload");
            var database = new LocalDatabase(_logger);
            var manager = new ContentDownloadManager(
                _logger,
                new ContentApiSource(server.BaseUrl),
                database: database);

            ContentDownloadResult result = await manager.DownloadAsync(
                ContentType.Stage,
                includeUnpublished: false,
                dryRun: false,
                CancellationToken.None);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            ContentFileRecord record = Assert.Single(database.GetContentFilesCopy(ContentType.Stage, 30));
            Assert.Equal(ContentType.Stage, record.ContentType);
            Assert.Equal("stage-thirty (#30) (Remastered v2).stage", Path.GetFileName(record.FilePath));
            Assert.Equal("stage thirty payload".Length, record.Length);
            Assert.Equal(64, record.Sha256.Length);
            Assert.True(record.IsPrimary);
            Assert.Equal("installed", record.Status);
            Assert.Equal("stage", record.FileRole);
            Assert.False(string.IsNullOrWhiteSpace(record.VoteIdentityId));
        }

        [Fact]
        public async Task DownloadAsync_RecheckRemovedClearsTheTombstone()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, """
                [{"id":31,"published":true,"filename_original":"stage-thirty-one.stage","download_url":"/api/models/stages/31/download"}]
                """);
            server.Enqueue(200, "payload");
            var database = new LocalDatabase(_logger);
            database.MarkContentRemoved(ContentType.Stage, 31, DateTime.UtcNow);
            var manager = new ContentDownloadManager(
                _logger,
                new ContentApiSource(server.BaseUrl),
                database: database);

            ContentDownloadResult result = await manager.DownloadAsync(
                ContentType.Stage,
                includeUnpublished: false,
                dryRun: false,
                CancellationToken.None,
                recheckRemoved: true);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.False(database.IsContentRemoved(ContentType.Stage, 31));
            Assert.Null(database.GetContentTombstone(ContentType.Stage, 31));
        }

        [Fact]
        public async Task DownloadAsync_QuestPlatformDownloadsStagedroidFile()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, """
                [{"id":9,"published":true,"download_url":"/api/models/stages/9/download","files":[
                  {"id":10,"platform":"pc","version":2,"file":{"id":100,"filename":"pc.stage","extension":".stage"}},
                  {"id":11,"platform":"quest","version":2,"file":{"id":101,"filename":"quest.stagedroid","extension":".stagedroid"}}
                ]}]
                """);
            server.Enqueue(200, "quest payload");
            var manager = CreateManager(server);

            ContentDownloadResult result = await manager.DownloadAsync(
                ContentType.Stage,
                includeUnpublished: false,
                dryRun: false,
                CancellationToken.None,
                stagePlatforms: StagePlatformSelection.Quest);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(1, result.Downloaded);
            Assert.Contains(
                server.RequestUrls,
                url => url.Contains("file_id=101", StringComparison.Ordinal));
            Assert.DoesNotContain(
                server.RequestUrls,
                url => url.Contains("file_id=100", StringComparison.Ordinal));
            string[] files = Directory.GetFiles(FileUtils.CustomStagesPath);
            string file = Assert.Single(files);
            Assert.EndsWith(".stagedroid", file, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task DownloadAsync_BothStagePlatformsDownloadsPcAndQuest()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, """
                [{"id":9,"published":true,"download_url":"/api/models/stages/9/download","files":[
                  {"id":10,"platform":"pc","version":2,"file":{"id":100,"filename":"pc.stage","extension":".stage"}},
                  {"id":11,"platform":"quest","version":2,"file":{"id":101,"filename":"quest.stagedroid","extension":".stagedroid"}}
                ]}]
                """);
            server.Enqueue(200, "pc payload");
            server.Enqueue(200, "quest payload");
            var manager = CreateManager(server);

            ContentDownloadResult result = await manager.DownloadAsync(
                ContentType.Stage,
                includeUnpublished: false,
                dryRun: false,
                CancellationToken.None,
                stagePlatforms: StagePlatformSelection.Both);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(2, result.Downloaded);
            Assert.Equal(3, server.RequestCount);
            string[] files = Directory.GetFiles(FileUtils.CustomStagesPath);
            Assert.Equal(2, files.Length);
            Assert.Contains(files, file => file.EndsWith(".stage", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(files, file => file.EndsWith(".stagedroid", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public async Task DownloadAsync_CurrentStageWithLegacyFilesDownloadsAllRequestedVariants()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, """
                [{"id":9,"name":"Stage Nine","published":true,"user":{"id":1,"username":"Mapper"},
                  "download_url":"/api/models/stages/9/download","files":[
                  {"id":10,"platform":"pc","version":2,"file":{"id":100,"filename":"current.stage","extension":".stage"}},
                  {"id":11,"platform":"quest","version":2,"file":{"id":101,"filename":"current.stagedroid","extension":".stagedroid"}},
                  {"id":12,"platform":"pc","version":1,"file":{"id":102,"filename":"legacy.stage","extension":".stage"}},
                  {"id":13,"platform":"quest","version":1,"file":{"id":103,"filename":"legacy.stagequest","extension":".stagequest"}}
                ]}]
                """);
            server.Enqueue(200, "current pc payload");
            server.Enqueue(200, "current quest payload");
            server.Enqueue(200, "legacy pc payload");
            server.Enqueue(200, "legacy quest payload");
            var manager = CreateManager(server);

            ContentDownloadResult result = await manager.DownloadAsync(
                ContentType.Stage,
                includeUnpublished: false,
                dryRun: false,
                CancellationToken.None,
                stagePlatforms: StagePlatformSelection.Both,
                legacyStagePlatforms: StagePlatformSelection.Both);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            string[] files = Directory.GetFiles(FileUtils.CustomStagesPath);
            Assert.True(
                result.Downloaded == 4,
                $"Downloaded={result.Downloaded}; files={string.Join(",", files)}; " +
                string.Join(" | ", _logger.DebugMessages));
            Assert.Equal(4, files.Length);
            Assert.Contains(files, file => file.EndsWith("Stage Nine (v2) by Mapper (#9) (Remastered v2).stage", StringComparison.Ordinal));
            Assert.Contains(files, file => file.EndsWith("Stage Nine (v2) by Mapper (#9) (Remastered v2).stagedroid", StringComparison.Ordinal));
            Assert.Contains(files, file => file.EndsWith("Stage Nine (v1) by Mapper (#9) (Remastered v2).stage", StringComparison.Ordinal));
            Assert.Contains(files, file => file.EndsWith("Stage Nine (v1) by Mapper (#9) (Legacy v1).stagequest", StringComparison.Ordinal));
        }

        [Fact]
        public async Task DownloadAsync_DryRunReportsStageNameCreatorAndVariant()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, """
                [{"id":9,"name":"Stage Nine","published":true,"user":{"id":1,"username":"Mapper"},
                  "download_url":"/api/models/stages/9/download","files":[
                  {"id":10,"platform":"pc","version":2,"file":{"id":100,"filename":"current.stage","extension":".stage"}}
                ]}]
                """);
            var manager = CreateManager(server);

            ContentDownloadResult result = await manager.DownloadAsync(
                ContentType.Stage,
                includeUnpublished: false,
                dryRun: true,
                CancellationToken.None,
                stagePlatforms: StagePlatformSelection.Pc);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(1, result.Planned);
            Assert.Contains(
                _logger.DebugMessages,
                message => message.Contains("stage 9", StringComparison.Ordinal) &&
                    message.Contains("Stage Nine", StringComparison.Ordinal) &&
                    message.Contains("Mapper", StringComparison.Ordinal) &&
                    message.Contains("[PC current v2.stage]", StringComparison.Ordinal));
        }

        [Fact]
        public async Task DownloadAsync_LegacyStagesDownloadsPcAndStagequest()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, """
                [{"id":9,"published":true,"legacy":true,"download_url":"/api/models/stages/9/download","files":[
                  {"id":10,"platform":"pc","version":1,"file":{"id":100,"filename":"legacy.spinstage","extension":".spinstage"}},
                  {"id":11,"platform":"quest","version":1,"file":{"id":101,"filename":"legacy.stagequest","extension":".stagequest"}}
                ]}]
                """);
            server.Enqueue(200, "legacy pc payload");
            server.Enqueue(200, "legacy quest payload");
            var manager = CreateManager(server);

            ContentDownloadResult result = await manager.DownloadAsync(
                ContentType.Stage,
                includeUnpublished: false,
                dryRun: false,
                CancellationToken.None,
                stagePlatforms: StagePlatformSelection.Pc,
                legacyStagePlatforms: StagePlatformSelection.Both);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(2, result.Downloaded);
            Assert.Equal(3, server.RequestCount);
            string[] files = Directory.GetFiles(FileUtils.CustomStagesPath);
            Assert.Contains(files, file => file.EndsWith(".spinstage", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(files, file => file.EndsWith(".stagequest", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public async Task DownloadAsync_ReusesPrimaryStageWithMatchingApiFileSize()
        {
            Directory.CreateDirectory(FileUtils.CustomStagesPath);
            string existingPath = Path.Combine(FileUtils.CustomStagesPath, "9-existing.stage");
            await File.WriteAllTextAsync(existingPath, "stage payload");
            long length = new FileInfo(existingPath).Length;
            var database = new LocalDatabase(_logger);
            database.RecordContentFile(new ContentFileRecord
            {
                ContentKey = DownloadPolicy.FormatContentKey(ContentType.Stage, 9),
                FileRole = "stage",
                ContentType = ContentType.Stage,
                ContentId = 9,
                FilePath = existingPath,
                Length = length,
                Status = "installed",
                IsPrimary = true,
                FirstSeenAtUtc = DateTime.UtcNow,
                LastSeenAtUtc = DateTime.UtcNow,
            });
            using var server = new TestHttpServer();
            server.Enqueue(
                200,
                "[{\"id\":9,\"published\":true," +
                "\"download_url\":\"/api/models/stages/9/download\",\"files\":[" +
                "{\"id\":10,\"platform\":\"pc\",\"version\":2," +
                "\"file\":{\"id\":100,\"filename\":\"pc.stage\"," +
                "\"extension\":\".stage\",\"filesize\":" + length + "}}]}]");
            var manager = new ContentDownloadManager(
                _logger,
                new ContentApiSource(server.BaseUrl),
                database: database);

            ContentDownloadResult result = await manager.DownloadAsync(
                ContentType.Stage,
                includeUnpublished: false,
                dryRun: false,
                CancellationToken.None);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(1, result.Reused);
            Assert.Equal(0, result.Downloaded);
            Assert.Equal(1, server.RequestCount);
        }

        [Fact]
        public async Task DownloadAsync_ReusedFileUpdatesTimestamp()
        {
            Directory.CreateDirectory(FileUtils.CustomStagesPath);
            string existingPath = Path.Combine(FileUtils.CustomStagesPath, "9-existing.stage");
            await File.WriteAllTextAsync(existingPath, "stage payload");
            File.SetLastWriteTimeUtc(existingPath, new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            var database = new LocalDatabase(_logger);
            database.RecordContentFile(new ContentFileRecord
            {
                ContentKey = DownloadPolicy.FormatContentKey(ContentType.Stage, 9),
                VoteIdentityId = VoteIdentityKey.Create(
                    DownloadPolicy.FormatContentKey(ContentType.Stage, 9),
                    0,
                    null,
                    null),
                FileRole = "stage",
                ContentType = ContentType.Stage,
                ContentId = 9,
                FilePath = existingPath,
                Status = "installed",
                IsPrimary = true,
                FirstSeenAtUtc = DateTime.UtcNow,
                LastSeenAtUtc = DateTime.UtcNow,
            });
            using var server = new TestHttpServer();
            server.Enqueue(200, """
                [{"id":9,"published":true,"published_at":"2024-01-02T03:04:05Z","download_url":"/api/models/stages/9/download"}]
                """);
            var manager = new ContentDownloadManager(
                _logger,
                new ContentApiSource(server.BaseUrl),
                database: database);

            ContentDownloadResult result = await manager.DownloadAsync(
                ContentType.Stage,
                includeUnpublished: false,
                dryRun: false,
                CancellationToken.None);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(1, result.Reused);
            Assert.Equal(0, result.Downloaded);
            Assert.Equal(
                new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc),
                File.GetLastWriteTimeUtc(existingPath));
        }

        [Fact]
        public async Task DownloadAsync_RejectsMaps()
        {
            var manager = new ContentDownloadManager(_logger);

            await Assert.ThrowsAsync<ArgumentException>(() => manager.DownloadAsync(
                ContentType.Map,
                includeUnpublished: false,
                dryRun: true,
                CancellationToken.None));
        }

        [Fact]
        public async Task DownloadAsync_ReusesRenamedFileWithMatchingVoteIdentity()
        {
            Directory.CreateDirectory(FileUtils.CustomStagesPath);
            string renamedPath = Path.Combine(FileUtils.CustomStagesPath, "my-stage.stage");
            await File.WriteAllTextAsync(renamedPath, "stage payload");
            (string? sha256, string? md5) =
                await FileUtils.ComputeFileHashesAsync(renamedPath);
            var info = new FileInfo(renamedPath);
            var database = new LocalDatabase(_logger);
            string identity = VoteIdentityKey.Create(
                DownloadPolicy.FormatContentKey(ContentType.Stage, 9),
                2,
                "stage-hash",
                "2024-01-01T00:00:00Z");
            database.RecordContentFile(new ContentFileRecord
            {
                ContentKey = DownloadPolicy.FormatContentKey(ContentType.Stage, 9),
                VoteIdentityId = identity,
                FileRole = "stage",
                ContentType = ContentType.Stage,
                ContentId = 9,
                FilePath = renamedPath,
                Sha256 = sha256 ?? "",
                Md5 = md5 ?? "",
                Length = info.Length,
                LastWriteTimeUtcTicks = info.LastWriteTimeUtc.Ticks,
                Status = "installed",
                IsPrimary = true,
                FirstSeenAtUtc = DateTime.UtcNow,
                LastSeenAtUtc = DateTime.UtcNow,
            });

            using var server = new TestHttpServer();
            server.Enqueue(200, """
                [{"id":9,"version":2,"hash":"stage-hash","updated_at":"2024-01-01T00:00:00Z","published":true,"filename_original":"stage-nine.stage","download_url":"/api/models/stages/9/download"}]
                """);
            var manager = new ContentDownloadManager(
                _logger,
                new ContentApiSource(server.BaseUrl),
                database: database);

            ContentDownloadResult result = await manager.DownloadAsync(
                ContentType.Stage,
                includeUnpublished: false,
                dryRun: false,
                CancellationToken.None);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(1, result.Reused);
            Assert.Equal(0, result.Downloaded);
            Assert.Equal(1, server.RequestCount);
            Assert.True(File.Exists(renamedPath));
            Assert.False(File.Exists(Path.Combine(FileUtils.CustomStagesPath, "stage-nine.stage")));
            Assert.DoesNotContain(
                _logger.DebugMessages,
                message => message.Contains("Reusing existing"));
        }

        [Fact]
        public async Task DownloadAsync_ReplacesOlderVersionAtRenamedPath()
        {
            Directory.CreateDirectory(FileUtils.CustomStagesPath);
            string renamedPath = Path.Combine(FileUtils.CustomStagesPath, "my-stage.stage");
            await File.WriteAllTextAsync(renamedPath, "old payload");
            (string? oldSha256, string? oldMd5) =
                await FileUtils.ComputeFileHashesAsync(renamedPath);
            var oldInfo = new FileInfo(renamedPath);
            var database = new LocalDatabase(_logger);
            database.RecordContentFile(new ContentFileRecord
            {
                ContentKey = DownloadPolicy.FormatContentKey(ContentType.Stage, 9),
                VoteIdentityId = VoteIdentityKey.Create(
                    DownloadPolicy.FormatContentKey(ContentType.Stage, 9),
                    1,
                    "old-hash",
                    "2023-01-01T00:00:00Z"),
                FileRole = "stage",
                ContentType = ContentType.Stage,
                ContentId = 9,
                FilePath = renamedPath,
                Sha256 = oldSha256 ?? "",
                Md5 = oldMd5 ?? "",
                Length = oldInfo.Length,
                LastWriteTimeUtcTicks = oldInfo.LastWriteTimeUtc.Ticks,
                Status = "installed",
                IsPrimary = true,
                FirstSeenAtUtc = DateTime.UtcNow,
                LastSeenAtUtc = DateTime.UtcNow,
            });

            using var server = new TestHttpServer();
            server.Enqueue(200, """
                [{"id":9,"version":2,"hash":"new-hash","updated_at":"2024-01-01T00:00:00Z","published":true,"filename_original":"stage-nine.stage","download_url":"/api/models/stages/9/download"}]
                """);
            server.Enqueue(200, "new payload");
            var manager = new ContentDownloadManager(
                _logger,
                new ContentApiSource(server.BaseUrl),
                database: database);

            ContentDownloadResult result = await manager.DownloadAsync(
                ContentType.Stage,
                includeUnpublished: false,
                dryRun: false,
                CancellationToken.None);

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(0, result.Reused);
            Assert.Equal(1, result.Downloaded);
            Assert.Equal("new payload", await File.ReadAllTextAsync(renamedPath));
            Assert.False(File.Exists(Path.Combine(FileUtils.CustomStagesPath, "stage-nine.stage")));
            ContentFileRecord record = Assert.Single(
                database.GetContentFilesCopy(ContentType.Stage, 9));
            Assert.Equal(renamedPath, record.FilePath);
            Assert.Equal(
                VoteIdentityKey.Create(
                    DownloadPolicy.FormatContentKey(ContentType.Stage, 9),
                    2,
                    "new-hash",
                    "2024-01-01T00:00:00Z"),
                record.VoteIdentityId);
        }

        [Theory]
        [InlineData(ContentType.Stage, "../escape.stage", "escape.stage")]
        [InlineData(ContentType.Stage, "folder\\map.stage", "map.stage")]
        [InlineData(ContentType.Stage, "epic%20twilight.stage", "epic twilight.stage")]
        [InlineData(ContentType.Stage, "evil.exe", null)]
        [InlineData(ContentType.Avatar, "avatar.vrm", "avatar.vrm")]
        [InlineData(ContentType.Playlist, "mix.playlist", "mix.playlist")]
        [InlineData(ContentType.Playlist, "mix.stage", null)]
        public void GetSafeContentFileName_KeepsOnlySupportedBasenames(
            ContentType type,
            string fileName,
            string? expected)
        {
            Assert.Equal(expected, ContentDownloadManager.GetSafeContentFileName(type, fileName, 9));
        }

        [Fact]
        public void GetSafeContentFileName_UsesTheTypeDefaultWhenTheNameIsMissing()
        {
            Assert.Equal("stage-9.stage", ContentDownloadManager.GetSafeContentFileName(ContentType.Stage, null, 9));
            Assert.Equal("avatar-9.vrm", ContentDownloadManager.GetSafeContentFileName(ContentType.Avatar, "", 9));
            Assert.Equal("playlist-9.playlist", ContentDownloadManager.GetSafeContentFileName(ContentType.Playlist, null, 9));
        }

        [Theory]
        [InlineData("lost | sreicht mir", "lost _ sreicht mir.playlist")]
        [InlineData("EDM Playlist - <3", "EDM Playlist - _3.playlist")]
        [InlineData("HOLY S***!", "HOLY S___!.playlist")]
        [InlineData("{(\"Happy\")#B-Day}", "{(_Happy_)#B-Day}.playlist")]
        [InlineData("Maps by .*YaMimikyu*.", "Maps by ._YaMimikyu_.playlist")]
        [InlineData("Reynoldszahl >2300", "Reynoldszahl _2300.playlist")]
        [InlineData("...", "playlist-9.playlist")]
        public void GetSafePlaylistFileName_ReplacesInvalidCharacters(
            string displayName,
            string expected)
        {
            Assert.Equal(expected, ContentDownloadManager.GetSafePlaylistFileName(displayName, 9));
        }

        private sealed class ProgressRecordingLogger : ILogHandler, IProgressLogHandler
        {
            public List<string> ProgressMessages { get; } = new();

            public void DebugLog(string message)
            {
            }

            public void ErrorLog(string message)
            {
            }

            public void ProgressLog(string message, int line) => ProgressMessages.Add(message);

            public void RecordProgressLog(string message) => ProgressMessages.Add(message);

            public void CompleteProgressLog()
            {
            }
        }

        private ContentDownloadManager CreateManager(TestHttpServer server) =>
            new(_logger, new ContentApiSource(server.BaseUrl));
    }
}
