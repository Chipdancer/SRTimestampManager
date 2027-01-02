using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SynthRiderzManager.Content;
using SynthRiderzManager.Core;
using Xunit;

namespace SynthRiderzManager.Tests
{
    [Collection("FileUtils")]
    [Trait("Category", "Network")]
    [Trait("Category", "Functional")]
    public sealed class MapRepoFunctionalTests : IDisposable
    {
        private readonly string _directory;
        private readonly string _contentRoot;
        private readonly string _persistentRoot;
        private readonly string _originalContentDirectory = FileUtils.OverrideSynthCustomContentDir;
        private readonly string _originalPersistentDirectory = FileUtils.OverridePersistentFolder;
        private readonly TestLogger _logger = new();

        public MapRepoFunctionalTests()
        {
            _directory = Path.Combine(Path.GetTempPath(), "srtimestamp-maprepo-" + Guid.NewGuid().ToString("N"));
            _contentRoot = Path.Combine(_directory, "SynthRidersUC");
            _persistentRoot = Path.Combine(_directory, "persistent");
            Directory.CreateDirectory(Path.Combine(_contentRoot, "CustomSongs"));
            Directory.CreateDirectory(_persistentRoot);
            FileUtils.OverrideSynthCustomContentDir = _contentRoot;
            FileUtils.OverridePersistentFolder = _persistentRoot;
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
        public void NormalizeDifficulties_TreatsAnEmptySelectionAsNoFilter()
        {
            Assert.Null(MapRepo.NormalizeDifficulties(null));
            Assert.Null(MapRepo.NormalizeDifficulties(new List<string>()));

            HashSet<string>? difficulties = MapRepo.NormalizeDifficulties(
                new List<string> { "Expert", "Hard" });

            Assert.NotNull(difficulties);
            Assert.Contains("Expert", difficulties);
            Assert.Contains("Hard", difficulties);
        }

        [Fact]
        public void MapRepo_TorrentIsDisabledByDefault()
        {
            var repo = new MapRepo(
                _logger,
                useSynthriderz: false,
                useSynplicity: false,
                customFileManager: new CustomFileManager(_logger));

            FieldInfo? torrent = typeof(MapRepo).GetField(
                "_repoTorrent",
                BindingFlags.Instance | BindingFlags.NonPublic);

            Assert.NotNull(torrent);
            Assert.Null(torrent!.GetValue(repo));
        }

        [Fact]
        public async Task TryDownloadWithFallbacks_DoesNotUseSynByDefault()
        {
            using var server = new TestHttpServer();
            server.Enqueue(404, "missing");
            var synthriderzSource = new ContentApiSource(server.BaseUrl + "z/");
            var synplicitySource = new ContentApiSource(server.BaseUrl + "syn/");
            var customFileManager = new CustomFileManager(_logger);
            var repo = new MapRepo(
                _logger,
                useSynthriderz: true,
                customFileManager: customFileManager,
                synthriderzApiSource: synthriderzSource,
                synplicityApiSource: synplicitySource);

            DownloadResult result = await repo.TryDownloadWithFallbacks(
                DateTime.UtcNow.AddDays(-1),
                null,
                CancellationToken.None);

            Assert.False(result.Success);
            Assert.Equal(1, server.RequestCount);
            Assert.DoesNotContain(
                _logger.DebugMessages,
                message => message.StartsWith("Attempting to download", StringComparison.Ordinal));
        }

        [Fact]
        public async Task TryDownloadWithFallbacks_DoesNotAnnounceASourceWithoutDownloads()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, Page());
            var synthriderzSource = new ContentApiSource(server.BaseUrl + "z/");
            var repo = new MapRepo(
                _logger,
                useSynthriderz: true,
                customFileManager: new CustomFileManager(_logger),
                synthriderzApiSource: synthriderzSource);

            DownloadResult result = await repo.TryDownloadWithFallbacks(
                DateTime.UtcNow.AddDays(-1),
                null,
                CancellationToken.None);

