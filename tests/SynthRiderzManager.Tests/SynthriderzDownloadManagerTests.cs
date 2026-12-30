using System;
using System.IO;
using System.IO.Compression;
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
    public sealed class SynthriderzDownloadManagerTests : IDisposable
    {
        private readonly string _directory;
        private readonly TestLogger _logger = new();

        public SynthriderzDownloadManagerTests()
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

        [Fact]
        public async Task DownloadBeatmapsByIdWalk_ReusesCachedMapMetadata()
        {
            string synthRoot = Path.Combine(_directory, "SynthRidersUC");
            string songsDirectory = Path.Combine(synthRoot, "CustomSongs");
            Directory.CreateDirectory(songsDirectory);
            string mapPath = Path.Combine(songsDirectory, "42-cached.synth");
            File.WriteAllBytes(mapPath, CreatePayload(42, "hash-42"));
            var map = new MapItem
            {
                id = 42,
                hash = "hash-42",
                filename = "42-cached.synth",
                title = "Cached",
                published = true,
            };

            string originalOverride = FileUtils.OverrideSynthCustomContentDir;
            try
            {
                FileUtils.OverrideSynthCustomContentDir = synthRoot;
                using var server = new TestHttpServer();
                var manager = new CustomFileManager(_logger);
                manager.db.TryAddMap(new MapMetadata(42, "hash-42", mapPath), _logger);
                manager.db.RecordContentMetadata(
                    ContentMetadataSnapshot.FromContentItem(map, ContentType.Map, DateTime.UtcNow));
                var downloadManager = new TestDownloadManager(
                    _logger,
                    manager,
                    server.BaseUrl + "download",
                    server.BaseUrl + "beatmaps");

                DownloadResult result = await downloadManager.DownloadBeatmapsByIdWalk(
                    42,
                    42,
                    42,
                    CancellationToken.None);

                Assert.True(result.Success);
                Assert.Equal(0, server.RequestCount);
            }
            finally
            {
                FileUtils.OverrideSynthCustomContentDir = originalOverride;
            }
        }

        [Fact]
        public async Task DownloadSongsSinceTime_ReportsFailedDownloads()
        {
            string synthRoot = Path.Combine(_directory, "SynthRidersUC");
            Directory.CreateDirectory(Path.Combine(synthRoot, "CustomSongs"));

            const string listing = """
                {
                  "pagecount": 1,
                  "data": [
                    {
                      "id": 101,
                      "published": true,
                      "hash": "hash-101",
                      "title": "First",
                      "filename": "101-first.synth"
                    },
                    {
                      "id": 102,
                      "published": true,
                      "hash": "hash-102",
                      "title": "Second",
                      "filename": "102-second.synth"
                    }
                  ]
                }
                """;

            string originalOverride = FileUtils.OverrideSynthCustomContentDir;
            try
            {
                FileUtils.OverrideSynthCustomContentDir = synthRoot;
                using var server = new TestHttpServer();
                server.Enqueue(200, listing);
                server.Enqueue(404, "missing");
                server.Enqueue(404, "missing");
                var manager = new CustomFileManager(_logger);
                var downloadManager = new TestDownloadManager(
                    _logger,
                    manager,
                    server.BaseUrl + "download",
                    server.BaseUrl + "beatmaps");

                var result = await downloadManager.DownloadSongsSinceTime(
                    DateTimeOffset.UtcNow.AddDays(-1),
                    null,
                    CancellationToken.None);

                Assert.False(result.Success);
                Assert.Equal(2, result.NewMapsFound);
                Assert.Equal(0, result.NewMapsDownloaded);
                Assert.Equal(2, result.NewMapsFailed);
            }
            finally
            {
                FileUtils.OverrideSynthCustomContentDir = originalOverride;
            }
        }

        [Fact]
        public async Task DownloadSongsSinceTime_UsesOneProgressLineForTheDownload()
        {
            string synthRoot = Path.Combine(_directory, "SynthRidersUC");
            Directory.CreateDirectory(Path.Combine(synthRoot, "CustomSongs"));
            string originalOverride = FileUtils.OverrideSynthCustomContentDir;
            try
            {
                FileUtils.OverrideSynthCustomContentDir = synthRoot;
                using var server = new TestHttpServer();
                server.Enqueue(200, "{\"pagecount\":1,\"data\":[{\"id\":31,\"published\":true,\"hash\":\"hash-31\",\"filename\":\"thirty-one.synth\"}]}");
                server.Enqueue(200, CreatePayload(31, "hash-31"));
                var progress = new RecordingProgressLogger();
                var downloadManager = new TestDownloadManager(
                    progress,
                    new CustomFileManager(progress),
                    server.BaseUrl + "download",
                    server.BaseUrl + "beatmaps");

                await downloadManager.DownloadSongsSinceTime(
                    DateTimeOffset.UtcNow.AddDays(-1),
                    null,
                    CancellationToken.None,
                    finalizeProgress: false);

                Assert.DoesNotContain(progress.ProgressRows, row => row.Line != 0);
                Assert.True(progress.CompletedBlocks >= 1);
                Assert.Contains(
                    progress.ProgressRows,
                    row => row.Message.StartsWith("Downloaded 1 beatmap", StringComparison.Ordinal));
                Assert.Contains(
                    progress.ProgressRows,
                    row => row.Message.Contains("new beatmap to download since"));
            }
            finally
            {
                FileUtils.OverrideSynthCustomContentDir = originalOverride;
            }
        }

        [Fact]
        public async Task DownloadSongsSinceTime_KeepsTheZeroDownloadSummaryVisible()
        {
            string synthRoot = Path.Combine(_directory, "SynthRidersUC");
            Directory.CreateDirectory(Path.Combine(synthRoot, "CustomSongs"));
            string originalOverride = FileUtils.OverrideSynthCustomContentDir;
            try
            {
                FileUtils.OverrideSynthCustomContentDir = synthRoot;
                using var server = new TestHttpServer();
                server.Enqueue(200, "{\"pagecount\":1,\"data\":[]}");
                var progress = new RecordingProgressLogger();
                var downloadManager = new TestDownloadManager(
                    progress,
                    new CustomFileManager(progress),
                    server.BaseUrl + "download",
                    server.BaseUrl + "beatmaps");

                await downloadManager.DownloadSongsSinceTime(
                    DateTimeOffset.UtcNow.AddDays(-1),
                    null,
                    CancellationToken.None);

                Assert.Contains(
                    progress.ProgressRows,
                    row => row.Message.Contains("local beatmaps | 0 new beatmaps to download since"));
                Assert.True(progress.CompletedBlocks >= 1);
                Assert.DoesNotContain(
                    progress.DebugMessages,
                    message => message.Contains("Downloading published beatmaps since"));
            }
            finally
            {
                FileUtils.OverrideSynthCustomContentDir = originalOverride;
            }
        }

        private sealed class RecordingProgressLogger : ILogHandler, IProgressLogHandler
        {
            public List<(string Message, int Line)> ProgressRows { get; } = new();
            public List<string> DebugMessages { get; } = new();
            public List<string> ErrorMessages { get; } = new();
            public int CompletedBlocks { get; private set; }

            public void DebugLog(string message) => DebugMessages.Add(message);

            public void ErrorLog(string message) => ErrorMessages.Add(message);

            public void ProgressLog(string message, int line) => ProgressRows.Add((message, line));

            public void RecordProgressLog(string message) => ProgressRows.Add((message, 0));

            public void CompleteProgressLog() => CompletedBlocks++;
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
                        writer.Write(archiveTime.HasValue
                            ? $"{{\"id\":{id},\"hash\":\"{hash}\",\"uploaded_at\":\"{archiveTime.Value:O}\"}}"
                            : $"{{\"id\":{id},\"hash\":\"{hash}\"}}");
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

        private sealed class TestDownloadManager : SynthriderzDownloadManager
        {
            private readonly string _downloadUrl;
            private readonly string? _pageUrl;

            public TestDownloadManager(
                ILogHandler logger,
                CustomFileManager customFileManager,
                string downloadUrl,
                string? pageUrl = null)
                : base(logger, customFileManager)
            {
                _downloadUrl = downloadUrl;
                _pageUrl = pageUrl;
            }

            public override string GetDownloadUrl(MapItem map) => _downloadUrl;

            public override string MapPageUrl => _pageUrl ?? base.MapPageUrl;
        }
    }
}
