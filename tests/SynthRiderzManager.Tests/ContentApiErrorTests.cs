using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SynthRiderzManager.Content;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using Xunit;

namespace SynthRiderzManager.Tests
{
    [Collection("FileUtils")]
    [Trait("Category", "Network")]
    public sealed class ContentApiErrorTests
    {
        private readonly TestLogger _logger = new();

        [Fact]
        public void UsesPagedEnvelope_OnlyAcceptsMaps()
        {
            Assert.True(ContentApiSource.UsesPagedEnvelope(ContentType.Map));
            Assert.False(ContentApiSource.UsesPagedEnvelope(ContentType.Stage));
            Assert.False(ContentApiSource.UsesPagedEnvelope(ContentType.Avatar));
            Assert.False(ContentApiSource.UsesPagedEnvelope(ContentType.Playlist));
        }

        [Fact]
        public void GetCollectionUri_ReturnsTheCollectionEndpoint()
        {
            var source = new ContentApiSource("https://example.test/");

            Assert.Equal(
                "https://example.test/api/models/stages",
                source.GetCollectionUri(ContentType.Stage).ToString());
        }

        [Fact]
        public async Task GetItemsAsync_RejectsPagedContent()
        {
            var source = new ContentApiSource("https://example.test");

            await Assert.ThrowsAsync<ArgumentException>(
                () => source.GetItemsAsync<ContentItem>(
                    ContentType.Map,
                    _logger,
                    CancellationToken.None));
        }

        [Fact]
        public async Task GetItemsAsync_ReturnsNullForAnEmptyBody()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, string.Empty);
            var source = new ContentApiSource(server.BaseUrl);

            var items = await source.GetItemsAsync<ContentItem>(
                ContentType.Playlist,
                _logger,
                CancellationToken.None);

            Assert.Null(items);
            Assert.Contains(_logger.ErrorMessages, message => message.Contains("Failed to get Playlist"));
        }

        [Fact]
        public async Task GetItemsAsync_ReturnsNullForMalformedJson()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, "[{\"id\":");
            var source = new ContentApiSource(server.BaseUrl);

            var items = await source.GetItemsAsync<ContentItem>(
                ContentType.Avatar,
                _logger,
                CancellationToken.None);

            Assert.Null(items);
            Assert.Contains(_logger.ErrorMessages, message => message.Contains("Failed to deserialize Avatar"));
        }

        [Fact]
        public async Task GetPageAsync_RejectsBareArrayContent()
        {
            var source = new ContentApiSource("https://example.test");

            await Assert.ThrowsAsync<ArgumentException>(
                () => source.GetPageAsync<ContentItem>(
                    ContentType.Stage,
                    50,
                    1,
                    "id,DESC",
                    null,
                    _logger,
                    CancellationToken.None));
        }

        [Theory]
        [InlineData(0, 1)]
        [InlineData(-1, 1)]
        [InlineData(50, 0)]
        [InlineData(50, -1)]
        public async Task GetPageAsync_RejectsInvalidPaging(int pageSize, int pageIndex)
        {
            var source = new ContentApiSource("https://example.test");

            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
                () => source.GetPageAsync<MapItem>(
                    ContentType.Map,
                    pageSize,
                    pageIndex,
                    "id,DESC",
                    null,
                    _logger,
                    CancellationToken.None));
        }

        [Fact]
        public async Task GetPageAsync_ReturnsNullForAnEmptyBody()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, string.Empty);
            var source = new ContentApiSource(server.BaseUrl);

            var page = await source.GetPageAsync<MapItem>(
                ContentType.Map,
                50,
                1,
                "id,DESC",
                null,
                _logger,
                CancellationToken.None);

            Assert.Null(page);
            Assert.Contains(_logger.ErrorMessages, message => message.Contains("Failed to get Map page 1"));
        }

        [Fact]
        public async Task GetPageAsync_ReturnsNullForMalformedJson()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, "{\"data\":[");
            var source = new ContentApiSource(server.BaseUrl);

            var page = await source.GetPageAsync<MapItem>(
                ContentType.Map,
                50,
                1,
                "id,DESC",
                null,
                _logger,
                CancellationToken.None);

            Assert.Null(page);
            Assert.Contains(_logger.ErrorMessages, message => message.Contains("Failed to deserialize Map page"));
        }

        [Fact]
        public async Task GetPageAsync_SendsSortLimitPageAndSearchFilter()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, "{\"count\":0,\"total\":0,\"page\":2,\"pagecount\":1,\"data\":[]}");
            var source = new ContentApiSource(server.BaseUrl);

            var page = await source.GetPageAsync<MapItem>(
                ContentType.Map,
                25,
                2,
                "published_at,DESC",
                new JObject(new JProperty("published", true)),
                _logger,
                CancellationToken.None);

            Assert.NotNull(page);
            string request = Uri.UnescapeDataString(Assert.Single(server.RequestUrls));
            Assert.Contains("limit=25", request);
            Assert.Contains("page=2", request);
            Assert.Contains("sort=published_at,DESC", request);
            Assert.Contains("s={\"published\":true}", request);
        }

        [Fact]
        public async Task GetItemsAsync_ReadsPlaylistsAndStages()
        {
            using var server = new TestHttpServer();
            server.Enqueue(200, "[{\"id\":1,\"name\":\"Stage\"}]");
            server.Enqueue(200, "[{\"id\":2,\"name\":\"Playlist\"}]");
            var source = new ContentApiSource(server.BaseUrl);

            var stages = await source.GetItemsAsync<ContentItem>(
                ContentType.Stage,
                _logger,
                CancellationToken.None);
            var playlists = await source.GetItemsAsync<ContentItem>(
                ContentType.Playlist,
                _logger,
                CancellationToken.None);

            Assert.Equal(1, Assert.Single(stages!).id);
            Assert.Equal(2, Assert.Single(playlists!).id);
            Assert.Equal(2, server.RequestUrls.Count);
            Assert.Contains("/api/models/stages", server.RequestUrls.First());
            Assert.Contains("/api/playlists", server.RequestUrls.Last());
        }
    }
}
