using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using SQLite;
using SynthRiderzManager.Core.Models;

#nullable enable

namespace SynthRiderzManager.Core
{
    internal sealed class LibrarySnapshot
    {
        public List<MapMetadata> Maps { get; set; } = new();
        public List<ContentFileRecord> ContentFiles { get; set; } = new();
        public ContentRootState? ContentRoot { get; set; }
        public List<MapVersionRecord> MapVersions { get; set; } = new();
        public List<MapVersionEvent> MapVersionEvents { get; set; } = new();
        public List<PendingSynthDbUpdate> PendingSynthDbUpdates { get; set; } = new();
        public int SchemaVersion { get; set; }
    }

    internal sealed class ApiCacheSnapshot
    {
        public HashSet<int> ConfirmedMissingApiMapIds { get; set; } = new();
        public HashSet<int> ConfirmedAvailableApiMapIds { get; set; } = new();
        public Dictionary<string, List<string>> SongMarkersByFileName { get; set; } =
            new(StringComparer.OrdinalIgnoreCase);
        public long LastFetchTimestampSec { get; set; }
        public int SchemaVersion { get; set; }
        public List<VoteIdentity> VoteIdentities { get; set; } = new();
        public List<VoteHistoryBucket> VoteHistory { get; set; } = new();
        public List<MapperSnapshot> MapperHistory { get; set; } = new();
        public List<ContentTombstone> RemovedContent { get; set; } = new();
        public List<ContentMetadataSnapshot> ContentMetadata { get; set; } = new();
        public List<ResolvedTimestampRecord> ResolvedTimestamps { get; set; } = new();
        public List<ContentOverride> ContentOverrides { get; set; } = new();
    }

    /// <summary>
    /// Normalized SQLite persistence for manager state. Runtime lookups stay in memory,
    /// but every persisted field has a column, a key, or an index.
    /// </summary>
    internal static class SqliteDatabaseStore
    {
        public static LibrarySnapshot? ReadLibrary(string path, ILogHandler logger)
        {
            if (!File.Exists(path))
            {
                return null;
            }

            try
            {
                using var connection = Open(path);
                if (!TableExists(connection, "maps"))
                {
                    return null;
                }

                return new LibrarySnapshot
                {
                    SchemaVersion = ReadSchemaVersion(connection),
                    ContentRoot = connection.Query<ContentRootRow>(
                            "SELECT * FROM content_roots LIMIT 1")
                        .Select(ToContentRootState)
                        .FirstOrDefault(),
                    Maps = connection.Query<MapRow>("SELECT * FROM maps")
                        .Select(ToMapMetadata)
                        .ToList(),
                    ContentFiles = connection.Query<ContentFileRow>("SELECT * FROM content_files")
                        .Select(ToContentFileRecord)
                        .ToList(),
                    MapVersions = TableExists(connection, "map_versions")
                        ? connection.Query<MapVersionRow>("SELECT * FROM map_versions")
                            .Select(ToMapVersionRecord)
                            .ToList()
                        : new List<MapVersionRecord>(),
                    MapVersionEvents = TableExists(connection, "map_version_events")
                        ? connection.Query<MapVersionEventRow>("SELECT * FROM map_version_events")
                            .Select(ToMapVersionEvent)
                            .ToList()
                        : new List<MapVersionEvent>(),
                    PendingSynthDbUpdates = TableExists(connection, "synthdb_pending_updates")
                        ? connection.Query<PendingSynthDbUpdateRow>("SELECT * FROM synthdb_pending_updates")
                            .Select(ToPendingSynthDbUpdate)
                            .ToList()
                        : new List<PendingSynthDbUpdate>(),
                };
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Failed to read library database '{path}': {e.Message}");
                return null;
            }
        }

        public static bool WriteLibrary(string path, LibrarySnapshot snapshot, ILogHandler logger)
        {
            try
            {
                string? directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                using (var connection = Open(path))
                {
                    EnsureLibrarySchema(connection);
                    connection.RunInTransaction(() =>
                    {
                        connection.Execute("DELETE FROM maps");
                        connection.Execute("DELETE FROM content_files");
                        connection.Execute("DELETE FROM content_roots");
                        connection.Execute("DELETE FROM map_versions");
                        connection.Execute("DELETE FROM map_version_events");
                        connection.Execute("DELETE FROM synthdb_pending_updates");

                        List<MapRow> maps = snapshot.Maps.Select(ToMapRow).ToList();
                        if (maps.Count > 0)
                        {
                            connection.InsertAll(maps);
                        }

                        List<ContentFileRow> files = snapshot.ContentFiles
                            .Select(ToContentFileRow)
                            .ToList();
                        if (files.Count > 0)
                        {
                            connection.InsertAll(files);
                        }

                        if (snapshot.ContentRoot != null)
                        {
                            connection.Insert(ToContentRootRow(snapshot.ContentRoot));
                        }

                        if (snapshot.MapVersions.Count > 0)
                        {
                            connection.InsertAll(snapshot.MapVersions.Select(ToMapVersionRow));
                        }
                        if (snapshot.MapVersionEvents.Count > 0)
                        {
                            connection.InsertAll(snapshot.MapVersionEvents.Select(ToMapVersionEventRow));
                        }
                        if (snapshot.PendingSynthDbUpdates.Count > 0)
                        {
                            connection.InsertAll(
                                snapshot.PendingSynthDbUpdates.Select(ToPendingSynthDbUpdateRow));
                        }

                        connection.Execute(
                            "INSERT OR REPLACE INTO schema_info(id, version) VALUES(1, ?)",
                            StateSchema.CurrentVersion);
                        connection.Execute("DROP TABLE IF EXISTS state");
                    });
                }

                TryBackup(path, logger);
                return true;
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Failed to write library database '{path}': {e.Message}");
                return false;
            }
        }

        public static ApiCacheSnapshot? ReadApiCache(string path, ILogHandler logger)
        {
            if (!File.Exists(path))
            {
                return null;
            }

            try
            {
                using var connection = Open(path);
                if (!TableExists(connection, "api_map_availability"))
                {
                    return null;
                }

                var snapshot = new ApiCacheSnapshot
                {
                    SchemaVersion = ReadSchemaVersion(connection),
                    LastFetchTimestampSec = ReadSettingLong(connection, "last_fetch_timestamp_sec"),
                    VoteIdentities = connection.Query<VoteIdentityRow>("SELECT * FROM vote_identities")
                        .Select(ToVoteIdentity)
                        .ToList(),
                    VoteHistory = connection.Query<VoteHistoryRow>("SELECT * FROM vote_history")
                        .Select(ToVoteHistory)
                        .ToList(),
                    MapperHistory = connection.Query<MapperSnapshotRow>("SELECT * FROM mapper_snapshots")
                        .Select(ToMapperSnapshot)
                        .ToList(),
                    RemovedContent = connection.Query<ContentTombstoneRow>("SELECT * FROM content_tombstones")
                        .Select(ToContentTombstone)
                        .ToList(),
                    ContentMetadata = TableExists(connection, "content_metadata")
                        ? connection.Query<ContentMetadataRow>("SELECT * FROM content_metadata")
                            .Select(ToContentMetadataSnapshot)
                            .ToList()
                        : new List<ContentMetadataSnapshot>(),
                    ResolvedTimestamps = TableExists(connection, "resolved_timestamps")
                        ? connection.Query<ResolvedTimestampRow>("SELECT * FROM resolved_timestamps")
                            .Select(ToResolvedTimestampRecord)
                            .ToList()
                        : new List<ResolvedTimestampRecord>(),
                    ContentOverrides = TableExists(connection, "content_overrides")
                        ? connection.Query<ContentOverrideRow>("SELECT * FROM content_overrides")
                            .Select(ToContentOverride)
                            .ToList()
                        : new List<ContentOverride>(),
                };

                foreach (ApiMapAvailabilityRow row in connection.Query<ApiMapAvailabilityRow>(
                             "SELECT * FROM api_map_availability"))
                {
                    if (string.Equals(row.Availability, "missing", StringComparison.OrdinalIgnoreCase))
                    {
                        snapshot.ConfirmedMissingApiMapIds.Add(row.SiteId);
                    }
                    else if (string.Equals(row.Availability, "available", StringComparison.OrdinalIgnoreCase))
                    {
                        snapshot.ConfirmedAvailableApiMapIds.Add(row.SiteId);
                    }
                }

                foreach (SongMarkerRow row in connection.Query<SongMarkerRow>(
                             "SELECT * FROM song_markers ORDER BY file_name, position"))
                {
                    if (!snapshot.SongMarkersByFileName.TryGetValue(row.FileName, out var markers))
                    {
                        markers = new List<string>();
                        snapshot.SongMarkersByFileName[row.FileName] = markers;
                    }
                    markers.Add(row.Marker);
                }

                return snapshot;
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Failed to read API cache '{path}': {e.Message}");
                return null;
            }
        }

