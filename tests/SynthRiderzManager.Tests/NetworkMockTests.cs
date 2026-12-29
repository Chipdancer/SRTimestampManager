using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MonoTorrent;
using SynthRiderzManager.Content;
using SynthRiderzManager.Content.Models;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using Xunit;

namespace SynthRiderzManager.Tests
{
    [Collection("FileUtils")]
    [Trait("Category", "Network")]
    public sealed class NetworkMockTests : IDisposable
    {
        private const string MagnetA =
            "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567&dn=first";
        private const string MagnetB =
            "magnet:?xt=urn:btih:76543210fedcba9876543210fedcba9876543210&dn=second";

        private readonly string _directory;
        private readonly string _persistentDirectory;
        private readonly string _synthRoot;
        private readonly string _originalContentDirectory = FileUtils.OverrideSynthCustomContentDir;
        private readonly string _originalPersistentDirectory = FileUtils.OverridePersistentFolder;
        private readonly TestLogger _logger = new();

        public NetworkMockTests()
        {
            _directory = Path.Combine(Path.GetTempPath(), "srtimestamp-network-" + Guid.NewGuid().ToString("N"));
            _persistentDirectory = Path.Combine(_directory, "persistent");
            _synthRoot = Path.Combine(_directory, "SynthRidersUC");
            Directory.CreateDirectory(Path.Combine(_synthRoot, "CustomSongs"));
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
        public async Task GetLatestPublishedBeatmapId_ReadsTheNewestPublishedMap()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, Page(
                "{\"id\":5,\"published\":true,\"hash\":\"hash-5\",\"filename\":\"five.synth\"}," +
                "{\"id\":6,\"published\":false,\"hash\":\"hash-6\",\"filename\":\"six.synth\"}"));
            var manager = CreateManager(server.BaseUrl + "beatmaps");

            int? id = await manager.GetLatestPublishedBeatmapId(CancellationToken.None);

            Assert.Equal(5, id);
        }

        [Fact]
        public async Task GetMapAvailability_IgnoresIdsBeyondLatestPublished()
        {
            using var server = new TestHttpServer();
            var manager = CreateManager(server.BaseUrl + "beatmaps");
            manager.customFileManager.db.SetApiMapAvailability(105, isAvailable: false);

            Dictionary<int, bool?> availability = await manager.GetMapAvailability(
                new[] { 101, 105 },
                CancellationToken.None,
                latestPublishedId: 100);

            Assert.Empty(availability);
            Assert.False(manager.customFileManager.db.IsApiMapConfirmedMissing(105));
            Assert.Equal(0, server.RequestCount);
        }

