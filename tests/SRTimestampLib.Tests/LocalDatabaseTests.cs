using System;
using System.IO;
using SRTimestampLib.Models;
using Xunit;

namespace SRTimestampLib.Tests
{
    [Collection("FileUtils")]
    public sealed class LocalDatabaseTests : IDisposable
    {
        private readonly string _contentDirectory;
        private readonly string _originalContentDirectory = FileUtils.OverrideSynthCustomContentDir;
        private readonly TestLogger _logger = new();

        public LocalDatabaseTests()
        {
            _contentDirectory = Path.Combine(Path.GetTempPath(), "srtimestamp-db-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_contentDirectory);
            FileUtils.OverrideSynthCustomContentDir = _contentDirectory;
        }

        public void Dispose()
        {
            FileUtils.OverrideSynthCustomContentDir = _originalContentDirectory;
            try
            {
                Directory.Delete(_contentDirectory, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        private string MapPath(string name) => Path.Combine(_contentDirectory, "CustomSongs", name);

        [Fact]
        public void TryAddMap_IndexesByPathHashAndId()
        {
            var database = new LocalDatabase(_logger);
            var map = new MapZMetadata(7, "hash-7", MapPath("seven.synth"));

            Assert.True(database.TryAddMap(map, _logger));

            Assert.Same(map, database.GetFromPath(MapPath("seven.synth")));
            Assert.Same(map, database.GetFromHash("hash-7"));
            Assert.Single(database.GetLocalMapsByIdCopy(7));
            Assert.Equal(1, database.GetNumberOfMaps());
        }

        [Fact]
        public void TryAddMap_RejectsASecondEntryWithTheSamePath()
        {
            var database = new LocalDatabase(_logger);
            database.TryAddMap(new MapZMetadata(7, "hash-7", MapPath("seven.synth")), _logger);

            Assert.False(database.TryAddMap(new MapZMetadata(8, "hash-8", MapPath("seven.synth")), _logger));
            Assert.Equal(1, database.GetNumberOfMaps());
        }

        [Fact]
        public void TryAddMap_RecordsAConflictForADuplicateHash()
        {
            var database = new LocalDatabase(_logger);
            database.TryAddMap(new MapZMetadata(7, "shared-hash", MapPath("seven.synth")), _logger);

            Assert.False(database.TryAddMap(new MapZMetadata(8, "shared-hash", MapPath("eight.synth")), _logger));

            Assert.Equal(1, database.GetNumberOfMaps());
            Assert.Null(database.GetFromPath(MapPath("eight.synth")));
            Assert.Single(database.GetDuplicateHashConflictsCopy());
        }

        [Fact]
        public void RemoveMapByPath_RemovesEveryIndex()
        {
            var database = new LocalDatabase(_logger);
            database.TryAddMap(new MapZMetadata(7, "hash-7", MapPath("seven.synth")), _logger);

            Assert.True(database.RemoveMapByPath(MapPath("seven.synth")));
            Assert.Null(database.GetFromPath(MapPath("seven.synth")));
            Assert.Null(database.GetFromHash("hash-7"));
            Assert.Empty(database.GetLocalMapsByIdCopy(7));
            Assert.False(database.RemoveMapByPath(MapPath("seven.synth")));
        }

        [Fact]
        public void SetApiMapStatus_OnlyReportsAChangeWhenAValueChanges()
        {
            var database = new LocalDatabase(_logger);
            database.TryAddMap(new MapZMetadata(7, "hash-7", MapPath("seven.synth")), _logger);

            Assert.True(database.SetApiMapStatus(MapPath("seven.synth"), published: true, beatSaberConvert: false, automapper: false));
            Assert.False(database.SetApiMapStatus(MapPath("seven.synth"), published: true, beatSaberConvert: false, automapper: false));
            Assert.True(database.SetApiMapStatus(MapPath("seven.synth"), published: true, beatSaberConvert: true, automapper: false));
            Assert.False(database.SetApiMapStatus(MapPath("missing.synth"), published: true, beatSaberConvert: false, automapper: false));
        }

        [Fact]
        public void SetApiMapAvailability_MovesAnIdBetweenTheTwoSets()
        {
            var database = new LocalDatabase(_logger);

            Assert.False(database.SetApiMapAvailability(0, isAvailable: true));
            Assert.True(database.SetApiMapAvailability(9, isAvailable: true));
            Assert.True(database.IsApiMapConfirmedAvailable(9));
            Assert.False(database.IsApiMapConfirmedMissing(9));

            Assert.False(database.SetApiMapAvailability(9, isAvailable: true));
            Assert.True(database.SetApiMapAvailability(9, isAvailable: false));
            Assert.True(database.IsApiMapConfirmedMissing(9));
            Assert.False(database.IsApiMapConfirmedAvailable(9));
        }

        [Fact]
        public void SetSongMarkersForFileName_DeduplicatesAndRemovesEmptySets()
        {
            var database = new LocalDatabase(_logger);

            Assert.False(database.SetSongMarkersForFileName("", new[] { "DRAFT" }));
            Assert.True(database.SetSongMarkersForFileName("song.synth", new[] { "DRAFT", "draft" }));
            Assert.False(database.SetSongMarkersForFileName("song.synth", new[] { "DRAFT" }));
            Assert.True(database.SetSongMarkersForFileName("song.synth", Array.Empty<string>()));
            Assert.False(database.SetSongMarkersForFileName("song.synth", Array.Empty<string>()));
        }

        [Fact]
        public void LastDownloadedTime_RoundTripsThroughUnixSeconds()
        {
            var database = new LocalDatabase(_logger);
            var timestamp = new DateTime(2024, 6, 7, 8, 9, 10, DateTimeKind.Utc);

            database.SetLastDownloadedTime(timestamp);

            Assert.Equal(timestamp, database.GetLastDownloadedTime());
        }
    }
}
