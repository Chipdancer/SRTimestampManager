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

        private string DatabasePath => Path.Combine(_contentDirectory, "db", "SRQD_local.db");

        private LocalDatabase CreatePersistentDatabase() => new(_logger, DatabasePath);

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

        [Fact]
        public async Task SaveAndLoad_RoundTripsMapsAndStatus()
        {
            var timestamp = new DateTime(2024, 6, 7, 8, 9, 10, DateTimeKind.Utc);
            var database = CreatePersistentDatabase();
            database.TryAddMap(new MapZMetadata(7, "hash-7", MapPath("seven.synth")), _logger);
            database.SetApiMapStatus(MapPath("seven.synth"), published: false, beatSaberConvert: false, automapper: false);
            database.SetSongMarkersForFileName("seven.synth", new[] { "UNPUBLISHED" });
            database.SetLastDownloadedTime(timestamp);

            Assert.True(await database.Save());

            var loaded = CreatePersistentDatabase();
            Assert.True(await loaded.LoadExisting());

            Assert.Equal(1, loaded.GetNumberOfMaps());
            Assert.Equal(timestamp, loaded.GetLastDownloadedTime());
            Assert.False(loaded.GetFromPath(MapPath("seven.synth"))!.Published);
            Assert.Equal(new[] { "UNPUBLISHED" }, loaded.GetSongMarkersForFileName("seven.synth"));
        }

        [Fact]
        public async Task LoadExisting_RecoversFromBackupWhenPrimaryIsCorrupt()
        {
            var database = CreatePersistentDatabase();
            database.TryAddMap(new MapZMetadata(7, "hash-7", MapPath("seven.synth")), _logger);
            Assert.True(await database.Save());
            Assert.True(await database.Save(force: true));

            Assert.True(File.Exists(DatabasePath + ".bak"));
            await File.WriteAllTextAsync(DatabasePath, "{ this is not valid json");

            var loaded = CreatePersistentDatabase();
            Assert.True(await loaded.LoadExisting());
            Assert.Equal(1, loaded.GetNumberOfMaps());
            Assert.NotNull(loaded.GetFromHash("hash-7"));
        }

        [Fact]
        public async Task ConcurrentMutatorsAndSaves_DoNotLoseMaps()
        {
            var database = CreatePersistentDatabase();
            var adds = Enumerable.Range(0, 100).Select(index => Task.Run(() =>
            {
                database.TryAddMap(
                    new MapZMetadata(index, $"hash-{index}", MapPath($"map-{index}.synth")),
                    _logger);
            }));
            var saves = Enumerable.Range(0, 20).Select(_ => Task.Run(async () => await database.Save()));

            await Task.WhenAll(adds.Concat(saves));
            Assert.True(await database.Save());

            var loaded = CreatePersistentDatabase();
            Assert.True(await loaded.LoadExisting());
            Assert.Equal(100, loaded.GetNumberOfMaps());
        }
    }
}
