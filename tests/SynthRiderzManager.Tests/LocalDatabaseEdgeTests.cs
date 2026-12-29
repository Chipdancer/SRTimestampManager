using System;
using System.Collections.Generic;
using System.IO;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using Xunit;

namespace SynthRiderzManager.Tests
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
            database.TryAddMap(new MapMetadata(7, "hash-7", path), _logger);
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
            database.TryAddMap(new MapMetadata(7, "hash-7", path), _logger);

            Assert.True(database.SetArchiveTimestampCache(path, 100, 200, null));
            Assert.True(database.TryGetArchiveTimestampCache(path, 100, 200, out DateTime? cached));
            Assert.Null(cached);
        }

        [Fact]
        public void RemoveMissingHashes_RemovesOnlyUnlistedMaps()
        {
            var database = new LocalDatabase(_logger);
            database.TryAddMap(new MapMetadata(1, "keep", MapPath("keep.synth")), _logger);
            database.TryAddMap(new MapMetadata(2, "drop", MapPath("drop.synth")), _logger);

            int removed = database.RemoveMissingHashes(new HashSet<string> { "keep" });

            Assert.Equal(1, removed);
            Assert.Contains(
                _logger.DebugMessages,
                message => message.Contains("Removing database entry for missing file:"));
            Assert.Contains(
                _logger.DebugMessages,
                message => message.Contains("Removed 1 database entry from the local library"));
            Assert.NotNull(database.GetFromHash("keep"));
            Assert.Null(database.GetFromHash("drop"));
            Assert.Equal(1, database.GetNumberOfMaps());
        }

        [Fact]
        public void RemoveMissingHashes_ReportsAnEmptyCleanup()
        {
            var database = new LocalDatabase(_logger);
            database.TryAddMap(new MapMetadata(1, "keep", MapPath("keep.synth")), _logger);

            int removed = database.RemoveMissingHashes(new HashSet<string> { "keep" });

            Assert.Equal(0, removed);
            Assert.Contains(
                _logger.DebugMessages,
                message => message.Contains("No database entries removed from the local library"));
        }

        [Fact]
        public void RemoveMissingHashes_SuppressesEmptyRefreshReport()
        {
            var database = new LocalDatabase(_logger);
            database.TryAddMap(new MapMetadata(1, "keep", MapPath("keep.synth")), _logger);

            int removed = database.RemoveMissingHashes(
                new HashSet<string> { "keep" },
                reportEmpty: false);

            Assert.Equal(0, removed);
            Assert.DoesNotContain(
                _logger.DebugMessages,
                message => message.Contains("Removing database entries"));
        }

        [Fact]
        public void ReplaceMapByPath_AllowsSharedHashesAndRejectsAnExistingPath()
        {
            string firstPath = MapPath("first.synth");
            string secondPath = MapPath("second.synth");
            string thirdPath = MapPath("third.synth");
            var database = new LocalDatabase(_logger);
            database.TryAddMap(new MapMetadata(1, "hash-1", firstPath), _logger);
            database.TryAddMap(new MapMetadata(2, "hash-2", secondPath), _logger);

            Assert.True(database.ReplaceMapByPath(
                firstPath,
                new MapMetadata(3, "hash-2", thirdPath)));
            Assert.False(database.ReplaceMapByPath(
                thirdPath,
                new MapMetadata(4, "hash-4", secondPath)));
            Assert.Null(database.GetFromPath(firstPath));
            Assert.NotNull(database.GetFromPath(thirdPath));
        }

        [Fact]
        public void ReplaceMapByPath_ReturnsTrueForTheSameObject()
        {
            string path = MapPath("seven.synth");
            var map = new MapMetadata(7, "hash-7", path);
            var database = new LocalDatabase(_logger);
            database.TryAddMap(map, _logger);

            Assert.True(database.ReplaceMapByPath(path, map));
            Assert.False(database.ReplaceMapByPath(MapPath("missing.synth"), map));
        }

        private static string MapPath(string name) => Path.Combine(FileUtils.CustomSongsPath, name);
    }
}
