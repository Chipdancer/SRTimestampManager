using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SQLite;
using SRTimestampLib;
using SRTimestampLib.Models;
using Xunit;
using SharpZip = ICSharpCode.SharpZipLib.Zip;

namespace SRTimestampLib.Tests
{
    [Collection("FileUtils")]
    [Trait("Category", "Functional")]
    public sealed class CustomFileManagerMarkerTests : IDisposable
    {
        private readonly string _directory;
        private readonly string _persistentDirectory;
        private readonly string _synthRoot;
        private readonly string _songsDirectory;
        private readonly string _originalContentDirectory = FileUtils.OverrideSynthCustomContentDir;
        private readonly string _originalPersistentDirectory = FileUtils.OverridePersistentFolder;
        private readonly TestLogger _logger = new();

        public CustomFileManagerMarkerTests()
        {
            _directory = Path.Combine(Path.GetTempPath(), "srtimestamp-markers-" + Guid.NewGuid().ToString("N"));
            _persistentDirectory = Path.Combine(_directory, "persistent");
            _synthRoot = Path.Combine(_directory, "SynthRidersUC");
            _songsDirectory = Path.Combine(_synthRoot, "CustomSongs");
            Directory.CreateDirectory(_songsDirectory);
            Directory.CreateDirectory(_persistentDirectory);
            FileUtils.OverrideSynthCustomContentDir = _synthRoot;
            FileUtils.OverridePersistentFolder = _persistentDirectory;
        }