            Assert.True(result.Success);
            Assert.Equal(0, result.NewMapsFound);
            Assert.DoesNotContain(
                _logger.DebugMessages,
                message => message.StartsWith("Attempting to download", StringComparison.Ordinal));
        }

        [Fact]
        public async Task TryDownloadWithFallbacks_UsesSynWhenZReturnsPermanentFailure()
        {
            using var server = new TestHttpServer();
            server.Enqueue(404, "missing");
            server.Enqueue(200, Page(
                "{\"id\":61,\"hash\":\"hash-61\",\"filename\":\"sixty-one.synth\"," +
                "\"download_url\":\"download\",\"title\":\"Sixty One\",\"published\":true}"));
            server.Enqueue(200, CreatePayload(61, "hash-61"));
            var synthriderzSource = new ContentApiSource(server.BaseUrl + "z/");
            var synplicitySource = new ContentApiSource(server.BaseUrl + "syn/");
            var customFileManager = new CustomFileManager(_logger);
            var repo = new MapRepo(
                _logger,
                useSynthriderz: true,
                useSynplicity: true,
                useTorrent: false,
                customFileManager,
                synthriderzSource,
                synplicitySource);

            DownloadResult result = await repo.TryDownloadWithFallbacks(
                DateTime.UtcNow.AddDays(-1),
                null,
                CancellationToken.None);

            Assert.True(result.Success);
            Assert.Equal(1, result.NewMapsFound);
            Assert.Equal(1, result.NewMapsDownloaded);
            Assert.Equal(3, server.RequestCount);
            Assert.True(File.Exists(Path.Combine(FileUtils.CustomSongsPath, "sixty-one.synth")));
            Assert.Contains(
                _logger.DebugMessages,
                message => message == "Attempting to download from Synplicity...");
            Assert.DoesNotContain(
                _logger.DebugMessages,
                message => message == "Attempting to download from Z...");
        }

        [Fact]
        public async Task TryDownloadWithFallbacks_DryRunOnlyQueriesZ()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, Page(
                "{\"id\":62,\"hash\":\"hash-62\",\"filename\":\"sixty-two.synth\",\"published\":true}"));
            var synthriderzSource = new ContentApiSource(server.BaseUrl + "z/");
            var synplicitySource = new ContentApiSource(server.BaseUrl + "syn/");
            var customFileManager = new CustomFileManager(_logger) { DryRun = true };
            var repo = new MapRepo(
                _logger,
                useSynthriderz: true,
                useSynplicity: true,
                useTorrent: false,
                customFileManager,
                synthriderzSource,
                synplicitySource);

            DownloadResult result = await repo.TryDownloadWithFallbacks(
                DateTime.UtcNow.AddDays(-1),
                null,
                CancellationToken.None);

            Assert.True(result.Success);
            Assert.Equal(1, result.NewMapsFound);
            Assert.Equal(0, result.NewMapsDownloaded);
            Assert.Equal(1, server.RequestCount);
            Assert.Contains(server.RequestUrls, url => url.Contains("/z/api/beatmaps"));
            Assert.Contains(
                _logger.DebugMessages,
                message => message == "Attempting to download from Z...");
        }

        private static string Page(params string[] items) =>
            $"{{\"count\":{items.Length},\"total\":{items.Length},\"page\":1,\"pagecount\":1," +
            $"\"data\":[{string.Join(",", items)}]}}";

        private static byte[] CreatePayload(int id, string hash)
        {
            string path = Path.Combine(Path.GetTempPath(), "srtimestamp-maprepo-payload-" + Guid.NewGuid().ToString("N"));
            try
            {
                using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
                {
                    var metadataEntry = archive.CreateEntry("synthriderz.meta.json");
                    using var writer = new StreamWriter(metadataEntry.Open(), new UTF8Encoding(false));
                    writer.Write($"{{\"id\":{id},\"hash\":\"{hash}\"}}");
                }

                return File.ReadAllBytes(path);
            }
            finally
            {
                File.Delete(path);
            }
        }
    }
}
