using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using SQLite;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using Xunit;

namespace SynthRiderzManager.Tests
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

        private string DatabasePath => Path.Combine(_contentDirectory, "db", "library.sqlite");

        private LocalDatabase CreatePersistentDatabase() => new(_logger, DatabasePath);

        [Fact]
        public void TryAddMap_IndexesByPathHashAndId()
        {
            var database = new LocalDatabase(_logger);
            var map = new MapMetadata(7, "hash-7", MapPath("seven.synth"));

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
            database.TryAddMap(new MapMetadata(7, "hash-7", MapPath("seven.synth")), _logger);

            Assert.False(database.TryAddMap(new MapMetadata(8, "hash-8", MapPath("seven.synth")), _logger));
            Assert.Equal(1, database.GetNumberOfMaps());
        }

        [Fact]
        public void TryAddMap_ReplacesAnEntryWhoseFileWasRenamed()
        {
            string oldPath = MapPath("Unknown-Removed-Handlebars.synth");
            string newPath = MapPath("2034-Flobots-Handlebars-SonsLestat.synth");
            Directory.CreateDirectory(Path.GetDirectoryName(oldPath)!);
            File.WriteAllText(oldPath, "old");
            var database = new LocalDatabase(_logger);
            Assert.True(database.TryAddMap(new MapMetadata(2034, "hash-2034", oldPath), _logger));

            File.Delete(oldPath);
            File.WriteAllText(newPath, "new");
            Assert.True(database.TryAddMap(new MapMetadata(2034, "hash-2034", newPath), _logger));

            Assert.Null(database.GetFromPath(oldPath));
            Assert.NotNull(database.GetFromPath(newPath));
            Assert.Single(database.GetLocalMapsByIdCopy(2034));
        }

        [Fact]
        public void TryAddMap_IndexesMultipleIdsThatShareAHash()
        {
            var database = new LocalDatabase(_logger);
            var first = new MapMetadata(7, "shared-hash", MapPath("seven.synth"));
            var second = new MapMetadata(8, "shared-hash", MapPath("eight.synth"));
            database.TryAddMap(first, _logger);

            Assert.True(database.TryAddMap(second, _logger));

            Assert.Equal(2, database.GetNumberOfMaps());
            Assert.Same(first, database.GetFromHash("shared-hash"));
            Assert.Equal(2, database.GetFromHashAll("shared-hash").Count);
            Assert.Same(second, database.GetFromPath(MapPath("eight.synth")));
            Assert.Single(database.GetDuplicateHashConflictsCopy());
        }

        [Fact]
        public async Task RecordMapVersion_DeduplicatesTheUniqueTuple()
        {
            var database = CreatePersistentDatabase();
            string path = MapPath("same.synth");
            DateTime now = DateTime.UtcNow;
            var first = new MapVersionRecord
            {
                VersionId = "map:42:hash-42:v1",
                ContentKey = "map:42",
                SiteId = 42,
                Hash = "hash-42",
                VersionNumber = 1,
                FilePath = path,
                FileName = "same.synth",
                FolderState = ArchiveFolders.Active,
                IsActive = true,
                FirstSeenAtUtc = now,
                LastSeenAtUtc = now,
                StateChangedAtUtc = now,
            };
            var second = new MapVersionRecord
            {
                VersionId = "map:42:hash-42:v1:REMOVED",
                ContentKey = "map:42",
                SiteId = 42,
                Hash = "hash-42",
                VersionNumber = 1,
                FilePath = path,
                FileName = "same.synth",
                FolderState = ArchiveFolders.Removed,
                IsActive = false,
                FirstSeenAtUtc = now,
                LastSeenAtUtc = now,
                StateChangedAtUtc = now,
            };

            Assert.True(database.RecordMapVersion(first));
            database.RecordMapVersion(second);
            Assert.Single(database.GetMapVersions("map:42"));
            Assert.True(await database.Save());

            var loaded = CreatePersistentDatabase();
            Assert.True(await loaded.LoadExisting());
            Assert.Single(loaded.GetMapVersions("map:42"));
        }

        [Fact]
        public void RemoveMapByPath_RemovesEveryIndex()
        {
            var database = new LocalDatabase(_logger);
            database.TryAddMap(new MapMetadata(7, "hash-7", MapPath("seven.synth")), _logger);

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
            database.TryAddMap(new MapMetadata(7, "hash-7", MapPath("seven.synth")), _logger);

            Assert.True(database.SetApiMapStatus(MapPath("seven.synth"), published: true, beatSaberConvert: false, automapper: false));
            Assert.False(database.SetApiMapStatus(MapPath("seven.synth"), published: true, beatSaberConvert: false, automapper: false));
            Assert.True(database.SetApiMapStatus(MapPath("seven.synth"), published: true, beatSaberConvert: true, automapper: false));
            Assert.False(database.SetApiMapStatus(MapPath("missing.synth"), published: true, beatSaberConvert: false, automapper: false));
        }

        [Fact]
        public async Task SetApiMapStatus_RemembersThatAMapWasPublished()
        {
            var database = CreatePersistentDatabase();
            database.TryAddMap(new MapMetadata(7, "hash-7", MapPath("seven.synth")), _logger);
            database.SetApiMapStatus(
                MapPath("seven.synth"),
                published: true,
                beatSaberConvert: false,
                automapper: false);
            database.SetApiMapStatus(
                MapPath("seven.synth"),
                published: false,
                beatSaberConvert: false,
                automapper: false);

            MapMetadata map = database.GetFromPath(MapPath("seven.synth"))!;
            Assert.False(map.Published);
            Assert.True(map.WasEverPublished);

            Assert.True(await database.Save(), string.Join("; ", _logger.ErrorMessages));
            var loaded = CreatePersistentDatabase();
            Assert.True(await loaded.LoadExisting());
            map = loaded.GetFromPath(MapPath("seven.synth"))!;
            Assert.False(map.Published);
            Assert.True(map.WasEverPublished);
        }

        [Fact]
        public void SetApiMapStatus_PreservesConfirmedTypeFlags()
        {
            var database = new LocalDatabase(_logger);
            database.TryAddMap(new MapMetadata(7, "hash-7", MapPath("seven.synth")), _logger);
            database.SetApiMapStatus(
                MapPath("seven.synth"),
                published: true,
                beatSaberConvert: true,
                automapper: true);

            Assert.False(database.SetApiMapStatus(
                MapPath("seven.synth"),
                published: true,
                beatSaberConvert: false,
                automapper: false));

            MapMetadata map = database.GetFromPath(MapPath("seven.synth"))!;
            Assert.True(map.BeatSaberConvert);
            Assert.True(map.Automapper);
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
            database.TryAddMap(new MapMetadata(7, "hash-7", MapPath("seven.synth")), _logger);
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
        public async Task Save_KeepsApiCacheOutOfTheLibraryDatabase()
        {
            var database = CreatePersistentDatabase();
            database.TryAddMap(new MapMetadata(7, "hash-7", MapPath("seven.synth")), _logger);
            database.SetApiMapAvailability(9, isAvailable: true);
            database.SetSongMarkersForFileName("seven.synth", new[] { "UNPUBLISHED" });
            database.SetLastDownloadedTime(new DateTime(2024, 6, 7, 8, 9, 10, DateTimeKind.Utc));

            Assert.True(await database.Save());

            using var library = new SQLiteConnection(DatabasePath);
            Assert.Equal(
                1,
                library.ExecuteScalar<int>("SELECT COUNT(*) FROM maps WHERE site_id = 7"));
            Assert.Equal(
                0,
                library.ExecuteScalar<int>(
                    "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='state'"));

            using var cache = new SQLiteConnection(DatabasePath + ".api-cache");
            Assert.Equal(
                1,
                cache.ExecuteScalar<int>(
                    "SELECT COUNT(*) FROM api_map_availability " +
                    "WHERE site_id = 9 AND availability = 'available'"));
            Assert.Equal(
                1,
                cache.ExecuteScalar<int>(
                    "SELECT COUNT(*) FROM song_markers WHERE marker = 'UNPUBLISHED'"));
            Assert.Equal(
                "1717747750",
                cache.ExecuteScalar<string>(
                    "SELECT value FROM settings WHERE key = 'last_fetch_timestamp_sec'"));
        }

        [Fact]
        public async Task SaveAndLoad_SharesApiCacheAcrossLibraries()
        {
            string cachePath = Path.Combine(_contentDirectory, "shared", "api-cache.db");
            string firstPath = Path.Combine(_contentDirectory, "first", "library.sqlite");
            string secondPath = Path.Combine(_contentDirectory, "second", "library.sqlite");
            var timestamp = new DateTime(2024, 6, 7, 8, 9, 10, DateTimeKind.Utc);

            var first = new LocalDatabase(_logger, firstPath, cachePath);
            first.SetApiMapAvailability(42, isAvailable: true);
            first.SetSongMarkersForFileName("shared.synth", new[] { "DRAFT" });
            first.SetLastDownloadedTime(timestamp);
            Assert.True(await first.Save());

            var second = new LocalDatabase(_logger, secondPath, cachePath);
            Assert.False(await second.LoadExisting());

            Assert.True(second.IsApiMapConfirmedAvailable(42));
            Assert.Equal(new[] { "DRAFT" }, second.GetSongMarkersForFileName("shared.synth"));
            Assert.Equal(timestamp, second.GetLastDownloadedTime());
        }


        [Fact]
        public async Task ContentFiles_PersistAndUpdateTheExistingRecord()
        {
            var database = CreatePersistentDatabase();
            string filePath = MapPath("stage.stage");
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            await File.WriteAllTextAsync(filePath, "stage payload");
            Assert.True(database.RecordContentFile(new ContentFileRecord
            {
                ContentKey = DownloadPolicy.FormatContentKey(ContentType.Stage, 77),
                ContentType = ContentType.Stage,
                ContentId = 77,
                FilePath = filePath,
                Sha256 = "old-hash",
                Md5 = "old-md5",
                Length = 1,
                LastWriteTimeUtcTicks = 123,
                Status = "installed",
                IsPrimary = true,
                FirstSeenAtUtc = new DateTime(2026, 12, 17, 0, 0, 0, DateTimeKind.Utc),
                LastSeenAtUtc = new DateTime(2026, 12, 17, 0, 0, 0, DateTimeKind.Utc),
            }));
            Assert.True(await database.Save());

            var loaded = CreatePersistentDatabase();
            Assert.True(await loaded.LoadExisting());
            ContentFileRecord record = Assert.Single(
                loaded.GetContentFilesCopy(ContentType.Stage, 77));
            Assert.Equal("old-hash", record.Sha256);
            Assert.Equal("old-md5", record.Md5);
            Assert.Equal(123, record.LastWriteTimeUtcTicks);
            Assert.True(record.IsPrimary);

            Assert.True(loaded.RecordContentFile(new ContentFileRecord
            {
                ContentKey = record.ContentKey,
                ContentType = ContentType.Stage,
                ContentId = 77,
                FilePath = filePath,
                Sha256 = "new-hash",
                Md5 = "new-md5",
                Length = 13,
                LastWriteTimeUtcTicks = 456,
                Status = "modified",
                IsPrimary = false,
                FirstSeenAtUtc = new DateTime(2026, 12, 17, 0, 0, 0, DateTimeKind.Utc),
                LastSeenAtUtc = new DateTime(2026, 12, 17, 1, 0, 0, DateTimeKind.Utc),
                Timestamp = new TimestampState
                {
                    DesiredTimestampUtc = new DateTime(2023, 7, 6, 15, 20, 40, DateTimeKind.Utc),
                    DesiredTimestampSource = TimestampSources.SitePublishedAt,
                    State = TimestampStates.Applied,
                },
            }));
            record = Assert.Single(loaded.GetContentFilesCopy(ContentType.Stage, 77));
            Assert.Equal("new-hash", record.Sha256);
            Assert.Equal("new-md5", record.Md5);
            Assert.Equal(13, record.Length);
            Assert.Equal(456, record.LastWriteTimeUtcTicks);
            Assert.Equal("modified", record.Status);
            Assert.False(record.IsPrimary);
            Assert.Equal(TimestampStates.Applied, record.Timestamp?.State);
            Assert.True(await loaded.Save());

            var reloaded = CreatePersistentDatabase();
            Assert.True(await reloaded.LoadExisting());
            record = Assert.Single(reloaded.GetContentFilesCopy(ContentType.Stage, 77));
            Assert.Equal(TimestampStates.Applied, record.Timestamp?.State);
            Assert.Equal(
                new DateTime(2023, 7, 6, 15, 20, 40, DateTimeKind.Utc),
                record.Timestamp?.DesiredTimestampUtc);
        }

        [Fact]
        public async Task ContentFiles_HashLookupPrefersShaAndSurvivesReload()
        {
            var database = CreatePersistentDatabase();
            string olderPath = MapPath("older.stage");
            string primaryPath = MapPath("primary.stage");
            DateTime olderSeen = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            DateTime newerSeen = new(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc);
            Assert.True(database.RecordContentFile(new ContentFileRecord
            {
                ContentKey = DownloadPolicy.FormatContentKey(ContentType.Stage, 9),
                ContentType = ContentType.Stage,
                ContentId = 9,
                FilePath = olderPath,
                Sha256 = "shared-sha",
                Md5 = "older-md5",
                Length = 10,
                Status = "installed",
                IsPrimary = false,
                FirstSeenAtUtc = olderSeen,
                LastSeenAtUtc = olderSeen,
            }));
            Assert.True(database.RecordContentFile(new ContentFileRecord
            {
                ContentKey = DownloadPolicy.FormatContentKey(ContentType.Stage, 10),
                ContentType = ContentType.Stage,
                ContentId = 10,
                FilePath = primaryPath,
                Sha256 = "shared-sha",
                Md5 = "primary-md5",
                Length = 10,
                Status = "installed",
                IsPrimary = true,
                FirstSeenAtUtc = newerSeen,
                LastSeenAtUtc = newerSeen,
            }));

            Assert.Same(
                database.GetPrimaryContentFile(ContentType.Stage, 10),
                database.FindContentFileByHash(ContentType.Stage, "shared-sha", null, 0));
            Assert.Equal(
                olderPath,
                database.FindContentFileByHash(ContentType.Stage, "missing", "older-md5", 10)?.FilePath);
            Assert.True(await database.Save());

            var loaded = CreatePersistentDatabase();
            Assert.True(await loaded.LoadExisting());
            Assert.Equal(
                olderPath,
                loaded.FindContentFileByHash(ContentType.Stage, "missing", "older-md5", 10)?.FilePath);

            string movedPath = MapPath("moved.stage");
            Assert.True(loaded.MoveContentFilePath(
                olderPath,
                movedPath,
                12,
                DateTime.UtcNow.Ticks,
                DateTime.UtcNow));
            Assert.Equal(
                movedPath,
                loaded.FindContentFileByHash(ContentType.Stage, "missing", "older-md5", 12)?.FilePath);

            Assert.True(loaded.UpdateContentFileFingerprint(
                movedPath,
                "new-sha",
                "new-md5",
                12,
                DateTime.UtcNow.Ticks,
                DateTime.UtcNow));
            Assert.Equal(
                movedPath,
                loaded.FindContentFileByHash(ContentType.Stage, "new-sha", null, 12)?.FilePath);
            Assert.Empty(loaded.GetContentFilesByHashCopy(ContentType.Stage, "missing", "older-md5", 12));
        }

        [Fact]
        public async Task ContentTombstones_PersistAndClearExplicitly()
        {
            var database = CreatePersistentDatabase();
            Assert.True(database.MarkContentRemoved(
                ContentType.Map,
                42,
                new DateTime(2026, 12, 17, 2, 0, 0, DateTimeKind.Utc)));
            Assert.True(database.IsContentRemoved(ContentType.Map, 42));
            Assert.True(await database.Save());

            var loaded = CreatePersistentDatabase();
            Assert.True(await loaded.LoadExisting());
            ContentTombstone tombstone = Assert.IsType<ContentTombstone>(
                loaded.GetContentTombstone(ContentType.Map, 42));
            Assert.True(tombstone.DoNotCheck);
            Assert.True(loaded.ClearContentTombstone(ContentType.Map, 42));
            Assert.False(loaded.IsContentRemoved(ContentType.Map, 42));
            Assert.False(loaded.ClearContentTombstone(ContentType.Map, 42));
        }

        [Fact]
        public void PersistentFolder_UsesApplicationData()
        {
            string originalPersistent = FileUtils.OverridePersistentFolder;
            try
            {
                FileUtils.OverridePersistentFolder = "";
                string folder = FileUtils.GetPersistentFolder();
                Assert.Equal(
                    Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        "SynthRiderzManager"),
                    folder);
                Assert.True(Directory.Exists(folder));
                Assert.Equal(
                    Path.Combine(
                        Path.GetFullPath(_contentDirectory),
                        "SynthRiderzManager",
                        "library.sqlite"),
                    FileUtils.GetLocalDatabasePath());
                Assert.Equal(
                    Path.Combine(folder, "api-cache.sqlite"),
                    FileUtils.GetApiCachePath());
            }
            finally
            {
                FileUtils.OverridePersistentFolder = originalPersistent;
            }
        }

        [Fact]
        public async Task Load_LoadsApiCacheOnce()
        {
            var database = CreatePersistentDatabase();
            database.TryAddMap(new MapMetadata(7, "hash-7", MapPath("seven.synth")), _logger);
            Assert.True(await database.Save());
            _logger.DebugMessages.Clear();

            await database.Load();

            Assert.Single(
                _logger.DebugMessages,
                message => message.StartsWith("Loaded API cache from \"", StringComparison.Ordinal));
        }

        [Fact]
        public async Task ContentFiles_CachedMd5InvalidatesWhenLengthOrWriteTimeChanges()
        {
            var database = new LocalDatabase(_logger);
            string filePath = MapPath("stage-cache.stage");
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            await File.WriteAllTextAsync(filePath, "abc");
            var info = new FileInfo(filePath);
            const string md5 = "900150983cd24fb0d6963f7d28e17f72";

            ContentFileRecord Record(long length, long ticks) => new()
            {
                ContentKey = DownloadPolicy.FormatContentKey(ContentType.Stage, 9),
                ContentType = ContentType.Stage,
                ContentId = 9,
                FilePath = filePath,
                Sha256 = "sha",
                Md5 = md5,
                Length = length,
                LastWriteTimeUtcTicks = ticks,
                Status = "installed",
                FirstSeenAtUtc = DateTime.UtcNow,
                LastSeenAtUtc = DateTime.UtcNow,
            };

            Assert.True(database.RecordContentFile(
                Record(info.Length, info.LastWriteTimeUtc.Ticks)));
            Assert.Equal(md5, database.GetCachedContentFileMd5(filePath));

            File.SetLastWriteTimeUtc(filePath, info.LastWriteTimeUtc.AddSeconds(1));
            Assert.Null(database.GetCachedContentFileMd5(filePath));

            long changedTicks = File.GetLastWriteTimeUtc(filePath).Ticks;
            Assert.True(database.RecordContentFile(Record(info.Length + 1, changedTicks)));
            Assert.Null(database.GetCachedContentFileMd5(filePath));

            Assert.True(database.RecordContentFile(Record(info.Length, changedTicks)));
            Assert.Equal(md5, database.GetCachedContentFileMd5(filePath));
        }

        [Fact]
        public void LocalDatabasePath_DependsOnTheContentDirectory()
        {
            string first = FileUtils.GetLocalDatabasePath();
            string original = FileUtils.OverrideSynthCustomContentDir;
            string other = Path.Combine(_contentDirectory, "other-install");
            try
            {
                FileUtils.OverrideSynthCustomContentDir = other;
                string second = FileUtils.GetLocalDatabasePath();
                Assert.NotEqual(first, second);
            }
            finally
            {
                FileUtils.OverrideSynthCustomContentDir = original;
            }
        }

        [Fact]
        public async Task ApiCache_RecoversFromBackupWhenPrimaryIsCorrupt()
        {
            string cachePath = Path.Combine(_contentDirectory, "shared", "api-cache.db");
            var cache = new ApiCache(_logger, cachePath);
            cache.SetApiMapAvailability(42, isAvailable: false);
            Assert.True(await cache.Save());
            Assert.True(await cache.Save(force: true));

            await File.WriteAllTextAsync(cachePath, "{ this is not valid json");

            var loaded = new ApiCache(_logger, cachePath);
            Assert.True(await loaded.LoadExisting());
            Assert.True(loaded.IsApiMapConfirmedMissing(42));
        }

        [Fact]
        public async Task LoadExisting_RecoversFromBackupWhenPrimaryIsCorrupt()
        {
            var database = CreatePersistentDatabase();
            database.TryAddMap(new MapMetadata(7, "hash-7", MapPath("seven.synth")), _logger);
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
        public async Task Save_ReportsCompletionWithElapsedTime()
        {
            var logger = new RecordingProgressLogger();
            var database = new LocalDatabase(logger, DatabasePath);
            database.TryAddMap(new MapMetadata(1, "hash-1", MapPath("one.synth")), logger);

            Assert.True(await database.Save(force: true));

            Assert.Contains(
                logger.ProgressMessages,
                message => message.StartsWith("Saving local database", StringComparison.Ordinal) &&
                    message.EndsWith("...", StringComparison.Ordinal));
            Assert.Contains(
                logger.ProgressMessages,
                message => message.StartsWith("Saved local database", StringComparison.Ordinal) &&
                    message.Contains(" in ", StringComparison.Ordinal) &&
                    message.EndsWith("s.", StringComparison.Ordinal));
            Assert.Equal(1, logger.CompletedProgressLogs);
        }

        [Fact]
        public async Task ConcurrentMutatorsAndSaves_DoNotLoseMaps()
        {
            var database = CreatePersistentDatabase();
            var adds = Enumerable.Range(0, 100).Select(index => Task.Run(() =>
            {
                database.TryAddMap(
                    new MapMetadata(index, $"hash-{index}", MapPath($"map-{index}.synth")),
                    _logger);
            }));
            var saves = Enumerable.Range(0, 20).Select(_ => Task.Run(async () => await database.Save()));

            await Task.WhenAll(adds.Concat(saves));
            Assert.True(await database.Save());

            var loaded = CreatePersistentDatabase();
            Assert.True(await loaded.LoadExisting());
            Assert.Equal(100, loaded.GetNumberOfMaps());
        }

        private sealed class RecordingProgressLogger : ILogHandler, IProgressLogHandler
        {
            public List<string> DebugMessages { get; } = new();
            public List<string> ProgressMessages { get; } = new();
            public int CompletedProgressLogs { get; private set; }

            public void DebugLog(string message) => DebugMessages.Add(message);

            public void ErrorLog(string message) => DebugMessages.Add("ERROR: " + message);

            public void ProgressLog(string message, int line) => ProgressMessages.Add(message);

            public void RecordProgressLog(string message) => ProgressMessages.Add(message);

            public void CompleteProgressLog() => CompletedProgressLogs++;
        }
    }
}
