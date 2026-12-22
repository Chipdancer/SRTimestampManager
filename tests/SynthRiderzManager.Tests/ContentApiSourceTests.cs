using System;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SynthRiderzManager.Content;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using Xunit;

namespace SynthRiderzManager.Tests
{
    [Trait("Category", "Network")]
    public sealed class ContentApiSourceTests
    {
        private readonly TestLogger _logger = new();

        [Theory]
        [InlineData(ContentType.Map, "beatmaps")]
        [InlineData(ContentType.Stage, "models/stages")]
        [InlineData(ContentType.Avatar, "models/avatars")]
        [InlineData(ContentType.Playlist, "playlists")]
        public void CollectionAndItemUrls_UseTheContentEndpoint(ContentType type, string segment)
        {
            var source = new ContentApiSource("https://example.test/");

            Assert.Equal($"https://example.test/api/{segment}", source.GetCollectionUrl(type));
            Assert.Equal($"https://example.test/api/{segment}/7", source.GetItemUri(type, 7).ToString());
        }

        [Fact]
        public void GetEndpointSegment_RejectsUnknownContentTypes()
        {
            Assert.Throws<ArgumentOutOfRangeException>(
                () => ContentApiSource.GetEndpointSegment((ContentType)999));
        }

        [Fact]
        public async Task GetMapperPageAsync_UsesThePagedMapperEndpoint()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, """
                {"count":1,"total":1,"page":1,"data":[{"id":9,"beatmap_count":33,"is_curated":true,"user":{"id":21,"username":"KuritsaDBS"}}]}
                """);
            var source = new ContentApiSource(server.BaseUrl);

            var page = await source.GetMapperPageAsync(
                50,
                1,
                _logger,
                CancellationToken.None);

            Assert.NotNull(page);
            MapperItem mapper = Assert.Single(page!.data);
            Assert.Equal(33, mapper.beatmap_count);
            Assert.Equal(21, mapper.user!.id);
            Assert.Contains(server.RequestUrls, url =>
                url.Contains("/api/beatmappers?limit=50&page=1", StringComparison.Ordinal));
        }

        [Fact]
        public async Task GetMapperPageAsync_RejectsInvalidPagingArguments()
        {
            var source = new ContentApiSource("https://example.test/");

            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
                () => source.GetMapperPageAsync(0, 1, _logger, CancellationToken.None));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
                () => source.GetMapperPageAsync(1, 0, _logger, CancellationToken.None));
        }

        [Fact]
        public async Task GetMapperPageAsync_ReturnsNullForMalformedJson()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, "{");
            var source = new ContentApiSource(server.BaseUrl);

            var page = await source.GetMapperPageAsync(50, 1, _logger, CancellationToken.None);

            Assert.Null(page);
            Assert.Single(_logger.ErrorMessages);
        }

        [Fact]
        public async Task GetItemsAsync_ReadsTheBareArrayCollections()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, "[{\"id\":4,\"name\":\"Synthette\",\"published_at\":\"2020-03-17T20:47:50.095Z\"}]");
            var source = new ContentApiSource(server.BaseUrl);

            var avatars = await source.GetItemsAsync<ContentItem>(
                ContentType.Avatar,
                _logger,
                CancellationToken.None);

            Assert.NotNull(avatars);
            ContentItem avatar = Assert.Single(avatars!);
            Assert.Equal(4, avatar.id);
            Assert.Equal("Synthette", avatar.name);
        }

        [Fact]
        public async Task GetPageAsync_DeserializesSharedContentFields()
        {
            using var server = new TestHttpServer();
            server.Enqueue(
                200,
                "{\"count\":1,\"total\":1,\"page\":1,\"pagecount\":1,\"data\":[" +
                "{\"id\":7,\"hash\":\"hash-7\",\"filename\":\"seven.synth\"," +
                "\"published_at\":\"2024-01-01T00:00:00Z\",\"title\":\"Seven\",\"mapper\":\"Mapper\"}]}");
            var source = new ContentApiSource(server.BaseUrl);

            var page = await source.GetPageAsync<MapItem>(
                ContentType.Map,
                50,
                1,
                "id,DESC",
                new JObject(new JProperty("published", true)),
                _logger,
                CancellationToken.None);

            Assert.NotNull(page);
            var map = Assert.Single(page!.data);
            Assert.Equal(7, map.id);
            Assert.Equal("hash-7", map.hash);
            Assert.Equal("seven.synth", map.filename);
            Assert.Equal("Seven", map.title);
            Assert.Equal(new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc), map.GetPublishedAtUtc());
        }

        [Fact]
        public void ContentPage_ReplacesNullDataWithEmptyList()
        {
            var page = JsonConvert.DeserializeObject<ContentPage<ContentItem>>("{\"data\":null}");

            Assert.NotNull(page);
            Assert.NotNull(page!.data);
            Assert.Empty(page.data);
        }
    }
}
