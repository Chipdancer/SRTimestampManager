using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SQLite;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using Xunit;
using SharpZip = ICSharpCode.SharpZipLib.Zip;

namespace SynthRiderzManager.Tests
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
        public async Task InsertSynthDbTracksForDownloadedMaps_WritesFinalMarkerAndTimestampOnce()
        {
            string mapPath = CreateMap("42-song.synth", 42, "hash-42", "Archive Song");
            CreateDownloadSynthDb();
            var manager = new CustomFileManager(_logger);
            var desired = new DateTime(2024, 5, 6, 7, 8, 8, DateTimeKind.Utc);
            manager.db.TryAddMap(new MapMetadata(42, "hash-42", mapPath)
            {
                Timestamp = new TimestampState
                {
                    DesiredTimestampUtc = desired,
                    State = TimestampStates.Applied,
                },
            }, _logger);

            SynthDbUpdateResult result = await manager.InsertSynthDbTracksForDownloadedMaps(
                new[]
                {
                    new MapItem
                    {
                        id = 42,
                        hash = "hash-42",
                        filename = "42-song.synth",
                        title = "API Song",
                        artist = "Artist",
                        mapper = "Mapper",
                        bpm = "120",
                        duration = "180",
                        published = true,
                    },
                },
                new[] { mapPath },
                suppressDatabaseSave: true);

            Assert.Equal(1, result.Inserted);
            Assert.True(result.Success);
            Assert.Equal("API Song Z-42", ReadSongName("42-song.synth"));
            using var connection = new SQLiteConnection(FileUtils.SynthDBPath, SQLiteOpenFlags.ReadOnly);
            Assert.Equal("Artist", connection.ExecuteScalar<string>(
                "SELECT author FROM TracksCache WHERE file_name = ?", "42-song.synth"));
            Assert.Equal("Mapper", connection.ExecuteScalar<string>(
                "SELECT beatmapper FROM TracksCache WHERE file_name = ?", "42-song.synth"));
            Assert.Equal((long)(desired - DateTime.UnixEpoch).TotalSeconds, connection.ExecuteScalar<long>(
                "SELECT date_created FROM TracksCache WHERE file_name = ?", "42-song.synth"));
            Assert.True(File.Exists(FileUtils.SynthDBPath + ".srm.bak"));
        }

        [Fact]
        public async Task InsertSynthDbTracksForDownloadedMaps_UpdatesExistingScannedRow()
        {
            string mapPath = CreateMap("42-song.synth", 42, "hash-42", "Song");
            CreateDownloadSynthDb("42-song.synth", "hash-42", "Song U-42", insert: true);
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapMetadata(42, "hash-42", mapPath), _logger);

            SynthDbUpdateResult result = await manager.InsertSynthDbTracksForDownloadedMaps(
                new[]
                {
                    new MapItem
                    {
                        id = 42,
                        hash = "hash-42",
                        filename = "42-song.synth",
                        title = "API Song",
                        published = true,
                    },
                },
                new[] { mapPath },
                suppressDatabaseSave: true);

            Assert.Equal(0, result.Inserted);
            Assert.Equal(1, result.Updated);
            Assert.Equal("API Song Z-42", ReadSongName("42-song.synth"));
            Assert.Equal(1, CountTracks());
        }

        [Fact]
        public async Task InsertSynthDbTracksForDownloadedMaps_FlushesOutstandingTimestampOnly()
        {
            string mapPath = CreateMap("42-song.synth", 42, "hash-42", "Song");
            CreateDownloadSynthDb("42-song.synth", "hash-42", "Song U-42", insert: true);
            var manager = new CustomFileManager(_logger);
            var desired = new DateTime(2024, 6, 7, 8, 9, 10, DateTimeKind.Utc);
            manager.db.TryAddMap(new MapMetadata(42, "hash-42", mapPath)
            {
                Timestamp = new TimestampState
                {
                    DesiredTimestampUtc = desired,
                    State = TimestampStates.Tracked,
                },
            }, _logger);

            SynthDbUpdateResult result = await manager.InsertSynthDbTracksForDownloadedMaps(
                new[] { new MapItem { id = 42, hash = "hash-42", published = true } },
                Array.Empty<string>(),
                new[] { mapPath },
                suppressDatabaseSave: true);

            Assert.Equal(0, result.Inserted);
            Assert.Equal("Song U-42", ReadSongName("42-song.synth"));
            using var connection = new SQLiteConnection(FileUtils.SynthDBPath, SQLiteOpenFlags.ReadOnly);
            Assert.Equal((long)(desired - DateTime.UnixEpoch).TotalSeconds, connection.ExecuteScalar<long>(
                "SELECT date_created FROM TracksCache WHERE file_name = ?", "42-song.synth"));
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_AddsAutomapperMarker()
        {
            string mapPath = CreateMap("42-song.synth", 42, "hash-42");
            CreateSynthDb("42-song.synth", "hash-42", "Song");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapMetadata(42, "hash-42", mapPath), _logger);

            await manager.UpdateSynthDBMapSongNames(
                new[]
                {
                    new MapItem
                    {
                        id = 42,
                        hash = "hash-42",
                        filename = "42-song.synth",
                        title = "Song",
                        published = false,
                        automapper = true
                    }
                },
                updateAllMaps: true);

            Assert.Equal("Song U-42-A", ReadSongName());
            Assert.Contains(
                "U-42-A",
                manager.db.GetSongMarkersForFileName("42-song.synth"));
        }


        [Fact]
        public async Task UpdateSynthDBMapSongNames_ReplacesCurrentUnpublishedMarkerWhenMapIsRemoved()
        {
            string mapPath = CreateMap("42-song.synth", 42, "hash-42");
            CreateSynthDb("42-song.synth", "hash-42", "Song U-42-A");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapMetadata(42, "hash-42", mapPath), _logger);
            manager.db.SetApiMapStatus(
                mapPath,
                published: true,
                beatSaberConvert: false,
                automapper: false);
            manager.db.SetApiMapAvailability(42, isAvailable: false);

            await manager.UpdateSynthDBMapSongNames(
                Array.Empty<MapItem>(),
                updateAllMaps: true);

            Assert.Equal("Song R-42-A", ReadSongName());
            Assert.Contains(
                "R-42-A",
                manager.db.GetSongMarkersForFileName("42-song.synth"));
        }
        [Fact]
        public async Task UpdateSynthDBMapSongNames_IgnoresZeroThatLooksLikeAMarker()
        {
            string mapPath = CreateMap("42-song.synth", 42, "hash-42", "Song 0");
            CreateSynthDb("42-song.synth", "hash-42", "Song 0");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapMetadata(42, "hash-42", mapPath), _logger);

            await manager.UpdateSynthDBMapSongNames(
                new[]
                {
                    new MapItem
                    {
                        id = 42,
                        hash = "hash-42",
                        filename = "42-song.synth",
                        title = "Song 0",
                        published = true
                    }
                },
                updateAllMaps: true);

            Assert.Equal("Song 0 Z-42", ReadSongName());
            Assert.Empty(_logger.ErrorMessages);
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_TruncatesLongTitleToKeepTheMarker()
        {
            string mapPath = CreateMap("42-song.synth", 42, "hash-42", "This Is A Very Long Song Title");
            CreateSynthDb("42-song.synth", "hash-42", "This Is A Very Long Song Title");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapMetadata(42, "hash-42", mapPath)
            {
                HasApiStatus = true,
                Published = true,
                WasEverPublished = true,
            }, _logger);

            await manager.UpdateSynthDBMapSongNames(
                Array.Empty<MapItem>(),
                updateAllMaps: true);

            string songName = ReadSongName();
            Assert.Equal(SongMarker.MaxSongNameLength, songName.Length);
            Assert.Equal("This Is A Very L Z-42", songName);
        }

        [Fact]
        public void GetSongNameFromFileName_NormalizesDraftFileName()
        {
            Assert.Equal(
                "deepblu038",
                CustomFileManager.GetSongNameFromFileName("DRAFT-10702-v1-deepblu038.synth"));
            Assert.Equal(
                "Deep Blue",
                CustomFileManager.GetSongNameFromFileName("10702-v2-Deep-Blue.synth"));
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_FallsBackToFileNameWhenApiTitleIsPlaceholder()
        {
            const string fileName = "DRAFT-10702-v1-deepblu038.synth";
            CreateMap(fileName, 10702, "hash-10702", songName: "");
            CreateSynthDb(fileName, "hash-10702", "...");
            var manager = new CustomFileManager(_logger);

            await manager.UpdateSynthDBMapSongNames(
                new[]
                {
                    new MapItem
                    {
                        id = 10702,
                        hash = "hash-10702",
                        filename = fileName,
                        title = "...",
                        artist = "....",
                        published = false,
                    },
                },
                updateAllMaps: true);

            Assert.StartsWith("deepblu038", ReadSongName(), StringComparison.Ordinal);
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_AddsDraftMarkerForUnidentifiedDraft()
        {
            string mapPath = CreateMap("DRAFT-XXXX-v1-song.synth", 0, "hash-draft");
            CreateSynthDb("DRAFT-XXXX-v1-song.synth", "hash-draft", "Song");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapMetadata(0, "hash-draft", mapPath), _logger);

            await manager.UpdateSynthDBMapSongNames(
                Array.Empty<MapItem>(),
                updateAllMaps: true);

            Assert.Equal("Song DRAFT", ReadSongName());
            Assert.Contains(
                "DRAFT",
                manager.db.GetSongMarkersForFileName("DRAFT-XXXX-v1-song.synth"));
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_MigratesBarePublishedMarker()
        {
            string mapPath = CreateMap("42-song.synth", 42, "hash-42");
            CreateSynthDb("42-song.synth", "hash-42", "Song 42");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapMetadata(42, "hash-42", mapPath)
            {
                HasApiStatus = true,
                Published = true,
                WasEverPublished = true,
            }, _logger);

            await manager.UpdateSynthDBMapSongNames(
                Array.Empty<MapItem>(),
                updateAllMaps: true);

            Assert.Equal("Song Z-42", ReadSongName());
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_AddsUnpublishedMarkerWhenUpdatingAllMaps()
        {
            string mapPath = CreateMap("44-song.synth", 44, "hash-44");
            CreateSynthDb("44-song.synth", "hash-44", "Song");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapMetadata(44, "hash-44", mapPath), _logger);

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

            Assert.Equal("Song U-44", ReadSongName());
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_KeepsConfirmedTypeMarkers()
        {
            string mapPath = CreateMap("47-song.synth", 47, "hash-47");
            CreateSynthDb("47-song.synth", "hash-47", "Song");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapMetadata(47, "hash-47", mapPath), _logger);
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
                        published = false,
                        beat_saber_convert = false,
                        automapper = false
                    }
                },
                updateAllMaps: true);

            Assert.Equal("Song U-47-ABS", ReadSongName());
            MapMetadata map = manager.db.GetFromPath(mapPath)!;
            Assert.True(map.BeatSaberConvert);
            Assert.True(map.Automapper);
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_AddsRemovedMarkerForRemovedPublishedMap()
        {
            string mapPath = CreateMap("48-song.synth", 48, "hash-48");
            CreateSynthDb("48-song.synth", "hash-48", "Song");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapMetadata(48, "hash-48", mapPath), _logger);
            manager.db.SetApiMapStatus(
                mapPath,
                published: true,
                beatSaberConvert: false,
                automapper: false);
            manager.db.SetApiMapAvailability(48, isAvailable: false);

            await manager.UpdateSynthDBMapSongNames(
                Array.Empty<MapItem>(),
                updateAllMaps: true);

            Assert.Equal("Song R-48", ReadSongName());
            Assert.Contains(
                "R-48",
                manager.db.GetSongMarkersForFileName("48-song.synth"));
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_AddsRemovedDraftMarkerForMissingDraft()
        {
            string mapPath = CreateMap("DRAFT-49-v1-song.synth", 49, "hash-49");
            CreateSynthDb("DRAFT-49-v1-song.synth", "hash-49", "Song");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapMetadata(49, "hash-49", mapPath), _logger);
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

            Assert.Equal("Song Dr49v1", ReadSongName());
            Assert.Contains(
                "Dr49v1",
                manager.db.GetSongMarkersForFileName("DRAFT-49-v1-song.synth"));
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_LeavesAvailableDraftAsDraft()
        {
            string mapPath = CreateMap("DRAFT-50-v1-song.synth", 50, "hash-50");
            CreateSynthDb("DRAFT-50-v1-song.synth", "hash-50", "Song");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapMetadata(50, "hash-50", mapPath), _logger);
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

            Assert.Equal("Song Dr50v1", ReadSongName());
            Assert.DoesNotContain("REMOVED", ReadSongName());
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_DoesNotRemoveDraftWithPublishedVersion()
        {
            string draftPath = CreateMap("DRAFT-51-v1-song.synth", 51, "hash-51");
            string publishedPath = CreateMap("51-published.synth", 51, "hash-51-published");
            CreateSynthDb("DRAFT-51-v1-song.synth", "hash-51", "Song");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapMetadata(51, "hash-51", draftPath), _logger);
            manager.db.TryAddMap(
                new MapMetadata(51, "hash-51-published", publishedPath),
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

            Assert.Equal("Song Dr51v1", ReadSongName());
            Assert.DoesNotContain("REMOVED", ReadSongName());
        }


        [Fact]
        public async Task UpdateSynthDBMapSongNames_KeepsCurrentTypeFlagsWhenMapIsRemoved()
        {
            string mapPath = CreateMap("53-song.synth", 53, "hash-53");
            CreateSynthDb("53-song.synth", "hash-53", "Song U-53-ABS");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapMetadata(53, "hash-53", mapPath), _logger);
            manager.db.SetApiMapStatus(
                mapPath,
                published: true,
                beatSaberConvert: false,
                automapper: false);
            manager.db.SetApiMapAvailability(53, isAvailable: false);

            await manager.UpdateSynthDBMapSongNames(
                Array.Empty<MapItem>(),
                updateAllMaps: true);

            Assert.Equal("Song R-53-ABS", ReadSongName());
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_ReplacesCurrentMarkerWhenMapBecomesDraft()
        {
            string mapPath = CreateMap("DRAFT-52-v1-song.synth", 52, "hash-52");
            CreateSynthDb(
                "DRAFT-52-v1-song.synth",
                "hash-52",
                "Song U-52v1");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapMetadata(52, "hash-52", mapPath), _logger);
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

            Assert.Equal("Song Dr52v1", ReadSongName());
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
            manager.db.TryAddMap(new MapMetadata(45, "hash-45", mapPath), _logger);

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
            manager.db.TryAddMap(new MapMetadata(46, "hash-46", mapPath), _logger);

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
            manager.db.TryAddMap(new MapMetadata(42, "hash-42", mapPath), _logger);
            SynthPasswordStore.Set("fixture-password");
            try
            {
                await manager.UpdateSynthDBMapSongNames(
                    new[] { new MapItem { id = 42, hash = "hash-42", filename = "42-song.synth" } }, updateAllMaps: true);

                Assert.Equal("Song U-42", ReadSongName());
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
        public async Task UpdateSynthDBMapSongNames_UsesBareIdForASingleUnversionedMap()
        {
            string mapPath = CreateMap("42-song.synth", 42, "hash-42");
            CreateSynthDb("42-song.synth", "hash-42", "Song");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapMetadata(42, "hash-42", mapPath)
            {
                HasApiStatus = true,
                Published = true,
                WasEverPublished = true,
            }, _logger);

            await manager.UpdateSynthDBMapSongNames(
                new[] { new MapItem { id = 42, hash = "hash-42", filename = "42-song.synth", title = "Song", published = false } }, updateAllMaps: true);

            Assert.Equal("Song U-42", ReadSongName());
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_AnnotatesAVersionedFileName()
        {
            string mapPath = CreateMap("42-v2-song.synth", 42, "hash-42");
            CreateSynthDb("42-v2-song.synth", "hash-42", "Song");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapMetadata(42, "hash-42", mapPath)
            {
                HasApiStatus = true,
                Published = true,
                WasEverPublished = true,
            }, _logger);

            await manager.UpdateSynthDBMapSongNames(
                new[] { new MapItem { id = 42, hash = "hash-42", filename = "42-v2-song.synth", title = "Song", published = false } }, updateAllMaps: true);

            Assert.Equal("Song U-42v2", ReadSongName());
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_AnnotatesEveryRetainedVersion()
        {
            string firstPath = CreateMap("42-v1-song.synth", 42, "hash-42-v1");
            string secondPath = CreateMap("42-v2-song.synth", 42, "hash-42-v2");
            using (var connection = new SQLiteConnection(FileUtils.SynthDBPath))
            {
                connection.Execute(
                    "CREATE TABLE TracksCache (" +
                    "id INTEGER PRIMARY KEY, file_name TEXT, leaderboard_hash TEXT, song_name TEXT)");
                connection.Execute(
                    "INSERT INTO TracksCache (id, file_name, leaderboard_hash, song_name) VALUES (1, ?, ?, 'Song')",
                    "42-v1-song.synth",
                    "hash-42-v1");
                connection.Execute(
                    "INSERT INTO TracksCache (id, file_name, leaderboard_hash, song_name) VALUES (2, ?, ?, 'Song')",
                    "42-v2-song.synth",
                    "hash-42-v2");
            }

            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapMetadata(42, "hash-42-v1", firstPath)
            {
                HasApiStatus = true,
                Published = true,
                WasEverPublished = true,
            }, _logger);
            manager.db.TryAddMap(new MapMetadata(42, "hash-42-v2", secondPath)
            {
                HasApiStatus = true,
                Published = true,
                WasEverPublished = true,
            }, _logger);

            await manager.UpdateSynthDBMapSongNames(
                new[] { new MapItem { id = 42, hash = "hash-42", filename = "42-v2-song.synth", title = "Song", published = false } }, updateAllMaps: true);

            Assert.Equal("Song U-42v1", ReadSongName("42-v1-song.synth"));
            Assert.Equal("Song U-42v2", ReadSongName("42-v2-song.synth"));
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_KeepsNumericParenthesesInTheTitle()
        {
            string mapPath = CreateMap("42-song.synth", 42, "hash-42", "Song (500 Miles)");
            CreateSynthDb("42-song.synth", "hash-42", "Song (500 Miles)");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapMetadata(42, "hash-42", mapPath)
            {
                HasApiStatus = true,
                Published = true,
                WasEverPublished = true,
            }, _logger);

            await manager.UpdateSynthDBMapSongNames(
                new[] { new MapItem { id = 42, hash = "hash-42", filename = "42-song.synth", title = "Song (500 Miles)", published = true } });

            Assert.Equal("Song (500 Miles) Z-42", ReadSongName());
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_PrefersApiTitleOverArchiveMetadata()
        {
            string mapPath = CreateMap("42-song.synth", 42, "hash-42", "Archive Title");
            CreateSynthDb("42-song.synth", "hash-42", ".");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapMetadata(42, "hash-42", mapPath)
            {
                HasApiStatus = true,
                Published = true,
                WasEverPublished = true,
            }, _logger);

            await manager.UpdateSynthDBMapSongNames(
                new[]
                {
                    new MapItem
                    {
                        id = 42,
                        hash = "hash-42",
                        filename = "42-song.synth",
                        title = "API Title",
                        published = true
                    }
                });

            Assert.Equal("API Title Z-42", ReadSongName());
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_UsesApiTitleInsteadOfOggFileName()
        {
            string path = Path.Combine(_songsDirectory, "42-song.synth");
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                var metadata = archive.CreateEntry("synthriderz.meta.json");
                using (var writer = new StreamWriter(metadata.Open()))
                {
                    writer.Write("{\"id\":42,\"hash\":\"hash-42\"}");
                }
                archive.CreateEntry(".ogg");
            }

            CreateSynthDb("42-song.synth", "hash-42", ".");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapMetadata(42, "hash-42", path)
            {
                HasApiStatus = true,
                Published = true,
                WasEverPublished = true,
            }, _logger);

            await manager.UpdateSynthDBMapSongNames(
                new[]
                {
                    new MapItem
                    {
                        id = 42,
                        hash = "hash-42",
                        filename = "42-song.synth",
                        title = "API Title",
                        published = true
                    }
                });

            Assert.Equal("API Title Z-42", ReadSongName());
        }

        [Fact]
        public async Task FixSynthDBSongNames_AppliesPublishedMarkerFromApiTitle()
        {
            string mapPath = CreateEncryptedMap("42-song.synth", 42, "hash-42");
            CreateSynthDb("42-song.synth", "hash-42", ".");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapMetadata(42, "hash-42", mapPath)
            {
                HasApiStatus = true,
                Published = true,
                WasEverPublished = true,
            }, _logger);

            await manager.FixSynthDBSongNames(new[]
            {
                new MapItem
                {
                    id = 42,
                    hash = "hash-42",
                    filename = "42-song.synth",
                    title = "API Title",
                    published = true,
                },
            });

            Assert.Equal("API Title Z-42", ReadSongName());
        }

        [Fact]
        public async Task FixSynthDBSongNames_ReportsTracksMissingFromTheApi()
        {
            string mapPath = CreateEncryptedMap("42-song.synth", 42, "hash-42");
            CreateSynthDb("42-song.synth", "hash-42", ".");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapMetadata(42, "hash-42", mapPath), _logger);

            await manager.FixSynthDBSongNames(Array.Empty<MapItem>());

            Assert.Equal(".", ReadSongName());
            Assert.Contains(
                _logger.DebugMessages,
                message => message.Contains("not validated", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public async Task FixSynthDBSongNames_UsesEncryptedMetadataWhenTheApiHasNoMap()
        {
            string mapPath = CreateEncryptedMap("42-song.synth", 42, "hash-42", "Encrypted Title");
            CreateSynthDb("42-song.synth", "hash-42", ".");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapMetadata(42, "hash-42", mapPath), _logger);

            SynthPasswordStore.Set("fixture-password");
            try
            {
                await manager.FixSynthDBSongNames(Array.Empty<MapItem>());
            }
            finally
            {
                SynthPasswordStore.Reset();
            }

            Assert.Equal("Encrypted Title Z-42", ReadSongName());
            Assert.Contains(
                _logger.DebugMessages,
                message => message.Contains("not validated", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_AddsNotOnSiteMarkerForPrivateMap()
        {
            string mapPath = CreatePrivateMap("Private Song.synth", "Song");
            CreateSynthDb("Private Song.synth", "", "Song");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapMetadata(-1, "", mapPath), _logger);

            await manager.UpdateSynthDBMapSongNames(
                Array.Empty<MapItem>(),
                updateAllMaps: true);

            Assert.Equal("Song !Z!", ReadSongName());
            Assert.Contains(
                "!Z!",
                manager.db.GetSongMarkersForFileName("Private Song.synth"));
        }


        [Fact]
        public async Task UpdateSynthDBMapSongNames_RemovesCurrentMarkerWhenMapBecomesPublished()
        {
            string mapPath = CreateMap("42-song.synth", 42, "hash-42");
            CreateSynthDb("42-song.synth", "hash-42", "Song U-42");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapMetadata(42, "hash-42", mapPath)
            {
                HasApiStatus = true,
                Published = true,
                WasEverPublished = true,
            }, _logger);

            await manager.UpdateSynthDBMapSongNames(
                new[]
                {
                    new MapItem
                    {
                        id = 42,
                        hash = "hash-42",
                        filename = "42-song.synth",
                        title = "Song",
                        published = true
                    }
                },
                updateAllMaps: true);

            Assert.Equal("Song Z-42", ReadSongName());
            Assert.Equal(
                new[] { "Z-42" },
                manager.db.GetSongMarkersForFileName("42-song.synth"));
        }

        [Fact]
        public async Task UpdateSynthDBMapSongNames_ReplacesCurrentMarkerWhenMapIsRemovedAndIsIdempotent()
        {
            string mapPath = CreateMap("44-song.synth", 44, "hash-44");
            CreateSynthDb("44-song.synth", "hash-44", "Song U-44-A");
            var manager = new CustomFileManager(_logger);
            manager.db.TryAddMap(new MapMetadata(44, "hash-44", mapPath), _logger);
            manager.db.SetApiMapStatus(
                mapPath,
                published: true,
                beatSaberConvert: false,
                automapper: false);
            manager.db.SetApiMapAvailability(44, isAvailable: false);

            await manager.UpdateSynthDBMapSongNames(
                Array.Empty<MapItem>(),
                updateAllMaps: true);

            Assert.Equal("Song R-44-A", ReadSongName());
            Assert.Equal(
                new[] { "R-44-A" },
                manager.db.GetSongMarkersForFileName("44-song.synth"));

            await manager.UpdateSynthDBMapSongNames(
                Array.Empty<MapItem>(),
                updateAllMaps: true);

            Assert.Equal("Song R-44-A", ReadSongName());
            Assert.Single(manager.db.GetSongMarkersForFileName("44-song.synth"));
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
        public void ApplyResolvedContentTimestamps_SetsStageFileMtime()
        {
            string stageDirectory = Path.Combine(_synthRoot, "CustomStages");
            Directory.CreateDirectory(stageDirectory);
            string stagePath = Path.Combine(stageDirectory, "Test.stage");
            File.WriteAllText(stagePath, "stage payload");
            DateTime original = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(stagePath, original);
            DateTime expected = new(2023, 7, 6, 15, 20, 40, DateTimeKind.Utc);
            var record = new ContentFileRecord
            {
                ContentKey = "stage:5",
                ContentType = ContentType.Stage,
                ContentId = 5,
                FilePath = stagePath,
                Timestamp = new TimestampState { DesiredTimestampUtc = expected },
            };
            var manager = new CustomFileManager(_logger);

            int updated = manager.ApplyResolvedContentTimestamps(new[] { record });

            Assert.Equal(1, updated);
            Assert.Equal(expected, File.GetLastWriteTimeUtc(stagePath));
            Assert.Equal(TimestampStates.Applied, record.Timestamp!.State);
            Assert.Equal(expected, record.Timestamp.FilesystemTimestampUtc);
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

            SynthDbUpdateResult result = manager.UpdateSynthDbContentTimestamps(new[] { record });

            Assert.Equal(1, result.TimestampsUpdated);
            Assert.True(result.Success);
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

        [Fact]
        public async Task ApplyPendingSynthDbUpdates_WritesPendingStageTimestamp()
        {
            string stageDirectory = Path.Combine(_synthRoot, "CustomStages");
            Directory.CreateDirectory(stageDirectory);
            string stagePath = Path.Combine(stageDirectory, "Test.stage");
            File.WriteAllText(stagePath, "stage payload");
            using (var connection = new SQLiteConnection(FileUtils.SynthDBPath))
            {
                connection.Execute(
                    "CREATE TABLE StagesCache (id INTEGER PRIMARY KEY, file_name TEXT, date_created INTEGER)");
                connection.Execute(
                    "INSERT INTO StagesCache (id, file_name, date_created) VALUES (1, ?, NULL)",
                    "CustomStages/Test.stage");
            }

            DateTime expected = new(2023, 7, 6, 15, 20, 40, DateTimeKind.Utc);
            var record = new ContentFileRecord
            {
                ContentKey = "stage:5",
                ContentType = ContentType.Stage,
                ContentId = 5,
                FilePath = stagePath,
                Timestamp = new TimestampState { DesiredTimestampUtc = expected },
            };
            var manager = new CustomFileManager(_logger);
            manager.db.RecordContentFile(record);
            Assert.True(manager.db.QueuePendingSynthDbUpdate(
                stagePath,
                5,
                hash: null,
                needsInsert: false,
                needsMarker: false,
                needsTimestamp: true,
                contentType: ContentType.Stage));

            int cleared = await manager.ApplyPendingSynthDbUpdates(
                Array.Empty<MapItem>(),
                suppressDatabaseSave: true);

            Assert.Equal(1, cleared);
            Assert.Empty(manager.db.GetPendingSynthDbUpdatesCopy());
            using var read = new SQLiteConnection(FileUtils.SynthDBPath, SQLiteOpenFlags.ReadOnly);
            Assert.Equal(
                (long)(expected - DateTime.UnixEpoch).TotalSeconds,
                read.ExecuteScalar<long>("SELECT date_created FROM StagesCache WHERE id = 1"));
            ContentFileRecord saved = Assert.Single(manager.db.GetAllContentFilesCopy());
            Assert.Equal("StagesCache", saved.Timestamp!.SynthDbTable);
            Assert.Equal(expected, saved.Timestamp.SynthDbTimestampUtc);
        }

        [Fact]
        public void UpdateSynthDbContentTimestamps_MissingTableKeepsTrackedAndClearsPending()
        {
            string stageDirectory = Path.Combine(_synthRoot, "CustomStages");
            Directory.CreateDirectory(stageDirectory);
            string stagePath = Path.Combine(stageDirectory, "Test.stage");
            File.WriteAllText(stagePath, "stage payload");
            using (var connection = new SQLiteConnection(FileUtils.SynthDBPath))
            {
                connection.Execute(
                    "CREATE TABLE TracksCache (id INTEGER PRIMARY KEY, file_name TEXT, date_created INTEGER)");
            }

            var record = new ContentFileRecord
            {
                ContentKey = "stage:5",
                ContentType = ContentType.Stage,
                ContentId = 5,
                FilePath = stagePath,
                Timestamp = new TimestampState
                {
                    DesiredTimestampUtc = new DateTime(2023, 7, 6, 15, 20, 40, DateTimeKind.Utc),
                },
            };
            var manager = new CustomFileManager(_logger);
            manager.db.RecordContentFile(record);
            Assert.True(manager.db.QueuePendingSynthDbUpdate(
                stagePath,
                5,
                hash: null,
                needsInsert: false,
                needsMarker: false,
                needsTimestamp: true,
                contentType: ContentType.Stage));

            SynthDbUpdateResult result = manager.UpdateSynthDbContentTimestamps(new[] { record });

            Assert.True(result.Success);
            Assert.Equal(0, result.TimestampsUpdated);
            Assert.Empty(manager.db.GetPendingSynthDbUpdatesCopy());
        }

        [Fact]
        public void UpdateSynthDbContentTimestamps_RecordsProvenanceWhenTheRowAlreadyMatches()
        {
            string stageDirectory = Path.Combine(_synthRoot, "CustomStages");
            Directory.CreateDirectory(stageDirectory);
            string stagePath = Path.Combine(stageDirectory, "Test.stage");
            File.WriteAllText(stagePath, "stage payload");
            DateTime expected = new(2023, 7, 6, 15, 20, 40, DateTimeKind.Utc);
            long unixSeconds = (long)(expected - DateTime.UnixEpoch).TotalSeconds;
            using (var connection = new SQLiteConnection(FileUtils.SynthDBPath))
            {
                connection.Execute(
                    "CREATE TABLE StagesCache (id INTEGER PRIMARY KEY, file_name TEXT, date_created INTEGER)");
                connection.Execute(
                    "INSERT INTO StagesCache (id, file_name, date_created) VALUES (1, ?, ?)",
                    "CustomStages/Test.stage",
                    unixSeconds);
            }

            var record = new ContentFileRecord
            {
                ContentKey = "stage:5",
                ContentType = ContentType.Stage,
                ContentId = 5,
                FilePath = stagePath,
                Timestamp = new TimestampState { DesiredTimestampUtc = expected },
            };

            SynthDbUpdateResult result = new CustomFileManager(_logger)
                .UpdateSynthDbContentTimestamps(new[] { record });

            Assert.Equal(0, result.TimestampsUpdated);
            Assert.True(result.Success);
            Assert.Equal(expected, record.Timestamp!.SynthDbTimestampUtc);
            Assert.Equal("StagesCache", record.Timestamp.SynthDbTable);
            Assert.Equal("CustomStages/Test.stage", record.Timestamp.SynthDbKey);
        }

        [Fact]
        public void UpdateSynthDbContentTimestamps_MissingTableLeavesTimestampTracked()
        {
            string stageDirectory = Path.Combine(_synthRoot, "CustomStages");
            Directory.CreateDirectory(stageDirectory);
            string stagePath = Path.Combine(stageDirectory, "Test.stage");
            File.WriteAllText(stagePath, "stage payload");
            using (var connection = new SQLiteConnection(FileUtils.SynthDBPath))
            {
                connection.Execute("CREATE TABLE OtherTable (id INTEGER PRIMARY KEY)");
            }

            var record = new ContentFileRecord
            {
                ContentKey = "stage:5",
                ContentType = ContentType.Stage,
                ContentId = 5,
                FilePath = stagePath,
                Timestamp = new TimestampState
                {
                    DesiredTimestampUtc = new DateTime(2023, 7, 6, 15, 20, 40, DateTimeKind.Utc),
                },
            };

            SynthDbUpdateResult result = new CustomFileManager(_logger)
                .UpdateSynthDbContentTimestamps(new[] { record });

            Assert.Equal(0, result.TimestampsUpdated);
            Assert.True(result.Success);
            Assert.Null(record.Timestamp!.SynthDbTimestampUtc);
            Assert.Null(record.Timestamp.SynthDbTable);
            Assert.Null(record.Timestamp.SynthDbKey);
        }

        [Fact]
        public void UpdateSynthDbContentTimestamps_MissingRowReportsStageDetails()
        {
            string stageDirectory = Path.Combine(_synthRoot, "CustomStages");
            Directory.CreateDirectory(stageDirectory);
            string stagePath = Path.Combine(stageDirectory, "Test.stage");
            File.WriteAllText(stagePath, "stage payload");
            using (var connection = new SQLiteConnection(FileUtils.SynthDBPath))
            {
                connection.Execute(
                    "CREATE TABLE StagesCache (id INTEGER PRIMARY KEY, file_name TEXT, date_created INTEGER)");
                connection.Execute(
                    "INSERT INTO StagesCache (id, file_name, date_created) VALUES (1, ?, NULL)",
                    "CustomStages/Other.stage");
            }

            var database = new LocalDatabase(_logger);
            database.RecordContentMetadata(new ContentMetadataSnapshot
            {
                ContentKey = "stage:5",
                ContentType = ContentType.Stage,
                SiteId = 5,
                Username = "Jaysterr",
                FetchedAtUtc = DateTime.UtcNow,
            });
            var manager = new CustomFileManager(_logger)
            {
                db = database,
            };
            var record = new ContentFileRecord
            {
                ContentKey = "stage:5",
                ContentType = ContentType.Stage,
                ContentId = 5,
                FilePath = stagePath,
                StageTemplateVersion = StageTemplateVersion.V2,
                Timestamp = new TimestampState
                {
                    DesiredTimestampUtc = new DateTime(2023, 7, 6, 15, 20, 40, DateTimeKind.Utc),
                },
            };

            SynthDbUpdateResult result = manager.UpdateSynthDbContentTimestamps(new[] { record });

            Assert.Equal(0, result.TimestampsUpdated);
            Assert.True(result.Success);
            Assert.Contains(
                _logger.DebugMessages,
                message => message.Contains("stage 5") &&
                    message.Contains("creator Jaysterr") &&
                    message.Contains("template v2"));
        }

        [Fact]
        public void UpdateSynthDbContentTimestamps_RollsBackAndLeavesProvenanceUnchangedOnFailure()
        {
            string stageDirectory = Path.Combine(_synthRoot, "CustomStages");
            Directory.CreateDirectory(stageDirectory);
            string stagePath = Path.Combine(stageDirectory, "Test.stage");
            File.WriteAllText(stagePath, "stage payload");
            using (var connection = new SQLiteConnection(FileUtils.SynthDBPath))
            {
                connection.Execute(
                    "CREATE TABLE StagesCache (id INTEGER PRIMARY KEY, file_name TEXT, date_created INTEGER)");
                connection.Execute(
                    "INSERT INTO StagesCache (id, file_name, date_created) VALUES (1, ?, NULL)",
                    "CustomStages/Test.stage");
                connection.Execute(
                    "CREATE TRIGGER reject_stage_timestamp BEFORE UPDATE ON StagesCache " +
                    "BEGIN SELECT RAISE(ABORT, 'forced failure'); END;");
            }

            var record = new ContentFileRecord
            {
                ContentKey = "stage:5",
                ContentType = ContentType.Stage,
                ContentId = 5,
                FilePath = stagePath,
                Timestamp = new TimestampState
                {
                    DesiredTimestampUtc = new DateTime(2023, 7, 6, 15, 20, 40, DateTimeKind.Utc),
                },
            };

            SynthDbUpdateResult result = new CustomFileManager(_logger)
                .UpdateSynthDbContentTimestamps(new[] { record });

            Assert.Equal(0, result.TimestampsUpdated);
            Assert.False(result.Success);
            Assert.Null(record.Timestamp!.SynthDbTimestampUtc);
            Assert.Null(record.Timestamp.SynthDbTable);
            using var read = new SQLiteConnection(FileUtils.SynthDBPath, SQLiteOpenFlags.ReadOnly);
            Assert.Equal(
                1,
                read.ExecuteScalar<int>(
                    "SELECT date_created IS NULL FROM StagesCache WHERE id = 1"));
        }

        private string CreatePrivateMap(string fileName, string songName)
        {
            string path = Path.Combine(_songsDirectory, fileName);
            using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
            var beatmap = archive.CreateEntry("beatmap.meta.json");
            using var writer = new StreamWriter(beatmap.Open());
            writer.Write($"{{\"Name\":\"{songName}\"}}");
            return path;
        }

        private string CreateMap(string fileName, int id, string hash, string songName = "Song")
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
                writer.Write($"{{\"Name\":\"{songName}\"}}");
            }

            return path;
        }

        private string CreateEncryptedMap(
            string fileName,
            int id,
            string hash,
            string songName = "Song")
        {
            string path = Path.Combine(_songsDirectory, fileName);
            using (var file = File.Create(path))
            using (var zip = new SharpZip.ZipOutputStream(file))
            {
                zip.Password = "fixture-password";
                WriteZipEntry(zip, "synthriderz.meta.json", $"{{\"id\":{id},\"hash\":\"{hash}\"}}");
                WriteZipEntry(zip, "beatmap.meta.json", $"{{\"Name\":\"{songName}\"}}");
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

        private static void CreateDownloadSynthDb(
            string fileName = "unused.synth",
            string hash = "unused",
            string songName = "Unused",
            bool insert = false)
        {
            using var connection = new SQLiteConnection(FileUtils.SynthDBPath);
            connection.Execute(
                "CREATE TABLE TracksCache (" +
                "id INTEGER PRIMARY KEY AUTOINCREMENT, file_name TEXT, song_name TEXT, " +
                "author TEXT, beatmapper TEXT, bpm NUMERIC, image_file TEXT, " +
                "leaderboard_hash TEXT, notes_count TEXT, duration NUMERIC, date_created INTEGER)");
            if (insert)
            {
                connection.Execute(
                    "INSERT INTO TracksCache (file_name, leaderboard_hash, song_name) VALUES (?, ?, ?)",
                    fileName,
                    hash,
                    songName);
            }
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

        private static string ReadSongName(string fileName)
        {
            using var connection = new SQLiteConnection(FileUtils.SynthDBPath, SQLiteOpenFlags.ReadOnly);
            return connection.ExecuteScalar<string>(
                "SELECT song_name FROM TracksCache WHERE file_name = ?",
                fileName);
        }

        private static int CountTracks()
        {
            using var connection = new SQLiteConnection(FileUtils.SynthDBPath, SQLiteOpenFlags.ReadOnly);
            return connection.ExecuteScalar<int>("SELECT COUNT(*) FROM TracksCache");
        }
    }
}
