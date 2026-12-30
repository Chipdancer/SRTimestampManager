using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using Xunit;

namespace SynthRiderzManager.Tests
{
    [Collection("FileUtils")]
    public sealed class ContentFileReconcilerTests : IDisposable
    {
        private readonly string _directory;
        private readonly string _contentRoot;
        private readonly string _stages;
        private readonly string _originalContentDirectory = FileUtils.OverrideSynthCustomContentDir;
        private readonly TestLogger _logger = new();

        public ContentFileReconcilerTests()
        {
            _directory = Path.Combine(
                Path.GetTempPath(),
                "srtimestamp-reconcile-" + Guid.NewGuid().ToString("N"));
            _contentRoot = Path.Combine(_directory, "SynthRidersUC");
            _stages = Path.Combine(_contentRoot, "CustomStages");
            Directory.CreateDirectory(_stages);
            FileUtils.OverrideSynthCustomContentDir = _contentRoot;
        }

        public void Dispose()
        {
            FileUtils.OverrideSynthCustomContentDir = _originalContentDirectory;
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        [Fact]
        public async Task ReconcileAsync_MovesRecordToRenamedFile()
        {
            string oldPath = Path.Combine(_stages, "old.stage");
            string newPath = Path.Combine(_stages, "renamed.stage");
            await File.WriteAllTextAsync(newPath, "stage payload");
            (string sha256, string md5) = await HashAsync(newPath);
            long length = new FileInfo(newPath).Length;
            DateTime firstSeen = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            var database = new LocalDatabase(_logger);
            Assert.True(database.RecordContentFile(new ContentFileRecord
            {
                ContentKey = DownloadPolicy.FormatContentKey(ContentType.Stage, 9),
                ContentType = ContentType.Stage,
                ContentId = 9,
                FilePath = oldPath,
                Sha256 = sha256,
                Md5 = md5,
                Length = length,
                LastWriteTimeUtcTicks = 0,
                Status = "installed",
                IsPrimary = true,
                FirstSeenAtUtc = firstSeen,
                LastSeenAtUtc = firstSeen,
                Timestamp = new TimestampState
                {
                    DesiredTimestampUtc = new DateTime(2023, 7, 6, 15, 20, 40, DateTimeKind.Utc),
                    DesiredTimestampSource = TimestampSources.SitePublishedAt,
                    State = TimestampStates.Applied,
                },
            }));

            ContentFileReconcileResult result = await ContentFileReconciler.ReconcileAsync(
                database,
                ContentType.Stage,
                _stages,
                _logger);

            Assert.Equal(1, result.Renamed);
            Assert.Equal(1, result.Matched);
            Assert.Equal(0, result.Unmanaged);
            Assert.Equal(0, result.Duplicates);
            ContentFileRecord record = Assert.Single(
                database.GetContentFilesCopy(ContentType.Stage, 9));
            Assert.Equal(newPath, record.FilePath);
            Assert.Equal(firstSeen, record.FirstSeenAtUtc);
            Assert.True(record.IsPrimary);
            Assert.Equal(TimestampStates.Applied, record.Timestamp?.State);
        }

        [Fact]
        public async Task ReconcileAsync_RegistersDuplicateHashUnderTheExistingContentId()
        {
            string primaryPath = Path.Combine(_stages, "primary.stage");
            string duplicatePath = Path.Combine(_stages, "duplicate.stage");
            await File.WriteAllTextAsync(primaryPath, "stage payload");
            await File.WriteAllTextAsync(duplicatePath, "stage payload");
            (string sha256, string md5) = await HashAsync(primaryPath);
            long length = new FileInfo(primaryPath).Length;
            var database = new LocalDatabase(_logger);
            Assert.True(database.RecordContentFile(new ContentFileRecord
            {
                ContentKey = DownloadPolicy.FormatContentKey(ContentType.Stage, 12),
                ContentType = ContentType.Stage,
                ContentId = 12,
                FilePath = primaryPath,
                Sha256 = sha256,
                Md5 = md5,
                Length = length,
                Status = "installed",
                IsPrimary = true,
                FirstSeenAtUtc = DateTime.UtcNow,
                LastSeenAtUtc = DateTime.UtcNow,
            }));

            ContentFileReconcileResult result = await ContentFileReconciler.ReconcileAsync(
                database,
                ContentType.Stage,
                _stages,
                _logger);

            Assert.Equal(0, result.Renamed);
            Assert.Equal(0, result.Unmanaged);
            Assert.Equal(2, result.Matched);
            Assert.Equal(1, result.Duplicates);
            List<ContentFileRecord> records =
                database.GetContentFilesCopy(ContentType.Stage, 12);
            Assert.Equal(2, records.Count);
            Assert.Contains(records, record => record.FilePath == primaryPath && record.IsPrimary);
            Assert.Contains(records, record => record.FilePath == duplicatePath && !record.IsPrimary);
            Assert.True(File.Exists(duplicatePath));
        }

        [Fact]
        public async Task ReconcileAsync_RecoversAFileFromTheApiCacheFirstDownloadHash()
        {
            string path = Path.Combine(_stages, "from-api-cache.stage");
            await File.WriteAllTextAsync(path, "stage payload");
            (string sha256, string md5) = await HashAsync(path);
            var database = new LocalDatabase(_logger);
            database.RecordContentMetadata(new ContentMetadataSnapshot
            {
                ContentKey = DownloadPolicy.FormatContentKey(ContentType.Stage, 12),
                ContentType = ContentType.Stage,
                SiteId = 12,
                NormalizedFilename = "12-Recovered-PC.stage",
                FirstDownloadSha256 = sha256,
                FirstDownloadedAtUtc = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
                FetchedAtUtc = DateTime.UtcNow,
            });

            ContentFileReconcileResult result = await ContentFileReconciler.ReconcileAsync(
                database,
                ContentType.Stage,
                _stages,
                _logger);

            Assert.Equal(1, result.Matched);
            Assert.Equal(0, result.Unmanaged);
            ContentFileRecord record = Assert.Single(
                database.GetContentFilesCopy(ContentType.Stage, 12));
            Assert.Equal(sha256, record.Sha256);
            Assert.Equal(md5, record.Md5);
            Assert.True(record.IsPrimary);
        }

        [Fact]
        public async Task ReconcileAsync_RecognizesStageByEmbeddedIdFromApiCache()
        {
            string path = Path.Combine(
                _stages,
                "Above Sunset by OmniDreamer (#240) (Remastered Edition).stagedroid");
            await File.WriteAllTextAsync(path, "quest stage payload");
            var database = new LocalDatabase(_logger);
            database.RecordContentMetadata(new ContentMetadataSnapshot
            {
                ContentKey = DownloadPolicy.FormatContentKey(ContentType.Stage, 240),
                ContentType = ContentType.Stage,
                SiteId = 240,
                Name = "Above Sunset",
                Username = "OmniDreamer",
                StageVersion = 2,
                StageTemplateVersion = StageTemplateVersion.V2,
                FetchedAtUtc = DateTime.UtcNow,
            });

            ContentFileReconcileResult result = await ContentFileReconciler.ReconcileAsync(
                database,
                ContentType.Stage,
                _stages,
                _logger);

            Assert.Equal(1, result.Matched);
            Assert.Equal(0, result.Unmanaged);
            ContentFileRecord record = Assert.Single(
                database.GetContentFilesCopy(ContentType.Stage, 240));
            Assert.Equal(path, record.FilePath);
            Assert.Equal(StageTemplateVersion.V2, record.StageTemplateVersion);
        }

        [Fact]
        public async Task ReconcileAsync_InfersAndCachesStageMetadataFromManagedFileName()
        {
            string path = Path.Combine(
                _stages,
                "Above Sunset Base (v2) by 0mni_dreamer (#240) (Remastered v2).stage");
            await File.WriteAllTextAsync(path, "managed stage payload");
            var database = new LocalDatabase(_logger);

            ContentFileReconcileResult result = await ContentFileReconciler.ReconcileAsync(
                database,
                ContentType.Stage,
                _stages,
                _logger);

            Assert.Equal(1, result.Matched);
            ContentMetadataSnapshot? metadata = database.GetContentMetadata(
                DownloadPolicy.FormatContentKey(ContentType.Stage, 240));
            Assert.NotNull(metadata);
            Assert.Equal("Above Sunset Base", metadata!.Name);
            Assert.Equal("0mni_dreamer", metadata.Username);
            Assert.Equal(2, metadata.StageVersion);
            Assert.Equal(StageTemplateVersion.V2, metadata.StageTemplateVersion);
            ContentFileRecord record = Assert.Single(
                database.GetContentFilesCopy(ContentType.Stage, 240));
            Assert.Equal(2, record.StageVersion);
            Assert.Equal(StageTemplateVersion.V2, record.StageTemplateVersion);
        }

        [Fact]
        public async Task ReconcileAsync_RecognizesStageByCachedVariantHash()
        {
            string path = Path.Combine(_stages, "generic-quest.stagedroid");
            await File.WriteAllTextAsync(path, "quest stage payload");
            (string sha256, string md5) = await HashAsync(path);
            var database = new LocalDatabase(_logger);
            database.RecordContentMetadata(new ContentMetadataSnapshot
            {
                ContentKey = DownloadPolicy.FormatContentKey(ContentType.Stage, 240),
                ContentType = ContentType.Stage,
                SiteId = 240,
                MetadataJson =
                    $"{{\"latest_files\":[{{\"hash\":\"{sha256}\"}}]}}",
                FetchedAtUtc = DateTime.UtcNow,
            });

            ContentFileReconcileResult result = await ContentFileReconciler.ReconcileAsync(
                database,
                ContentType.Stage,
                _stages,
                _logger);

            Assert.Equal(1, result.Matched);
            Assert.Equal(0, result.Unmanaged);
            ContentFileRecord record = Assert.Single(
                database.GetContentFilesCopy(ContentType.Stage, 240));
            Assert.Equal(sha256, record.Sha256);
            Assert.Equal(md5, record.Md5);
        }

        [Fact]
        public async Task ReconcileAsync_RecognizesStageByApiNameAndCreator()
        {
            string path = Path.Combine(
                _stages,
                "Cyber City by SpiderMonkeyNr1 (Remastered Edition).stage");
            await File.WriteAllTextAsync(path, "stage payload");
            var database = new LocalDatabase(_logger);
            database.RecordContentMetadata(new ContentMetadataSnapshot
            {
                ContentKey = DownloadPolicy.FormatContentKey(ContentType.Stage, 239),
                ContentType = ContentType.Stage,
                SiteId = 239,
                Name = "Cyber City",
                Username = "SpiderMonkeyNr1",
                StageVersion = 2,
                StageTemplateVersion = StageTemplateVersion.V2,
                FetchedAtUtc = DateTime.UtcNow,
            });

            ContentFileReconcileResult result = await ContentFileReconciler.ReconcileAsync(
                database,
                ContentType.Stage,
                _stages,
                _logger);

            Assert.Equal(1, result.Matched);
            Assert.Equal(0, result.Unmanaged);
            ContentFileRecord record = Assert.Single(
                database.GetContentFilesCopy(ContentType.Stage, 239));
            Assert.Equal(path, record.FilePath);
        }

        [Fact]
        public async Task ReconcileAsync_RecognizesRemovedStageByEmbeddedIdWithoutApiMetadata()
        {
            string path = Path.Combine(
                _stages,
                "Land of Colour (Pride) by OmniDreamer (#206) (Remastered Edition) (PC – Full).stage");
            await File.WriteAllTextAsync(path, "removed stage payload");
            var database = new LocalDatabase(_logger);

            ContentFileReconcileResult result = await ContentFileReconciler.ReconcileAsync(
                database,
                ContentType.Stage,
                _stages,
                _logger);

            Assert.Equal(1, result.Matched);
            Assert.Equal(0, result.Unmanaged);
            ContentFileRecord record = Assert.Single(
                database.GetContentFilesCopy(ContentType.Stage, 206));
            Assert.Equal(Path.GetFileName(path), record.NormalizedFilename);
            Assert.Equal("PC", record.StagePlatform);
            Assert.Equal(path, record.FilePath);
        }

        [Fact]
        public async Task ReconcileAsync_RemovesIdenticalStageDuplicateWithDifferentName()
        {
            string canonicalPath = Path.Combine(
                _stages,
                "240-Above-Sunset-Base-Quest-v2.stagedroid");
            string legacyNamePath = Path.Combine(
                _stages,
                "Above Sunset (Base) by OmniDreamer (#240) (Remastered Edition).stagedroid");
            await File.WriteAllTextAsync(canonicalPath, "quest stage payload");
            await File.WriteAllTextAsync(legacyNamePath, "quest stage payload");
            var database = new LocalDatabase(_logger);

            ContentFileReconcileResult result = await ContentFileReconciler.ReconcileAsync(
                database,
                ContentType.Stage,
                _stages,
                _logger);

            Assert.Equal(0, result.Unmanaged);
            Assert.Equal(1, result.Removed);
            Assert.True(File.Exists(canonicalPath));
            Assert.False(File.Exists(legacyNamePath));
            ContentFileRecord record = Assert.Single(
                database.GetContentFilesCopy(ContentType.Stage, 240));
            Assert.Equal(canonicalPath, record.FilePath);
            Assert.True(record.IsPrimary);
        }

        [Fact]
        public async Task ReconcileAsync_DryRunDoesNotRemoveIdenticalStageDuplicates()
        {
            string canonicalPath = Path.Combine(
                _stages,
                "240-Above-Sunset-Base-Quest-v2.stagedroid");
            string legacyNamePath = Path.Combine(
                _stages,
                "Above Sunset (Base) by OmniDreamer (#240) (Remastered Edition).stagedroid");
            await File.WriteAllTextAsync(canonicalPath, "quest stage payload");
            await File.WriteAllTextAsync(legacyNamePath, "quest stage payload");
            var database = new LocalDatabase(_logger);

            ContentFileReconcileResult result = await ContentFileReconciler.ReconcileAsync(
                database,
                ContentType.Stage,
                _stages,
                _logger,
                dryRun: true);

            Assert.Equal(0, result.Removed);
            Assert.True(File.Exists(canonicalPath));
            Assert.True(File.Exists(legacyNamePath));
        }

        [Fact]
        public async Task ReconcileAsync_KeepsDifferentStageVersionsWithTheSameIdAndPlatform()
        {
            string firstPath = Path.Combine(
                _stages,
                "The Void Remastered by Jaysterr (#201) (Remastered Edition).stagedroid");
            string secondPath = Path.Combine(
                _stages,
                "Void (by Wonderful) by OmniDreamer (#201) (Remastered Edition).stagedroid");
            await File.WriteAllTextAsync(firstPath, "older quest stage payload");
            await File.WriteAllTextAsync(secondPath, "newer quest stage payload");
            var database = new LocalDatabase(_logger);

            ContentFileReconcileResult result = await ContentFileReconciler.ReconcileAsync(
                database,
                ContentType.Stage,
                _stages,
                _logger);

            Assert.Equal(0, result.Removed);
            Assert.True(File.Exists(firstPath));
            Assert.True(File.Exists(secondPath));
            Assert.Equal(2, database.GetContentFilesCopy(ContentType.Stage, 201).Count);
        }

        [Fact]
        public async Task ReconcileAsync_LeavesUnmatchedFilesUnmanaged()
        {
            string path = Path.Combine(_stages, "unmanaged.stage");
            await File.WriteAllTextAsync(path, "unmanaged payload");
            var database = new LocalDatabase(_logger);

            ContentFileReconcileResult result = await ContentFileReconciler.ReconcileAsync(
                database,
                ContentType.Stage,
                _stages,
                _logger);

            Assert.Equal(1, result.Unmanaged);
            Assert.Empty(database.GetAllContentFilesCopy());
            Assert.True(File.Exists(path));
            string expectedDisplayPath = Path.Combine(
                "<Content Root>",
                "CustomStages",
                "unmanaged.stage");
            Assert.Contains(_logger.DebugMessages, message => message.Contains(expectedDisplayPath));
            Assert.DoesNotContain(_logger.DebugMessages, message => message.Contains(path));
        }

        private static async Task<(string Sha256, string Md5)> HashAsync(string path)
        {
            (string? sha256, string? md5) = await FileUtils.ComputeFileHashesAsync(path);
            return (sha256!, md5!);
        }
    }
}
