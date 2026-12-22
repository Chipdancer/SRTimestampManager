using System;
using System.IO;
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
    [Trait("Category", "Network")]
    public sealed class SynthriderzApiFixtureTests
    {
        private readonly TestLogger _logger = new();

        [Fact]
        public async Task StageFixtures_ParseCollectionAndItem()
        {
            using var collectionServer = new TestHttpServer();
            collectionServer.Enqueue(200, Fixture("stages/collection.json"));
            var source = new ContentApiSource(collectionServer.BaseUrl);
            var stages = await source.GetItemsAsync<StageItem>(
                ContentType.Stage,
                _logger,
                CancellationToken.None);
            Assert.NotEmpty(stages!);
            StageItem stage = stages![0];
            Assert.Equal(262, stage.id);
            Assert.False(string.IsNullOrWhiteSpace(stage.published_at));
            Assert.NotNull(ContentMetadataSnapshot.FromContentItem(stage, ContentType.Stage, DateTime.UtcNow));
            AssertAllFieldsMapped<StageItem>("stages/item.json");
            AssertAllCollectionFieldsMapped<StageItem>("stages/collection.json");

            using var itemServer = new TestHttpServer();
            itemServer.Enqueue(200, Fixture("stages/item.json"));
            var itemSource = new ContentApiSource(itemServer.BaseUrl);
            ContentItemResult<StageItem> result = await itemSource.GetItemAsync<StageItem>(
                ContentType.Stage,
                262,
                _logger,
                CancellationToken.None);
            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(262, result.Item!.id);
            Assert.Contains(itemServer.RequestUrls, url => url.EndsWith("/api/models/stages/262", StringComparison.Ordinal));
        }

        [Fact]
        public async Task AvatarFixtures_ParseCollectionAndItem()
        {
            using var collectionServer = new TestHttpServer();
            collectionServer.Enqueue(200, Fixture("avatars/collection.json"));
            var source = new ContentApiSource(collectionServer.BaseUrl);
            var avatars = await source.GetItemsAsync<AvatarItem>(
                ContentType.Avatar,
                _logger,
                CancellationToken.None);
            Assert.NotEmpty(avatars!);
            Assert.NotNull(ContentMetadataSnapshot.FromContentItem(avatars![0], ContentType.Avatar, DateTime.UtcNow));
            AssertAllFieldsMapped<AvatarItem>("avatars/item.json");
            AssertAllCollectionFieldsMapped<AvatarItem>("avatars/collection.json");

            using var itemServer = new TestHttpServer();
            itemServer.Enqueue(200, Fixture("avatars/item.json"));
            var itemSource = new ContentApiSource(itemServer.BaseUrl);
            ContentItemResult<AvatarItem> result = await itemSource.GetItemAsync<AvatarItem>(
                ContentType.Avatar,
                113,
                _logger,
                CancellationToken.None);
            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(113, result.Item!.id);
            Assert.Contains(itemServer.RequestUrls, url => url.EndsWith("/api/models/avatars/113", StringComparison.Ordinal));
        }

        [Fact]
        public async Task PlaylistFixtures_ParseCollectionAndItem()
        {
            using var collectionServer = new TestHttpServer();
            collectionServer.Enqueue(200, Fixture("playlists/collection.json"));
            var source = new ContentApiSource(collectionServer.BaseUrl);
            var playlists = await source.GetItemsAsync<PlaylistItem>(
                ContentType.Playlist,
                _logger,
                CancellationToken.None);
            Assert.NotEmpty(playlists!);
            Assert.NotNull(ContentMetadataSnapshot.FromContentItem(playlists![0], ContentType.Playlist, DateTime.UtcNow));
            AssertAllFieldsMapped<PlaylistItem>("playlists/item.json");
            AssertAllCollectionFieldsMapped<PlaylistItem>("playlists/collection.json");

            using var itemServer = new TestHttpServer();
            itemServer.Enqueue(200, Fixture("playlists/item.json"));
            var itemSource = new ContentApiSource(itemServer.BaseUrl);
            ContentItemResult<PlaylistItem> result = await itemSource.GetItemAsync<PlaylistItem>(
                ContentType.Playlist,
                479,
                _logger,
                CancellationToken.None);
            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(479, result.Item!.id);
            Assert.Contains(itemServer.RequestUrls, url => url.EndsWith("/api/playlists/479", StringComparison.Ordinal));
        }

        [Fact]
        public async Task MapFixtures_ParseCollectionAndItem()
        {
            using var collectionServer = new TestHttpServer();
            collectionServer.Enqueue(200, Fixture("maps/collection.json"));
            var source = new ContentApiSource(collectionServer.BaseUrl);
            ContentPage<MapItem>? page = await source.GetPageAsync<MapItem>(
                ContentType.Map,
                50,
                1,
                sort: "",
                searchFilter: null,
                _logger,
                CancellationToken.None);
            Assert.NotNull(page);
            Assert.NotEmpty(page!.data);
            Assert.NotNull(ContentMetadataSnapshot.FromContentItem(page.data[0], ContentType.Map, DateTime.UtcNow));
            AssertAllFieldsMapped<MapItem>("maps/item.json");
            AssertAllPagedFieldsMapped<MapItem>("maps/collection.json");

            using var itemServer = new TestHttpServer();
            itemServer.Enqueue(200, Fixture("maps/item.json"));
            var itemSource = new ContentApiSource(itemServer.BaseUrl);
            ContentItemResult<MapItem> result = await itemSource.GetItemAsync<MapItem>(
                ContentType.Map,
                6899,
                _logger,
                CancellationToken.None);
            Assert.True(result.Success, string.Join(" | ", _logger.ErrorMessages));
            Assert.Equal(6899, result.Item!.id);
            Assert.Contains(itemServer.RequestUrls, url => url.EndsWith("/api/beatmaps/6899", StringComparison.Ordinal));
        }

        private static string Fixture(string relativePath) =>
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "synthriderz-api", relativePath));

        private static void AssertAllFieldsMapped<T>(string relativePath) =>
            AssertAllFieldsMapped<T>(JObject.Parse(Fixture(relativePath)));

        private static void AssertAllCollectionFieldsMapped<T>(string relativePath) =>
            AssertAllFieldsMapped<T>((JObject)JArray.Parse(Fixture(relativePath)).First());

        private static void AssertAllPagedFieldsMapped<T>(string relativePath) =>
            AssertAllFieldsMapped<T>((JObject)JObject.Parse(Fixture(relativePath))["data"]!.First());

        private static void AssertAllFieldsMapped<T>(JObject item)
        {
            var properties = typeof(T).GetProperties()
                .Select(property => property.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            string[] missing = item.Properties()
                .Select(property => property.Name)
                .Where(name => !properties.Contains(name))
                .ToArray();
            Assert.Empty(missing);
        }
    }
}
