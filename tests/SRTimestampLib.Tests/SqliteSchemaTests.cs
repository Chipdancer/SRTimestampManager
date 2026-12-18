using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using SQLite;
using SRTimestampLib.Models;
using Xunit;

namespace SRTimestampLib.Tests
{
    [Collection("FileUtils")]
    public sealed class SqliteSchemaTests : IDisposable
    {
        private readonly string _directory;
        private readonly string _contentRoot;
        private readonly string _libraryPath;
        private readonly string _cachePath;
        private readonly string _originalContentDirectory = FileUtils.OverrideSynthCustomContentDir;
        private readonly TestLogger _logger = new();

        public SqliteSchemaTests()
        {
            _directory = Path.Combine(Path.GetTempPath(), "srtimestamp-schema-" + Guid.NewGuid().ToString("N"));
            _contentRoot = Path.Combine(_directory, "SynthRidersUC");
            Directory.CreateDirectory(Path.Combine(_contentRoot, "CustomSongs"));
            FileUtils.OverrideSynthCustomContentDir = _contentRoot;
            _libraryPath = Path.Combine(_directory, "library.sqlite");
            _cachePath = Path.Combine(_directory, "api-cache.sqlite");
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
        public async Task LibraryDatabase_HasNormalizedTablesColumnsAndIndexes()
        {
            var database = new LocalDatabase(_logger, _libraryPath, _cachePath);
            string mapPath = Path.Combine(_contentRoot, "CustomSongs", "77-song.synth");
            DateTime desired = new(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            database.TryAddMap(
                new MapZMetadata(77, "hash-77", mapPath)
                {
                    Timestamp = new TimestampState
                    {
                        State = TimestampStates.Pending,
                        DesiredTimestampUtc = desired,
                    },
                },
                _logger);
            database.SetApiMapStatus(mapPath, published: true, beatSaberConvert: true, automapper: false);
            database.ContentRoot = new ContentRootState
            {
                RootPath = _contentRoot,
                Layout = "modern",
                TimestampCapability = TimestampCapabilities.Supported,
                SqliteJournalMode = "delete",
            };
            database.RecordContentFile(new ContentFileRecord
            {
                ContentKey = "stage:5",
                VoteIdentityId = "vote-stage-5",
                FileRole = "stage",
                ContentType = ContentType.Stage,
                ContentId = 5,
                FilePath = Path.Combine(_contentRoot, "CustomStages", "stage5.stage"),
                Sha256 = "sha-stage-5",
                Length = 123,
                Status = "installed",
                IsPrimary = true,
                FirstSeenAtUtc = desired,
                LastSeenAtUtc = desired,
            });

            Assert.True(await database.Save(), string.Join("; ", _logger.ErrorMessages));

            using var connection = new SQLiteConnection(_libraryPath);
            HashSet<string> tables = ReadNames(connection, "table");
            Assert.Contains("schema_info", tables);
            Assert.Contains("maps", tables);
            Assert.Contains("content_files", tables);
            Assert.Contains("content_roots", tables);
            Assert.DoesNotContain("state", tables);

            HashSet<string> mapColumns = ReadColumnNames(connection, "maps");
            Assert.Contains("file_path", mapColumns);
            Assert.Contains("content_key", mapColumns);
            Assert.Contains("site_id", mapColumns);
            Assert.Contains("timestamp_state", mapColumns);
            Assert.Contains("desired_timestamp_utc", mapColumns);

            HashSet<string> indexes = ReadNames(connection, "index");
            Assert.Contains("idx_maps_site_id", indexes);
            Assert.Contains("idx_maps_hash", indexes);
            Assert.Contains("idx_maps_content_key", indexes);
            Assert.Contains("idx_content_files_content_key", indexes);
            Assert.Contains("idx_content_files_vote_identity", indexes);
            Assert.Contains("idx_content_files_content_id", indexes);

            Assert.Equal(
                "map:77",
                connection.ExecuteScalar<string>(
                    "SELECT content_key FROM maps WHERE site_id = 77"));
            Assert.Equal(
                "pending",
                connection.ExecuteScalar<string>(
                    "SELECT timestamp_state FROM maps WHERE site_id = 77"));
            Assert.Equal(
                "stage:5",
                connection.ExecuteScalar<string>(
                    "SELECT content_key FROM content_files WHERE content_id = 5"));
            Assert.Equal(
                _contentRoot,
                connection.ExecuteScalar<string>(
                    "SELECT root_path FROM content_roots WHERE root_id = 1"));
        }

        [Fact]
        public async Task LegacySqliteStateRow_MigratesToNormalizedTables()
        {
            string mapPath = Path.Combine(_contentRoot, "CustomSongs", "77-song.synth");
            string json = JsonConvert.SerializeObject(new
            {
                localMapMetadata = new[] { new MapZMetadata(77, "hash-77", mapPath) },
                contentFiles = Array.Empty<ContentFileRecord>(),
                ContentRoot = new ContentRootState
                {
                    RootPath = _contentRoot,
                    Layout = "modern",
                },
                SchemaVersion = 2,
            });
            Assert.True(SqliteStateFile.Write(json, _libraryPath, _logger));

            var database = new LocalDatabase(_logger, _libraryPath, _cachePath);
            Assert.True(await database.LoadExisting());

            using var connection = new SQLiteConnection(_libraryPath);
            Assert.Equal(
                1,
                connection.ExecuteScalar<int>("SELECT COUNT(*) FROM maps WHERE site_id = 77"));
            Assert.Equal(
                0,
                connection.ExecuteScalar<int>(
                    "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='state'"));
            Assert.Equal(StateSchema.CurrentVersion, database.SchemaVersion);
        }

        [Fact]
        public async Task LegacySqliteApiCacheRow_MigratesToNormalizedTables()
        {
            string json = JsonConvert.SerializeObject(new
            {
                confirmedMissingApiMapIds = new[] { 9 },
                confirmedAvailableApiMapIds = new[] { 8 },
                songMarkersByFileName = new Dictionary<string, List<string>>
                {
                    ["77-song.synth"] = new() { "REMOVED" },
                },
                LastFetchTimestampSec = 1234L,
                SchemaVersion = 2,
            });
            Assert.True(SqliteStateFile.Write(json, _cachePath, _logger));

            var cache = new ApiCache(_logger, _cachePath);
            Assert.True(await cache.LoadExisting());

            using var connection = new SQLiteConnection(_cachePath);
            Assert.Equal(
                1,
                connection.ExecuteScalar<int>(
                    "SELECT COUNT(*) FROM api_map_availability " +
                    "WHERE site_id = 9 AND availability = 'missing'"));
            Assert.Equal(
                0,
                connection.ExecuteScalar<int>(
                    "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='state'"));
            Assert.Equal(StateSchema.CurrentVersion, cache.SchemaVersion);
        }

        [Fact]
        public async Task ApiCache_HasNormalizedTablesColumnsAndIndexes()
        {
            var database = new LocalDatabase(_logger, _libraryPath, _cachePath);
            DateTime observed = new(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            database.SetApiMapAvailability(9, isAvailable: true);
            database.SetApiMapAvailability(10, isAvailable: false);
            database.SetSongMarkersForFileName("77-song.synth", new[] { "REMOVED", "AUTOMAPPER" });
            database.RecordVoteObservation(
                new ContentItem
                {
                    id = 77,
                    version = 3,
                    hash = "hash-77",
                    updated_at = "2025-01-01T00:00:00Z",
                    upvote_count = 11,
                    downvote_count = 2,
                    vote_diff = 9,
                    download_count = 44,
                    rating = "4.5",
                },
                ContentType.Map,
                observed);
            database.RecordMapperObservation(
                new MapperItem
                {
                    id = 8,
                    beatmap_count = 12,
                    play_count = 34,
                    user = new User { id = 9, username = "mapper" },
                },
                observed);
            database.MarkContentRemoved(ContentType.Map, 11, observed);
            database.SetLastDownloadedTime(observed);

            Assert.True(await database.Save(), string.Join("; ", _logger.ErrorMessages));

            using var connection = new SQLiteConnection(_cachePath);
            HashSet<string> tables = ReadNames(connection, "table");
            Assert.Contains("schema_info", tables);
            Assert.Contains("api_map_availability", tables);
            Assert.Contains("song_markers", tables);
            Assert.Contains("vote_identities", tables);
            Assert.Contains("vote_history", tables);
            Assert.Contains("mapper_snapshots", tables);
            Assert.Contains("content_tombstones", tables);
            Assert.Contains("settings", tables);
            Assert.DoesNotContain("state", tables);

            HashSet<string> indexes = ReadNames(connection, "index");
            Assert.Contains("idx_vote_identities_content_key", indexes);
            Assert.Contains("idx_vote_history_content_key", indexes);
            Assert.Contains("idx_mapper_snapshots_username", indexes);
            Assert.Contains("idx_mapper_snapshots_last_observed", indexes);
            Assert.Contains("idx_content_tombstones_content_key", indexes);

            Assert.Equal(
                1,
                connection.ExecuteScalar<int>(
                    "SELECT COUNT(*) FROM api_map_availability " +
                    "WHERE site_id = 9 AND availability = 'available'"));
            Assert.Equal(
                1,
                connection.ExecuteScalar<int>(
                    "SELECT COUNT(*) FROM api_map_availability " +
                    "WHERE site_id = 10 AND availability = 'missing'"));
            Assert.Equal(
                "AUTOMAPPER",
                connection.ExecuteScalar<string>(
                    "SELECT marker FROM song_markers " +
                    "WHERE file_name = '77-song.synth' AND position = 1"));
            Assert.Equal(
                1,
                connection.ExecuteScalar<int>("SELECT COUNT(*) FROM vote_identities"));
            Assert.Equal(
                1,
                connection.ExecuteScalar<int>("SELECT COUNT(*) FROM vote_history"));
            Assert.Equal(
                1,
                connection.ExecuteScalar<int>("SELECT COUNT(*) FROM mapper_snapshots"));
            Assert.Equal(
                "map:11",
                connection.ExecuteScalar<string>(
                    "SELECT content_key FROM content_tombstones WHERE content_id = 11"));
            Assert.Equal(
                new DateTimeOffset(observed).ToUnixTimeSeconds().ToString(),
                connection.ExecuteScalar<string>(
                    "SELECT value FROM settings WHERE key = 'last_fetch_timestamp_sec'"));
        }

        private static HashSet<string> ReadNames(SQLiteConnection connection, string type) =>
            connection.Query<NameRow>(
                    "SELECT name FROM sqlite_master WHERE type = ?",
                    type)
                .Select(row => row.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

        private static HashSet<string> ReadColumnNames(SQLiteConnection connection, string table) =>
            connection.Query<NameRow>($"PRAGMA table_info({table})")
                .Select(row => row.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

        private sealed class NameRow
        {
            public string Name { get; set; } = "";
        }
    }
}
