using System;
using Newtonsoft.Json;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using Xunit;

namespace SynthRiderzManager.Tests
{
    public class MapItemTests
    {
        [Fact]
        public void GetPublishedAtUtc_ParsesApiTimestamp()
        {
            var item = new MapItem { published_at = "2023-01-20T04:54:13.807Z" };

            var publishedAt = item.GetPublishedAtUtc();

            Assert.NotNull(publishedAt);
            Assert.Equal(
                new DateTime(2023, 1, 20, 4, 54, 13, 807, DateTimeKind.Utc),
                publishedAt.Value.ToUniversalTime());
        }

        [Fact]
        public void GetPublishedAtUtc_ReturnsNullWhenMissingOrInvalid()
        {
            Assert.Null(new MapItem().GetPublishedAtUtc());
            Assert.Null(new MapItem { published_at = "not a timestamp" }.GetPublishedAtUtc());
        }

        [Fact]
        public void GetBestAvailableTimestampUtc_PrefersPublishedThenUpdatedThenCreatedThenUploaded()
        {
            var item = new MapItem
            {
                published_at = "2024-01-01T00:00:00Z",
                updated_at = "2024-02-01T00:00:00Z",
                created_at = "2024-03-01T00:00:00Z",
                uploaded_at = "2024-04-01T00:00:00Z",
            };
            Assert.Equal(Utc(2024, 1, 1), item.GetBestAvailableTimestampUtc());

            item.published_at = null;
            Assert.Equal(Utc(2024, 2, 1), item.GetBestAvailableTimestampUtc());

            item.updated_at = null;
            Assert.Equal(Utc(2024, 3, 1), item.GetBestAvailableTimestampUtc());

            item.created_at = null;
            Assert.Equal(Utc(2024, 4, 1), item.GetBestAvailableTimestampUtc());

            item.uploaded_at = null;
            Assert.Null(item.GetBestAvailableTimestampUtc());
        }

        [Fact]
        public void GetBestAvailableTimestampUtc_ConvertsOffsetsToUtc()
        {
            var item = new MapItem { published_at = "2024-01-01T02:00:00+02:00" };

            Assert.Equal(Utc(2024, 1, 1), item.GetBestAvailableTimestampUtc());
        }

        [Fact]
        public void MapPage_ReplacesNullDataWithEmptyList()
        {
            var page = JsonConvert.DeserializeObject<MapPage>("{\"data\":null}");

            Assert.NotNull(page);
            Assert.NotNull(page!.data);
            Assert.Empty(page.data);
        }

        private static DateTime Utc(int year, int month, int day) =>
            new(year, month, day, 0, 0, 0, DateTimeKind.Utc);
    }
}
