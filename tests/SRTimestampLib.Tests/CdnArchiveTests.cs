using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SRCustomLib;
using Xunit;

namespace SRTimestampLib.Tests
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
            IReadOnlyList<CdnBeatmapFile> files = await catalog.ListBeatmapFilesAsync(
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
            Assert.Equal(1, first.MapsSelected);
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
                new FakeStatusProvider(new Dictionary<int, CdnMapStatus>
                {
                    [42] = new CdnMapStatus(42, CdnMapPublication.Unknown, null),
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
            var statuses = new Dictionary<int, CdnMapStatus>
            {
                [42] = new CdnMapStatus(42, CdnMapPublication.Published, null),
                [77] = new CdnMapStatus(77, CdnMapPublication.Draft, null),
                [88] = new CdnMapStatus(88, CdnMapPublication.Unpublished, null),
                [99] = new CdnMapStatus(99, CdnMapPublication.Removed, null),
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
            Assert.Equal(2, defaults.MapsSelected);
            Assert.Equal(2, defaults.FilesSelected);
            Assert.True(widened.Success);
            Assert.Equal(4, widened.MapsSelected);
            Assert.Equal(4, widened.FilesSelected);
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
            Assert.Equal(1, result.MapsFound);
            Assert.Equal(1, result.FilesFound);
            Assert.Equal(1, result.MapsSelected);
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
            Assert.Equal(1, result.MapsSelected);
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
            IReadOnlyList<CdnBeatmapFile> files = await catalog.ListBeatmapFilesAsync(
                _logger,
                CancellationToken.None);

            CdnBeatmapFile file = Assert.Single(files);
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

        private sealed class FakeStatusProvider : ICdnMapStatusProvider
        {
            private readonly IReadOnlyDictionary<int, CdnMapStatus> _statuses;

            public FakeStatusProvider(IReadOnlyDictionary<int, CdnMapStatus> statuses)
            {
                _statuses = statuses;
            }

            public Task<IReadOnlyDictionary<int, CdnMapStatus>> GetStatusesAsync(
                IReadOnlyCollection<int> mapIds,
                CancellationToken cancellationToken = default) =>
                Task.FromResult(_statuses);
        }
    }
}
