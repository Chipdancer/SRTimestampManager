using System;
using System.Collections.Generic;
using System.IO;
using SRTimestampLib;
using SRTimestampLib.Models;
using Xunit;

namespace SRTimestampLib.Tests
{
    [Collection("FileUtils")]
    public sealed class LocalDatabaseEdgeTests : IDisposable
    {
        private readonly string _directory;
        private readonly string _originalContentDirectory = FileUtils.OverrideSynthCustomContentDir;
        private readonly TestLogger _logger = new();

        public LocalDatabaseEdgeTests()
        {
            _directory = Path.Combine(Path.GetTempPath(), "srtimestamp-db-edge-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(_directory, "CustomSongs"));
            FileUtils.OverrideSynthCustomContentDir = _directory;
        }

        public void Dispose()
        {
            FileUtils.OverrideSynthCustomContentDir = _originalContentDirectory;
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        [Fact]
        public void ArchiveTimestampCache_RequiresTheSameFileFingerprint()
        {
            string path = MapPath("seven.synth");
            var database = new LocalDatabase(_logger);
            database.TryAddMap(new MapZMetadata(7, "hash-7", path), _logger);
            var timestamp = new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc);

            Assert.True(database.SetArchiveTimestampCache(path, 100, 200, timestamp));
            Assert.False(database.SetArchiveTimestampCache(path, 100, 200, timestamp));

            Assert.True(database.TryGetArchiveTimestampCache(path, 100, 200, out DateTime? cached));
            Assert.Equal(timestamp, cached);

            Assert.False(database.TryGetArchiveTimestampCache(path, 101, 200, out _));
            Assert.False(database.TryGetArchiveTimestampCache(path, 100, 201, out _));
            Assert.False(database.TryGetArchiveTimestampCache(MapPath("missing.synth"), 100, 200, out _));
        }

        [Fact]
        public void ArchiveTimestampCache_CanRepresentAnUnknownTimestamp()
        {
            string path = MapPath("seven.synth");
            var database = new LocalDatabase(_logger);
            database.TryAddMap(new MapZMetadata(7, "hash-7", path), _logger);

            Assert.True(database.SetArchiveTimestampCache(path, 100, 200, null));
            Assert.True(database.TryGetArchiveTimestampCache(path, 100, 200, out DateTime? cached));
            Assert.Null(cached);
        }

        [Fact]
        public void RemoveMissingHashes_RemovesOnlyUnlistedMaps()
        {
            var database = new LocalDatabase(_logger);
            database.TryAddMap(new MapZMetadata(1, "keep", MapPath("keep.synth")), _logger);
            database.TryAddMap(new MapZMetadata(2, "drop", MapPath("drop.synth")), _logger);

            database.RemoveMissingHashes(new HashSet<string> { "keep" });

            Assert.NotNull(database.GetFromHash("keep"));
            Assert.Null(database.GetFromHash("drop"));
            Assert.Equal(1, database.GetNumberOfMaps());
        }

        [Fact]
        public void ReplaceMapByPath_RejectsAConflictingReplacement()
        {
            string firstPath = MapPath("first.synth");
            string secondPath = MapPath("second.synth");
            var database = new LocalDatabase(_logger);
            database.TryAddMap(new MapZMetadata(1, "hash-1", firstPath), _logger);
            database.TryAddMap(new MapZMetadata(2, "hash-2", secondPath), _logger);

            Assert.False(database.ReplaceMapByPath(
                firstPath,
                new MapZMetadata(3, "hash-2", MapPath("third.synth"))));
            Assert.False(database.ReplaceMapByPath(
                firstPath,
                new MapZMetadata(3, "hash-3", secondPath)));
            Assert.True(database.ReplaceMapByPath(
                firstPath,
                new MapZMetadata(3, "hash-3", MapPath("third.synth"))));
            Assert.Null(database.GetFromPath(firstPath));
            Assert.NotNull(database.GetFromPath(MapPath("third.synth")));
        }

        [Fact]
        public void ReplaceMapByPath_ReturnsTrueForTheSameObject()
        {
            string path = MapPath("seven.synth");
            var map = new MapZMetadata(7, "hash-7", path);
            var database = new LocalDatabase(_logger);
            database.TryAddMap(map, _logger);

            Assert.True(database.ReplaceMapByPath(path, map));
            Assert.False(database.ReplaceMapByPath(MapPath("missing.synth"), map));
        }

        private static string MapPath(string name) => Path.Combine(FileUtils.CustomSongsPath, name);
    }
}
