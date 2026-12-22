using System;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using SQLite;
using SRTimestampLib;
using SRTimestampLib.Models;
using Xunit;

namespace SRTimestampLib.Tests
{
    [Collection("FileUtils")]
    [Trait("Category", "Functional")]
    public sealed class CustomFileManagerTimestampTests : IDisposable
    {
        private readonly string _directory;
        private readonly TestLogger _logger = new();

        public CustomFileManagerTimestampTests()
        {
            _directory = Path.Combine(Path.GetTempPath(), "srtimestamp-fixer-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        [Fact]
        public async Task ApplyLocalMappings_UpdatesSynthFileTimestampFromCompactMapping()
        {
            var (synthRoot, mapPath) = CreateSynthMap();
            await ApplyMappingAsync(
                synthRoot,
                mapPath,
                "[{\"hash\":\"hash-42\",\"modified_time\":1714979289}]");

            AssertTimestamp(mapPath);
        }

        [Fact]
        public async Task ApplyLocalMappings_FallsBackToFilenameWhenTheHashChanged()
        {
            var (synthRoot, mapPath) = CreateSynthMap();
            await ApplyMappingAsync(
                synthRoot,
                mapPath,
                "[{\"hash\":\"old-hash\",\"filename\":\"song.synth\",\"modified_time\":1714979289}]");

            AssertTimestamp(mapPath);
        }

        [Fact]
        public async Task ApplyLocalMappings_FindsNestedMapByFilenameWhenTheHashChanged()
        {
            string synthRoot = Path.Combine(_directory, "SynthRidersUC");
            string nestedDirectory = Path.Combine(synthRoot, "CustomSongs", "Artist");
            Directory.CreateDirectory(nestedDirectory);
            string mapPath = Path.Combine(nestedDirectory, "song.synth");
            using (var archive = ZipFile.Open(mapPath, ZipArchiveMode.Create))
            {
                var metadataEntry = archive.CreateEntry("synthriderz.meta.json");
                using var writer = new StreamWriter(metadataEntry.Open());
                writer.Write("{\"id\":42,\"hash\":\"local-hash\"}");
            }

            File.SetLastWriteTimeUtc(mapPath, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            string originalOverride = FileUtils.OverrideSynthCustomContentDir;
            try
            {
                FileUtils.OverrideSynthCustomContentDir = synthRoot;
                var manager = new CustomFileManager(_logger);
                manager.db.TryAddMap(new MapZMetadata(42, "local-hash", mapPath), _logger);
                var mappings = new LocalMapTimestampMappings();
                mappings.Add(new MapItem
                {
                    hash = "old-hash",
                    filename = "song.synth",
                    published_at = DateTime.UnixEpoch.AddSeconds(1714979289).ToString("O"),
                });

                await manager.ApplyLocalMappings(mappings);
            }
            finally
            {
                FileUtils.OverrideSynthCustomContentDir = originalOverride;
            }

            AssertTimestamp(mapPath);
        }

        [Fact]
        public async Task ApplyLocalMappings_UsesFilenameIdWhenMetadataHasNoId()
        {
            string synthRoot = Path.Combine(_directory, "SynthRidersUC");
            string songsDirectory = Path.Combine(synthRoot, "CustomSongs");
            Directory.CreateDirectory(songsDirectory);
            string mapPath = Path.Combine(songsDirectory, "42-api-map.synth");
            using (var archive = ZipFile.Open(mapPath, ZipArchiveMode.Create))
            {
                var metadataEntry = archive.CreateEntry("synthriderz.meta.json");
                using var writer = new StreamWriter(metadataEntry.Open());
                writer.Write("{\"id\":0,\"hash\":\"hash-42\"}");
            }

            var publishedAt = new DateTime(2023, 4, 5, 6, 7, 8, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(mapPath, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            string originalOverride = FileUtils.OverrideSynthCustomContentDir;
            try
            {
                FileUtils.OverrideSynthCustomContentDir = synthRoot;
                var manager = new CustomFileManager(_logger);
                manager.db.TryAddMap(new MapZMetadata(0, "hash-42", mapPath), _logger);
                manager.db.RecordContentMetadata(new ContentMetadataSnapshot
                {
                    ContentKey = DownloadPolicy.FormatContentKey(ContentType.Map, 42),
                    ContentType = ContentType.Map,
                    SiteId = 42,
                    PublishedAtUtc = publishedAt,
                    FetchedAtUtc = DateTime.UtcNow,
                });

                await manager.ApplyLocalMappings(new LocalMapTimestampMappings());
            }
            finally
            {
                FileUtils.OverrideSynthCustomContentDir = originalOverride;
            }

            Assert.Equal(publishedAt, File.GetLastWriteTimeUtc(mapPath), TimeSpan.FromSeconds(2));
        }

        [Fact]
        public async Task ApplyLocalMappings_UsesArchiveTimestampWhenMappingIsMissing()
        {
            string synthRoot = Path.Combine(_directory, "SynthRidersUC");
            string songsDirectory = Path.Combine(synthRoot, "CustomSongs");
            Directory.CreateDirectory(songsDirectory);

            string mapPath = Path.Combine(songsDirectory, "DRAFT-12421-v1-test.synth");
            var archiveTime = new DateTimeOffset(2024, 5, 6, 7, 8, 8, TimeSpan.Zero);
            using (var archive = ZipFile.Open(mapPath, ZipArchiveMode.Create))
            {
                var metadataEntry = archive.CreateEntry("synthriderz.meta.json");
                using (var writer = new StreamWriter(metadataEntry.Open()))
                {
                    writer.Write("{\"id\":12421,\"hash\":\"draft-hash\",\"uploaded_at\":\"2024-05-06T07:08:08Z\"}");
                }

                var beatmapEntry = archive.CreateEntry("beatmap.meta.json");
                beatmapEntry.LastWriteTime = archiveTime;
                using (var writer = new StreamWriter(beatmapEntry.Open()))
                {
                    writer.Write("{}");
                }
            }

            File.SetLastWriteTimeUtc(mapPath, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            string originalOverride = FileUtils.OverrideSynthCustomContentDir;
            try
            {
                FileUtils.OverrideSynthCustomContentDir = synthRoot;
                var manager = new CustomFileManager(_logger);

                await manager.ApplyLocalMappings(new LocalMapTimestampMappings());
            }
            finally
            {
                FileUtils.OverrideSynthCustomContentDir = originalOverride;
            }

            Assert.Equal(archiveTime.UtcDateTime, File.GetLastWriteTimeUtc(mapPath), TimeSpan.FromSeconds(2));
            Assert.Contains(
                _logger.DebugMessages,
                message => message.Contains("Checked 1/1 local map files", StringComparison.Ordinal));
            Assert.Contains(
                _logger.DebugMessages,
                message => message.Contains(
                    "Timestamp update complete: 0 saved mappings checked (0 updated); " +
                    "1 local map files checked (0 already mapped, 1 updated).",
                    StringComparison.Ordinal));
        }

        [Fact]
        public async Task ApplyLocalMappings_PrefersMappingOverArchiveTimestamp()
        {
            string synthRoot = Path.Combine(_directory, "SynthRidersUC");
            string songsDirectory = Path.Combine(synthRoot, "CustomSongs");
            Directory.CreateDirectory(songsDirectory);

            string mapPath = Path.Combine(songsDirectory, "mapped.synth");
            var archiveTime = new DateTimeOffset(2024, 5, 6, 7, 8, 8, TimeSpan.Zero);
            var mappingTime = new DateTimeOffset(2023, 4, 5, 6, 7, 8, TimeSpan.Zero);
            using (var archive = ZipFile.Open(mapPath, ZipArchiveMode.Create))
            {
                var metadataEntry = archive.CreateEntry("synthriderz.meta.json");
                using (var writer = new StreamWriter(metadataEntry.Open()))
                {
                    writer.Write("{\"id\":42,\"hash\":\"hash-42\",\"uploaded_at\":\"2024-05-06T07:08:08Z\"}");
                }

                var beatmapEntry = archive.CreateEntry("beatmap.meta.json");
                beatmapEntry.LastWriteTime = archiveTime;
                using (var writer = new StreamWriter(beatmapEntry.Open()))
                {
                    writer.Write("{}");
                }
            }

            File.SetLastWriteTimeUtc(mapPath, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            var mappings = new LocalMapTimestampMappings();
            mappings.Add(new MapItem
            {
                hash = "hash-42",
                filename = "mapped.synth",
                published_at = mappingTime.ToString("O")
            });

            string originalOverride = FileUtils.OverrideSynthCustomContentDir;
            try
            {
                FileUtils.OverrideSynthCustomContentDir = synthRoot;
                var manager = new CustomFileManager(_logger);
                manager.db.TryAddMap(new MapZMetadata(42, "hash-42", mapPath), _logger);

                await manager.ApplyLocalMappings(mappings);
                Assert.Equal(mappingTime.UtcDateTime, File.GetLastWriteTimeUtc(mapPath), TimeSpan.FromSeconds(2));

                var untouchedAccessTime = new DateTime(2019, 1, 2, 3, 4, 5, DateTimeKind.Utc);
                File.SetLastAccessTimeUtc(mapPath, untouchedAccessTime);
                await manager.ApplyLocalMappings(mappings);
                Assert.Equal(untouchedAccessTime, File.GetLastAccessTimeUtc(mapPath), TimeSpan.FromSeconds(1));
                Assert.Contains(
                    _logger.DebugMessages,
                    message => message.Contains(
                        "Timestamp update complete: 1 saved mappings checked (1 updated); " +
                        "1 local map files checked (1 already mapped, 0 updated).",
                        StringComparison.Ordinal));
            }
            finally
            {
                FileUtils.OverrideSynthCustomContentDir = originalOverride;
            }
        }

        [Fact]
        public async Task ParseLocalMap_RecordsUnknownPublicationStatusForZMetadata()
        {
            var (synthRoot, mapPath) = CreateSynthMap();
            string originalOverride = FileUtils.OverrideSynthCustomContentDir;
            try
            {
                FileUtils.OverrideSynthCustomContentDir = synthRoot;
                MapZMetadata? metadata = await CustomFileManager.ParseLocalMap(mapPath, _logger);

                Assert.NotNull(metadata);
                Assert.True(metadata.IsZDistributed);
                Assert.True(metadata.PublicationStatusUnknown);
                Assert.True(metadata.Timestamp?.PublicationStatusUnknown);
            }
            finally
            {
                FileUtils.OverrideSynthCustomContentDir = originalOverride;
            }
        }

        [Fact]
        public void MoveCustomSong_UsesExplicitDestinationFileName()
        {
            string synthRoot = Path.Combine(_directory, "SynthRidersUC");
            string songsDirectory = Path.Combine(synthRoot, "CustomSongs");
            Directory.CreateDirectory(songsDirectory);
            string sourcePath = Path.Combine(_directory, "source.synth");
            File.WriteAllBytes(sourcePath, new byte[] { 1, 2, 3 });

            string originalOverride = FileUtils.OverrideSynthCustomContentDir;
            try
            {
                FileUtils.OverrideSynthCustomContentDir = synthRoot;
                var manager = new CustomFileManager(_logger);
                string finalPath = manager.MoveCustomSong(sourcePath, null, "renamed.synth");

                Assert.Equal(Path.Combine(songsDirectory, "renamed.synth"), finalPath);
                Assert.True(File.Exists(finalPath));
                Assert.False(File.Exists(sourcePath));
            }
            finally
            {
                FileUtils.OverrideSynthCustomContentDir = originalOverride;
            }
        }

        [Fact]
        public async Task UpdateSynthDBTimestamps_AppliesArchiveTimestampToFileAndDatabase()
        {
            string synthRoot = Path.Combine(_directory, "SynthRidersUC");
            string songsDirectory = Path.Combine(synthRoot, "CustomSongs");
            Directory.CreateDirectory(songsDirectory);

            string mapPath = Path.Combine(songsDirectory, "song.synth");
            var archiveTime = new DateTimeOffset(2024, 5, 6, 7, 8, 8, TimeSpan.Zero);
            using (var archive = ZipFile.Open(mapPath, ZipArchiveMode.Create))
            {
                var metadataEntry = archive.CreateEntry("synthriderz.meta.json");
                using (var writer = new StreamWriter(metadataEntry.Open()))
                {
                    writer.Write("{\"id\":42,\"hash\":\"hash-42\",\"uploaded_at\":\"2024-05-06T07:08:08Z\"}");
                }

                var beatmapEntry = archive.CreateEntry("beatmap.meta.json");
                beatmapEntry.LastWriteTime = archiveTime;
                using (var writer = new StreamWriter(beatmapEntry.Open()))
                {
                    writer.Write("{}");
                }
            }

            string databasePath = Path.Combine(synthRoot, "SynthDB");
            using (var connection = new SQLiteConnection(databasePath))
            {
                connection.Execute(
                    "CREATE TABLE TracksCache (leaderboard_hash TEXT, file_name TEXT, date_created INTEGER)");
                connection.Execute(
                    "INSERT INTO TracksCache (leaderboard_hash, file_name, date_created) VALUES (?, ?, NULL)",
                    "hash-42",
                    "song.synth");
            }

            MapZMetadata? mapMetadata = null;
            string originalOverride = FileUtils.OverrideSynthCustomContentDir;
            try
            {
                FileUtils.OverrideSynthCustomContentDir = synthRoot;

                var manager = new CustomFileManager(_logger);
                mapMetadata = new MapZMetadata(42, "hash-42", mapPath);
                manager.db.TryAddMap(mapMetadata, _logger);
                await manager.UpdateSynthDBTimestamps(
                    apiMaps: null,
                    scanUnindexed: true,
                    filePathsToUpdate: new[] { mapPath });
            }
            finally
            {
                FileUtils.OverrideSynthCustomContentDir = originalOverride;
            }

            Assert.Equal(archiveTime.UtcDateTime, File.GetLastWriteTimeUtc(mapPath), TimeSpan.FromSeconds(2));
            Assert.NotNull(mapMetadata!.Timestamp);
            Assert.Equal(TimestampStates.Applied, mapMetadata.Timestamp!.State);
            Assert.Equal(archiveTime.UtcDateTime, mapMetadata.Timestamp.DesiredTimestampUtc);
            Assert.Equal(archiveTime.UtcDateTime, mapMetadata.Timestamp.SynthDbTimestampUtc);
            Assert.NotNull(mapMetadata.Timestamp.LastTimestampCheckUtc);

            using var verification = new SQLiteConnection(databasePath);
            int dateCreated = verification.ExecuteScalar<int>(
                "SELECT date_created FROM TracksCache WHERE leaderboard_hash = ?",
                "hash-42");
            Assert.Equal((int)(archiveTime.UtcDateTime - DateTime.UnixEpoch).TotalSeconds, dateCreated);

            string backupPath = databasePath + ".srm.bak";
            Assert.True(File.Exists(backupPath));
            using var backup = new SQLiteConnection(backupPath);
            Assert.Equal(1, backup.ExecuteScalar<int>(
                "SELECT date_created IS NULL FROM TracksCache WHERE leaderboard_hash = ?",
                "hash-42"));
        }

        [Fact]
        public async Task UpdateSynthDBTimestamps_ArchivedDraftIgnoresStaleApiState()
        {
            string synthRoot = Path.Combine(_directory, "SynthRidersUC");
            string draftsDirectory = Path.Combine(synthRoot, "CustomSongs", ArchiveFolders.OldDrafts);
            Directory.CreateDirectory(draftsDirectory);

            string mapPath = Path.Combine(draftsDirectory, "DRAFT-42-v1-song.synth");
            var trackDataTime = new DateTimeOffset(2023, 1, 2, 3, 4, 6, TimeSpan.Zero);
            using (var archive = ZipFile.Open(mapPath, ZipArchiveMode.Create))
            {
                var metadataEntry = archive.CreateEntry("synthriderz.meta.json");
                using (var writer = new StreamWriter(metadataEntry.Open()))
                {
                    writer.Write("{\"id\":42,\"hash\":\"hash-42-v1\"}");
                }

                var trackEntry = archive.CreateEntry("track.data.json");
                trackEntry.LastWriteTime = trackDataTime;
                using var trackWriter = new StreamWriter(trackEntry.Open());
                trackWriter.Write("{}");
            }

            string databasePath = Path.Combine(synthRoot, "SynthDB");
            using (var connection = new SQLiteConnection(databasePath))
            {
                connection.Execute(
                    "CREATE TABLE TracksCache (leaderboard_hash TEXT, file_name TEXT, date_created INTEGER)");
                connection.Execute(
                    "INSERT INTO TracksCache (leaderboard_hash, file_name, date_created) VALUES (?, ?, NULL)",
                    "hash-42-v1",
                    "DRAFT-42-v1-song.synth");
            }

            MapZMetadata? mapMetadata = null;
            string originalOverride = FileUtils.OverrideSynthCustomContentDir;
            try
            {
                FileUtils.OverrideSynthCustomContentDir = synthRoot;
                var manager = new CustomFileManager(_logger);
                mapMetadata = new MapZMetadata(42, "hash-42-v1", mapPath)
                {
                    Timestamp = new TimestampState
                    {
                        SitePublishedAtUtc = new DateTime(2026, 6, 19, 9, 36, 16, DateTimeKind.Utc),
                        DesiredTimestampUtc = new DateTime(2026, 6, 19, 9, 36, 16, DateTimeKind.Utc),
                        DesiredTimestampSource = TimestampSources.SitePublishedAt,
                    },
                };
                manager.db.TryAddMap(mapMetadata, _logger);

                await manager.UpdateSynthDBTimestamps(
                    apiMaps: null,
                    scanUnindexed: true,
                    filePathsToUpdate: new[] { mapPath });
            }
            finally
            {
                FileUtils.OverrideSynthCustomContentDir = originalOverride;
            }

            Assert.Equal(trackDataTime.UtcDateTime, File.GetLastWriteTimeUtc(mapPath), TimeSpan.FromSeconds(2));
            Assert.Equal(
                trackDataTime.UtcDateTime,
                mapMetadata.Timestamp!.DesiredTimestampUtc);
            Assert.Equal(
                TimestampSources.ArchiveTrackDataMtime,
                mapMetadata.Timestamp.DesiredTimestampSource);
        }

        [Fact]
        public async Task UpdateSynthDBTimestamps_SkipsFilesystemWhenTheRootDoesNotSupportIt()
        {
            string synthRoot = Path.Combine(_directory, "SynthRidersUC");
            string songsDirectory = Path.Combine(synthRoot, "CustomSongs");
            Directory.CreateDirectory(songsDirectory);

            string mapPath = Path.Combine(songsDirectory, "song.synth");
            var archiveTime = new DateTimeOffset(2024, 5, 6, 7, 8, 8, TimeSpan.Zero);
            using (var archive = ZipFile.Open(mapPath, ZipArchiveMode.Create))
            {
                var metadataEntry = archive.CreateEntry("synthriderz.meta.json");
                using (var writer = new StreamWriter(metadataEntry.Open()))
                {
                    writer.Write("{\"id\":42,\"hash\":\"hash-42\",\"uploaded_at\":\"2024-05-06T07:08:08Z\"}");
                }

                var beatmapEntry = archive.CreateEntry("beatmap.meta.json");
                beatmapEntry.LastWriteTime = archiveTime;
                using (var writer = new StreamWriter(beatmapEntry.Open()))
                {
                    writer.Write("{}");
                }
            }

            var originalTime = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(mapPath, originalTime);
            string databasePath = Path.Combine(synthRoot, "SynthDB");
            using (var connection = new SQLiteConnection(databasePath))
            {
                connection.Execute(
                    "CREATE TABLE TracksCache (leaderboard_hash TEXT, file_name TEXT, date_created INTEGER)");
                connection.Execute(
                    "INSERT INTO TracksCache (leaderboard_hash, file_name, date_created) VALUES (?, ?, NULL)",
                    "hash-42",
                    "song.synth");
            }

            string originalOverride = FileUtils.OverrideSynthCustomContentDir;
            MapZMetadata? mapMetadata = null;
            try
            {
                FileUtils.OverrideSynthCustomContentDir = synthRoot;
                var manager = new CustomFileManager(_logger);
                manager.db.ContentRoot = new ContentRootState
                {
                    RootPath = synthRoot,
                    TimestampCapability = TimestampCapabilities.Unsupported,
                };
                mapMetadata = new MapZMetadata(42, "hash-42", mapPath);
                manager.db.TryAddMap(mapMetadata, _logger);

                await manager.UpdateSynthDBTimestamps(
                    apiMaps: null,
                    scanUnindexed: true,
                    filePathsToUpdate: new[] { mapPath });
            }
            finally
            {
                FileUtils.OverrideSynthCustomContentDir = originalOverride;
            }

            Assert.Equal(originalTime, File.GetLastWriteTimeUtc(mapPath));
            Assert.NotNull(mapMetadata!.Timestamp);
            Assert.Equal(TimestampStates.SynthDbOnly, mapMetadata.Timestamp!.State);
            using var verification = new SQLiteConnection(databasePath);
            Assert.Equal(
                (int)(archiveTime.UtcDateTime - DateTime.UnixEpoch).TotalSeconds,
                verification.ExecuteScalar<int>(
                    "SELECT date_created FROM TracksCache WHERE leaderboard_hash = ?",
                    "hash-42"));
        }

        [Fact]
        public async Task UpdateSynthDBTimestamps_RollsBackWhenTheDatabaseRejectsTheUpdate()
        {
            var (synthRoot, mapPath) = CreateSynthMap();
            string databasePath = Path.Combine(synthRoot, "SynthDB");
            using (var connection = new SQLiteConnection(databasePath))
            {
                connection.Execute(
                    "CREATE TABLE TracksCache (leaderboard_hash TEXT, file_name TEXT, date_created INTEGER)");
                connection.Execute(
                    "INSERT INTO TracksCache (leaderboard_hash, file_name, date_created) VALUES (?, ?, NULL)",
                    "hash-42",
                    "song.synth");
                connection.Execute(
                    "CREATE TRIGGER reject_timestamp_update BEFORE UPDATE ON TracksCache " +
                    "BEGIN SELECT RAISE(ABORT, 'forced failure'); END;");
            }

            string originalOverride = FileUtils.OverrideSynthCustomContentDir;
            try
            {
                FileUtils.OverrideSynthCustomContentDir = synthRoot;
                var manager = new CustomFileManager(_logger);
                manager.db.TryAddMap(new MapZMetadata(42, "hash-42", mapPath), _logger);

                await manager.UpdateSynthDBTimestamps(
                    apiMaps: null,
                    scanUnindexed: false,
                    filePathsToUpdate: new[] { mapPath });
            }
            finally
            {
                FileUtils.OverrideSynthCustomContentDir = originalOverride;
            }

            using var verification = new SQLiteConnection(databasePath);
            Assert.Equal(1, verification.ExecuteScalar<int>(
                "SELECT date_created IS NULL FROM TracksCache WHERE leaderboard_hash = ?",
                "hash-42"));
            Assert.Contains(_logger.ErrorMessages, message =>
                message.Contains("Failed to update SynthDB timestamps"));
        }

        [Fact]
        public async Task UpdateSynthDBTimestamps_CancelledBeforeStartDoesNotWrite()
        {
            var (synthRoot, mapPath) = CreateSynthMap();
            string databasePath = Path.Combine(synthRoot, "SynthDB");
            using (var connection = new SQLiteConnection(databasePath))
            {
                connection.Execute(
                    "CREATE TABLE TracksCache (leaderboard_hash TEXT, file_name TEXT, date_created INTEGER)");
                connection.Execute(
                    "INSERT INTO TracksCache (leaderboard_hash, file_name, date_created) VALUES (?, ?, NULL)",
                    "hash-42",
                    "song.synth");
            }

            var originalTime = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(mapPath, originalTime);
            string originalOverride = FileUtils.OverrideSynthCustomContentDir;
            try
            {
                FileUtils.OverrideSynthCustomContentDir = synthRoot;
                var manager = new CustomFileManager(_logger);
                manager.db.TryAddMap(new MapZMetadata(42, "hash-42", mapPath), _logger);
                using var cancellation = new CancellationTokenSource();
                cancellation.Cancel();

                await manager.UpdateSynthDBTimestamps(
                    apiMaps: null,
                    scanUnindexed: true,
                    filePathsToUpdate: new[] { mapPath },
                    cancellationToken: cancellation.Token);
            }
            finally
            {
                FileUtils.OverrideSynthCustomContentDir = originalOverride;
            }

            Assert.Equal(originalTime, File.GetLastWriteTimeUtc(mapPath));
            using var verification = new SQLiteConnection(databasePath);
            Assert.Equal(1, verification.ExecuteScalar<int>(
                "SELECT date_created IS NULL FROM TracksCache WHERE leaderboard_hash = ?",
                "hash-42"));
            Assert.Contains(_logger.DebugMessages, message => message.Contains("cancelled"));
        }

        [Fact]
        public async Task UpdateSynthDBTimestamps_FallsBackToFileNameWhenHashIsMissing()
        {
            var (synthRoot, mapPath) = CreateSynthMap();
            string databasePath = Path.Combine(synthRoot, "SynthDB");
            using (var connection = new SQLiteConnection(databasePath))
            {
                connection.Execute(
                    "CREATE TABLE TracksCache (leaderboard_hash TEXT, file_name TEXT, date_created INTEGER)");
                connection.Execute(
                    "INSERT INTO TracksCache (leaderboard_hash, file_name, date_created) VALUES (?, ?, NULL)",
                    "old-hash",
                    "song.synth");
            }

            MapZMetadata? mapMetadata = null;
            string originalOverride = FileUtils.OverrideSynthCustomContentDir;
            try
            {
                FileUtils.OverrideSynthCustomContentDir = synthRoot;
                var manager = new CustomFileManager(_logger);
                mapMetadata = new MapZMetadata(42, "missing-hash", mapPath);
                manager.db.TryAddMap(mapMetadata, _logger);

                await manager.UpdateSynthDBTimestamps(
                    apiMaps: null,
                    scanUnindexed: false,
                    filePathsToUpdate: new[] { mapPath });
            }
            finally
            {
                FileUtils.OverrideSynthCustomContentDir = originalOverride;
            }

            Assert.NotNull(mapMetadata!.Timestamp);
            Assert.Equal("song.synth", mapMetadata.Timestamp!.SynthDbKey);
            Assert.Equal("TracksCache", mapMetadata.Timestamp.SynthDbTable);
            using var verification = new SQLiteConnection(databasePath);
            Assert.Equal(
                (int)(mapMetadata.Timestamp.SynthDbTimestampUtc!.Value - DateTime.UnixEpoch).TotalSeconds,
                verification.ExecuteScalar<int>(
                    "SELECT date_created FROM TracksCache WHERE file_name = 'song.synth'"));
        }

        [Fact]
        public async Task UpdateSynthDBTimestamps_LeavesSynthDbStateEmptyWhenNoRowMatches()
        {
            var (synthRoot, mapPath) = CreateSynthMap();
            string databasePath = Path.Combine(synthRoot, "SynthDB");
            using (var connection = new SQLiteConnection(databasePath))
            {
                connection.Execute(
                    "CREATE TABLE TracksCache (leaderboard_hash TEXT, file_name TEXT, date_created INTEGER)");
            }

            MapZMetadata? mapMetadata = null;
            string originalOverride = FileUtils.OverrideSynthCustomContentDir;
            try
            {
                FileUtils.OverrideSynthCustomContentDir = synthRoot;
                var manager = new CustomFileManager(_logger);
                mapMetadata = new MapZMetadata(42, "missing-hash", mapPath);
                manager.db.TryAddMap(mapMetadata, _logger);

                await manager.UpdateSynthDBTimestamps(
                    apiMaps: null,
                    scanUnindexed: false,
                    filePathsToUpdate: new[] { mapPath });
            }
            finally
            {
                FileUtils.OverrideSynthCustomContentDir = originalOverride;
            }

            Assert.NotNull(mapMetadata!.Timestamp);
            Assert.Null(mapMetadata.Timestamp!.SynthDbTimestampUtc);
            Assert.Null(mapMetadata.Timestamp.SynthDbTable);
            Assert.Null(mapMetadata.Timestamp.SynthDbColumn);
            Assert.Null(mapMetadata.Timestamp.SynthDbKey);
        }


        [Fact]
        public async Task ApplyLocalMappings_UpdatesNestedSubdirectory()
        {
            string synthRoot = Path.Combine(_directory, "SynthRidersUC");
            string nestedDirectory = Path.Combine(synthRoot, "CustomSongs", "Artist");
            Directory.CreateDirectory(nestedDirectory);
            string mapPath = Path.Combine(nestedDirectory, "nested.synth");
            var archiveTime = new DateTimeOffset(2024, 5, 6, 7, 8, 8, TimeSpan.Zero);
            using (var archive = ZipFile.Open(mapPath, ZipArchiveMode.Create))
            {
                var metadataEntry = archive.CreateEntry("synthriderz.meta.json");
                using (var writer = new StreamWriter(metadataEntry.Open()))
                {
                    writer.Write("{\"id\":42,\"hash\":\"hash-42\",\"uploaded_at\":\"2024-05-06T07:08:08Z\"}");
                }
            }

            File.SetLastWriteTimeUtc(mapPath, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            string originalOverride = FileUtils.OverrideSynthCustomContentDir;
            try
            {
                FileUtils.OverrideSynthCustomContentDir = synthRoot;
                var manager = new CustomFileManager(_logger);

                await manager.ApplyLocalMappings(new LocalMapTimestampMappings());
            }
            finally
            {
                FileUtils.OverrideSynthCustomContentDir = originalOverride;
            }

            Assert.Equal(archiveTime.UtcDateTime, File.GetLastWriteTimeUtc(mapPath), TimeSpan.FromSeconds(2));
        }

        [Fact]
        public async Task ApplyLocalMappings_UsesCachedApiMetadataWithoutMappingFile()
        {
            string synthRoot = Path.Combine(_directory, "SynthRidersUC");
            string songsDirectory = Path.Combine(synthRoot, "CustomSongs");
            Directory.CreateDirectory(songsDirectory);
            string mapPath = Path.Combine(songsDirectory, "api-cache.synth");
            using (var archive = ZipFile.Open(mapPath, ZipArchiveMode.Create))
            {
                var metadataEntry = archive.CreateEntry("synthriderz.meta.json");
                using var writer = new StreamWriter(metadataEntry.Open());
                writer.Write("{\"id\":42,\"hash\":\"hash-42\"}");
            }

            var publishedAt = new DateTime(2022, 3, 4, 5, 6, 7, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(mapPath, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            string originalOverride = FileUtils.OverrideSynthCustomContentDir;
            try
            {
                FileUtils.OverrideSynthCustomContentDir = synthRoot;
                var manager = new CustomFileManager(_logger);
                manager.CacheApiMapMetadata(new[]
                {
                    new MapItem
                    {
                        id = 42,
                        hash = "hash-42",
                        published_at = publishedAt.ToString("O"),
                    }
                });

                Assert.NotNull(
                    manager.db.GetContentMetadata(DownloadPolicy.FormatContentKey(ContentType.Map, 42)));
                await manager.ApplyLocalMappings(new LocalMapTimestampMappings());
            }
            finally
            {
                FileUtils.OverrideSynthCustomContentDir = originalOverride;
            }

            Assert.Equal(publishedAt, File.GetLastWriteTimeUtc(mapPath), TimeSpan.FromSeconds(2));
        }

        [Fact]
        public async Task ApplyLocalMappings_UsesCachedApiTimestampWhenArchiveHasNoTimestamp()
        {
            string synthRoot = Path.Combine(_directory, "SynthRidersUC");
            string songsDirectory = Path.Combine(synthRoot, "CustomSongs");
            Directory.CreateDirectory(songsDirectory);
            string mapPath = Path.Combine(songsDirectory, "api-time.synth");
            using (var archive = ZipFile.Open(mapPath, ZipArchiveMode.Create))
            {
                var metadataEntry = archive.CreateEntry("synthriderz.meta.json");
                using var writer = new StreamWriter(metadataEntry.Open());
                writer.Write("{\"id\":42,\"hash\":\"hash-42\"}");
            }

            var publishedAt = new DateTime(2023, 4, 5, 6, 7, 8, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(mapPath, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            string originalOverride = FileUtils.OverrideSynthCustomContentDir;
            try
            {
                FileUtils.OverrideSynthCustomContentDir = synthRoot;
                var manager = new CustomFileManager(_logger);
                manager.db.RecordContentMetadata(new ContentMetadataSnapshot
                {
                    ContentKey = DownloadPolicy.FormatContentKey(ContentType.Map, 42),
                    ContentType = ContentType.Map,
                    SiteId = 42,
                    PublishedAtUtc = publishedAt,
                    FetchedAtUtc = DateTime.UtcNow,
                });

                await manager.ApplyLocalMappings(new LocalMapTimestampMappings());
            }
            finally
            {
                FileUtils.OverrideSynthCustomContentDir = originalOverride;
            }

            Assert.Equal(publishedAt, File.GetLastWriteTimeUtc(mapPath), TimeSpan.FromSeconds(2));
        }

        [Fact]
        public async Task ApplyLocalMappings_PrefersOlderCdnTimestampOverArchive()
        {
            string synthRoot = Path.Combine(_directory, "SynthRidersUC");
            string songsDirectory = Path.Combine(synthRoot, "CustomSongs");
            Directory.CreateDirectory(songsDirectory);
            string mapPath = Path.Combine(songsDirectory, "cdn-vs-archive.synth");
            using (var archive = ZipFile.Open(mapPath, ZipArchiveMode.Create))
            {
                var metadataEntry = archive.CreateEntry("synthriderz.meta.json");
                using var writer = new StreamWriter(metadataEntry.Open());
                writer.Write("{\"id\":42,\"hash\":\"hash-42\",\"uploaded_at\":\"2024-05-06T07:08:08Z\"}");
            }

            var cdnTimestamp = new DateTime(2024, 4, 1, 0, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(mapPath, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            string originalOverride = FileUtils.OverrideSynthCustomContentDir;
            try
            {
                FileUtils.OverrideSynthCustomContentDir = synthRoot;
                var manager = new CustomFileManager(_logger);
                manager.db.RecordContentMetadata(new ContentMetadataSnapshot
                {
                    ContentKey = DownloadPolicy.FormatContentKey(ContentType.Map, 42),
                    ContentType = ContentType.Map,
                    SiteId = 42,
                    CdnLastModifiedUtc = cdnTimestamp,
                    FetchedAtUtc = DateTime.UtcNow,
                });

                await manager.ApplyLocalMappings(new LocalMapTimestampMappings());
            }
            finally
            {
                FileUtils.OverrideSynthCustomContentDir = originalOverride;
            }

            Assert.Equal(cdnTimestamp, File.GetLastWriteTimeUtc(mapPath), TimeSpan.FromSeconds(2));
        }

        [Fact]
        public async Task RefreshLocalDatabase_IndexesNestedActiveMap()
        {
            string synthRoot = Path.Combine(_directory, "SynthRidersUC");
            string nestedDirectory = Path.Combine(synthRoot, "CustomSongs", "Artist");
            Directory.CreateDirectory(nestedDirectory);
            string mapPath = Path.Combine(nestedDirectory, "nested.synth");
            using (var archive = ZipFile.Open(mapPath, ZipArchiveMode.Create))
            {
                var metadataEntry = archive.CreateEntry("synthriderz.meta.json");
                using var writer = new StreamWriter(metadataEntry.Open());
                writer.Write("{\"id\":42,\"hash\":\"hash-42\"}");
            }

            string originalOverride = FileUtils.OverrideSynthCustomContentDir;
            try
            {
                FileUtils.OverrideSynthCustomContentDir = synthRoot;
                var manager = new CustomFileManager(_logger);

                await manager.Initialize();

                Assert.NotNull(manager.db.GetFromPath(mapPath));
            }
            finally
            {
                FileUtils.OverrideSynthCustomContentDir = originalOverride;
            }
        }

        private (string SynthRoot, string MapPath) CreateSynthMap()
        {
            string synthRoot = Path.Combine(_directory, "SynthRidersUC");
            string songsDirectory = Path.Combine(synthRoot, "CustomSongs");
            Directory.CreateDirectory(songsDirectory);

            string mapPath = Path.Combine(songsDirectory, "song.synth");
            using (var archive = ZipFile.Open(mapPath, ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry("synthriderz.meta.json");
                using var writer = new StreamWriter(entry.Open());
                writer.Write("{\"id\":42,\"hash\":\"hash-42\",\"uploaded_at\":\"2024-05-06T07:08:08Z\"}");
            }

            File.SetLastWriteTimeUtc(mapPath, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            return (synthRoot, mapPath);
        }

        private async Task ApplyMappingAsync(string synthRoot, string mapPath, string mappingJson)
        {
            File.WriteAllText(Path.Combine(_directory, "sr_timestamp_mapping.json"), mappingJson);

            string originalDirectory = Directory.GetCurrentDirectory();
            string originalOverride = FileUtils.OverrideSynthCustomContentDir;
            try
            {
                Directory.SetCurrentDirectory(_directory);
                FileUtils.OverrideSynthCustomContentDir = synthRoot;

                var manager = new CustomFileManager(_logger);
                manager.db.TryAddMap(new MapZMetadata(42, "hash-42", mapPath), _logger);
                var mappings = await manager.GetLocalTimestampMappings();
                await manager.ApplyLocalMappings(mappings);
            }
            finally
            {
                Directory.SetCurrentDirectory(originalDirectory);
                FileUtils.OverrideSynthCustomContentDir = originalOverride;
            }
        }

        private static void AssertTimestamp(string mapPath)
        {
            Assert.Equal(
                DateTime.UnixEpoch.AddSeconds(1714979289),
                File.GetLastWriteTimeUtc(mapPath),
                TimeSpan.FromSeconds(1));
        }
    }
}
