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
    public sealed class MapperHistoryTests : IDisposable
    {
        private readonly string _directory;
        private readonly string _databasePath;
        private readonly TestLogger _logger = new();

        public MapperHistoryTests()
        {
            _directory = Path.Combine(
                Path.GetTempPath(),
                "srtimestamp-mappers-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            _databasePath = Path.Combine(_directory, "library.sqlite");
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
        public void RecordMapperObservation_CreatesDailyHistoryAndLookups()
        {
            var database = new LocalDatabase(_logger, _databasePath);
            DateTime observedAt = new(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);

            Assert.True(database.RecordMapperObservation(CreateMapper(), observedAt));
            database.RecordMapperObservation(
                CreateMapper(beatmaps: 12, rating: "0.9"),
                observedAt.AddHours(2));

            MapperSnapshot current = Assert.Single(database.GetMapperSnapshotsCopy());
            Assert.Equal(21, current.UserId);
            Assert.Equal("KuritsaDBS", current.Username);
            Assert.Equal(12, current.BeatmapCount);
            Assert.True(current.IsCurated);
            Assert.Equal(0.9, current.Rating);
            Assert.Same(
                current,
                database.GetMapperSnapshotByUserId(21));
            Assert.Same(
                current,
                database.GetMapperSnapshotByUsername("kuritsadbs"));
            Assert.Single(database.GetMapperHistoryCopy(21));
        }

        [Fact]
        public void RecordMapperObservation_SplitsHistoryByDay()
        {
            var database = new LocalDatabase(_logger, _databasePath);
            DateTime first = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);
            database.RecordMapperObservation(CreateMapper(), first);
            database.RecordMapperObservation(CreateMapper(beatmaps: 13), first.AddDays(1));

            Assert.Equal(2, database.GetMapperHistoryCopy(21).Count);
            Assert.Equal(13, database.GetMapperSnapshotByUserId(21)!.BeatmapCount);
        }

        [Fact]
        public async Task MapperHistory_PersistsWithTheSharedApiCache()
        {
            var database = new LocalDatabase(_logger, _databasePath);
            database.RecordMapperObservation(
                CreateMapper(),
                new DateTime(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc));
            Assert.True(await database.Save(force: true));

            var loaded = new LocalDatabase(_logger, _databasePath);
            Assert.True(await loaded.LoadExisting());
            MapperSnapshot snapshot = Assert.Single(loaded.GetMapperSnapshotsCopy());
            Assert.True(snapshot.IsCurated);
            Assert.Equal("KuritsaDBS", snapshot.Username);
        }

        [Fact]
        public async Task MapperCacheSync_ReadsAllPagesAndSavesTheCache()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, """
                {"count":2,"total":2,"page":1,"data":[
                  {"id":9,"beatmap_count":33,"upvote_count":969,"downvote_count":82,"vote_diff":887,"download_count":754756,"rating":"0.96","score":"612.9","is_curated":true,"is_hot":false,"user":{"id":21,"username":"KuritsaDBS"}},
                  {"id":11,"beatmap_count":11,"upvote_count":136,"downvote_count":46,"vote_diff":90,"download_count":279972,"rating":"0.74","score":"612.9","is_curated":false,"is_hot":true,"user":{"id":62,"username":"fractal"}}
                ]}
                """);
            var database = new LocalDatabase(_logger, _databasePath);

            int recorded = await MapperCacheSync.RefreshAsync(
                _logger,
                database,
                new ContentApiSource(server.BaseUrl),
                pageSize: 2,
                CancellationToken.None);

            Assert.Equal(2, recorded);
            Assert.Equal(2, database.GetMapperSnapshotsCopy().Count);
            Assert.True(database.GetMapperSnapshotByUsername("fractal")!.IsHot);
            Assert.Contains(server.RequestUrls, url =>
                url.Contains("/api/beatmappers?limit=2&page=1", StringComparison.Ordinal));
        }

        [Fact]
        public async Task MapperCacheSync_UsesTotalWhenTheApiReturnsAShortPage()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, """
                {"count":2,"total":2,"page":1,"pagecount":2,"data":[
                  {"id":9,"beatmap_count":33,"user":{"id":21,"username":"KuritsaDBS"}}
                ]}
                """);
            server.Enqueue(200, """
                {"count":2,"total":2,"page":2,"pagecount":2,"data":[
                  {"id":11,"beatmap_count":11,"user":{"id":62,"username":"fractal"}}
                ]}
                """);
            var database = new LocalDatabase(_logger, _databasePath);

            int recorded = await MapperCacheSync.RefreshAsync(
                _logger,
                database,
                new ContentApiSource(server.BaseUrl),
                pageSize: 2,
                CancellationToken.None);

            Assert.Equal(2, recorded);
            Assert.Equal(2, database.GetMapperSnapshotsCopy().Count);
            Assert.Equal(2, server.RequestCount);
        }

        [Fact]
        public async Task MapperCacheSync_ReturnsFailureWhenAPageCannotBeRead()
        {
            using var server = new TestHttpServer();
            server.Enqueue(500, "unavailable");
            var database = new LocalDatabase(_logger, _databasePath);

            int recorded = await MapperCacheSync.RefreshAsync(
                _logger,
                database,
                new ContentApiSource(server.BaseUrl),
                pageSize: 2,
                CancellationToken.None);

            Assert.Equal(-1, recorded);
            Assert.Empty(database.GetMapperSnapshotsCopy());
        }

        private static MapperItem CreateMapper(int beatmaps = 33, string rating = "0.96") =>
            new()
            {
                id = 9,
                beatmap_count = beatmaps,
                play_count = 50761,
                download_count = 754756,
                upvote_count = 969,
                downvote_count = 82,
                vote_diff = 887,
                rating = rating,
                score = "612.9",
                is_curated = true,
                is_hot = false,
                last_beatmap_at = "2024-01-21T02:15:13.266Z",
                user = new User { id = 21, username = "KuritsaDBS" },
            };
    }
}