        public static bool WriteApiCache(string path, ApiCacheSnapshot snapshot, ILogHandler logger)
        {
            try
            {
                string? directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                using (var connection = Open(path))
                {
                    EnsureApiCacheSchema(connection);
                    connection.RunInTransaction(() =>
                    {
                        connection.Execute("DELETE FROM api_map_availability");
                        connection.Execute("DELETE FROM song_markers");
                        connection.Execute("DELETE FROM vote_identities");
                        connection.Execute("DELETE FROM vote_history");
                        connection.Execute("DELETE FROM mapper_snapshots");
                        connection.Execute("DELETE FROM content_tombstones");
                        connection.Execute("DELETE FROM content_metadata");
                        connection.Execute("DELETE FROM resolved_timestamps");
                        connection.Execute("DELETE FROM content_overrides");
                        connection.Execute("DELETE FROM settings");

                        DateTime observedAtUtc = DateTime.UtcNow;
                        var availability = snapshot.ConfirmedAvailableApiMapIds
                            .Select(id => new ApiMapAvailabilityRow
                            {
                                SiteId = id,
                                Availability = "available",
                                UpdatedAtUtc = ToDb(observedAtUtc),
                            })
                            .Concat(snapshot.ConfirmedMissingApiMapIds
                                .Where(id => !snapshot.ConfirmedAvailableApiMapIds.Contains(id))
                                .Select(id => new ApiMapAvailabilityRow
                                {
                                    SiteId = id,
                                    Availability = "missing",
                                    UpdatedAtUtc = ToDb(observedAtUtc),
                                }))
                            .ToList();
                        if (availability.Count > 0)
                        {
                            connection.InsertAll(availability);
                        }

                        var markers = snapshot.SongMarkersByFileName
                            .SelectMany(pair => pair.Value.Select((marker, index) => new SongMarkerRow
                            {
                                FileName = pair.Key,
                                Marker = marker,
                                Position = index,
                            }))
                            .ToList();
                        if (markers.Count > 0)
                        {
                            connection.InsertAll(markers);
                        }

                        if (snapshot.VoteIdentities.Count > 0)
                        {
                            connection.InsertAll(snapshot.VoteIdentities.Select(ToVoteIdentityRow));
                        }
                        if (snapshot.VoteHistory.Count > 0)
                        {
                            connection.InsertAll(snapshot.VoteHistory.Select(ToVoteHistoryRow));
                        }
                        if (snapshot.MapperHistory.Count > 0)
                        {
                            connection.InsertAll(snapshot.MapperHistory.Select(ToMapperSnapshotRow));
                        }
                        if (snapshot.RemovedContent.Count > 0)
                        {
                            connection.InsertAll(snapshot.RemovedContent.Select(ToContentTombstoneRow));
                        }
                        if (snapshot.ContentMetadata.Count > 0)
                        {
                            connection.InsertAll(snapshot.ContentMetadata.Select(ToContentMetadataRow));
                        }
                        if (snapshot.ResolvedTimestamps.Count > 0)
                        {
                            connection.InsertAll(snapshot.ResolvedTimestamps.Select(ToResolvedTimestampRow));
                        }
                        if (snapshot.ContentOverrides.Count > 0)
                        {
                            connection.InsertAll(snapshot.ContentOverrides.Select(ToContentOverrideRow));
                        }

                        connection.Execute(
                            "INSERT OR REPLACE INTO settings(key, value) VALUES(?, ?)",
                            "last_fetch_timestamp_sec",
                            snapshot.LastFetchTimestampSec.ToString(CultureInfo.InvariantCulture));
                        connection.Execute(
                            "INSERT OR REPLACE INTO schema_info(id, version) VALUES(1, ?)",
                            StateSchema.CurrentVersion);
                        connection.Execute("DROP TABLE IF EXISTS state");
                    });
                }

                TryBackup(path, logger);
                return true;
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Failed to write API cache '{path}': {e.Message}");
                return false;
            }
        }

        private static SQLiteConnection Open(string path)
        {
            var connection = new SQLiteConnection(path);
            connection.ExecuteScalar<string>("PRAGMA journal_mode=DELETE;");
            return connection;
        }

        private static bool TableExists(SQLiteConnection connection, string tableName) =>
            connection.ExecuteScalar<int>(
                "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=?",
                tableName) > 0;

        private static int ReadSchemaVersion(SQLiteConnection connection)
        {
            if (!TableExists(connection, "schema_info"))
            {
                return StateSchema.CurrentVersion;
            }
            return connection.ExecuteScalar<int>(
                "SELECT version FROM schema_info WHERE id=1");
        }

        private static long ReadSettingLong(SQLiteConnection connection, string key)
        {
            string? value = connection.ExecuteScalar<string>(
                "SELECT value FROM settings WHERE key=?",
                key);
            return long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed)
                ? parsed
                : 0;
        }

        private static void EnsureLibrarySchema(SQLiteConnection connection)
        {
            connection.Execute(
                "CREATE TABLE IF NOT EXISTS schema_info (" +
                "id INTEGER PRIMARY KEY CHECK (id = 1), " +
                "version INTEGER NOT NULL)");
            connection.Execute(
                "CREATE TABLE IF NOT EXISTS content_roots (" +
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
                "CREATE TABLE IF NOT EXISTS maps (" +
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
                "version_number INTEGER NOT NULL DEFAULT 1, " +
                "archive_folder TEXT, " +
                "is_archived INTEGER NOT NULL DEFAULT 0, " +
                "is_z_distributed INTEGER NOT NULL DEFAULT 0, " +
                "publication_status_unknown INTEGER NOT NULL DEFAULT 0, " +
                "timestamp_json TEXT, " +
                "timestamp_state TEXT, " +
                "desired_timestamp_utc TEXT, " +
                "filesystem_timestamp_utc TEXT, " +
                "filesystem_timestamp_set_at_utc TEXT, " +
                "synthdb_timestamp_utc TEXT, " +
                "synthdb_timestamp_applied_at_utc TEXT, " +
                "last_timestamp_check_utc TEXT)");
            connection.Execute("CREATE INDEX IF NOT EXISTS idx_maps_site_id ON maps(site_id)");
            connection.Execute("CREATE INDEX IF NOT EXISTS idx_maps_hash ON maps(hash)");
            connection.Execute("CREATE INDEX IF NOT EXISTS idx_maps_content_key ON maps(content_key)");
            connection.Execute(
                "CREATE TABLE IF NOT EXISTS content_files (" +
                "content_key TEXT NOT NULL, " +
                "vote_identity_id TEXT NOT NULL DEFAULT '', " +
                "file_role TEXT NOT NULL DEFAULT '', " +
                "content_type TEXT NOT NULL, " +
                "content_id INTEGER NOT NULL, " +
                "file_path TEXT NOT NULL COLLATE NOCASE, " +
                "sha256 TEXT NOT NULL DEFAULT '', " +
                "md5 TEXT NOT NULL DEFAULT '', " +
                "length INTEGER NOT NULL DEFAULT 0, " +
                "last_write_time_utc_ticks INTEGER NOT NULL DEFAULT 0, " +
                "status TEXT NOT NULL DEFAULT 'installed', " +
                "is_primary INTEGER NOT NULL DEFAULT 0, " +
                "first_seen_at_utc TEXT NOT NULL, " +
                "last_seen_at_utc TEXT NOT NULL, " +
                "timestamp_json TEXT, " +
                "PRIMARY KEY(content_key, file_path))");
            connection.Execute(
                "CREATE INDEX IF NOT EXISTS idx_content_files_content_key " +
                "ON content_files(content_key)");
            connection.Execute(
                "CREATE INDEX IF NOT EXISTS idx_content_files_vote_identity " +
                "ON content_files(vote_identity_id)");
            connection.Execute(
                "CREATE INDEX IF NOT EXISTS idx_content_files_content_id " +
                "ON content_files(content_type, content_id)");

            EnsureColumn(connection, "maps", "version_number", "INTEGER NOT NULL DEFAULT 1");
            EnsureColumn(connection, "maps", "archive_folder", "TEXT");
            EnsureColumn(connection, "maps", "is_archived", "INTEGER NOT NULL DEFAULT 0");
            EnsureColumn(connection, "maps", "is_z_distributed", "INTEGER NOT NULL DEFAULT 0");
            EnsureColumn(connection, "maps", "publication_status_unknown", "INTEGER NOT NULL DEFAULT 0");
            EnsureColumn(connection, "maps", "timestamp_json", "TEXT");
            EnsureColumn(connection, "content_files", "timestamp_json", "TEXT");
            EnsureColumn(connection, "content_files", "md5", "TEXT NOT NULL DEFAULT ''");
            EnsureColumn(
                connection,
                "content_files",
                "last_write_time_utc_ticks",
                "INTEGER NOT NULL DEFAULT 0");
            EnsureColumn(connection, "content_files", "normalized_filename", "TEXT");
            EnsureColumn(connection, "content_files", "first_sha256", "TEXT");
            EnsureColumn(connection, "content_files", "first_downloaded_at_utc", "TEXT");
            EnsureColumn(
                connection,
                "content_files",
                "stage_template_version",
                "INTEGER NOT NULL DEFAULT 0");
            EnsureColumn(connection, "content_files", "stage_template_source", "TEXT");
            EnsureColumn(connection, "content_files", "stage_version", "INTEGER");
            EnsureColumn(connection, "content_files", "stage_platform", "TEXT");
            EnsureColumn(connection, "content_files", "stage_variant", "TEXT");

            connection.Execute(
                "CREATE TABLE IF NOT EXISTS map_versions (" +
                "version_id TEXT PRIMARY KEY, " +
                "content_key TEXT NOT NULL, " +
                "site_id INTEGER NOT NULL, " +
                "hash TEXT NOT NULL, " +
                "version_number INTEGER NOT NULL, " +
                "file_path TEXT NOT NULL COLLATE NOCASE, " +
                "file_name TEXT NOT NULL, " +
                "folder_state TEXT NOT NULL, " +
                "is_active INTEGER NOT NULL, " +
                "first_seen_at_utc TEXT NOT NULL, " +
                "last_seen_at_utc TEXT NOT NULL, " +
                "state_changed_at_utc TEXT NOT NULL, " +
                "replaced_by_path TEXT, " +
                "UNIQUE(content_key, hash, version_number, file_path))");
            connection.Execute(
                "CREATE INDEX IF NOT EXISTS idx_map_versions_content_key " +
                "ON map_versions(content_key)");
            connection.Execute(
                "CREATE INDEX IF NOT EXISTS idx_map_versions_site_id " +
                "ON map_versions(site_id)");
            connection.Execute(
                "CREATE TABLE IF NOT EXISTS map_version_events (" +
                "version_id TEXT NOT NULL, " +
                "from_state TEXT NOT NULL, " +
                "to_state TEXT NOT NULL, " +
                "changed_at_utc TEXT NOT NULL, " +
                "reason TEXT)");
            connection.Execute(
                "CREATE INDEX IF NOT EXISTS idx_map_version_events_version_id " +
                "ON map_version_events(version_id)");
            connection.Execute(
                "CREATE TABLE IF NOT EXISTS synthdb_pending_updates (" +
                "file_path TEXT PRIMARY KEY COLLATE NOCASE, " +
                "content_key TEXT NOT NULL, " +
                "site_id INTEGER NOT NULL, " +
                "hash TEXT NOT NULL DEFAULT '', " +
                "needs_insert INTEGER NOT NULL DEFAULT 0, " +
                "needs_marker INTEGER NOT NULL DEFAULT 0, " +
                "needs_timestamp INTEGER NOT NULL DEFAULT 0, " +
                "queued_at_utc TEXT NOT NULL)");
            EnsureColumn(connection, "synthdb_pending_updates", "content_type", "TEXT NOT NULL DEFAULT 'Map'");
        }