        public void Dispose()
        {
            FileUtils.OverrideSynthCustomContentDir = _originalContentDirectory;
            FileUtils.OverridePersistentFolder = _originalPersistentDirectory;
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_AddsAutomapperMarker()
        {
            string mapPath = CreateMap("42-song.synth", 42, "hash-42");
            CreateSynthDb("42-song.synth", "hash-42", "Song");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapZMetadata(42, "hash-42", mapPath), _logger);

            await manager.UpdateSynthDBMapSongNames(
                new[]
                {
                    new MapItem
                    {
                        id = 42,
                        hash = "hash-42",
                        filename = "42-song.synth",
                        title = "Song",
                        published = true,
                        automapper = true
                    }
                });

            Assert.Equal("Song (42 AUTOMAPPER)", ReadSongName());
            Assert.Contains(
                "(42 AUTOMAPPER)",
                manager.db.GetSongMarkersForFileName("42-song.synth"));
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_AddsUnpublishedMarkerWhenUpdatingAllMaps()
        {
            string mapPath = CreateMap("44-song.synth", 44, "hash-44");
            CreateSynthDb("44-song.synth", "hash-44", "Song");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapZMetadata(44, "hash-44", mapPath), _logger);

            await manager.UpdateSynthDBMapSongNames(
                new[]
                {
                    new MapItem
                    {
                        id = 44,
                        hash = "hash-44",
                        filename = "44-song.synth",
                        title = "Song",
                        published = false
                    }
                },
                updateAllMaps: true);

            Assert.Equal("Song (UNPUBLISHED 44)", ReadSongName());
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_KeepsConfirmedTypeMarkers()
        {
            string mapPath = CreateMap("47-song.synth", 47, "hash-47");
            CreateSynthDb("47-song.synth", "hash-47", "Song");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapZMetadata(47, "hash-47", mapPath), _logger);
            manager.db.SetApiMapStatus(
                mapPath,
                published: true,
                beatSaberConvert: true,
                automapper: true);

            await manager.UpdateSynthDBMapSongNames(
                new[]
                {
                    new MapItem
                    {
                        id = 47,
                        hash = "hash-47",
                        filename = "47-song.synth",
                        title = "Song",
                        published = true,
                        beat_saber_convert = false,
                        automapper = false
                    }
                });

            Assert.Equal("Song (47 AUTOMAPPER BEAT SABER CONVERT)", ReadSongName());
            MapZMetadata map = manager.db.GetFromPath(mapPath)!;
            Assert.True(map.BeatSaberConvert);
            Assert.True(map.Automapper);
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_AddsRemovedMarkerForRemovedPublishedMap()
        {
            string mapPath = CreateMap("48-song.synth", 48, "hash-48");
            CreateSynthDb("48-song.synth", "hash-48", "Song");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapZMetadata(48, "hash-48", mapPath), _logger);
            manager.db.SetApiMapStatus(
                mapPath,
                published: true,
                beatSaberConvert: false,
                automapper: false);
            manager.db.SetApiMapAvailability(48, isAvailable: false);

            await manager.UpdateSynthDBMapSongNames(
                Array.Empty<MapItem>(),
                updateAllMaps: true);

            Assert.Equal("Song (REMOVED 48)", ReadSongName());
            Assert.Contains(
                "(REMOVED 48)",
                manager.db.GetSongMarkersForFileName("48-song.synth"));
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_AddsRemovedDraftMarkerForMissingDraft()
        {
            string mapPath = CreateMap("DRAFT-49-v1-song.synth", 49, "hash-49");
            CreateSynthDb("DRAFT-49-v1-song.synth", "hash-49", "Song");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapZMetadata(49, "hash-49", mapPath), _logger);
            manager.db.SetApiMapStatus(
                mapPath,
                published: false,
                beatSaberConvert: false,
                automapper: false,
                isDraft: true);
            manager.db.SetApiMapAvailability(49, isAvailable: false);

            await manager.UpdateSynthDBMapSongNames(
                Array.Empty<MapItem>(),
                updateAllMaps: true);

            Assert.Equal("Song (REMOVED DRAFT 49 v1)", ReadSongName());
            Assert.Contains(
                "(REMOVED DRAFT 49 v1)",
                manager.db.GetSongMarkersForFileName("DRAFT-49-v1-song.synth"));
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_LeavesAvailableDraftAsDraft()
        {
            string mapPath = CreateMap("DRAFT-50-v1-song.synth", 50, "hash-50");
            CreateSynthDb("DRAFT-50-v1-song.synth", "hash-50", "Song");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapZMetadata(50, "hash-50", mapPath), _logger);
            manager.db.SetApiMapStatus(
                mapPath,
                published: false,
                beatSaberConvert: false,
                automapper: false,
                isDraft: true);
            manager.db.SetApiMapAvailability(50, isAvailable: true);

            await manager.UpdateSynthDBMapSongNames(
                Array.Empty<MapItem>(),
                updateAllMaps: true);

            Assert.Equal("Song (DRAFT 50 v1)", ReadSongName());
            Assert.DoesNotContain("REMOVED", ReadSongName());
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_DoesNotRemoveDraftWithPublishedVersion()
        {
            string draftPath = CreateMap("DRAFT-51-v1-song.synth", 51, "hash-51");
            string publishedPath = CreateMap("51-published.synth", 51, "hash-51-published");
            CreateSynthDb("DRAFT-51-v1-song.synth", "hash-51", "Song");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapZMetadata(51, "hash-51", draftPath), _logger);
            manager.db.TryAddMap(
                new MapZMetadata(51, "hash-51-published", publishedPath),
                _logger);
            manager.db.SetApiMapStatus(
                draftPath,
                published: false,
                beatSaberConvert: false,
                automapper: false,
                isDraft: true);
            manager.db.SetApiMapStatus(
                publishedPath,
                published: true,
                beatSaberConvert: false,
                automapper: false);
            manager.db.SetApiMapAvailability(51, isAvailable: false);

            await manager.UpdateSynthDBMapSongNames(
                Array.Empty<MapItem>(),
                updateAllMaps: true);

            Assert.Equal("Song (DRAFT 51 v1)", ReadSongName());
            Assert.DoesNotContain("REMOVED", ReadSongName());
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_RecoversTypeMarkersFromExistingSongName()
        {
            string mapPath = CreateMap("53-song.synth", 53, "hash-53");
            CreateSynthDb(
                "53-song.synth",
                "hash-53",
                "Song (Automapper Beat Saber Convert)");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapZMetadata(53, "hash-53", mapPath), _logger);

            await manager.UpdateSynthDBMapSongNames(
                Array.Empty<MapItem>(),
                updateAllMaps: true);

            Assert.Equal("Song (53 AUTOMAPPER BEAT SABER CONVERT)", ReadSongName());
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_CollapsesDuplicateMarkers()
        {
            string mapPath = CreateMap("DRAFT-52-v1-song.synth", 52, "hash-52");
            CreateSynthDb(
                "DRAFT-52-v1-song.synth",
                "hash-52",
                "Song (Removed Draft 52 v1) (UNPUBLISHED DRAFT 52 v1)");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapZMetadata(52, "hash-52", mapPath), _logger);
            manager.db.SetApiMapStatus(
                mapPath,
                published: false,
                beatSaberConvert: false,
                automapper: false,
                isDraft: true);
            manager.db.SetApiMapAvailability(52, isAvailable: false);

            await manager.UpdateSynthDBMapSongNames(
                Array.Empty<MapItem>(),
                updateAllMaps: true);

            Assert.Equal("Song (REMOVED DRAFT 52 v1)", ReadSongName());
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_DeletesRowsForMissingFiles()
        {
            CreateSynthDb("99-missing.synth", "hash-99", "Song");
            var manager = new CustomFileManager(_logger);

            await manager.UpdateSynthDBMapSongNames(
                Array.Empty<MapItem>(),
                updateAllMaps: true);

            Assert.Equal(0, CountTracks());
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_IncrementalUpdateKeepsMissingRows()
        {
            CreateSynthDb("98-missing.synth", "hash-98", "Song");
            var manager = new CustomFileManager(_logger);

            await manager.UpdateSynthDBMapSongNames(
                Array.Empty<MapItem>(),
                updateAllMaps: false);

            Assert.Equal(1, CountTracks());
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_DryRunDoesNotWrite()
        {
            string mapPath = CreateMap("45-song.synth", 45, "hash-45");
            CreateSynthDb("45-song.synth", "hash-45", "Song");
            var manager = new CustomFileManager(_logger)
            {
                DryRun = true
            };
            manager.db.TryAddMap(new MapZMetadata(45, "hash-45", mapPath), _logger);

            await manager.UpdateSynthDBMapSongNames(
                new[]
                {
                    new MapItem
                    {
                        id = 45,
                        hash = "hash-45",
                        filename = "45-song.synth",
                        title = "Song",
                        published = true,
                        automapper = true
                    }
                });

            Assert.Equal("Song", ReadSongName());
            Assert.False(File.Exists(FileUtils.SynthDBPath + ".srm.bak"));
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_MissingSynthDbLogsAndReturns()
        {
            string mapPath = CreateMap("46-song.synth", 46, "hash-46");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapZMetadata(46, "hash-46", mapPath), _logger);

            await manager.UpdateSynthDBMapSongNames(
                new[] { new MapItem { id = 46, hash = "hash-46", filename = "46-song.synth" } });

            Assert.Contains(_logger.ErrorMessages, message => message.Contains("SynthDB not found"));
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_ReadsEncryptedBeatmapMetadata()
        {
            CreateSynthDb("42-song.synth", "hash-42", "Placeholder");
            string mapPath = CreateEncryptedMap("42-song.synth", 42, "hash-42");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapZMetadata(42, "hash-42", mapPath), _logger);
            SynthPasswordStore.Set("fixture-password");
            try
            {
                await manager.UpdateSynthDBMapSongNames(
                    new[] { new MapItem { id = 42, hash = "hash-42", filename = "42-song.synth" } });

                Assert.Equal("Song (42)", ReadSongName());
            }
            finally
            {
                SynthPasswordStore.Reset();
            }
        }

        [Fact]
        public void GetDraftTrackMapIds_ReadsOnlyDraftRows()
        {
            CreateSynthDb("DRAFT-77-v1-song.synth", "hash-77", "Draft");
            using (var connection = new SQLiteConnection(FileUtils.SynthDBPath))
            {
                connection.Execute(
                    "INSERT INTO TracksCache (id, file_name, leaderboard_hash, song_name) VALUES (?, ?, ?, ?)",
                    2,
                    "88-published.synth",
                    "hash-88",
                    "Published");
            }

            var manager = new CustomFileManager(_logger);

            Assert.Equal(new[] { 77 }, manager.GetDraftTrackMapIds().OrderBy(id => id));
        }

        [Fact]
        public void DeleteSynthDbRowsForFileName_RemovesMoveOnlyArchiveRows()
        {
            CreateSynthDb("42-song.synth", "hash-42", "Song");
            var manager = new CustomFileManager(_logger);

            Assert.True(manager.DeleteSynthDbRowsForFileName("42-song.synth", "hash-42"));

            Assert.Equal(0, CountTracks());
        }

        [Fact]
        public void UpdateSynthDbContentTimestamps_WritesStagesCacheDateCreated()
        {
            string stageDirectory = Path.Combine(_synthRoot, "CustomStages");
            Directory.CreateDirectory(stageDirectory);
            string stagePath = Path.Combine(stageDirectory, "Test.stage");
            File.WriteAllText(stagePath, "stage payload");
            using (var connection = new SQLiteConnection(FileUtils.SynthDBPath))
            {
                connection.Execute(
                    "CREATE TABLE StagesCache (" +
                    "id INTEGER PRIMARY KEY, file_name TEXT, date_created INTEGER)");
                connection.Execute(
                    "INSERT INTO StagesCache (id, file_name, date_created) VALUES (1, ?, ?)",
                    "CustomStages/Test.stage",
                    1700000000);
            }

            DateTime expected = new(2023, 7, 6, 15, 20, 40, DateTimeKind.Utc);
            var record = new ContentFileRecord
            {
                ContentKey = "stage:5",
                ContentType = ContentType.Stage,
                ContentId = 5,
                FilePath = stagePath,
                Timestamp = new TimestampState
                {
                    DesiredTimestampUtc = expected,
                    DesiredTimestampSource = TimestampSources.SitePublishedAt,
                },
            };
            var manager = new CustomFileManager(_logger);

            int updated = manager.UpdateSynthDbContentTimestamps(new[] { record });

            Assert.Equal(1, updated);
            Assert.Equal(expected, record.Timestamp!.SynthDbTimestampUtc);
            Assert.Equal("StagesCache", record.Timestamp.SynthDbTable);
            Assert.Equal("date_created", record.Timestamp.SynthDbColumn);
            Assert.Equal("CustomStages/Test.stage", record.Timestamp.SynthDbKey);
            using var read = new SQLiteConnection(FileUtils.SynthDBPath, SQLiteOpenFlags.ReadOnly);
            Assert.Equal(
                (long)(expected - DateTime.UnixEpoch).TotalSeconds,
                read.ExecuteScalar<long>("SELECT date_created FROM StagesCache WHERE id = 1"));
            Assert.True(File.Exists(FileUtils.SynthDBPath + ".srm.bak"));
        }

        private string CreateMap(string fileName, int id, string hash)
        {
            string path = Path.Combine(_songsDirectory, fileName);
            using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
            var metadata = archive.CreateEntry("synthriderz.meta.json");
            using (var writer = new StreamWriter(metadata.Open()))
            {
                writer.Write($"{{\"id\":{id},\"hash\":\"{hash}\"}}");
            }

            var beatmap = archive.CreateEntry("beatmap.meta.json");
            using (var writer = new StreamWriter(beatmap.Open()))
            {
                writer.Write("{\"Name\":\"Song\"}");
            }

            return path;
        }

        private string CreateEncryptedMap(string fileName, int id, string hash)
        {
            string path = Path.Combine(_songsDirectory, fileName);
            using (var file = File.Create(path))
            using (var zip = new SharpZip.ZipOutputStream(file))
            {
                zip.Password = "fixture-password";
                WriteZipEntry(zip, "synthriderz.meta.json", $"{{\"id\":{id},\"hash\":\"{hash}\"}}");
                WriteZipEntry(zip, "beatmap.meta.json", "{\"Name\":\"Song\"}");
            }
            return path;
        }

        private static void WriteZipEntry(SharpZip.ZipOutputStream zip, string name, string content)
        {
            var entry = new SharpZip.ZipEntry(name);
            zip.PutNextEntry(entry);
            byte[] payload = System.Text.Encoding.UTF8.GetBytes(content);
            zip.Write(payload, 0, payload.Length);
            zip.CloseEntry();
        }

        private static void CreateSynthDb(string fileName, string hash, string songName)
        {
            using var connection = new SQLiteConnection(FileUtils.SynthDBPath);
            connection.Execute(
                "CREATE TABLE TracksCache (" +
                "id INTEGER PRIMARY KEY, file_name TEXT, leaderboard_hash TEXT, song_name TEXT)");
            connection.Execute(
                "INSERT INTO TracksCache (id, file_name, leaderboard_hash, song_name) VALUES (?, ?, ?, ?)",
                1,
                fileName,
                hash,
                songName);
        }

        private static string ReadSongName()
        {
            using var connection = new SQLiteConnection(FileUtils.SynthDBPath, SQLiteOpenFlags.ReadOnly);
            return connection.ExecuteScalar<string>("SELECT song_name FROM TracksCache WHERE id = 1");
        }

        private static int CountTracks()
        {
            using var connection = new SQLiteConnection(FileUtils.SynthDBPath, SQLiteOpenFlags.ReadOnly);
            return connection.ExecuteScalar<int>("SELECT COUNT(*) FROM TracksCache");
        }
    }
}