        [Fact]
        public async Task GetMapById_ReadsTheRequestedMap()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, "{\"id\":7,\"hash\":\"hash-7\",\"filename\":\"seven.synth\"}");
            var manager = CreateManager(server.BaseUrl + "beatmaps");

            MapItem? map = await manager.GetMapById(7, CancellationToken.None);

            Assert.NotNull(map);
            Assert.Equal(7, map!.id);
            Assert.Equal("seven.synth", map.filename);
        }

        [Fact]
        public async Task GetMapById_ReturnsNullForAMissingMap()
        {
            using var server = new TestHttpServer();
            server.Enqueue(404, "missing");
            var manager = CreateManager(server.BaseUrl + "beatmaps");

            Assert.Null(await manager.GetMapById(404, CancellationToken.None));
        }

        [Fact]
        public async Task GetConfirmedMissingMapIds_ClassifiesMissingAndAvailableMaps()
        {
            using var server = new TestHttpServer();
            server.Enqueue(404, "missing");
            server.Enqueue(200, "{\"id\":2,\"hash\":\"hash-2\",\"filename\":\"two.synth\"}");
            var manager = CreateManager(server.BaseUrl + "beatmaps");

            // The mock server returns queued responses in request order, and parallel
            // lookups would race for the 404 and 200 entries.
            HashSet<int> missingOne = await manager.GetConfirmedMissingMapIds(
                new[] { 1 },
                CancellationToken.None);
            HashSet<int> missingTwo = await manager.GetConfirmedMissingMapIds(
                new[] { 2 },
                CancellationToken.None);

            Assert.Equal(new HashSet<int> { 1 }, missingOne);
            Assert.Empty(missingTwo);
            Assert.Equal(2, server.RequestCount);
        }

        [Fact]
        public async Task GetMapsInIdRange_ReadsEveryPage()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, Page(
                "{\"id\":10,\"hash\":\"hash-10\",\"filename\":\"ten.synth\"}," +
                "{\"id\":11,\"hash\":\"hash-11\",\"filename\":\"eleven.synth\"}"));
            var manager = CreateManager(server.BaseUrl + "beatmaps");

            List<MapItem>? maps = await manager.GetMapsInIdRange(10, 11, CancellationToken.None);

            Assert.NotNull(maps);
            Assert.Equal(new[] { 10, 11 }, maps!.Select(map => map.id));
            Assert.Equal(1, server.RequestCount);
        }

        [Fact]
        public async Task GetMapPage_ReadsOnePage()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, Page("{\"id\":12,\"hash\":\"hash-12\",\"filename\":\"twelve.synth\"}"));
            var manager = CreateManager(server.BaseUrl + "beatmaps");

            MapPage? page = await manager.GetMapPage(
                50,
                1,
                DateTimeOffset.UtcNow.AddDays(-1),
                null,
                CancellationToken.None);

            Assert.NotNull(page);
            MapItem map = Assert.Single(page!.data);
            Assert.Equal(12, map.id);
        }

        [Fact]
        public async Task GetMapsSinceTimeForDifficulties_ReadsEveryPage()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, Page("{\"id\":13,\"hash\":\"hash-13\",\"filename\":\"thirteen.synth\"}"));
            var manager = CreateManager(server.BaseUrl + "beatmaps");

            List<MapItem>? maps = await manager.GetMapsSinceTimeForDifficulties(
                DateTimeOffset.UtcNow.AddDays(-1),
                new List<string> { "Expert" },
                CancellationToken.None);

            Assert.NotNull(maps);
            Assert.Equal(13, Assert.Single(maps!).id);
        }

        [Fact]
        public async Task DownloadSongsSinceTime_DownloadsAMapFromTheMockedApi()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, Page("{\"id\":21,\"hash\":\"hash-21\",\"filename\":\"twenty-one.synth\"}"));
            server.Enqueue(200, CreatePayload(21, "hash-21"));
            var manager = CreateManager(server.BaseUrl + "beatmaps", server.BaseUrl + "download");

            DownloadResult result = await manager.DownloadSongsSinceTime(
                DateTimeOffset.UtcNow.AddDays(-1),
                null,
                CancellationToken.None);

            Assert.True(result.Success);
            Assert.Equal(1, result.NewMapsFound);
            Assert.Equal(1, result.NewMapsDownloaded);
            Assert.True(File.Exists(Path.Combine(_synthRoot, "CustomSongs", "twenty-one.synth")));
            Assert.Contains(
                _logger.DebugMessages,
                message => message.Contains(
                    "Queued beatmap: ID 21 | File: twenty-one.synth",
                    StringComparison.Ordinal));
            Assert.Contains(
                _logger.DebugMessages,
                message => message.Contains(
                    "Downloaded beatmap: ID 21 | File: twenty-one.synth",
                    StringComparison.Ordinal));
            Assert.Contains(
                _logger.DebugMessages,
                message => message.Contains("Temporary download directory:"));
        }

        [Fact]
        public async Task DownloadSongsSinceTime_DoesNotAnnounceTempDirectoryWhenNothingIsNeeded()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, Page());
            var manager = CreateManager(server.BaseUrl + "beatmaps");

            DownloadResult result = await manager.DownloadSongsSinceTime(
                DateTimeOffset.UtcNow.AddDays(-1),
                null,
                CancellationToken.None);

            Assert.True(result.Success);
            Assert.Equal(0, result.NewMapsFound);
            Assert.DoesNotContain(
                _logger.DebugMessages,
                message => message.Contains("Temporary download directory"));
        }

        [Fact]
        public async Task DownloadBeatmapsInIdRange_DownloadsAPublishedMap()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, Page(
                "{\"id\":22,\"published\":true,\"hash\":\"hash-22\",\"filename\":\"twenty-two.synth\"}"));
            server.Enqueue(200, CreatePayload(22, "hash-22"));
            var manager = CreateManager(server.BaseUrl + "beatmaps", server.BaseUrl + "download");

            DownloadResult result = await manager.DownloadBeatmapsInIdRange(22, 22, CancellationToken.None);

            Assert.True(result.Success);
            Assert.Equal(1, result.NewMapsDownloaded);
            Assert.True(File.Exists(Path.Combine(_synthRoot, "CustomSongs", "twenty-two.synth")));
        }

        [Fact]
        public async Task DownloadBeatmapsByIdWalk_DryRunProbesDownloadAndMetadata()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, "payload");
            server.Enqueue(200, "{\"id\":23,\"published\":true,\"hash\":\"hash-23\",\"filename\":\"twenty-three.synth\"}");
            var manager = CreateManager(server.BaseUrl + "beatmaps", server.BaseUrl + "download");
            manager.customFileManager.DryRun = true;

            DownloadResult result = await manager.DownloadBeatmapsByIdWalk(
                23,
                23,
                23,
                CancellationToken.None);

            Assert.True(result.Success);
            Assert.Equal(1, result.NewMapsFound);
            Assert.Equal(2, server.RequestCount);
        }


        [Fact]
        public async Task DownloadBeatmapsByIdWalk_SkipsDraftsByDefault()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, CreatePayload(24, "hash-24"));
            server.Enqueue(200, """
                {"id":24,"published":true,"is_draft":true,"hash":"hash-24","filename":"DRAFT-24-song.synth"}
                """);
            var manager = CreateManager(server.BaseUrl + "beatmaps", server.BaseUrl + "download");

            DownloadResult result = await manager.DownloadBeatmapsByIdWalk(
                24,
                24,
                24,
                CancellationToken.None);

            Assert.True(result.Success);
            Assert.Equal(0, result.NewMapsDownloaded);
            Assert.False(File.Exists(Path.Combine(_synthRoot, "CustomSongs", "DRAFT-24-song.synth")));
        }

        [Fact]
        public async Task DownloadBeatmapsByIdWalk_IncludesDraftsWhenRequested()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, CreatePayload(25, "hash-25"));
            server.Enqueue(200, """
                {"id":25,"published":true,"is_draft":true,"hash":"hash-25","filename":"DRAFT-25-song.synth"}
                """);
            var manager = CreateManager(server.BaseUrl + "beatmaps", server.BaseUrl + "download");

            DownloadResult result = await manager.DownloadBeatmapsByIdWalk(
                25,
                25,
                25,
                CancellationToken.None,
                includeDrafts: true);

            Assert.True(result.Success);
            Assert.Equal(1, result.NewMapsDownloaded);
            Assert.True(File.Exists(Path.Combine(_synthRoot, "CustomSongs", "DRAFT-25-song.synth")));
        }

        [Fact]
        public async Task DownloadBeatmapsByIdWalk_SkipsUnpublishedByDefault()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, CreatePayload(26, "hash-26"));
            server.Enqueue(200, """
                {"id":26,"published":false,"is_draft":false,"hash":"hash-26","filename":"26-song.synth"}
                """);
            var manager = CreateManager(server.BaseUrl + "beatmaps", server.BaseUrl + "download");

            DownloadResult result = await manager.DownloadBeatmapsByIdWalk(
                26,
                26,
                26,
                CancellationToken.None);

            Assert.True(result.Success);
            Assert.Equal(0, result.NewMapsDownloaded);
            Assert.False(File.Exists(Path.Combine(_synthRoot, "CustomSongs", "26-song.synth")));
        }

        [Fact]
        public async Task DownloadBeatmapsByIdWalk_IncludesUnpublishedWhenRequested()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, CreatePayload(27, "hash-27"));
            server.Enqueue(200, """
                {"id":27,"published":false,"is_draft":false,"hash":"hash-27","filename":"27-song.synth"}
                """);
            var manager = CreateManager(server.BaseUrl + "beatmaps", server.BaseUrl + "download");

            DownloadResult result = await manager.DownloadBeatmapsByIdWalk(
                27,
                27,
                27,
                CancellationToken.None,
                includeUnpublished: true);

            Assert.True(result.Success);
            Assert.Equal(1, result.NewMapsDownloaded);
            Assert.True(File.Exists(Path.Combine(_synthRoot, "CustomSongs", "27-song.synth")));
        }

        [Fact]
        public async Task DownloadMap_ReturnsFalseWhenTheEndpointIsPermanentlyUnavailable()
        {
            using var server = new TestHttpServer();
            server.Enqueue(404, "missing");
            var manager = CreateManager(server.BaseUrl + "beatmaps", server.BaseUrl + "download");
            var map = new MapItem
            {
                id = 31,
                hash = "hash-31",
                filename = "thirty-one.synth",
            };

            bool downloaded = await manager.DownloadMap(
                map,
                Path.Combine(_directory, "temp"),
                CancellationToken.None);

            Assert.False(downloaded);
            Assert.False(File.Exists(Path.Combine(_synthRoot, "CustomSongs", "thirty-one.synth")));
        }

        [Fact]
        public async Task SynplicityDownloadManager_GetMapPage_UsesTheInjectedEndpoint()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, Page("{\"id\":41,\"hash\":\"hash-41\",\"filename\":\"forty-one.synth\"}"));
            var customFileManager = new CustomFileManager(_logger);
            var manager = new SynplicityDownloadManager(
                _logger,
                customFileManager,
                server.BaseUrl + "beatmaps");

            MapPage? page = await manager.GetMapPage(
                50,
                1,
                DateTimeOffset.UtcNow.AddDays(-1),
                null,
                CancellationToken.None);

            Assert.NotNull(page);
            Assert.Equal(41, Assert.Single(page!.data).id);
        }

        [Fact]
        public async Task GetHeadersOnlyAsync_ReturnsTheResponseHeaders()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, "payload");

            using var response = await HttpUtils.Instance.GetHeadersOnlyAsync(
                new Uri(server.BaseUrl),
                5,
                _logger);

            Assert.NotNull(response);
            Assert.Equal(System.Net.HttpStatusCode.OK, response!.StatusCode);
            Assert.Equal(1, server.RequestCount);
        }

        [Fact]
        public async Task MapSearchMetadataRepo_CachesSynthriderzResultAndSkipsTheSecondRequest()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, Page(
                "{\"id\":51,\"hash\":\"hash-51\",\"filename\":\"fifty-one.synth\"," +
                "\"title\":\"Fifty One\",\"artist\":\"Artist\",\"mapper\":\"Mapper\"," +
                "\"published_at\":\"2024-01-01T00:00:00Z\"}"));
            var repo = new MapSearchMetadataRepo(_logger, server.BaseUrl + "beatmaps", useSynplicity: false);
            await repo.Initialize();

            MapSearchMetadata? first = await repo.GetMetadataWithFallbacks(
                "fifty-one.synth",
                TimeSpan.FromSeconds(5),
                CancellationToken.None);
            MapSearchMetadata? second = await repo.GetMetadataWithFallbacks(
                "fifty-one.synth",
                TimeSpan.FromSeconds(5),
                CancellationToken.None);

            Assert.NotNull(first);
            Assert.Equal("Fifty One", first!.MapName);
            Assert.Equal("Fifty One", second!.MapName);
            Assert.Equal(1, server.RequestCount);
        }

        [Fact]
        public async Task MapSearchMetadataRepo_FallsBackToSynplicityWhenSynthriderzMisses()
        {
            using var server = new TestHttpServer();
            server.Enqueue(404, "missing");
            server.Enqueue(200, "{\"FileName\":\"fifty-two.synth\",\"MapName\":\"Syn Fifty Two\",\"PublishedAtTimestampSec\":123}");
            var repo = new MapSearchMetadataRepo(
                _logger,
                server.BaseUrl + "beatmaps",
                server.BaseUrl + "syn/beatmaps",
                useSynthriderz: true,
                useSynplicity: true);
            await repo.Initialize();

            MapSearchMetadata? metadata = await repo.GetMetadataWithFallbacks(
                "fifty-two.synth",
                TimeSpan.FromSeconds(5),
                CancellationToken.None);

            Assert.NotNull(metadata);
            Assert.Equal("Syn Fifty Two", metadata!.MapName);
            Assert.Equal(2, server.RequestCount);
        }

        [Fact]
        public async Task MagnetLinkRepo_CachesTheRemoteMagnetAndReusesIt()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, $"{{\"magnet_uri\":\"{MagnetA}\",\"updated_at\":\"2024-01-01\"}}");
            server.Enqueue(200, $"{{\"magnet_uri\":\"{MagnetA}\",\"updated_at\":\"2024-01-01\"}}");
            string magnetPath = Path.Combine(_persistentDirectory, "magnet_songs.txt");
            var repo = new MagnetLinkRepo(_logger, server.BaseUrl + "torrent", magnetPath);

            MagnetLink? first = await repo.TryGetMagnetLinkAsync();
            MagnetLink? second = await repo.TryGetMagnetLinkAsync();

            Assert.NotNull(first);
            Assert.NotNull(second);
            Assert.True(File.Exists(magnetPath));
            Assert.Equal(2, server.RequestCount);
        }

        [Fact]
        public async Task MagnetLinkRepo_UsesTheLocalMagnetWhenTheApiFails()
        {
            using var server = new TestHttpServer();
            server.Enqueue(404, "missing");
            string magnetPath = Path.Combine(_persistentDirectory, "magnet_songs.txt");
            await File.WriteAllTextAsync(magnetPath, MagnetA);
            var repo = new MagnetLinkRepo(_logger, server.BaseUrl + "torrent", magnetPath);

            MagnetLink? magnet = await repo.TryGetMagnetLinkAsync();

            Assert.NotNull(magnet);
            Assert.Contains(_logger.ErrorMessages, message => message.Contains("using local cached link"));
        }

        [Fact]
        public async Task MagnetLinkRepo_InvalidatesTheCachedTorrentWhenTheMagnetChanges()
        {
            using var server = new TestHttpServer();
            string magnetPath = Path.Combine(_persistentDirectory, "magnet_songs.txt");
            await File.WriteAllTextAsync(magnetPath, MagnetA);
            await File.WriteAllTextAsync(FileUtils.CachedTorrentFile, "cached torrent");
            server.Enqueue(200, $"{{\"magnet_uri\":\"{MagnetB}\",\"updated_at\":\"2024-02-01\"}}");
            var repo = new MagnetLinkRepo(_logger, server.BaseUrl + "torrent", magnetPath);

            MagnetLink? magnet = await repo.TryGetMagnetLinkAsync();

            Assert.NotNull(magnet);
            Assert.False(File.Exists(FileUtils.CachedTorrentFile));
            Assert.Contains(MagnetB, await File.ReadAllTextAsync(magnetPath));
        }

        [Fact]
        public async Task MagnetLinkRepo_ReturnsNullWhenNeitherSourceHasAMagnet()
        {
            using var server = new TestHttpServer();
            server.Enqueue(404, "missing");
            string magnetPath = Path.Combine(_persistentDirectory, "magnet_songs.txt");
            var repo = new MagnetLinkRepo(_logger, server.BaseUrl + "torrent", magnetPath);

            Assert.Null(await repo.TryGetMagnetLinkAsync());
            Assert.Contains(_logger.ErrorMessages, message => message.Contains("No local link"));
        }

        private TestDownloadManager CreateManager(string pageUrl, string? downloadUrl = null) =>
            new(
                _logger,
                new CustomFileManager(_logger),
                downloadUrl ?? pageUrl + "/download",
                pageUrl);

        private static string Page(params string[] items) =>
            $"{{\"count\":{items.Length},\"total\":{items.Length},\"page\":1,\"pagecount\":1," +
            $"\"data\":[{string.Join(",", items)}]}}";

        private static byte[] CreatePayload(int id, string hash)
        {
            string path = Path.Combine(Path.GetTempPath(), "srtimestamp-payload-" + Guid.NewGuid().ToString("N"));
            try
            {
                using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
                {
                    var metadataEntry = archive.CreateEntry("synthriderz.meta.json");
                    using var writer = new StreamWriter(metadataEntry.Open());
                    writer.Write($"{{\"id\":{id},\"hash\":\"{hash}\"}}");
                }

                return File.ReadAllBytes(path);
            }
            finally
            {
                File.Delete(path);
            }
        }

        private sealed class TestDownloadManager : SynthriderzDownloadManager
        {
            private readonly string _downloadUrl;
            private readonly string _pageUrl;

            public TestDownloadManager(
                ILogHandler logger,
                CustomFileManager customFileManager,
                string downloadUrl,
                string pageUrl)
                : base(logger, customFileManager)
            {
                _downloadUrl = downloadUrl;
                _pageUrl = pageUrl;
            }

            public override string GetDownloadUrl(MapItem map) => _downloadUrl;

            public override string GetDownloadUrl(int id) => _downloadUrl;

            public override string MapPageUrl => _pageUrl;
        }
    }
}