        private static void EnsureApiCacheSchema(SQLiteConnection connection)
        {
            connection.Execute(
                "CREATE TABLE IF NOT EXISTS schema_info (" +
                "id INTEGER PRIMARY KEY CHECK (id = 1), " +
                "version INTEGER NOT NULL)");
            connection.Execute(
                "CREATE TABLE IF NOT EXISTS api_map_availability (" +
                "site_id INTEGER PRIMARY KEY, " +
                "availability TEXT NOT NULL CHECK (availability IN ('available', 'missing')), " +
                "updated_at_utc TEXT NOT NULL)");
            connection.Execute(
                "CREATE TABLE IF NOT EXISTS song_markers (" +
                "file_name TEXT NOT NULL, " +
                "marker TEXT NOT NULL, " +
                "position INTEGER NOT NULL, " +
                "PRIMARY KEY(file_name, marker))");
            connection.Execute(
                "CREATE TABLE IF NOT EXISTS vote_identities (" +
                "vote_identity_id TEXT PRIMARY KEY, " +
                "content_key TEXT NOT NULL, " +
                "content_type TEXT NOT NULL, " +
                "site_id INTEGER NOT NULL, " +
                "site_version INTEGER NOT NULL, " +
                "site_hash TEXT, " +
                "site_updated_at_utc TEXT, " +
                "first_seen_at_utc TEXT NOT NULL, " +
                "last_seen_at_utc TEXT NOT NULL, " +
                "is_current INTEGER NOT NULL)");
            connection.Execute(
                "CREATE INDEX IF NOT EXISTS idx_vote_identities_content_key " +
                "ON vote_identities(content_key)");
            connection.Execute(
                "CREATE TABLE IF NOT EXISTS vote_history (" +
                "content_key TEXT NOT NULL, " +
                "vote_identity_id TEXT NOT NULL, " +
                "bucket_start_utc TEXT NOT NULL, " +
                "upvote_count INTEGER NOT NULL, " +
                "downvote_count INTEGER NOT NULL, " +
                "vote_diff INTEGER NOT NULL, " +
                "download_count INTEGER NOT NULL, " +
                "rating REAL, " +
                "score TEXT, " +
                "previous_checked_at_utc TEXT NOT NULL, " +
                "observed_at_utc TEXT NOT NULL, " +
                "last_observed_at_utc TEXT NOT NULL, " +
                "PRIMARY KEY(content_key, vote_identity_id, bucket_start_utc))");
            connection.Execute(
                "CREATE INDEX IF NOT EXISTS idx_vote_history_content_key " +
                "ON vote_history(content_key)");
            connection.Execute(
                "CREATE TABLE IF NOT EXISTS mapper_snapshots (" +
                "user_id INTEGER NOT NULL, " +
                "bucket_start_utc TEXT NOT NULL, " +
                "username TEXT, " +
                "mapper_id INTEGER NOT NULL, " +
                "beatmap_count INTEGER NOT NULL, " +
                "play_count INTEGER NOT NULL, " +
                "play_count_daily INTEGER NOT NULL, " +
                "download_count INTEGER NOT NULL, " +
                "upvote_count INTEGER NOT NULL, " +
                "downvote_count INTEGER NOT NULL, " +
                "vote_diff INTEGER NOT NULL, " +
                "rating REAL, " +
                "score TEXT, " +
                "is_curated INTEGER NOT NULL, " +
                "is_hot INTEGER NOT NULL, " +
                "last_beatmap_at_utc TEXT, " +
                "curated_qualified_at_utc TEXT, " +
                "observed_at_utc TEXT NOT NULL, " +
                "last_observed_at_utc TEXT NOT NULL, " +
                "PRIMARY KEY(user_id, bucket_start_utc))");
            connection.Execute(
                "CREATE INDEX IF NOT EXISTS idx_mapper_snapshots_username " +
                "ON mapper_snapshots(username)");
            connection.Execute(
                "CREATE INDEX IF NOT EXISTS idx_mapper_snapshots_last_observed " +
                "ON mapper_snapshots(last_observed_at_utc)");
            connection.Execute(
                "CREATE TABLE IF NOT EXISTS content_tombstones (" +
                "content_key TEXT NOT NULL, " +
                "content_type TEXT NOT NULL, " +
                "content_id INTEGER NOT NULL, " +
                "removed_at_utc TEXT NOT NULL, " +
                "do_not_check INTEGER NOT NULL, " +
                "PRIMARY KEY(content_type, content_id))");
            connection.Execute(
                "CREATE INDEX IF NOT EXISTS idx_content_tombstones_content_key " +
                "ON content_tombstones(content_key)");
            connection.Execute(
                "CREATE TABLE IF NOT EXISTS content_metadata (" +
                "content_key TEXT PRIMARY KEY, " +
                "content_type TEXT NOT NULL, " +
                "site_id INTEGER NOT NULL, " +
                "site_version INTEGER NOT NULL, " +
                "site_hash TEXT, " +
                "published INTEGER NOT NULL, " +
                "is_draft INTEGER NOT NULL, " +
                "beat_saber_convert INTEGER NOT NULL, " +
                "automapper INTEGER NOT NULL, " +
                "title TEXT, " +
                "name TEXT, " +
                "artist TEXT, " +
                "mapper TEXT, " +
                "duration TEXT, " +
                "difficulties TEXT, " +
                "filename TEXT, " +
                "filename_original TEXT, " +
                "description TEXT, " +
                "youtube_url TEXT, " +
                "cover_url TEXT, " +
                "cover_version INTEGER NOT NULL, " +
                "download_count INTEGER NOT NULL, " +
                "upvote_count INTEGER NOT NULL, " +
                "downvote_count INTEGER NOT NULL, " +
                "vote_diff INTEGER NOT NULL, " +
                "score TEXT, " +
                "rating TEXT, " +
                "user_id INTEGER NOT NULL, " +
                "username TEXT, " +
                "published_at_utc TEXT, " +
                "updated_at_utc TEXT, " +
                "created_at_utc TEXT, " +
                "uploaded_at_utc TEXT, " +
                "cdn_last_modified_utc TEXT, " +
                "cdn_newest_last_modified_utc TEXT, " +
                "cdn_etag TEXT, " +
                "cdn_size INTEGER, " +
                "cdn_file_name TEXT, " +
                "normalized_filename TEXT, " +
                "download_origin TEXT, " +
                "first_download_sha256 TEXT, " +
                "first_downloaded_at_utc TEXT, " +
                "stage_template_version INTEGER NOT NULL DEFAULT 0, " +
                "stage_template_source TEXT, " +
                "stage_version INTEGER, " +
                "stage_platform TEXT, " +
                "stage_variant TEXT, " +
                "fetched_at_utc TEXT NOT NULL, " +
                "metadata_json TEXT)");
            EnsureColumn(connection, "content_metadata", "metadata_json", "TEXT");
            EnsureColumn(connection, "content_metadata", "cdn_last_modified_utc", "TEXT");
            EnsureColumn(connection, "content_metadata", "cdn_newest_last_modified_utc", "TEXT");
            EnsureColumn(connection, "content_metadata", "cdn_etag", "TEXT");
            EnsureColumn(connection, "content_metadata", "cdn_size", "INTEGER");
            EnsureColumn(connection, "content_metadata", "cdn_file_name", "TEXT");
            EnsureColumn(connection, "content_metadata", "normalized_filename", "TEXT");
            EnsureColumn(connection, "content_metadata", "download_origin", "TEXT");
            EnsureColumn(connection, "content_metadata", "first_download_sha256", "TEXT");
            EnsureColumn(connection, "content_metadata", "first_downloaded_at_utc", "TEXT");
            EnsureColumn(
                connection,
                "content_metadata",
                "stage_template_version",
                "INTEGER NOT NULL DEFAULT 0");
            EnsureColumn(connection, "content_metadata", "stage_template_source", "TEXT");
            EnsureColumn(connection, "content_metadata", "stage_version", "INTEGER");
            EnsureColumn(connection, "content_metadata", "stage_platform", "TEXT");
            EnsureColumn(connection, "content_metadata", "stage_variant", "TEXT");
            connection.Execute(
                "CREATE INDEX IF NOT EXISTS idx_content_metadata_type_site " +
                "ON content_metadata(content_type, site_id)");
            connection.Execute(
                "CREATE INDEX IF NOT EXISTS idx_content_metadata_updated " +
                "ON content_metadata(updated_at_utc)");
            connection.Execute(
                "CREATE TABLE IF NOT EXISTS resolved_timestamps (" +
                "timestamp_key TEXT PRIMARY KEY, " +
                "content_key TEXT NOT NULL, " +
                "content_type TEXT NOT NULL, " +
                "site_id INTEGER NOT NULL, " +
                "site_hash TEXT, " +
                "file_name TEXT, " +
                "timestamp_utc TEXT NOT NULL, " +
                "source TEXT NOT NULL, " +
                "resolved_at_utc TEXT NOT NULL)");
            connection.Execute(
                "CREATE INDEX IF NOT EXISTS idx_resolved_timestamps_content_key " +
                "ON resolved_timestamps(content_key)");
            connection.Execute(
                "CREATE TABLE IF NOT EXISTS content_overrides (" +
                "content_key TEXT PRIMARY KEY, " +
                "content_type TEXT NOT NULL, " +
                "site_id INTEGER NOT NULL, " +
                "title TEXT, " +
                "artist TEXT, " +
                "mapper TEXT, " +
                "name TEXT, " +
                "author TEXT, " +
                "updated_at_utc TEXT NOT NULL)");
            EnsureColumn(connection, "content_overrides", "artist", "TEXT");
            EnsureColumn(connection, "content_overrides", "name", "TEXT");
            EnsureColumn(connection, "content_overrides", "author", "TEXT");
            connection.Execute(
                "CREATE TABLE IF NOT EXISTS settings (" +
                "key TEXT PRIMARY KEY, " +
                "value TEXT NOT NULL)");
        }

