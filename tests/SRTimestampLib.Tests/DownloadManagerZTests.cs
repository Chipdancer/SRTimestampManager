using System;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using SRCustomLib;
using SRTimestampLib;
using SRTimestampLib.Models;
using Xunit;

namespace SRTimestampLib.Tests
{
    [Collection("FileUtils")]
    public sealed class DownloadManagerZTests : IDisposable
    {
        private readonly string _directory;
        private readonly TestLogger _logger = new();

        public DownloadManagerZTests()
        {
            _directory = Path.Combine(Path.GetTempPath(), "srtimestamp-download-" + Guid.NewGuid().ToString("N"));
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
        public async Task DownloadMap_AppliesApiTimestampToFreshFile()
        {
            var publishedAt = new DateTimeOffset(2024, 5, 6, 7, 8, 8, TimeSpan.Zero);
            byte[] payload = CreatePayload(42, "hash-42");
            var map = new MapItem
            {
                id = 42,
                hash = "hash-42",
                filename = "song.synth",
                published_at = publishedAt.ToString("O")
            };

            string synthRoot = Path.Combine(_directory, "SynthRidersUC");
            string songsDirectory = Path.Combine(synthRoot, "CustomSongs");
            Directory.CreateDirectory(songsDirectory);

            string originalOverride = FileUtils.OverrideSynthCustomContentDir;
            try
            {
                FileUtils.OverrideSynthCustomContentDir = synthRoot;
                using var server = new TestHttpServer();
                server.Enqueue(200, payload);
                var manager = new CustomFileManager(_logger);
                var downloadManager = new TestDownloadManager(_logger, manager, server.BaseUrl);

                bool downloaded = await downloadManager.DownloadMap(
                    map,
                    Path.Combine(_directory, "temp"),
                    CancellationToken.None);

                Assert.True(downloaded);
                string finalPath = Path.Combine(songsDirectory, "song.synth");
                Assert.True(File.Exists(finalPath));
                Assert.Equal(publishedAt.UtcDateTime, File.GetLastWriteTimeUtc(finalPath), TimeSpan.FromSeconds(1));
            }
            finally
            {
                FileUtils.OverrideSynthCustomContentDir = originalOverride;
            }
        }

        [Fact]
        public async Task DownloadMap_FallsBackToArchiveTimestampWhenApiTimestampIsMissing()
        {
            var archiveTime = new DateTimeOffset(2024, 5, 6, 7, 8, 8, TimeSpan.Zero);
            byte[] payload = CreatePayload(43, "hash-43", archiveTime);
            var map = new MapItem
            {
                id = 43,
                hash = "hash-43",
                filename = "archive-song.synth"
            };

            string synthRoot = Path.Combine(_directory, "SynthRidersUC");
            string songsDirectory = Path.Combine(synthRoot, "CustomSongs");
            Directory.CreateDirectory(songsDirectory);

            string originalOverride = FileUtils.OverrideSynthCustomContentDir;
            try
            {
                FileUtils.OverrideSynthCustomContentDir = synthRoot;
                using var server = new TestHttpServer();
                server.Enqueue(200, payload);
                var manager = new CustomFileManager(_logger);
                var downloadManager = new TestDownloadManager(_logger, manager, server.BaseUrl);

                bool downloaded = await downloadManager.DownloadMap(
                    map,
                    Path.Combine(_directory, "temp"),
                    CancellationToken.None);

                Assert.True(downloaded);
                string finalPath = Path.Combine(songsDirectory, "archive-song.synth");
                Assert.True(File.Exists(finalPath));
                Assert.Equal(archiveTime.UtcDateTime, File.GetLastWriteTimeUtc(finalPath), TimeSpan.FromSeconds(2));
            }
            finally
            {
                FileUtils.OverrideSynthCustomContentDir = originalOverride;
            }
        }

        private static byte[] CreatePayload(int id, string hash, DateTimeOffset? archiveTime = null)
        {
            string path = Path.Combine(Path.GetTempPath(), "srtimestamp-payload-" + Guid.NewGuid().ToString("N"));
            try
            {
                using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
                {
                    var metadataEntry = archive.CreateEntry("synthriderz.meta.json");
                    using (var writer = new StreamWriter(metadataEntry.Open()))
                    {
                        writer.Write($"{{\"id\":{id},\"hash\":\"{hash}\"}}");
                    }

                    if (archiveTime.HasValue)
                    {
                        var beatmapEntry = archive.CreateEntry("beatmap.meta.json");
                        beatmapEntry.LastWriteTime = archiveTime.Value;
                        using var writer = new StreamWriter(beatmapEntry.Open());
                        writer.Write("{}");
                    }
                }

                return File.ReadAllBytes(path);
            }
            finally
            {
                File.Delete(path);
            }
        }

        private sealed class TestDownloadManager : DownloadManagerZ
        {
            private readonly string _downloadUrl;

            public TestDownloadManager(ISRLogHandler logger, CustomFileManager customFileManager, string downloadUrl)
                : base(logger, customFileManager)
            {
                _downloadUrl = downloadUrl;
            }

            public override string GetDownloadUrl(MapItem map) => _downloadUrl;
        }
    }
}
