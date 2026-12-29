using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using SQLite;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;
using Xunit;

namespace SynthRiderzManager.Tests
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
                new MapMetadata(77, "hash-77", mapPath)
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

            HashSet<string> contentColumns = ReadColumnNames(connection, "content_files");
            Assert.Contains("sha256", contentColumns);
            Assert.Contains("md5", contentColumns);
            Assert.Contains("last_write_time_utc_ticks", contentColumns);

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

        [Fact]
        public async Task LibraryDatabase_MigratesVersion3SchemaInPlace()
        {
            using (var connection = new SQLiteConnection(_libraryPath))
            {
                connection.Execute(
                    "CREATE TABLE schema_info (id INTEGER PRIMARY KEY CHECK (id = 1), version INTEGER NOT NULL)");
                connection.Execute("INSERT INTO schema_info (id, version) VALUES (1, 3)");
                connection.Execute(
                    "CREATE TABLE content_roots (" +
                    "root_id INTEGER PRIMARY KEY CHECK (root_id = 1), " +
                    "root_path TEXT NOT NULL, " +
                    "layout TEXT NOT NULL, " +
                    "volume_id TEXT, " +
                    "filesystem_type TEXT, " +
                    "timestamp_capability TEXT NOT NULL, " +
                    "timestamp_probe_at_utc TEXT, " +
                    "timestamp_probe_result TEXT, " +
                    "sqlite_journal_mode TEXT NOT NULL, " +
                    "atomic_rename_supported INTEGER NOT NULL, " +
                    "atomic_rename_probe_at_utc TEXT)");
                connection.Execute(
                    "CREATE TABLE maps (" +
                    "file_path TEXT PRIMARY KEY COLLATE NOCASE, " +
                    "content_key TEXT NOT NULL, " +
                    "site_id INTEGER NOT NULL, " +
                    "hash TEXT NOT NULL, " +
                    "has_api_status INTEGER NOT NULL DEFAULT 0, " +
                    "published INTEGER NOT NULL DEFAULT 0, " +
                    "was_ever_published INTEGER NOT NULL DEFAULT 0, " +
                    "is_draft INTEGER NOT NULL DEFAULT 0, " +
                    "beat_saber_convert INTEGER NOT NULL DEFAULT 0, " +
                    "automapper INTEGER NOT NULL DEFAULT 0, " +
                    "archive_timestamp_file_length INTEGER NOT NULL DEFAULT 0, " +
                    "archive_timestamp_last_write_utc_ticks INTEGER NOT NULL DEFAULT 0, " +
                    "archive_timestamp_utc_ticks INTEGER NOT NULL DEFAULT 0, " +
                    "has_cached_archive_timestamp INTEGER NOT NULL DEFAULT 0, " +
                    "timestamp_json TEXT, " +
                    "timestamp_state TEXT, " +
                    "desired_timestamp_utc TEXT, " +
                    "filesystem_timestamp_utc TEXT, " +
                    "filesystem_timestamp_set_at_utc TEXT, " +
                    "synthdb_timestamp_utc TEXT, " +
                    "synthdb_timestamp_applied_at_utc TEXT, " +
                    "last_timestamp_check_utc TEXT)");
                connection.Execute(
                    "CREATE TABLE content_files (" +
                    "content_key TEXT NOT NULL, " +
                    "vote_identity_id TEXT NOT NULL DEFAULT '', " +
                    "file_role TEXT NOT NULL DEFAULT '', " +
                    "content_type TEXT NOT NULL, " +
                    "content_id INTEGER NOT NULL, " +
                    "file_path TEXT NOT NULL COLLATE NOCASE, " +
                    "sha256 TEXT NOT NULL DEFAULT '', " +
                    "length INTEGER NOT NULL DEFAULT 0, " +
                    "status TEXT NOT NULL DEFAULT 'installed', " +
                    "is_primary INTEGER NOT NULL DEFAULT 0, " +
                    "first_seen_at_utc TEXT NOT NULL, " +
                    "last_seen_at_utc TEXT NOT NULL, " +
                    "PRIMARY KEY(content_key, file_path))");
                connection.Execute(
                    "INSERT INTO maps (file_path, content_key, site_id, hash, published, was_ever_published, " +
                    "timestamp_json, timestamp_state, desired_timestamp_utc) " +
                    "VALUES (?, ?, ?, ?, 1, 1, ?, 'applied', ?)",
                    Path.Combine(_contentRoot, "CustomSongs", "77-song.synth"),
                    "map:77",
                    77,
                    "hash-77",
                    "{\"DesiredTimestampUtc\":\"2025-01-02T03:04:05Z\"," +
                    "\"DesiredTimestampSource\":\"site_published_at\"}",
                    "2025-01-02T03:04:05Z");
            }

            var database = new LocalDatabase(_logger, _libraryPath, _cachePath);
            Assert.True(await database.LoadExisting(loadApiCache: false));
            Assert.Equal(StateSchema.CurrentVersion, database.SchemaVersion);
            MapMetadata map = Assert.Single(database.GetLocalMapsByIdCopy(77));
            Assert.Equal(77, map.id);
            Assert.Equal(TimestampSources.SitePublishedAt, map.Timestamp!.DesiredTimestampSource);
            Assert.True(map.Published);
            Assert.True(map.WasEverPublished);

            Assert.True(await database.Save(force: true), string.Join("; ", _logger.ErrorMessages));
            using var verification = new SQLiteConnection(_libraryPath);
            Assert.Equal(
                StateSchema.CurrentVersion,
                verification.ExecuteScalar<int>("SELECT version FROM schema_info WHERE id = 1"));
            HashSet<string> mapColumns = ReadColumnNames(verification, "maps");
            Assert.Contains("version_number", mapColumns);
            Assert.Contains("archive_folder", mapColumns);
            Assert.Contains("is_archived", mapColumns);
            Assert.Contains("is_z_distributed", mapColumns);
            Assert.Contains("publication_status_unknown", mapColumns);
            Assert.Contains("timestamp_json", mapColumns);
            Assert.Contains("timestamp_json", ReadColumnNames(verification, "content_files"));
            Assert.Contains("synthdb_pending_updates", ReadNames(verification, "table"));
            Assert.Contains("content_type", ReadColumnNames(verification, "synthdb_pending_updates"));
            Assert.Equal(1, verification.ExecuteScalar<int>("SELECT COUNT(*) FROM maps WHERE site_id = 77"));
            Assert.True(File.Exists(_libraryPath + ".bak"));
        }

        [Fact]
        public async Task LibraryDatabase_PersistsPendingSynthDbUpdatesAcrossLoads()
        {
            string mapPath = Path.Combine(_contentRoot, "CustomSongs", "77-song.synth");
            var database = new LocalDatabase(_logger, _libraryPath, _cachePath);
            database.TryAddMap(new MapMetadata(77, "hash-77", mapPath), _logger);
            Assert.True(database.QueuePendingSynthDbUpdate(
                mapPath,
                77,
                "hash-77",
                needsInsert: true,
                needsMarker: false,
                needsTimestamp: false));
            Assert.True(database.QueuePendingSynthDbUpdate(
                mapPath,
                77,
                "hash-77",
                needsInsert: false,
                needsMarker: true,
                needsTimestamp: true));
            Assert.True(await database.Save(force: true), string.Join("; ", _logger.ErrorMessages));

            var reloaded = new LocalDatabase(_logger, _libraryPath, _cachePath);
            Assert.True(await reloaded.LoadExisting(loadApiCache: false));
            PendingSynthDbUpdate pending = Assert.Single(reloaded.GetPendingSynthDbUpdatesCopy());
            Assert.Equal(Path.GetFullPath(mapPath), pending.FilePath);
            Assert.Equal(ContentType.Map, pending.ContentType);
            Assert.Equal("map:77", pending.ContentKey);
            Assert.True(pending.NeedsInsert);
            Assert.True(pending.NeedsMarker);
            Assert.True(pending.NeedsTimestamp);

            string stagePath = Path.Combine(_contentRoot, "CustomStages", "5-stage.stage");
            reloaded.RecordContentFile(new ContentFileRecord
            {
                ContentKey = "stage:5",
                ContentType = ContentType.Stage,
                ContentId = 5,
                FilePath = stagePath,
            });
            Assert.True(reloaded.QueuePendingSynthDbUpdate(
                stagePath,
                5,
                hash: null,
                needsInsert: false,
                needsMarker: false,
                needsTimestamp: true,
                contentType: ContentType.Stage));
            Assert.True(await reloaded.Save(force: true), string.Join("; ", _logger.ErrorMessages));

            var stageReload = new LocalDatabase(_logger, _libraryPath, _cachePath);
            Assert.True(await stageReload.LoadExisting(loadApiCache: false));
            PendingSynthDbUpdate stagePending = Assert.Single(
                stageReload.GetPendingSynthDbUpdatesCopy(),
                update => update.ContentType == ContentType.Stage);
            Assert.Equal("stage:5", stagePending.ContentKey);
            Assert.True(stagePending.NeedsTimestamp);

            Assert.Equal(2, stageReload.RemovePendingSynthDbUpdates(new[] { mapPath, stagePath }));
            Assert.Empty(stageReload.GetPendingSynthDbUpdatesCopy());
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
