using System;
using SRTimestampLib.Models;
using Xunit;

namespace SRTimestampLib.Tests
{
    public class LocalMapTimestampMappingsTests
    {
        [Fact]
        public void Add_IndexesEntriesByHashAndFilename()
        {
            var mappings = new LocalMapTimestampMappings();
            var publishedAt = new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc);
            mappings.Add(new MapItem
            {
                hash = "hash-1",
                filename = "song.synth",
                published_at = publishedAt.ToString("O"),
            });

            Assert.True(mappings.TryGetDateModified("hash-1", out var byHash));
            Assert.True(mappings.TryGetPublishedAtForFilename("song.synth", out var byFilename));
            Assert.Equal(publishedAt, byHash.ToUniversalTime(), TimeSpan.FromSeconds(1));
            Assert.Equal(publishedAt, byFilename.ToUniversalTime(), TimeSpan.FromSeconds(1));
        }

        [Fact]
        public void Add_SkipsEntriesWithoutAHash()
        {
            var mappings = new LocalMapTimestampMappings();

            mappings.Add(new MapItem { hash = "", filename = "song.synth", published_at = "2024-01-01T00:00:00Z" });

            Assert.Empty(mappings.MapTimestamps);
        }

        [Fact]
        public void Add_KeepsEntriesWithAnUnparseableTimestampOutOfTheLookups()
        {
            var mappings = new LocalMapTimestampMappings();

            mappings.Add(new MapItem { hash = "hash-1", filename = "song.synth", published_at = "nope" });

            Assert.Single(mappings.MapTimestamps);
            Assert.False(mappings.TryGetDateModified("hash-1", out _));
            Assert.False(mappings.TryGetPublishedAtForFilename("song.synth", out _));
        }

        [Fact]
        public void Add_MapTimestampUsesModifiedTimeAndFilename()
        {
            var mappings = new LocalMapTimestampMappings();
            var modifiedAt = new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc);
            mappings.Add(new MapTimestamp
            {
                hash = "hash-1",
                filename = "song.synth",
                modified_time = (long)(modifiedAt - DateTime.UnixEpoch).TotalSeconds,
            });

            Assert.True(mappings.TryGetDateModified("hash-1", out var byHash));
            Assert.True(mappings.TryGetPublishedAtForFilename("song.synth", out var byFilename));
            Assert.Equal(modifiedAt, byHash, TimeSpan.FromSeconds(1));
            Assert.Equal(modifiedAt, byFilename, TimeSpan.FromSeconds(1));
        }

        [Fact]
        public void Add_MapTimestampWithoutFilenameStillIndexesHash()
        {
            var mappings = new LocalMapTimestampMappings();
            mappings.Add(new MapTimestamp
            {
                hash = "hash-1",
                modified_time = 1714979289,
            });

            Assert.True(mappings.TryGetDateModified("hash-1", out _));
        }

        [Fact]
        public void Add_MapTimestampWithInvalidTimeIsIgnored()
        {
            var mappings = new LocalMapTimestampMappings();
            mappings.Add(new MapTimestamp { hash = "hash-1", modified_time = 0 });

            Assert.False(mappings.TryGetDateModified("hash-1", out _));
        }

        [Fact]
        public void Add_DoesNotReplaceTheFirstEntryForADuplicateHash()
        {
            var mappings = new LocalMapTimestampMappings();
            mappings.Add(new MapItem
            {
                hash = "hash-1",
                filename = "first.synth",
                published_at = "2024-01-01T00:00:00Z",
            });

            mappings.Add(new MapItem
            {
                hash = "hash-1",
                filename = "second.synth",
                published_at = "2025-01-01T00:00:00Z",
            });

            Assert.True(mappings.TryGetDateModified("hash-1", out var byHash));
            Assert.Equal(new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc), byHash.ToUniversalTime());
            Assert.False(mappings.TryGetPublishedAtForFilename("second.synth", out _));
        }
    }
}
