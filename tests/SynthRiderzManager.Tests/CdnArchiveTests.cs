using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SynthRiderzManager.Content;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using Xunit;

namespace SynthRiderzManager.Tests
{
    [Trait("Category", "Network")]
    public sealed class CdnArchiveTests : IDisposable
    {
        private readonly string _directory;
        private readonly TestLogger _logger = new();

        public CdnArchiveTests()
        {
            _directory = Path.Combine(
                Path.GetTempPath(),
                "srtimestamp-cdn-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        [Fact]
        public async Task Catalog_ListsEveryPageAndEveryVersion()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXml(
                "next-page",
                ("beatmaps/6463/6463-Ninja-Sex-Party-Danny-Dont-You-Know-sodapie4.synth", 11, null),
                ("beatmaps/6463/6463-v2-Ninja-Sex-Party-Danny-Dont-You-Know-sodapie4.synth", 12, null)));
            server.Enqueue(200, ListingXml(
                null,
                ("beatmaps/1009/1009-v1-KARAOKE-The-Weeknd-Blinding-Lights-Karaoke-Fasty.synth", 13, null)));

            var catalog = new CdnCatalog(server.BaseUrl);
            IReadOnlyList<CdnContentFile> files = await catalog.ListBeatmapFilesAsync(
                _logger,
                CancellationToken.None);

            Assert.Equal(3, files.Count);
            Assert.Equal(new[] { 1009, 6463, 6463 }, files.Select(file => file.MapId).OrderBy(id => id));
            Assert.Equal(new[] { 1, 2 }, files
                .Where(file => file.MapId == 6463)
                .Select(file => file.VersionNumber)
                .OrderBy(version => version));
            Assert.Contains(
                server.RequestUrls,
                url => url.Contains("continuation-token=next-page", StringComparison.Ordinal));
        }

        [Fact]
        public async Task Catalog_RemovesUndefinedPlaceholderFromStageFileNames()
        {
            using var server = new TestHttpServer();
            const string rawKey = "models/stages/120/undefined-Epic-Twilight-PC-v1.stage";
            server.Enqueue(200, ListingXml(null, (rawKey, 10, null)));

            var catalog = new CdnCatalog(server.BaseUrl);
            IReadOnlyList<CdnContentFile> files = await catalog.ListContentFilesAsync(
                ContentType.Stage,
                _logger,
                CancellationToken.None);

            CdnContentFile file = Assert.Single(files);
            Assert.Equal(rawKey, file.Key);
            Assert.Equal("120-Epic-Twilight-PC-v1.stage", file.FileName);
        }

        [Fact]
        public void Catalog_UsesThePathIdWhenAFilenameStartsWithUndefined()
        {
            Assert.Equal(
                "42-undefined-song.synth",
                CdnCatalog.NormalizeRemoteFileName(42, "undefined-undefined-song.synth"));
        }

        [Fact]
        public void CdnBulkDownloader_ProgressNamesTheContentTypeAndItems()
        {
            Assert.Equal(
                "Downloading CDN stages: 2/5 stage IDs | 3/10 files",
                CdnBulkDownloader.BuildProgressMessage(ContentType.Stage, 2, 5, 3, 10));
            Assert.Equal(
                "Downloading CDN avatars: 1/1 item | 1/1 file",
                CdnBulkDownloader.BuildProgressMessage(ContentType.Avatar, 1, 1, 1, 1));
        }

        [Fact]
        public void ApiContentArchiver_DescribesItemsWithNameAndCreator()
        {
            var item = new ContentItem
            {
                id = 88,
                name = "Minecraft Enderman Girl",
                user = new User { username = "BeeWitcht" },
            };

            Assert.Equal(
                "avatar 88: Minecraft Enderman Girl | by BeeWitcht",
                ApiContentArchiver.DescribeItem(ContentType.Avatar, item));
        }

        [Fact]
        public void ApiContentArchiver_FallsBackToFilenameWhenTheNameIsUndefined()
        {
            var item = new ContentItem
            {
                id = 89,
                name = "undefined",
                filename_original = "MichuPup.vrm",
            };

            Assert.Equal(
                "avatar 89: MichuPup",
                ApiContentArchiver.DescribeItem(ContentType.Avatar, item));
        }