        private static void EnsureColumn(
            SQLiteConnection connection,
            string tableName,
            string columnName,
            string definition)
        {
            bool exists = connection.Query<ColumnInfoRow>($"PRAGMA table_info({tableName})")
                .Any(column => string.Equals(column.Name, columnName, StringComparison.OrdinalIgnoreCase));
            if (!exists)
            {
                connection.Execute($"ALTER TABLE {tableName} ADD COLUMN {columnName} {definition}");
            }
        }

        private sealed class ColumnInfoRow
        {
            [Column("name")]
            public string Name { get; set; } = "";
        }

        private static void TryBackup(string path, ILogHandler logger)
        {
            try
            {
                File.Copy(path, path + ".bak", overwrite: true);
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Failed to create database backup '{path}.bak': {e.Message}");
            }
        }

        private static string ToDb(DateTime value) =>
            DateTime.SpecifyKind(value, DateTimeKind.Utc)
                .ToString("O", CultureInfo.InvariantCulture);

        private static string? ToDb(DateTime? value) =>
            value.HasValue ? ToDb(value.Value) : null;

        private static DateTime? FromDb(string? value) =>
            DateTime.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTime parsed)
                ? DateTime.SpecifyKind(parsed, DateTimeKind.Utc)
                : null;

        private static MapRow ToMapRow(MapMetadata map) => new()
        {
            FilePath = map.FilePath,
            ContentKey = DownloadPolicy.FormatContentKey(ContentType.Map, map.id),
            SiteId = map.id,
            Hash = map.hash,
            HasApiStatus = map.HasApiStatus,
            Published = map.Published,
            WasEverPublished = map.WasEverPublished,
            IsDraft = map.IsDraft,
            BeatSaberConvert = map.BeatSaberConvert,
            Automapper = map.Automapper,
            ArchiveTimestampFileLength = map.ArchiveTimestampFileLength,
            ArchiveTimestampLastWriteUtcTicks = map.ArchiveTimestampLastWriteUtcTicks,
            ArchiveTimestampUtcTicks = map.ArchiveTimestampUtcTicks,
            HasCachedArchiveTimestamp = map.HasCachedArchiveTimestamp,
            VersionNumber = map.VersionNumber,
            ArchiveFolder = map.ArchiveFolder,
            IsArchived = map.IsArchived,
            IsSynthriderzDistributed = map.IsSynthriderzDistributed,
            PublicationStatusUnknown = map.PublicationStatusUnknown,
            TimestampJson = SerializeTimestamp(map.Timestamp),
            TimestampState = map.Timestamp?.State,
            DesiredTimestampUtc = ToDb(map.Timestamp?.DesiredTimestampUtc),
            FilesystemTimestampUtc = ToDb(map.Timestamp?.FilesystemTimestampUtc),
            FilesystemTimestampSetAtUtc = ToDb(map.Timestamp?.FilesystemTimestampSetAtUtc),
            SynthDbTimestampUtc = ToDb(map.Timestamp?.SynthDbTimestampUtc),
            SynthDbTimestampAppliedAtUtc = ToDb(map.Timestamp?.SynthDbTimestampAppliedAtUtc),
            LastTimestampCheckUtc = ToDb(map.Timestamp?.LastTimestampCheckUtc),
        };

        private static MapMetadata ToMapMetadata(MapRow row) => new(row.SiteId, row.Hash, row.FilePath)
        {
            HasApiStatus = row.HasApiStatus,
            Published = row.Published,
            WasEverPublished = row.WasEverPublished,
            IsDraft = row.IsDraft,
            BeatSaberConvert = row.BeatSaberConvert,
            Automapper = row.Automapper,
            ArchiveTimestampFileLength = row.ArchiveTimestampFileLength,
            ArchiveTimestampLastWriteUtcTicks = row.ArchiveTimestampLastWriteUtcTicks,
            ArchiveTimestampUtcTicks = row.ArchiveTimestampUtcTicks,
            HasCachedArchiveTimestamp = row.HasCachedArchiveTimestamp,
            VersionNumber = row.VersionNumber > 0 ? row.VersionNumber : 1,
            ArchiveFolder = row.ArchiveFolder,
            IsArchived = row.IsArchived,
            IsSynthriderzDistributed = row.IsSynthriderzDistributed,
            PublicationStatusUnknown = row.PublicationStatusUnknown,
            Timestamp = DeserializeTimestamp(row.TimestampJson) ?? (row.TimestampState == null
                ? null
                : new TimestampState
                {
                    State = row.TimestampState,
                    DesiredTimestampUtc = FromDb(row.DesiredTimestampUtc),
                    FilesystemTimestampUtc = FromDb(row.FilesystemTimestampUtc),
                    FilesystemTimestampSetAtUtc = FromDb(row.FilesystemTimestampSetAtUtc),
                    SynthDbTimestampUtc = FromDb(row.SynthDbTimestampUtc),
                    SynthDbTimestampAppliedAtUtc = FromDb(row.SynthDbTimestampAppliedAtUtc),
                    LastTimestampCheckUtc = FromDb(row.LastTimestampCheckUtc),
                }),
        };

        private static ContentFileRow ToContentFileRow(ContentFileRecord record) => new()
        {
            ContentKey = record.ContentKey,
            VoteIdentityId = record.VoteIdentityId,
            FileRole = record.FileRole,
            ContentType = record.ContentType.ToString(),
            ContentId = record.ContentId,
            FilePath = record.FilePath,
            Sha256 = record.Sha256,
            Md5 = record.Md5,
            Length = record.Length,
            LastWriteTimeUtcTicks = record.LastWriteTimeUtcTicks,
            Status = record.Status,
            IsPrimary = record.IsPrimary,
            FirstSeenAtUtc = ToDb(record.FirstSeenAtUtc),
            LastSeenAtUtc = ToDb(record.LastSeenAtUtc),
            NormalizedFilename = record.NormalizedFilename,
            FirstSha256 = record.FirstSha256,
            FirstDownloadedAtUtc = ToDb(record.FirstDownloadedAtUtc),
            StageTemplateVersion = (int)record.StageTemplateVersion,
            StageTemplateSource = record.StageTemplateSource,
            StageVersion = record.StageVersion,
            StagePlatform = record.StagePlatform,
            StageVariant = record.StageVariant,
            TimestampJson = SerializeTimestamp(record.Timestamp),
        };

        private static ContentFileRecord ToContentFileRecord(ContentFileRow row) => new()
        {
            ContentKey = row.ContentKey,
            VoteIdentityId = row.VoteIdentityId,
            FileRole = row.FileRole,
            ContentType = Enum.TryParse(row.ContentType, ignoreCase: true, out ContentType type)
                ? type
                : ContentType.Map,
            ContentId = row.ContentId,
            FilePath = row.FilePath,
            Sha256 = row.Sha256,
            Md5 = row.Md5,
            Length = row.Length,
            LastWriteTimeUtcTicks = row.LastWriteTimeUtcTicks,
            Status = row.Status,
            IsPrimary = row.IsPrimary,
            FirstSeenAtUtc = FromDb(row.FirstSeenAtUtc) ?? DateTime.MinValue,
            LastSeenAtUtc = FromDb(row.LastSeenAtUtc) ?? DateTime.MinValue,
            NormalizedFilename = row.NormalizedFilename,
            FirstSha256 = row.FirstSha256,
            FirstDownloadedAtUtc = FromDb(row.FirstDownloadedAtUtc),
            StageTemplateVersion = (StageTemplateVersion)row.StageTemplateVersion,
            StageTemplateSource = row.StageTemplateSource,
            StageVersion = row.StageVersion,
            StagePlatform = row.StagePlatform,
            StageVariant = row.StageVariant,
            Timestamp = DeserializeTimestamp(row.TimestampJson),
        };

        private static ContentRootRow ToContentRootRow(ContentRootState state) => new()
        {
            RootId = 1,
            RootPath = state.RootPath,
            Layout = state.Layout,
            VolumeId = state.VolumeId,
            FilesystemType = state.FilesystemType,
            TimestampCapability = state.TimestampCapability,
            TimestampProbeAtUtc = ToDb(state.TimestampProbeAtUtc),
            TimestampProbeResult = state.TimestampProbeResult,
            SqliteJournalMode = state.SqliteJournalMode,
            AtomicRenameSupported = state.AtomicRenameSupported,
            AtomicRenameProbeAtUtc = ToDb(state.AtomicRenameProbeAtUtc),
        };

        private static ContentRootState ToContentRootState(ContentRootRow row) => new()
        {
            RootPath = row.RootPath,
            Layout = row.Layout,
            VolumeId = row.VolumeId,
            FilesystemType = row.FilesystemType,
            TimestampCapability = row.TimestampCapability,
            TimestampProbeAtUtc = FromDb(row.TimestampProbeAtUtc),
            TimestampProbeResult = row.TimestampProbeResult,
            SqliteJournalMode = row.SqliteJournalMode,
            AtomicRenameSupported = row.AtomicRenameSupported,
            AtomicRenameProbeAtUtc = FromDb(row.AtomicRenameProbeAtUtc),
        };

        private static VoteIdentityRow ToVoteIdentityRow(VoteIdentity identity) => new()
        {
            VoteIdentityId = identity.VoteIdentityId,
            ContentKey = identity.ContentKey,
            ContentType = identity.ContentType.ToString(),
            SiteId = identity.SiteId,
            SiteVersion = identity.SiteVersion,
            SiteHash = identity.SiteHash,
            SiteUpdatedAtUtc = identity.SiteUpdatedAtUtc,
            FirstSeenAtUtc = ToDb(identity.FirstSeenAtUtc),
            LastSeenAtUtc = ToDb(identity.LastSeenAtUtc),
            IsCurrent = identity.IsCurrent,
        };

        private static VoteIdentity ToVoteIdentity(VoteIdentityRow row) => new()
        {
            VoteIdentityId = row.VoteIdentityId,
            ContentKey = row.ContentKey,
            ContentType = Enum.TryParse(row.ContentType, ignoreCase: true, out ContentType type)
                ? type
                : ContentType.Map,
            SiteId = row.SiteId,
            SiteVersion = row.SiteVersion,
            SiteHash = row.SiteHash,
            SiteUpdatedAtUtc = row.SiteUpdatedAtUtc,
            FirstSeenAtUtc = FromDb(row.FirstSeenAtUtc) ?? DateTime.MinValue,
            LastSeenAtUtc = FromDb(row.LastSeenAtUtc) ?? DateTime.MinValue,
            IsCurrent = row.IsCurrent,
        };

        private static VoteHistoryRow ToVoteHistoryRow(VoteHistoryBucket bucket) => new()
        {
            ContentKey = bucket.ContentKey,
            VoteIdentityId = bucket.VoteIdentityId,
            BucketStartUtc = ToDb(bucket.BucketStartUtc),
            UpvoteCount = bucket.UpvoteCount,
            DownvoteCount = bucket.DownvoteCount,
            VoteDiff = bucket.VoteDiff,
            DownloadCount = bucket.DownloadCount,
            Rating = bucket.Rating,
            Score = bucket.Score,
            PreviousCheckedAtUtc = ToDb(bucket.PreviousCheckedAtUtc),
            ObservedAtUtc = ToDb(bucket.ObservedAtUtc),
            LastObservedAtUtc = ToDb(bucket.LastObservedAtUtc),
        };

        private static VoteHistoryBucket ToVoteHistory(VoteHistoryRow row) => new()
        {
            ContentKey = row.ContentKey,
            VoteIdentityId = row.VoteIdentityId,
            BucketStartUtc = FromDb(row.BucketStartUtc) ?? DateTime.MinValue,
            UpvoteCount = row.UpvoteCount,
            DownvoteCount = row.DownvoteCount,
            VoteDiff = row.VoteDiff,
            DownloadCount = row.DownloadCount,
            Rating = row.Rating,
            Score = row.Score,
            PreviousCheckedAtUtc = FromDb(row.PreviousCheckedAtUtc) ?? DateTime.MinValue,
            ObservedAtUtc = FromDb(row.ObservedAtUtc) ?? DateTime.MinValue,
            LastObservedAtUtc = FromDb(row.LastObservedAtUtc) ?? DateTime.MinValue,
        };

        private static MapperSnapshotRow ToMapperSnapshotRow(MapperSnapshot snapshot) => new()
        {
            UserId = snapshot.UserId,
            BucketStartUtc = ToDb(snapshot.BucketStartUtc),
            Username = snapshot.Username,
            MapperId = snapshot.MapperId,
            BeatmapCount = snapshot.BeatmapCount,
            PlayCount = snapshot.PlayCount,
            PlayCountDaily = snapshot.PlayCountDaily,
            DownloadCount = snapshot.DownloadCount,
            UpvoteCount = snapshot.UpvoteCount,
            DownvoteCount = snapshot.DownvoteCount,
            VoteDiff = snapshot.VoteDiff,
            Rating = snapshot.Rating,
            Score = snapshot.Score,
            IsCurated = snapshot.IsCurated,
            IsHot = snapshot.IsHot,
            LastBeatmapAtUtc = ToDb(snapshot.LastBeatmapAtUtc),
            CuratedQualifiedAtUtc = ToDb(snapshot.CuratedQualifiedAtUtc),
            ObservedAtUtc = ToDb(snapshot.ObservedAtUtc),
            LastObservedAtUtc = ToDb(snapshot.LastObservedAtUtc),
        };

        private static MapperSnapshot ToMapperSnapshot(MapperSnapshotRow row) => new()
        {
            UserId = row.UserId,
            BucketStartUtc = FromDb(row.BucketStartUtc) ?? DateTime.MinValue,
            Username = row.Username,
            MapperId = row.MapperId,
            BeatmapCount = row.BeatmapCount,
            PlayCount = row.PlayCount,
            PlayCountDaily = row.PlayCountDaily,
            DownloadCount = row.DownloadCount,
            UpvoteCount = row.UpvoteCount,
            DownvoteCount = row.DownvoteCount,
            VoteDiff = row.VoteDiff,
            Rating = row.Rating,
            Score = row.Score,
            IsCurated = row.IsCurated,
            IsHot = row.IsHot,
            LastBeatmapAtUtc = FromDb(row.LastBeatmapAtUtc),
            CuratedQualifiedAtUtc = FromDb(row.CuratedQualifiedAtUtc),
            ObservedAtUtc = FromDb(row.ObservedAtUtc) ?? DateTime.MinValue,
            LastObservedAtUtc = FromDb(row.LastObservedAtUtc) ?? DateTime.MinValue,
        };

        private static ContentTombstoneRow ToContentTombstoneRow(ContentTombstone tombstone) => new()
        {
            ContentKey = DownloadPolicy.FormatContentKey(
                tombstone.ContentType,
                tombstone.ContentId),
            ContentType = tombstone.ContentType.ToString(),
            ContentId = tombstone.ContentId,
            RemovedAtUtc = ToDb(tombstone.RemovedAtUtc),
            DoNotCheck = tombstone.DoNotCheck,
        };

        private static ContentTombstone ToContentTombstone(ContentTombstoneRow row) => new()
        {
            ContentType = Enum.TryParse(row.ContentType, ignoreCase: true, out ContentType type)
                ? type
                : ContentType.Map,
            ContentId = row.ContentId,
            RemovedAtUtc = FromDb(row.RemovedAtUtc) ?? DateTime.MinValue,
            DoNotCheck = row.DoNotCheck,
        };

        private static string? SerializeTimestamp(TimestampState? timestamp) =>
            timestamp == null ? null : JsonConvert.SerializeObject(timestamp);

        private static TimestampState? DeserializeTimestamp(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            try
            {
                return JsonConvert.DeserializeObject<TimestampState>(json);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static MapVersionRow ToMapVersionRow(MapVersionRecord record) => new()
        {
            VersionId = record.VersionId,
            ContentKey = record.ContentKey,
            SiteId = record.SiteId,
            Hash = record.Hash,
            VersionNumber = record.VersionNumber,
            FilePath = record.FilePath,
            FileName = record.FileName,
            FolderState = record.FolderState,
            IsActive = record.IsActive,
            FirstSeenAtUtc = ToDb(record.FirstSeenAtUtc),
            LastSeenAtUtc = ToDb(record.LastSeenAtUtc),
            StateChangedAtUtc = ToDb(record.StateChangedAtUtc),
            ReplacedByPath = record.ReplacedByPath,
        };

        private static MapVersionRecord ToMapVersionRecord(MapVersionRow row) => new()
        {
            VersionId = row.VersionId,
            ContentKey = row.ContentKey,
            SiteId = row.SiteId,
            Hash = row.Hash,
            VersionNumber = row.VersionNumber,
            FilePath = row.FilePath,
            FileName = row.FileName,
            FolderState = row.FolderState,
            IsActive = row.IsActive,
            FirstSeenAtUtc = FromDb(row.FirstSeenAtUtc) ?? DateTime.MinValue,
            LastSeenAtUtc = FromDb(row.LastSeenAtUtc) ?? DateTime.MinValue,
            StateChangedAtUtc = FromDb(row.StateChangedAtUtc) ?? DateTime.MinValue,
            ReplacedByPath = row.ReplacedByPath,
        };

        private static MapVersionEventRow ToMapVersionEventRow(MapVersionEvent record) => new()
        {
            VersionId = record.VersionId,
            FromState = record.FromState,
            ToState = record.ToState,
            ChangedAtUtc = ToDb(record.ChangedAtUtc),
            Reason = record.Reason,
        };

        private static MapVersionEvent ToMapVersionEvent(MapVersionEventRow row) => new()
        {
            VersionId = row.VersionId,
            FromState = row.FromState,
            ToState = row.ToState,
            ChangedAtUtc = FromDb(row.ChangedAtUtc) ?? DateTime.MinValue,
            Reason = row.Reason,
        };

        private static PendingSynthDbUpdateRow ToPendingSynthDbUpdateRow(
            PendingSynthDbUpdate update) => new()
            {
                FilePath = update.FilePath,
                ContentType = update.ContentType.ToString(),
                ContentKey = update.ContentKey,
                SiteId = update.SiteId,
                Hash = update.Hash,
                NeedsInsert = update.NeedsInsert,
                NeedsMarker = update.NeedsMarker,
                NeedsTimestamp = update.NeedsTimestamp,
                QueuedAtUtc = ToDb(update.QueuedAtUtc),
            };

        private static PendingSynthDbUpdate ToPendingSynthDbUpdate(
            PendingSynthDbUpdateRow row) => new()
            {
                FilePath = row.FilePath,
                ContentType = Enum.TryParse(row.ContentType, ignoreCase: true, out ContentType contentType)
                    ? contentType
                    : ContentType.Map,
                ContentKey = row.ContentKey,
                SiteId = row.SiteId,
                Hash = row.Hash,
                NeedsInsert = row.NeedsInsert,
                NeedsMarker = row.NeedsMarker,
                NeedsTimestamp = row.NeedsTimestamp,
                QueuedAtUtc = FromDb(row.QueuedAtUtc) ?? DateTime.MinValue,
            };

        private static ResolvedTimestampRow ToResolvedTimestampRow(ResolvedTimestampRecord record) => new()
        {
            TimestampKey = record.TimestampKey,
            ContentKey = record.ContentKey,
            ContentType = record.ContentType.ToString(),
            SiteId = record.SiteId,
            Hash = record.Hash,
            FileName = record.FileName,
            TimestampUtc = ToDb(record.TimestampUtc)!,
            Source = record.Source,
            ResolvedAtUtc = ToDb(record.ResolvedAtUtc)!,
        };

        private static ResolvedTimestampRecord ToResolvedTimestampRecord(ResolvedTimestampRow row) => new()
        {
            TimestampKey = row.TimestampKey,
            ContentKey = row.ContentKey,
            ContentType = Enum.TryParse(row.ContentType, ignoreCase: true, out ContentType type)
                ? type
                : ContentType.Map,
            SiteId = row.SiteId,
            Hash = row.Hash,
            FileName = row.FileName,
            TimestampUtc = FromDb(row.TimestampUtc) ?? DateTime.MinValue,
            Source = row.Source,
            ResolvedAtUtc = FromDb(row.ResolvedAtUtc) ?? DateTime.MinValue,
        };

        private static ContentOverrideRow ToContentOverrideRow(ContentOverride contentOverride) => new()
        {
            ContentKey = contentOverride.ContentKey,
            ContentType = contentOverride.ContentType.ToString(),
            SiteId = contentOverride.SiteId,
            Title = contentOverride.Title,
            Artist = contentOverride.Artist,
            Mapper = contentOverride.Mapper,
            Name = contentOverride.Name,
            Author = contentOverride.Author,
            UpdatedAtUtc = ToDb(contentOverride.UpdatedAtUtc)!,
        };

        private static ContentOverride ToContentOverride(ContentOverrideRow row) => new()
        {
            ContentKey = row.ContentKey,
            ContentType = Enum.TryParse(row.ContentType, ignoreCase: true, out ContentType type)
                ? type
                : ContentType.Map,
            SiteId = row.SiteId,
            Title = row.Title,
            Artist = row.Artist,
            Mapper = row.Mapper,
            Name = row.Name,
            Author = row.Author,
            UpdatedAtUtc = FromDb(row.UpdatedAtUtc) ?? DateTime.MinValue,
        };

        private static ContentMetadataRow ToContentMetadataRow(ContentMetadataSnapshot snapshot) => new()
        {
            ContentKey = snapshot.ContentKey,
            ContentType = snapshot.ContentType.ToString(),
            SiteId = snapshot.SiteId,
            SiteVersion = snapshot.SiteVersion,
            SiteHash = snapshot.SiteHash,
            Published = snapshot.Published,
            IsDraft = snapshot.IsDraft,
            BeatSaberConvert = snapshot.BeatSaberConvert,
            Automapper = snapshot.Automapper,
            Title = snapshot.Title,
            Name = snapshot.Name,
            Artist = snapshot.Artist,
            Mapper = snapshot.Mapper,
            Duration = snapshot.Duration,
            Difficulties = snapshot.Difficulties,
            Filename = snapshot.Filename,
            FilenameOriginal = snapshot.FilenameOriginal,
            Description = snapshot.Description,
            YoutubeUrl = snapshot.YoutubeUrl,
            CoverUrl = snapshot.CoverUrl,
            CoverVersion = snapshot.CoverVersion,
            DownloadCount = snapshot.DownloadCount,
            UpvoteCount = snapshot.UpvoteCount,
            DownvoteCount = snapshot.DownvoteCount,
            VoteDiff = snapshot.VoteDiff,
            Score = snapshot.Score,
            Rating = snapshot.Rating,
            UserId = snapshot.UserId,
            Username = snapshot.Username,
            PublishedAtUtc = ToDb(snapshot.PublishedAtUtc),
            UpdatedAtUtc = ToDb(snapshot.UpdatedAtUtc),
            CreatedAtUtc = ToDb(snapshot.CreatedAtUtc),
            UploadedAtUtc = ToDb(snapshot.UploadedAtUtc),
            CdnLastModifiedUtc = ToDb(snapshot.CdnLastModifiedUtc),
            CdnNewestLastModifiedUtc = ToDb(snapshot.CdnNewestLastModifiedUtc),
            CdnETag = snapshot.CdnETag,
            CdnSize = snapshot.CdnSize,
            CdnFileName = snapshot.CdnFileName,
            NormalizedFilename = snapshot.NormalizedFilename,
            DownloadOrigin = snapshot.DownloadOrigin,
            FirstDownloadSha256 = snapshot.FirstDownloadSha256,
            FirstDownloadedAtUtc = ToDb(snapshot.FirstDownloadedAtUtc),
            StageTemplateVersion = (int)snapshot.StageTemplateVersion,
            StageTemplateSource = snapshot.StageTemplateSource,
            StageVersion = snapshot.StageVersion,
            StagePlatform = snapshot.StagePlatform,
            StageVariant = snapshot.StageVariant,
            FetchedAtUtc = ToDb(snapshot.FetchedAtUtc),
            MetadataJson = snapshot.MetadataJson,
        };

        private static ContentMetadataSnapshot ToContentMetadataSnapshot(ContentMetadataRow row) => new()
        {
            ContentKey = row.ContentKey,
            ContentType = Enum.TryParse(row.ContentType, ignoreCase: true, out ContentType type)
                ? type
                : ContentType.Map,
            SiteId = row.SiteId,
            SiteVersion = row.SiteVersion,
            SiteHash = row.SiteHash,
            Published = row.Published,
            IsDraft = row.IsDraft,
            BeatSaberConvert = row.BeatSaberConvert,
            Automapper = row.Automapper,
            Title = row.Title,
            Name = row.Name,
            Artist = row.Artist,
            Mapper = row.Mapper,
            Duration = row.Duration,
            Difficulties = row.Difficulties,
            Filename = row.Filename,
            FilenameOriginal = row.FilenameOriginal,
            Description = row.Description,
            YoutubeUrl = row.YoutubeUrl,
            CoverUrl = row.CoverUrl,
            CoverVersion = row.CoverVersion,
            DownloadCount = row.DownloadCount,
            UpvoteCount = row.UpvoteCount,
            DownvoteCount = row.DownvoteCount,
            VoteDiff = row.VoteDiff,
            Score = row.Score,
            Rating = row.Rating,
            UserId = row.UserId,
            Username = row.Username,
            PublishedAtUtc = FromDb(row.PublishedAtUtc),
            UpdatedAtUtc = FromDb(row.UpdatedAtUtc),
            CreatedAtUtc = FromDb(row.CreatedAtUtc),
            UploadedAtUtc = FromDb(row.UploadedAtUtc),
            CdnLastModifiedUtc = FromDb(row.CdnLastModifiedUtc),
            CdnNewestLastModifiedUtc = FromDb(row.CdnNewestLastModifiedUtc),
            CdnETag = row.CdnETag,
            CdnSize = row.CdnSize,
            CdnFileName = row.CdnFileName,
            NormalizedFilename = row.NormalizedFilename,
            DownloadOrigin = row.DownloadOrigin,
            FirstDownloadSha256 = row.FirstDownloadSha256,
            FirstDownloadedAtUtc = FromDb(row.FirstDownloadedAtUtc),
            StageTemplateVersion = (StageTemplateVersion)row.StageTemplateVersion,
            StageTemplateSource = row.StageTemplateSource,
            StageVersion = row.StageVersion,
            StagePlatform = row.StagePlatform,
            StageVariant = row.StageVariant,
            FetchedAtUtc = FromDb(row.FetchedAtUtc) ?? DateTime.MinValue,
            MetadataJson = row.MetadataJson,
        };

        [Table("maps")]
        private sealed class MapRow
        {
            [PrimaryKey, Column("file_path")]
            public string FilePath { get; set; } = "";
            [Column("content_key")]
            public string ContentKey { get; set; } = "";
            [Column("site_id")]
            public int SiteId { get; set; }
            [Column("hash")]
            public string Hash { get; set; } = "";
            [Column("has_api_status")]
            public bool HasApiStatus { get; set; }
            [Column("published")]
            public bool Published { get; set; }
            [Column("was_ever_published")]
            public bool WasEverPublished { get; set; }
            [Column("is_draft")]
            public bool IsDraft { get; set; }
            [Column("beat_saber_convert")]
            public bool BeatSaberConvert { get; set; }
            [Column("automapper")]
            public bool Automapper { get; set; }
            [Column("archive_timestamp_file_length")]
            public long ArchiveTimestampFileLength { get; set; }
            [Column("archive_timestamp_last_write_utc_ticks")]
            public long ArchiveTimestampLastWriteUtcTicks { get; set; }
            [Column("archive_timestamp_utc_ticks")]
            public long ArchiveTimestampUtcTicks { get; set; }
            [Column("has_cached_archive_timestamp")]
            public bool HasCachedArchiveTimestamp { get; set; }
            [Column("version_number")]
            public int VersionNumber { get; set; }
            [Column("archive_folder")]
            public string? ArchiveFolder { get; set; }
            [Column("is_archived")]
            public bool IsArchived { get; set; }
            [Column("is_z_distributed")]
            public bool IsSynthriderzDistributed { get; set; }
            [Column("publication_status_unknown")]
            public bool PublicationStatusUnknown { get; set; }
            [Column("timestamp_json")]
            public string? TimestampJson { get; set; }
            [Column("timestamp_state")]
            public string? TimestampState { get; set; }
            [Column("desired_timestamp_utc")]
            public string? DesiredTimestampUtc { get; set; }
            [Column("filesystem_timestamp_utc")]
            public string? FilesystemTimestampUtc { get; set; }
            [Column("filesystem_timestamp_set_at_utc")]
            public string? FilesystemTimestampSetAtUtc { get; set; }
            [Column("synthdb_timestamp_utc")]
            public string? SynthDbTimestampUtc { get; set; }
            [Column("synthdb_timestamp_applied_at_utc")]
            public string? SynthDbTimestampAppliedAtUtc { get; set; }
            [Column("last_timestamp_check_utc")]
            public string? LastTimestampCheckUtc { get; set; }
        }

        [Table("content_roots")]
        private sealed class ContentRootRow
        {
            [PrimaryKey, Column("root_id")]
            public int RootId { get; set; }
            [Column("root_path")]
            public string RootPath { get; set; } = "";
            [Column("layout")]
            public string Layout { get; set; } = "unknown";
            [Column("volume_id")]
            public string? VolumeId { get; set; }
            [Column("filesystem_type")]
            public string? FilesystemType { get; set; }
            [Column("timestamp_capability")]
            public string TimestampCapability { get; set; } = TimestampCapabilities.Unknown;
            [Column("timestamp_probe_at_utc")]
            public string? TimestampProbeAtUtc { get; set; }
            [Column("timestamp_probe_result")]
            public string? TimestampProbeResult { get; set; }
            [Column("sqlite_journal_mode")]
            public string SqliteJournalMode { get; set; } = "unknown";
            [Column("atomic_rename_supported")]
            public bool AtomicRenameSupported { get; set; }
            [Column("atomic_rename_probe_at_utc")]
            public string? AtomicRenameProbeAtUtc { get; set; }
        }

        [Table("content_files")]
        private sealed class ContentFileRow
        {
            [Column("content_key")]
            public string ContentKey { get; set; } = "";
            [Column("vote_identity_id")]
            public string VoteIdentityId { get; set; } = "";
            [Column("file_role")]
            public string FileRole { get; set; } = "";
            [Column("content_type")]
            public string ContentType { get; set; } = "";
            [Column("content_id")]
            public int ContentId { get; set; }
            [Column("file_path")]
            public string FilePath { get; set; } = "";
            [Column("sha256")]
            public string Sha256 { get; set; } = "";
            [Column("md5")]
            public string Md5 { get; set; } = "";
            [Column("length")]
            public long Length { get; set; }
            [Column("last_write_time_utc_ticks")]
            public long LastWriteTimeUtcTicks { get; set; }
            [Column("status")]
            public string Status { get; set; } = "installed";
            [Column("is_primary")]
            public bool IsPrimary { get; set; }
            [Column("first_seen_at_utc")]
            public string FirstSeenAtUtc { get; set; } = "";
            [Column("last_seen_at_utc")]
            public string LastSeenAtUtc { get; set; } = "";
            [Column("normalized_filename")]
            public string? NormalizedFilename { get; set; }
            [Column("first_sha256")]
            public string? FirstSha256 { get; set; }
            [Column("first_downloaded_at_utc")]
            public string? FirstDownloadedAtUtc { get; set; }
            [Column("stage_template_version")]
            public int StageTemplateVersion { get; set; }
            [Column("stage_template_source")]
            public string? StageTemplateSource { get; set; }
            [Column("stage_version")]
            public int? StageVersion { get; set; }
            [Column("stage_platform")]
            public string? StagePlatform { get; set; }
            [Column("stage_variant")]
            public string? StageVariant { get; set; }
            [Column("timestamp_json")]
            public string? TimestampJson { get; set; }
        }

        [Table("api_map_availability")]
        private sealed class ApiMapAvailabilityRow
        {
            [PrimaryKey, Column("site_id")]
            public int SiteId { get; set; }
            [Column("availability")]
            public string Availability { get; set; } = "";
            [Column("updated_at_utc")]
            public string UpdatedAtUtc { get; set; } = "";
        }

        [Table("song_markers")]
        private sealed class SongMarkerRow
        {
            [Column("file_name")]
            public string FileName { get; set; } = "";
            [Column("marker")]
            public string Marker { get; set; } = "";
            [Column("position")]
            public int Position { get; set; }
        }

        [Table("vote_identities")]
        private sealed class VoteIdentityRow
        {
            [PrimaryKey, Column("vote_identity_id")]
            public string VoteIdentityId { get; set; } = "";
            [Column("content_key")]
            public string ContentKey { get; set; } = "";
            [Column("content_type")]
            public string ContentType { get; set; } = "";
            [Column("site_id")]
            public int SiteId { get; set; }
            [Column("site_version")]
            public int SiteVersion { get; set; }
            [Column("site_hash")]
            public string? SiteHash { get; set; }
            [Column("site_updated_at_utc")]
            public string? SiteUpdatedAtUtc { get; set; }
            [Column("first_seen_at_utc")]
            public string FirstSeenAtUtc { get; set; } = "";
            [Column("last_seen_at_utc")]
            public string LastSeenAtUtc { get; set; } = "";
            [Column("is_current")]
            public bool IsCurrent { get; set; }
        }

        [Table("vote_history")]
        private sealed class VoteHistoryRow
        {
            [Column("content_key")]
            public string ContentKey { get; set; } = "";
            [Column("vote_identity_id")]
            public string VoteIdentityId { get; set; } = "";
            [Column("bucket_start_utc")]
            public string BucketStartUtc { get; set; } = "";
            [Column("upvote_count")]
            public int UpvoteCount { get; set; }
            [Column("downvote_count")]
            public int DownvoteCount { get; set; }
            [Column("vote_diff")]
            public int VoteDiff { get; set; }
            [Column("download_count")]
            public int DownloadCount { get; set; }
            [Column("rating")]
            public double? Rating { get; set; }
            [Column("score")]
            public string? Score { get; set; }
            [Column("previous_checked_at_utc")]
            public string PreviousCheckedAtUtc { get; set; } = "";
            [Column("observed_at_utc")]
            public string ObservedAtUtc { get; set; } = "";
            [Column("last_observed_at_utc")]
            public string LastObservedAtUtc { get; set; } = "";
        }

        [Table("mapper_snapshots")]
        private sealed class MapperSnapshotRow
        {
            [Column("user_id")]
            public int UserId { get; set; }
            [Column("bucket_start_utc")]
            public string BucketStartUtc { get; set; } = "";
            [Column("username")]
            public string? Username { get; set; }
            [Column("mapper_id")]
            public int MapperId { get; set; }
            [Column("beatmap_count")]
            public int BeatmapCount { get; set; }
            [Column("play_count")]
            public int PlayCount { get; set; }
            [Column("play_count_daily")]
            public int PlayCountDaily { get; set; }
            [Column("download_count")]
            public int DownloadCount { get; set; }
            [Column("upvote_count")]
            public int UpvoteCount { get; set; }
            [Column("downvote_count")]
            public int DownvoteCount { get; set; }
            [Column("vote_diff")]
            public int VoteDiff { get; set; }
            [Column("rating")]
            public double? Rating { get; set; }
            [Column("score")]
            public string? Score { get; set; }
            [Column("is_curated")]
            public bool IsCurated { get; set; }
            [Column("is_hot")]
            public bool IsHot { get; set; }
            [Column("last_beatmap_at_utc")]
            public string? LastBeatmapAtUtc { get; set; }
            [Column("curated_qualified_at_utc")]
            public string? CuratedQualifiedAtUtc { get; set; }
            [Column("observed_at_utc")]
            public string ObservedAtUtc { get; set; } = "";
            [Column("last_observed_at_utc")]
            public string LastObservedAtUtc { get; set; } = "";
        }

        [Table("map_versions")]
        private sealed class MapVersionRow
        {
            [PrimaryKey, Column("version_id")]
            public string VersionId { get; set; } = "";
            [Column("content_key")]
            public string ContentKey { get; set; } = "";
            [Column("site_id")]
            public int SiteId { get; set; }
            [Column("hash")]
            public string Hash { get; set; } = "";
            [Column("version_number")]
            public int VersionNumber { get; set; }
            [Column("file_path")]
            public string FilePath { get; set; } = "";
            [Column("file_name")]
            public string FileName { get; set; } = "";
            [Column("folder_state")]
            public string FolderState { get; set; } = "";
            [Column("is_active")]
            public bool IsActive { get; set; }
            [Column("first_seen_at_utc")]
            public string FirstSeenAtUtc { get; set; } = "";
            [Column("last_seen_at_utc")]
            public string LastSeenAtUtc { get; set; } = "";
            [Column("state_changed_at_utc")]
            public string StateChangedAtUtc { get; set; } = "";
            [Column("replaced_by_path")]
            public string? ReplacedByPath { get; set; }
        }

        [Table("map_version_events")]
        private sealed class MapVersionEventRow
        {
            [Column("version_id")]
            public string VersionId { get; set; } = "";
            [Column("from_state")]
            public string FromState { get; set; } = "";
            [Column("to_state")]
            public string ToState { get; set; } = "";
            [Column("changed_at_utc")]
            public string ChangedAtUtc { get; set; } = "";
            [Column("reason")]
            public string? Reason { get; set; }
        }

        [Table("synthdb_pending_updates")]
        private sealed class PendingSynthDbUpdateRow
        {
            [PrimaryKey, Column("file_path")]
            public string FilePath { get; set; } = "";
            [Column("content_type")]
            public string ContentType { get; set; } = "Map";
            [Column("content_key")]
            public string ContentKey { get; set; } = "";
            [Column("site_id")]
            public int SiteId { get; set; }
            [Column("hash")]
            public string Hash { get; set; } = "";
            [Column("needs_insert")]
            public bool NeedsInsert { get; set; }
            [Column("needs_marker")]
            public bool NeedsMarker { get; set; }
            [Column("needs_timestamp")]
            public bool NeedsTimestamp { get; set; }
            [Column("queued_at_utc")]
            public string QueuedAtUtc { get; set; } = "";
        }

        [Table("resolved_timestamps")]
        private sealed class ResolvedTimestampRow
        {
            [PrimaryKey, Column("timestamp_key")]
            public string TimestampKey { get; set; } = "";
            [Column("content_key")]
            public string ContentKey { get; set; } = "";
            [Column("content_type")]
            public string ContentType { get; set; } = "";
            [Column("site_id")]
            public int SiteId { get; set; }
            [Column("site_hash")]
            public string? Hash { get; set; }
            [Column("file_name")]
            public string? FileName { get; set; }
            [Column("timestamp_utc")]
            public string TimestampUtc { get; set; } = "";
            [Column("source")]
            public string Source { get; set; } = "";
            [Column("resolved_at_utc")]
            public string ResolvedAtUtc { get; set; } = "";
        }

        [Table("content_overrides")]
        private sealed class ContentOverrideRow
        {
            [PrimaryKey, Column("content_key")]
            public string ContentKey { get; set; } = "";
            [Column("content_type")]
            public string ContentType { get; set; } = "";
            [Column("site_id")]
            public int SiteId { get; set; }
            [Column("title")]
            public string? Title { get; set; }
            [Column("artist")]
            public string? Artist { get; set; }
            [Column("mapper")]
            public string? Mapper { get; set; }
            [Column("name")]
            public string? Name { get; set; }
            [Column("author")]
            public string? Author { get; set; }
            [Column("updated_at_utc")]
            public string UpdatedAtUtc { get; set; } = "";
        }

        [Table("content_metadata")]
        private sealed class ContentMetadataRow
        {
            [PrimaryKey, Column("content_key")]
            public string ContentKey { get; set; } = "";
            [Column("content_type")]
            public string ContentType { get; set; } = "";
            [Column("site_id")]
            public int SiteId { get; set; }
            [Column("site_version")]
            public int SiteVersion { get; set; }
            [Column("site_hash")]
            public string? SiteHash { get; set; }
            [Column("published")]
            public bool Published { get; set; }
            [Column("is_draft")]
            public bool IsDraft { get; set; }
            [Column("beat_saber_convert")]
            public bool BeatSaberConvert { get; set; }
            [Column("automapper")]
            public bool Automapper { get; set; }
            [Column("title")]
            public string? Title { get; set; }
            [Column("name")]
            public string? Name { get; set; }
            [Column("artist")]
            public string? Artist { get; set; }
            [Column("mapper")]
            public string? Mapper { get; set; }
            [Column("duration")]
            public string? Duration { get; set; }
            [Column("difficulties")]
            public string? Difficulties { get; set; }
            [Column("filename")]
            public string? Filename { get; set; }
            [Column("filename_original")]
            public string? FilenameOriginal { get; set; }
            [Column("description")]
            public string? Description { get; set; }
            [Column("youtube_url")]
            public string? YoutubeUrl { get; set; }
            [Column("cover_url")]
            public string? CoverUrl { get; set; }
            [Column("cover_version")]
            public int CoverVersion { get; set; }
            [Column("download_count")]
            public int DownloadCount { get; set; }
            [Column("upvote_count")]
            public int UpvoteCount { get; set; }
            [Column("downvote_count")]
            public int DownvoteCount { get; set; }
            [Column("vote_diff")]
            public int VoteDiff { get; set; }
            [Column("score")]
            public string? Score { get; set; }
            [Column("rating")]
            public string? Rating { get; set; }
            [Column("user_id")]
            public int UserId { get; set; }
            [Column("username")]
            public string? Username { get; set; }
            [Column("published_at_utc")]
            public string? PublishedAtUtc { get; set; }
            [Column("updated_at_utc")]
            public string? UpdatedAtUtc { get; set; }
            [Column("created_at_utc")]
            public string? CreatedAtUtc { get; set; }
            [Column("uploaded_at_utc")]
            public string? UploadedAtUtc { get; set; }
            [Column("cdn_last_modified_utc")]
            public string? CdnLastModifiedUtc { get; set; }
            [Column("cdn_newest_last_modified_utc")]
            public string? CdnNewestLastModifiedUtc { get; set; }
            [Column("cdn_etag")]
            public string? CdnETag { get; set; }
            [Column("cdn_size")]
            public long? CdnSize { get; set; }
            [Column("cdn_file_name")]
            public string? CdnFileName { get; set; }
            [Column("normalized_filename")]
            public string? NormalizedFilename { get; set; }
            [Column("download_origin")]
            public string? DownloadOrigin { get; set; }
            [Column("first_download_sha256")]
            public string? FirstDownloadSha256 { get; set; }
            [Column("first_downloaded_at_utc")]
            public string? FirstDownloadedAtUtc { get; set; }
            [Column("stage_template_version")]
            public int StageTemplateVersion { get; set; }
            [Column("stage_template_source")]
            public string? StageTemplateSource { get; set; }
            [Column("stage_version")]
            public int? StageVersion { get; set; }
            [Column("stage_platform")]
            public string? StagePlatform { get; set; }
            [Column("stage_variant")]
            public string? StageVariant { get; set; }
            [Column("fetched_at_utc")]
            public string FetchedAtUtc { get; set; } = "";
            [Column("metadata_json")]
            public string? MetadataJson { get; set; }
        }

        [Table("content_tombstones")]
        private sealed class ContentTombstoneRow
        {
            [Column("content_key")]
            public string ContentKey { get; set; } = "";
            [Column("content_type")]
            public string ContentType { get; set; } = "";
            [Column("content_id")]
            public int ContentId { get; set; }
            [Column("removed_at_utc")]
            public string RemovedAtUtc { get; set; } = "";
            [Column("do_not_check")]
            public bool DoNotCheck { get; set; }
        }
    }
}
