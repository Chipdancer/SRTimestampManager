using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using SQLite;
using SRTimestampLib.Models;

#nullable enable

namespace SRTimestampLib
{
    internal sealed class LibrarySnapshot
    {
        public List<MapZMetadata> Maps { get; set; } = new();
        public List<ContentFileRecord> ContentFiles { get; set; } = new();
        public ContentRootState? ContentRoot { get; set; }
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
    }

    /// <summary>
    /// Normalized SQLite persistence for manager state. Runtime lookups stay in memory,
    /// but every persisted field has a column, a key, or an index.
    /// </summary>
    internal static class SqliteDatabaseStore
    {
        public static LibrarySnapshot? ReadLibrary(string path, ISRLogHandler logger)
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
                };
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Failed to read library database '{path}': {e.Message}");
                return null;
            }
        }

        public static bool WriteLibrary(string path, LibrarySnapshot snapshot, ISRLogHandler logger)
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

        public static ApiCacheSnapshot? ReadApiCache(string path, ISRLogHandler logger)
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

        public static bool WriteApiCache(string path, ApiCacheSnapshot snapshot, ISRLogHandler logger)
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
                "length INTEGER NOT NULL DEFAULT 0, " +
                "status TEXT NOT NULL DEFAULT 'installed', " +
                "is_primary INTEGER NOT NULL DEFAULT 0, " +
                "first_seen_at_utc TEXT NOT NULL, " +
                "last_seen_at_utc TEXT NOT NULL, " +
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
                "CREATE TABLE IF NOT EXISTS settings (" +
                "key TEXT PRIMARY KEY, " +
                "value TEXT NOT NULL)");
        }

        private static void TryBackup(string path, ISRLogHandler logger)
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

        private static MapRow ToMapRow(MapZMetadata map) => new()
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
            TimestampState = map.Timestamp?.State,
            DesiredTimestampUtc = ToDb(map.Timestamp?.DesiredTimestampUtc),
            FilesystemTimestampUtc = ToDb(map.Timestamp?.FilesystemTimestampUtc),
            FilesystemTimestampSetAtUtc = ToDb(map.Timestamp?.FilesystemTimestampSetAtUtc),
            SynthDbTimestampUtc = ToDb(map.Timestamp?.SynthDbTimestampUtc),
            SynthDbTimestampAppliedAtUtc = ToDb(map.Timestamp?.SynthDbTimestampAppliedAtUtc),
            LastTimestampCheckUtc = ToDb(map.Timestamp?.LastTimestampCheckUtc),
        };

        private static MapZMetadata ToMapMetadata(MapRow row) => new(row.SiteId, row.Hash, row.FilePath)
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
            Timestamp = row.TimestampState == null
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
                },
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
            Length = record.Length,
            Status = record.Status,
            IsPrimary = record.IsPrimary,
            FirstSeenAtUtc = ToDb(record.FirstSeenAtUtc),
            LastSeenAtUtc = ToDb(record.LastSeenAtUtc),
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
            Length = row.Length,
            Status = row.Status,
            IsPrimary = row.IsPrimary,
            FirstSeenAtUtc = FromDb(row.FirstSeenAtUtc) ?? DateTime.MinValue,
            LastSeenAtUtc = FromDb(row.LastSeenAtUtc) ?? DateTime.MinValue,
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
            [Column("length")]
            public long Length { get; set; }
            [Column("status")]
            public string Status { get; set; } = "installed";
            [Column("is_primary")]
            public bool IsPrimary { get; set; }
            [Column("first_seen_at_utc")]
            public string FirstSeenAtUtc { get; set; } = "";
            [Column("last_seen_at_utc")]
            public string LastSeenAtUtc { get; set; } = "";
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