        [Fact]
        public async Task Catalog_LogsATimedSummaryWithQualifiedPlurals()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXml(
                null,
                ("beatmaps/42/42-song.synth", 1, null)));

            var catalog = new CdnCatalog(server.BaseUrl);
            IReadOnlyList<CdnContentFile> files = await catalog.ListBeatmapFilesAsync(
                _logger,
                CancellationToken.None);

            Assert.Single(files);
            Assert.Contains(
                _logger.DebugMessages,
                message => message.Contains(
                    "CDN beatmaps listing complete: 1 file across 1 page in",
                    StringComparison.Ordinal));
            Assert.DoesNotContain(_logger.DebugMessages, message => message.Contains("(s)"));
        }

        [Fact]
        public async Task DownloadAsync_DownloadsEveryVersionAndResumesBySize()
        {
            using var server = new TestHttpServer();
            const string v1 = "v1 payload";
            const string v2 = "v2 payload";
            string v1Key = "beatmaps/6463/6463-Ninja-Sex-Party-Danny-Dont-You-Know-sodapie4.synth";
            string v2Key = "beatmaps/6463/6463-v2-Ninja-Sex-Party-Danny-Dont-You-Know-sodapie4.synth";
            server.Enqueue(200, ListingXml(
                null,
                (v1Key, Encoding.UTF8.GetByteCount(v1), null),
                (v2Key, Encoding.UTF8.GetByteCount(v2), null)));
            server.Enqueue(200, v1);
            server.Enqueue(200, v2);

            string output = Path.Combine(_directory, "cdn");
            var downloader = new CdnBulkDownloader(new CdnCatalog(server.BaseUrl), _logger);
            CdnDownloadResult first = await downloader.DownloadAsync(
                new CdnDownloadOptions(
                    output,
                    LatestVersionOnly: false,
                    MaxConcurrentDownloads: 1));

            Assert.True(first.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(2, first.Downloaded);
            Assert.Equal(2, first.FilesSelected);
            Assert.Equal(1, first.ItemsSelected);
            Assert.Equal(Encoding.UTF8.GetByteCount(v1) + Encoding.UTF8.GetByteCount(v2), first.BytesDownloaded);
            Assert.Equal(v1, await File.ReadAllTextAsync(Path.Combine(
                output,
                "beatmaps",
                "6463",
                Path.GetFileName(v1Key))));
            Assert.Equal(v2, await File.ReadAllTextAsync(Path.Combine(
                output,
                "beatmaps",
                "6463",
                Path.GetFileName(v2Key))));

            int requestsAfterFirstRun = server.RequestCount;
            server.Enqueue(200, ListingXml(
                null,
                (v1Key, Encoding.UTF8.GetByteCount(v1), null),
                (v2Key, Encoding.UTF8.GetByteCount(v2), null)));
            CdnDownloadResult second = await downloader.DownloadAsync(
                new CdnDownloadOptions(
                    output,
                    LatestVersionOnly: false,
                    MaxConcurrentDownloads: 1));

            Assert.True(second.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(2, second.Skipped);
            Assert.Equal(0, second.Downloaded);
            Assert.Equal(requestsAfterFirstRun + 1, server.RequestCount);
            Assert.Contains(
                _logger.DebugMessages,
                message => message == $"Already downloaded {v1Key}.");
            Assert.Contains(
                _logger.DebugMessages,
                message => message == $"Already downloaded {v2Key}.");
        }



        [Fact]
        public async Task DownloadAsync_RemovesByteIdenticalDuplicateMapFiles()
        {
            using var server = new TestHttpServer();
            const string payload = "identical map payload";
            string canonicalKey = "beatmaps/6463/6463-v2-song.synth";
            string hashSuffixedKey =
                "beatmaps/6463/6463-v2-song-d6ab61adce784399a285bc3b52b24730.synth";
            server.Enqueue(200, ListingXml(
                null,
                (canonicalKey, Encoding.UTF8.GetByteCount(payload), null),
                (hashSuffixedKey, Encoding.UTF8.GetByteCount(payload), null)));
            server.Enqueue(200, payload);
            server.Enqueue(200, payload);

            string output = Path.Combine(_directory, "dedupe");
            var downloader = new CdnBulkDownloader(new CdnCatalog(server.BaseUrl), _logger);
            CdnDownloadResult result = await downloader.DownloadAsync(
                new CdnDownloadOptions(
                    output,
                    LatestVersionOnly: false,
                    MaxConcurrentDownloads: 1));

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.True(File.Exists(Path.Combine(output, "beatmaps", "6463", "6463-v2-song.synth")));
            Assert.False(File.Exists(Path.Combine(
                output,
                "beatmaps",
                "6463",
                "6463-v2-song-d6ab61adce784399a285bc3b52b24730.synth")));
            string relativeHashPath = Path.Combine(
                "beatmaps",
                "6463",
                "6463-v2-song-d6ab61adce784399a285bc3b52b24730.synth");
            Assert.Contains(
                _logger.DebugMessages,
                message => message.Contains("Removed identical duplicate CDN map"));
            Assert.Contains(
                _logger.DebugMessages,
                message => message.Contains(relativeHashPath, StringComparison.Ordinal));
            Assert.Contains(
                _logger.DebugMessages,
                message => message.Contains($"in {output}", StringComparison.Ordinal));
            Assert.DoesNotContain(
                _logger.DebugMessages,
                message => message.Contains("Removed identical duplicate CDN map") &&
                    message.Contains(output, StringComparison.Ordinal));
        }

        [Fact]
        public async Task DownloadAsync_FailsWhenMapStatusIsUnknown()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXml(
                null,
                ("beatmaps/42/42-v2-song.synth", 1, null)));
            var downloader = new CdnBulkDownloader(
                new CdnCatalog(server.BaseUrl),
                _logger,
                new FakeStatusProvider(new Dictionary<int, CdnContentStatus>
                {
                    [42] = new CdnContentStatus(42, CdnPublication.Unknown, null),
                }));

            CdnDownloadResult result = await downloader.DownloadAsync(
                new CdnDownloadOptions(
                    Path.Combine(_directory, "unknown"),
                    DryRun: true));

            Assert.False(result.Success);
            Assert.Contains(
                _logger.ErrorMessages,
                message => message.Contains("could not be classified", StringComparison.Ordinal));
        }

        [Fact]
        public async Task DownloadAsync_FiltersDraftsAndUnpublishedByDefault()
        {
            using var server = new TestHttpServer();
            string listing = ListingXml(
                null,
                ("beatmaps/42/42-v2-song.synth", 1, null),
                ("beatmaps/77/DRAFT-77-v2-song.synth", 1, null),
                ("beatmaps/88/88-v2-song.synth", 1, null),
                ("beatmaps/99/99-v2-song.synth", 1, null));
            server.Enqueue(200, listing);
            server.Enqueue(200, listing);
            var statuses = new Dictionary<int, CdnContentStatus>
            {
                [42] = new CdnContentStatus(42, CdnPublication.Published, null),
                [77] = new CdnContentStatus(77, CdnPublication.Draft, null),
                [88] = new CdnContentStatus(88, CdnPublication.Unpublished, null),
                [99] = new CdnContentStatus(99, CdnPublication.Removed, null),
            };
            var downloader = new CdnBulkDownloader(
                new CdnCatalog(server.BaseUrl),
                _logger,
                new FakeStatusProvider(statuses));
            string output = Path.Combine(_directory, "filtered");

            CdnDownloadResult defaults = await downloader.DownloadAsync(
                new CdnDownloadOptions(output, DryRun: true));
            CdnDownloadResult widened = await downloader.DownloadAsync(
                new CdnDownloadOptions(
                    output,
                    DryRun: true,
                    IncludeDrafts: true,
                    IncludeUnpublished: true));

            Assert.True(defaults.Success);
            Assert.Equal(2, defaults.ItemsSelected);
            Assert.Equal(2, defaults.FilesSelected);
            Assert.True(widened.Success);
            Assert.Equal(4, widened.ItemsSelected);
            Assert.Equal(4, widened.FilesSelected);
        }

        [Fact]
        public async Task DownloadAsync_WithoutStatusProviderMirrorsEveryListedItem()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXml(
                null,
                ("beatmaps/42/42-v2-song.synth", 1, null),
                ("beatmaps/77/DRAFT-77-v2-song.synth", 1, null),
                ("beatmaps/88/88-v2-song.synth", 1, null),
                ("beatmaps/99/99-v2-song.synth", 1, null)));
            var downloader = new CdnBulkDownloader(
                new CdnCatalog(server.BaseUrl),
                _logger);

            CdnDownloadResult result = await downloader.DownloadAsync(
                new CdnDownloadOptions(
                    Path.Combine(_directory, "raw"),
                    DryRun: true,
                    LatestVersionOnly: false));

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(4, result.ItemsSelected);
            Assert.Equal(4, result.FilesSelected);
        }

        [Fact]
        public async Task DownloadAsync_DryRunReportsWithoutCreatingTheOutput()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXml(
                null,
                ("beatmaps/1009/1009-v1-KARAOKE-The-Weeknd-Blinding-Lights-Karaoke-Fasty.synth", 10, null),
                ("beatmaps/6463/6463-v2-Ninja-Sex-Party-Danny-Dont-You-Know-sodapie4.synth", 20, null)));

            string output = Path.Combine(_directory, "dry-run");
            var downloader = new CdnBulkDownloader(new CdnCatalog(server.BaseUrl), _logger);
            CdnDownloadResult result = await downloader.DownloadAsync(
                new CdnDownloadOptions(
                    output,
                    DryRun: true,
                    StartId: 6000,
                    EndId: 7000));

            Assert.True(result.Success);
            Assert.Equal(1, result.ItemsFound);
            Assert.Equal(1, result.FilesFound);
            Assert.Equal(1, result.ItemsSelected);
            Assert.Equal(1, result.FilesSelected);
            Assert.Equal(20, result.BytesPlanned);
            Assert.False(Directory.Exists(output));
            Assert.Single(server.RequestUrls);
        }

        [Fact]
        public async Task DownloadAsync_LatestOnlyKeepsTheHighestVersion()
        {
            using var server = new TestHttpServer();
            string v1Key = "beatmaps/6463/6463-Ninja-Sex-Party-Danny-Dont-You-Know-sodapie4.synth";
            string v2Key = "beatmaps/6463/6463-v2-Ninja-Sex-Party-Danny-Dont-You-Know-sodapie4.synth";
            string v3Key = "beatmaps/6463/6463-v3-Ninja-Sex-Party-Danny-Dont-You-Know-sodapie4.synth";
            server.Enqueue(200, ListingXml(
                null,
                (v1Key, 2, null),
                (v2Key, 2, null),
                (v3Key, 2, null)));
            server.Enqueue(200, "v3");

            string output = Path.Combine(_directory, "latest");
            var downloader = new CdnBulkDownloader(new CdnCatalog(server.BaseUrl), _logger);
            CdnDownloadResult result = await downloader.DownloadAsync(
                new CdnDownloadOptions(
                    output,
                    LatestVersionOnly: true,
                    MaxConcurrentDownloads: 1));

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(1, result.FilesSelected);
            Assert.Equal(1, result.ItemsSelected);
            Assert.True(File.Exists(Path.Combine(output, "beatmaps", "6463", Path.GetFileName(v3Key))));
            Assert.False(File.Exists(Path.Combine(output, "beatmaps", "6463", Path.GetFileName(v1Key))));
            Assert.False(File.Exists(Path.Combine(output, "beatmaps", "6463", Path.GetFileName(v2Key))));
        }

        [Fact]
        public async Task DownloadAsync_RejectsASizeMismatch()
        {
            using var server = new TestHttpServer();
            string key = "beatmaps/6463/6463-v2-short.synth";
            server.Enqueue(200, ListingXml(null, (key, 999, null)));
            server.Enqueue(200, "short");

            string output = Path.Combine(_directory, "mismatch");
            var downloader = new CdnBulkDownloader(new CdnCatalog(server.BaseUrl), _logger);
            CdnDownloadResult result = await downloader.DownloadAsync(
                new CdnDownloadOptions(output, MaxConcurrentDownloads: 1));

            Assert.False(result.Success);
            Assert.Equal(1, result.Failed);
            Assert.False(File.Exists(Path.Combine(output, "beatmaps", "6463", "6463-v2-short.synth")));
            Assert.Empty(Directory.GetFiles(
                Path.Combine(output, "beatmaps", "6463"),
                "*.partial",
                SearchOption.TopDirectoryOnly));
        }

        [Fact]
        public async Task DownloadAsync_VerifiesEtagWhenRequested()
        {
            using var server = new TestHttpServer();
            string validKey = "beatmaps/6463/6463-v2-valid.synth";
            string invalidKey = "beatmaps/6463/6463-v2-invalid.synth";
            const string etagForAbc = "900150983cd24fb0d6963f7d28e17f72";
            server.Enqueue(200, ListingXml(
                null,
                (validKey, 3, etagForAbc),
                (invalidKey, 3, "00000000000000000000000000000000")));
            server.Enqueue(200, "abc");
            server.Enqueue(200, "abc");

            string output = Path.Combine(_directory, "etag");
            var downloader = new CdnBulkDownloader(new CdnCatalog(server.BaseUrl), _logger);
            CdnDownloadResult result = await downloader.DownloadAsync(
                new CdnDownloadOptions(
                    output,
                    LatestVersionOnly: false,
                    MaxConcurrentDownloads: 1,
                    VerifyEtag: true));

            Assert.False(result.Success);
            Assert.Equal(1, result.Downloaded);
            Assert.Equal(1, result.Failed);
            Assert.True(File.Exists(Path.Combine(output, "beatmaps", "6463", "6463-v2-valid.synth")));
            Assert.False(File.Exists(Path.Combine(output, "beatmaps", "6463", "6463-v2-invalid.synth")));
        }

        [Fact]
        public async Task Catalog_SkipsKeysThatAreNotSafeBeatmapArchives()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXml(
                null,
                ("beatmaps/6463/6463-v2-valid.synth", 2, null),
                ("beatmaps/6463/../escape.synth", 2, null),
                ("beatmaps/6463/6463-cover.jpg", 2, null),
                ("beatmaps/not-an-id/6463-v2-invalid.synth", 2, null),
                ("beatmaps/6463/6463-bad|name.synth", 2, null)));

            var catalog = new CdnCatalog(server.BaseUrl);
            IReadOnlyList<CdnContentFile> files = await catalog.ListBeatmapFilesAsync(
                _logger,
                CancellationToken.None);

            CdnContentFile file = Assert.Single(files);
            Assert.Equal(6463, file.MapId);
            Assert.Equal("6463-v2-valid.synth", file.FileName);
        }

        [Fact]
        public async Task Catalog_RejectsATruncatedPageWithoutAContinuationToken()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, """
                <?xml version="1.0" encoding="UTF-8"?>
                <ListBucketResult xmlns="http://s3.amazonaws.com/doc/2006-03-01/">
                  <IsTruncated>true</IsTruncated>
                </ListBucketResult>
                """);

            var catalog = new CdnCatalog(server.BaseUrl);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                catalog.ListBeatmapFilesAsync(_logger, CancellationToken.None));
        }

        [Fact]
        public async Task DownloadAsync_RejectsInvalidOptionsBeforeListing()
        {
            var downloader = new CdnBulkDownloader(
                new CdnCatalog("http://127.0.0.1:1"),
                _logger);

            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                downloader.DownloadAsync(new CdnDownloadOptions(
                    Path.Combine(_directory, "invalid"),
                    MaxConcurrentDownloads: 0)));
        }


        [Fact]
        public async Task Catalog_ListsStageFilesAndRejectsOtherPrefixes()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, ListingXml(
                null,
                ("models/stages/174/174-Rainbow-Road-PC-v1.stage", 10, null),
                ("models/stages/174/174-Rainbow-Road-Quest-v1.stagequest", 11, null),
                ("models/avatars/174/174-avatar.vrm", 12, null),
                ("models/stages/174/notes.txt", 13, null)));

            var catalog = new CdnCatalog(server.BaseUrl);
            IReadOnlyList<CdnContentFile> files = await catalog.ListContentFilesAsync(
                ContentType.Stage,
                _logger,
                CancellationToken.None);

            Assert.Equal(2, files.Count);
            Assert.All(files, file => Assert.Equal(ContentType.Stage, file.ContentType));
            Assert.All(files, file => Assert.Equal(174, file.ContentId));
            Assert.Contains(files, file => file.FileName.EndsWith(".stage", StringComparison.Ordinal));
            Assert.Contains(files, file => file.FileName.EndsWith(".stagequest", StringComparison.Ordinal));
        }

        [Fact]
        public async Task DownloadAsync_LogsPersistentRowsForUpdatedStageFiles()
        {
            using var server = new TestHttpServer();
            const string key = "models/stages/174/174-Rainbow-Road-PC-v1.stage";
            const string payload = "stage payload";
            server.Enqueue(200, ListingXml(
                null,
                (key, Encoding.UTF8.GetByteCount(payload), null)));
            server.Enqueue(200, payload);

            string output = Path.Combine(_directory, "cdn-stage-progress");
            var downloader = new CdnBulkDownloader(new CdnCatalog(server.BaseUrl), _logger);
            CdnDownloadResult result = await downloader.DownloadAsync(
                new CdnDownloadOptions(
                    output,
                    ContentType: ContentType.Stage,
                    MaxConcurrentDownloads: 1));

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Contains(
                _logger.DebugMessages,
                message => message == "Downloading CDN stages...");
            Assert.Contains(
                _logger.DebugMessages,
                message => message == "Downloaded models/stages/174/174-Rainbow-Road-PC-v1.stage.");
        }

        [Fact]
        public async Task DownloadAsync_LogsReplacedIncompleteFiles()
        {
            using var server = new TestHttpServer();
            const string key = "models/stages/174/174-Rainbow-Road-PC-v1.stage";
            const string payload = "complete stage payload";
            server.Enqueue(200, ListingXml(
                null,
                (key, Encoding.UTF8.GetByteCount(payload), null)));
            server.Enqueue(200, payload);

            string output = Path.Combine(_directory, "cdn-stage-replaced");
            string stageDirectory = Path.Combine(output, "models", "stages", "174");
            Directory.CreateDirectory(stageDirectory);
            await File.WriteAllTextAsync(
                Path.Combine(stageDirectory, Path.GetFileName(key)),
                "incomplete");

            var downloader = new CdnBulkDownloader(new CdnCatalog(server.BaseUrl), _logger);
            CdnDownloadResult result = await downloader.DownloadAsync(
                new CdnDownloadOptions(
                    output,
                    ContentType: ContentType.Stage,
                    MaxConcurrentDownloads: 1));

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(1, result.Downloaded);
            Assert.Contains(
                _logger.DebugMessages,
                message => message == $"Replaced incomplete CDN file {key}.");
        }

        [Fact]
        public async Task DownloadAsync_KeepsStagePlatformVariantsForTheHighestVersion()
        {
            using var server = new TestHttpServer();
            string listing = ListingXml(
                null,
                ("models/stages/174/174-Rainbow-Road-PC-v1.stage", 1, null),
                ("models/stages/174/174-Rainbow-Road-Quest-v1.stagequest", 2, null),
                ("models/stages/174/174-Rainbow-Road-PC-v2.stage", 3, null),
                ("models/stages/174/174-Rainbow-Road-Quest-v2.stagequest", 4, null));
            server.Enqueue(200, listing);
            server.Enqueue(200, listing);
            var statuses = new Dictionary<int, CdnContentStatus>
            {
                [174] = new CdnContentStatus(174, CdnPublication.Published, null),
            };
            var downloader = new CdnBulkDownloader(
                new CdnCatalog(server.BaseUrl),
                _logger,
                new FakeStatusProvider(statuses));
            string output = Path.Combine(_directory, "stages");

            CdnDownloadResult latest = await downloader.DownloadAsync(
                new CdnDownloadOptions(output, DryRun: true, ContentType: ContentType.Stage));
            CdnDownloadResult all = await downloader.DownloadAsync(
                new CdnDownloadOptions(
                    output,
                    DryRun: true,
                    LatestVersionOnly: false,
                    ContentType: ContentType.Stage));

            Assert.True(latest.Success);
            Assert.Equal(1, latest.ItemsSelected);
            Assert.Equal(2, latest.FilesSelected);
            Assert.True(all.Success);
            Assert.Equal(1, all.ItemsSelected);
            Assert.Equal(4, all.FilesSelected);
        }

        [Fact]
        public async Task DownloadAsync_WritesStageBucketLayout()
        {
            using var server = new TestHttpServer();
            const string pc = "pc stage";
            const string quest = "quest stage";
            string pcKey = "models/stages/174/174-Rainbow-Road-PC-v1.stage";
            string questKey = "models/stages/174/174-Rainbow-Road-Quest-v1.stagequest";
            server.Enqueue(200, ListingXml(
                null,
                (pcKey, Encoding.UTF8.GetByteCount(pc), null),
                (questKey, Encoding.UTF8.GetByteCount(quest), null)));
            server.Enqueue(200, pc);
            server.Enqueue(200, quest);

            string output = Path.Combine(_directory, "stage-download");
            var downloader = new CdnBulkDownloader(new CdnCatalog(server.BaseUrl), _logger);
            CdnDownloadResult result = await downloader.DownloadAsync(
                new CdnDownloadOptions(
                    output,
                    MaxConcurrentDownloads: 1,
                    ContentType: ContentType.Stage));

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(2, result.Downloaded);
            Assert.Equal(
                pc,
                await File.ReadAllTextAsync(Path.Combine(
                    output, "models", "stages", "174", Path.GetFileName(pcKey))));
            Assert.Equal(
                quest,
                await File.ReadAllTextAsync(Path.Combine(
                    output, "models", "stages", "174", Path.GetFileName(questKey))));
        }

        [Fact]
        public async Task DownloadAsync_RenamesLegacyUndefinedStageFileBeforeSkipping()
        {
            using var server = new TestHttpServer();
            const string rawKey = "models/stages/120/undefined-Epic-Twilight-PC-v1.stage";
            const string payload = "stage payload";
            server.Enqueue(200, ListingXml(null, (rawKey, Encoding.UTF8.GetByteCount(payload), null)));
            string output = Path.Combine(_directory, "cdn-stage-legacy");
            string legacyDirectory = Path.Combine(output, "models", "stages", "120");
            Directory.CreateDirectory(legacyDirectory);
            string legacyPath = Path.Combine(legacyDirectory, Path.GetFileName(rawKey));
            await File.WriteAllTextAsync(legacyPath, payload);

            var downloader = new CdnBulkDownloader(new CdnCatalog(server.BaseUrl), _logger);
            CdnDownloadResult result = await downloader.DownloadAsync(
                new CdnDownloadOptions(
                    output,
                    ContentType: ContentType.Stage,
                    MaxConcurrentDownloads: 1));

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(1, result.Skipped);
            Assert.True(File.Exists(Path.Combine(
                legacyDirectory, "120-Epic-Twilight-PC-v1.stage")));
            Assert.False(File.Exists(legacyPath));
            Assert.Contains(
                _logger.DebugMessages,
                message => message == "Renamed models/stages/120/120-Epic-Twilight-PC-v1.stage.");
        }

        [Fact]
        public async Task ApiContentArchiver_WritesAvatarAndPlaylistTrees()
        {
            using var server = new TestHttpServer();
            server.Enqueue(
                200,
                "[{\"id\":113,\"name\":\"MICHUPUP\",\"published\":true," +
                "\"filename_original\":\"MichuPup.vrm\",\"download_url\":\"/api/models/avatars/113/download\"}]");
            server.Enqueue(200, "avatar bytes");
            server.Enqueue(
                200,
                "[{\"id\":3209,\"name\":\"Video Game & 8 Bit\",\"published\":true," +
                "\"download_url\":\"/api/playlists/3209/download\"}]");
            server.Enqueue(200, "playlist bytes");

            var archiver = new ApiContentArchiver(
                new ContentApiSource(server.BaseUrl),
                _logger);
            string output = Path.Combine(_directory, "api-archive");

            CdnDownloadResult avatar = await archiver.ArchiveAsync(
                ContentType.Avatar,
                new CdnDownloadOptions(output, ContentType: ContentType.Avatar));
            CdnDownloadResult playlist = await archiver.ArchiveAsync(
                ContentType.Playlist,
                new CdnDownloadOptions(output, ContentType: ContentType.Playlist));

            Assert.True(avatar.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.True(playlist.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.True(File.Exists(Path.Combine(
                output, "models", "avatars", "113", "113-MICHUPUP.vrm")));
            Assert.True(File.Exists(Path.Combine(
                output, "playlists", "3209", "3209-Video-Game-and-8-Bit.playlist")));
        }

        [Fact]
        public async Task ApiContentArchiver_SanitizesPlaylistDisplayNames()
        {
            using var server = new TestHttpServer();
            string playlists =
                "[" +
                "{\"id\":413,\"name\":\"Reynoldszahl >2300\",\"published\":true}," +
                "{\"id\":1006,\"name\":\"EDM Playlist - <3\",\"published\":true}," +
                "{\"id\":1672,\"name\":\"lost | sreicht mir\",\"published\":true}," +
                "{\"id\":1815,\"name\":\"{(\\\"Happy\\\")#B-Day}\",\"published\":true}," +
                "{\"id\":3134,\"name\":\"HOLY S***!\",\"published\":true}," +
                "{\"id\":3461,\"name\":\"Maps by .*YaMimikyu*.\",\"published\":true}" +
                "]";
            server.Enqueue(200, playlists);
            for (int i = 0; i < 6; i++)
            {
                server.Enqueue(200, $"playlist bytes {i}");
            }

            var archiver = new ApiContentArchiver(
                new ContentApiSource(server.BaseUrl),
                _logger);
            string output = Path.Combine(_directory, "api-playlist-archive");
            CdnDownloadResult result = await archiver.ArchiveAsync(
                ContentType.Playlist,
                new CdnDownloadOptions(output, ContentType: ContentType.Playlist));

            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(6, result.Downloaded);
            Assert.Equal(0, result.Failed);
            Assert.True(File.Exists(Path.Combine(
                output, "playlists", "413", "413-Reynoldszahl-2300.playlist")));
            Assert.True(File.Exists(Path.Combine(
                output, "playlists", "1006", "1006-EDM-Playlist-3.playlist")));
            Assert.True(File.Exists(Path.Combine(
                output, "playlists", "1672", "1672-lost-sreicht-mir.playlist")));
            Assert.True(File.Exists(Path.Combine(
                output, "playlists", "1815", "1815-Happy-B-Day.playlist")));
            Assert.True(File.Exists(Path.Combine(
                output, "playlists", "3134", "3134-HOLY-S.playlist")));
            Assert.True(File.Exists(Path.Combine(
                output, "playlists", "3461", "3461-Maps-by-YaMimikyu.playlist")));
        }

        private static string ListingXml(
            string? nextToken,
            params (string Key, long Size, string? ETag)[] files)
        {
            var builder = new StringBuilder();
            builder.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
            builder.Append("<ListBucketResult xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\">");
            builder.Append("<IsTruncated>");
            builder.Append(nextToken == null ? "false" : "true");
            builder.Append("</IsTruncated>");
            if (nextToken != null)
            {
                builder.Append("<NextContinuationToken>");
                builder.Append(System.Security.SecurityElement.Escape(nextToken));
                builder.Append("</NextContinuationToken>");
            }

            foreach ((string key, long size, string? etag) in files)
            {
                builder.Append("<Contents><Key>");
                builder.Append(System.Security.SecurityElement.Escape(key));
                builder.Append("</Key><LastModified>2024-07-19T14:18:08.000Z</LastModified>");
                if (etag != null)
                {
                    builder.Append("<ETag>&quot;");
                    builder.Append(etag);
                    builder.Append("&quot;</ETag>");
                }
                builder.Append("<Size>");
                builder.Append(size);
                builder.Append("</Size></Contents>");
            }

            builder.Append("</ListBucketResult>");
            return builder.ToString();
        }

        private sealed class FakeStatusProvider : ICdnStatusProvider
        {
            private readonly IReadOnlyDictionary<int, CdnContentStatus> _statuses;

            public FakeStatusProvider(IReadOnlyDictionary<int, CdnContentStatus> statuses)
            {
                _statuses = statuses;
            }

            public Task<IReadOnlyDictionary<int, CdnContentStatus>> GetStatusesAsync(
                ContentType contentType,
                IReadOnlyCollection<int> contentIds,
                CancellationToken cancellationToken = default) =>
                Task.FromResult(_statuses);
        }
    }
}
