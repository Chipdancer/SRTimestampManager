using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SynthRiderzManager.Core.Models;

// Avoid annoying warnings in Unity
#nullable enable

namespace SynthRiderzManager.Core
{
    [Serializable]
    public class LocalDatabase
    {
        public int SameIdDuplicateHashSkipped { get; private set; }
        public int CrossIdDuplicateHashConflicts { get; private set; }
        public int ArchivedToActiveReplacements { get; private set; }
        public bool SuppressDetailedPathLogs { get; set; }

        public void ResetDuplicateHashCounters()
        {
            SameIdDuplicateHashSkipped = 0;
            CrossIdDuplicateHashConflicts = 0;
            ArchivedToActiveReplacements = 0;
        }

        [JsonIgnore]
        private bool _logVerbose = false;

        [JsonIgnore]
        private ILogHandler logger;

        [JsonProperty]
        private List<MapMetadata> localMapMetadata = new();

        [JsonProperty]
        private List<ContentFileRecord> contentFiles = new();

        [JsonIgnore]
        private readonly Dictionary<string, List<ContentFileRecord>> contentFilesBySha256 =
            new(StringComparer.OrdinalIgnoreCase);

        [JsonIgnore]
        private readonly Dictionary<(ContentType Type, string Md5, long Length), List<ContentFileRecord>>
            contentFilesByMd5Length = new();

        [JsonIgnore]
        private List<MapVersionRecord> mapVersions = new();

        [JsonIgnore]
        private List<MapVersionEvent> mapVersionEvents = new();

        [JsonIgnore]
        private List<PendingSynthDbUpdate> pendingSynthDbUpdates = new();

        [JsonProperty]
        public int SchemaVersion { get; private set; }

        [JsonProperty]
        public ContentRootState? ContentRoot { get; set; }

        [JsonIgnore]
        private readonly ApiCache _apiCache;

        [JsonIgnore]
        public long LastFetchTimestampSec => _apiCache.LastFetchTimestampSec;
        public int ApiCacheSchemaVersion => _apiCache.SchemaVersion;

        public List<MapMetadata> GetLocalMapsCopy()
        {
            lock (_sync)
            {
                return new List<MapMetadata>(localMapMetadata);
            }
        }

        public List<PendingSynthDbUpdate> GetPendingSynthDbUpdatesCopy()
        {
            lock (_sync)
            {
                return pendingSynthDbUpdates
                    .Select(update => new PendingSynthDbUpdate
                    {
                        FilePath = update.FilePath,
                        ContentType = update.ContentType,
                        ContentKey = update.ContentKey,
                        SiteId = update.SiteId,
                        Hash = update.Hash,
                        NeedsInsert = update.NeedsInsert,
                        NeedsMarker = update.NeedsMarker,
                        NeedsTimestamp = update.NeedsTimestamp,
                        QueuedAtUtc = update.QueuedAtUtc,
                    })
                    .ToList();
            }
        }

        public bool QueuePendingSynthDbUpdate(
            string filePath,
            int siteId,
            string? hash,
            bool needsInsert,
            bool needsMarker,
            bool needsTimestamp,
            ContentType contentType = ContentType.Map)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return false;
            }

            string fullPath = Path.GetFullPath(filePath);
            lock (_sync)
            {
                PendingSynthDbUpdate? existing = pendingSynthDbUpdates.FirstOrDefault(update =>
                    string.Equals(update.FilePath, fullPath, StringComparison.OrdinalIgnoreCase));
                if (existing == null)
                {
                    existing = new PendingSynthDbUpdate
                    {
                        FilePath = fullPath,
                        QueuedAtUtc = DateTime.UtcNow,
                    };
                    pendingSynthDbUpdates.Add(existing);
                }

                existing.ContentType = contentType;
                existing.ContentKey = siteId > 0
                    ? DownloadPolicy.FormatContentKey(contentType, siteId)
                    : existing.ContentKey;
                existing.SiteId = siteId > 0 ? siteId : existing.SiteId;
                existing.Hash = string.IsNullOrWhiteSpace(hash) ? existing.Hash : hash;
                existing.NeedsInsert |= needsInsert;
                existing.NeedsMarker |= needsMarker;
                existing.NeedsTimestamp |= needsTimestamp;
                MarkDirty();
                return true;
            }
        }

        public int RemovePendingSynthDbUpdates(IEnumerable<string> filePaths)
        {
            HashSet<string> paths = filePaths
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(Path.GetFullPath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (paths.Count == 0)
            {
                return 0;
            }

            lock (_sync)
            {
                int removed = pendingSynthDbUpdates.RemoveAll(update =>
                    paths.Contains(update.FilePath));
                if (removed > 0)
                {
                    MarkDirty();
                }
                return removed;
            }
        }

        public int RemoveConfirmedMissingApiMapIdsAbove(int maxId) =>
            _apiCache.RemoveConfirmedMissingApiMapIdsAbove(maxId);

        public HashSet<int> GetConfirmedMissingApiMapIdsCopy() =>
            _apiCache.GetConfirmedMissingApiMapIdsCopy();

        public bool IsApiMapConfirmedMissing(int id) =>
            _apiCache.IsApiMapConfirmedMissing(id);

        public bool IsApiMapConfirmedAvailable(int id) =>
            _apiCache.IsApiMapConfirmedAvailable(id);

        public bool SetApiMapAvailability(int id, bool isAvailable) =>
            _apiCache.SetApiMapAvailability(id, isAvailable);

        public bool ReplaceConfirmedMissingApiMapIds(IEnumerable<int> ids) =>
            _apiCache.ReplaceConfirmedMissingApiMapIds(ids);

        public ContentTombstone? GetContentTombstone(ContentType type, int id) =>
            _apiCache.GetContentTombstone(type, id);

        public bool IsContentRemoved(ContentType type, int id) =>
            _apiCache.IsContentRemoved(type, id);

        public bool MarkContentRemoved(ContentType type, int id, DateTime removedAtUtc) =>
            _apiCache.MarkContentRemoved(type, id, removedAtUtc);

        public bool ClearContentTombstone(ContentType type, int id) =>
            _apiCache.ClearContentTombstone(type, id);

        public int ClearContentTombstones(ContentType type) =>
            _apiCache.ClearContentTombstones(type);

        public List<ContentFileRecord> GetContentFilesCopy(ContentType type, int id)
        {
            string contentKey = DownloadPolicy.FormatContentKey(type, id);
            lock (_sync)
            {
                return contentFiles
                    .Where(file => file.ContentKey == contentKey)
                    .ToList();
            }
        }

        public List<ContentFileRecord> GetAllContentFilesCopy()
        {
            lock (_sync)
            {
                return new List<ContentFileRecord>(contentFiles);
            }
        }

        public List<ContentFileRecord> GetContentFilesForVoteIdentity(string voteIdentityId)
        {
            if (string.IsNullOrWhiteSpace(voteIdentityId))
            {
                return new List<ContentFileRecord>();
            }
            lock (_sync)
            {
                return contentFiles
                    .Where(file => file.VoteIdentityId == voteIdentityId)
                    .ToList();
            }
        }

        public ContentFileRecord? GetContentFileByPath(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return null;
            }

            lock (_sync)
            {
                return contentFiles.FirstOrDefault(file =>
                    string.Equals(file.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
            }
        }

        public bool RemoveContentFileByPath(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return false;
            }

            lock (_sync)
            {
                ContentFileRecord? existing = contentFiles.FirstOrDefault(file =>
                    string.Equals(file.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
                if (existing == null)
                {
                    return false;
                }

                RemoveContentFileFromIndex(existing);
                contentFiles.Remove(existing);
                MarkDirty();
                return true;
            }
        }

        public ContentFileRecord? GetPrimaryContentFile(ContentType type, int contentId)
        {
            string contentKey = DownloadPolicy.FormatContentKey(type, contentId);
            lock (_sync)
            {
                List<ContentFileRecord> files = contentFiles
                    .Where(file => file.ContentKey == contentKey)
                    .ToList();
                return files.FirstOrDefault(file => file.IsPrimary) ??
                       files.FirstOrDefault();
            }
        }

        /// <summary>
        /// Returns records with the same file hash, scoped to the content type. SHA-256
        /// matches win; MD5 plus length is the fallback for older records.
        /// </summary>
        public List<ContentFileRecord> GetContentFilesByHashCopy(
            ContentType type,
            string? sha256,
            string? md5,
            long length)
        {
            lock (_sync)
            {
                if (!string.IsNullOrWhiteSpace(sha256) &&
                    contentFilesBySha256.TryGetValue(sha256, out List<ContentFileRecord>? bySha))
                {
                    List<ContentFileRecord> matches = bySha
                        .Where(file => file.ContentType == type)
                        .ToList();
                    if (matches.Count > 0)
                    {
                        return matches;
                    }
                }

                if (!string.IsNullOrWhiteSpace(md5) &&
                    contentFilesByMd5Length.TryGetValue(
                        (type, md5, length),
                        out List<ContentFileRecord>? byMd5))
                {
                    return new List<ContentFileRecord>(byMd5);
                }

                return new List<ContentFileRecord>();
            }
        }

        public ContentFileRecord? FindContentFileByHash(
            ContentType type,
            string? sha256,
            string? md5,
            long length,
            string? currentPath = null,
            bool requireMissingPath = false)
        {
            List<ContentFileRecord> candidates = GetContentFilesByHashCopy(type, sha256, md5, length);
            if (candidates.Count == 0)
            {
                return null;
            }

            if (!string.IsNullOrWhiteSpace(currentPath))
            {
                ContentFileRecord? exact = candidates.FirstOrDefault(file =>
                    string.Equals(file.FilePath, currentPath, StringComparison.OrdinalIgnoreCase));
                if (exact != null)
                {
                    return exact;
                }
            }

            if (requireMissingPath)
            {
                candidates = candidates.Where(file => !File.Exists(file.FilePath)).ToList();
            }

            return candidates
                .OrderByDescending(file => file.IsPrimary)
                .ThenBy(file => file.FirstSeenAtUtc)
                .ThenBy(file => file.FilePath, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
        }

        /// <summary>
        /// Updates a record whose file content changed at the same path. Content identity and
        /// first-seen metadata are preserved.
        /// </summary>
        public bool UpdateContentFileFingerprint(
            string filePath,
            string sha256,
            string md5,
            long length,
            long lastWriteTimeUtcTicks,
            DateTime lastSeenAtUtc)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return false;
            }

            lock (_sync)
            {
                ContentFileRecord? existing = contentFiles.FirstOrDefault(file =>
                    string.Equals(file.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
                if (existing == null)
                {
                    return false;
                }

                bool changed =
                    existing.Sha256 != sha256 ||
                    existing.Md5 != md5 ||
                    existing.Length != length ||
                    existing.LastWriteTimeUtcTicks != lastWriteTimeUtcTicks;
                RemoveContentFileFromIndex(existing);
                existing.Sha256 = sha256;
                existing.Md5 = md5;
                existing.Length = length;
                existing.LastWriteTimeUtcTicks = lastWriteTimeUtcTicks;
                existing.LastSeenAtUtc = DateTime.SpecifyKind(lastSeenAtUtc, DateTimeKind.Utc);
                AddContentFileToIndex(existing);
                if (changed)
                {
                    MarkDirty();
                }
                return changed;
            }
        }

        /// <summary>
        /// Moves a record to a new local path while preserving its site identity, content key,
        /// primary flag, timestamp state, and first-seen time.
        /// </summary>
        public bool MoveContentFilePath(
            string oldPath,
            string newPath,
            long length,
            long lastWriteTimeUtcTicks,
            DateTime lastSeenAtUtc)
        {
            if (string.IsNullOrWhiteSpace(oldPath) || string.IsNullOrWhiteSpace(newPath))
            {
                return false;
            }

            lock (_sync)
            {
                ContentFileRecord? existing = contentFiles.FirstOrDefault(file =>
                    string.Equals(file.FilePath, oldPath, StringComparison.OrdinalIgnoreCase));
                if (existing == null)
                {
                    return false;
                }

                bool changed =
                    !string.Equals(existing.FilePath, newPath, StringComparison.OrdinalIgnoreCase) ||
                    existing.Length != length ||
                    existing.LastWriteTimeUtcTicks != lastWriteTimeUtcTicks;
                RemoveContentFileFromIndex(existing);
                existing.FilePath = newPath;
                existing.Length = length;
                existing.LastWriteTimeUtcTicks = lastWriteTimeUtcTicks;
                existing.LastSeenAtUtc = DateTime.SpecifyKind(lastSeenAtUtc, DateTimeKind.Utc);
                AddContentFileToIndex(existing);
                if (changed)
                {
                    MarkDirty();
                }
                return changed;
            }
        }

        public bool RecordContentFile(ContentFileRecord record)
        {
            if (string.IsNullOrWhiteSpace(record.ContentKey) ||
                string.IsNullOrWhiteSpace(record.FilePath) ||
                record.ContentId <= 0)
            {
                return false;
            }

            record.FirstSeenAtUtc = DateTime.SpecifyKind(record.FirstSeenAtUtc, DateTimeKind.Utc);
            record.LastSeenAtUtc = DateTime.SpecifyKind(record.LastSeenAtUtc, DateTimeKind.Utc);
            lock (_sync)
            {
                ContentFileRecord? existing = contentFiles.FirstOrDefault(file =>
                    file.ContentKey == record.ContentKey &&
                    string.Equals(file.FilePath, record.FilePath, StringComparison.OrdinalIgnoreCase));
                if (existing == null)
                {
                    contentFiles.Add(record);
                    AddContentFileToIndex(record);
                    MarkDirty();
                    return true;
                }

                string timestampBefore = JsonConvert.SerializeObject(existing.Timestamp);
                bool changed =
                    existing.Sha256 != record.Sha256 ||
                    existing.Md5 != record.Md5 ||
                    existing.Length != record.Length ||
                    existing.LastWriteTimeUtcTicks != record.LastWriteTimeUtcTicks ||
                    existing.Status != record.Status ||
                    existing.IsPrimary != record.IsPrimary ||
                    existing.VoteIdentityId != record.VoteIdentityId ||
                    existing.FileRole != record.FileRole ||
                    !string.Equals(
                        existing.NormalizedFilename,
                        record.NormalizedFilename,
                        StringComparison.OrdinalIgnoreCase) ||
                    existing.StageTemplateVersion != record.StageTemplateVersion ||
                    !string.Equals(
                        existing.StageTemplateSource,
                        record.StageTemplateSource,
                        StringComparison.OrdinalIgnoreCase) ||
                    existing.StageVersion != record.StageVersion ||
                    !string.Equals(
                        existing.StagePlatform,
                        record.StagePlatform,
                        StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(
                        existing.StageVariant,
                        record.StageVariant,
                        StringComparison.OrdinalIgnoreCase);
                RemoveContentFileFromIndex(existing);
                existing.Sha256 = record.Sha256;
                existing.Md5 = record.Md5;
                existing.Length = record.Length;
                existing.LastWriteTimeUtcTicks = record.LastWriteTimeUtcTicks;
                existing.Status = record.Status;
                existing.IsPrimary = record.IsPrimary;
                existing.VoteIdentityId = record.VoteIdentityId;
                existing.FileRole = record.FileRole;
                existing.NormalizedFilename =
                    record.NormalizedFilename ?? existing.NormalizedFilename;
                existing.FirstSha256 = existing.FirstSha256 ?? record.FirstSha256;
                existing.FirstDownloadedAtUtc =
                    existing.FirstDownloadedAtUtc ?? record.FirstDownloadedAtUtc;
                if (record.StageTemplateVersion != StageTemplateVersion.Unknown)
                {
                    existing.StageTemplateVersion = record.StageTemplateVersion;
                }
                existing.StageTemplateSource =
                    record.StageTemplateSource ?? existing.StageTemplateSource;
                existing.StageVersion = record.StageVersion ?? existing.StageVersion;
                existing.StagePlatform = record.StagePlatform ?? existing.StagePlatform;
                existing.StageVariant = record.StageVariant ?? existing.StageVariant;
                existing.LastSeenAtUtc = record.LastSeenAtUtc;
                existing.Timestamp = record.Timestamp;
                AddContentFileToIndex(existing);
                bool timestampChanged = timestampBefore != JsonConvert.SerializeObject(existing.Timestamp);
                if (changed || timestampChanged)
                {
                    MarkDirty();
                }
                return changed;
            }
        }

        /// <summary>
        /// Returns the cached MD5 when the file still has the recorded length and
        /// modification time. A mismatch means the cache is stale and the caller must
        /// recompute the hash.
        /// </summary>
        public string? GetCachedContentFileMd5(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return null;
            }

            lock (_sync)
            {
                ContentFileRecord? record = contentFiles.FirstOrDefault(file =>
                    string.Equals(file.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
                if (record == null ||
                    string.IsNullOrWhiteSpace(record.Md5) ||
                    record.LastWriteTimeUtcTicks <= 0)
                {
                    return null;
                }

                try
                {
                    var info = new FileInfo(filePath);
                    if (!info.Exists ||
                        info.Length != record.Length ||
                        info.LastWriteTimeUtc.Ticks != record.LastWriteTimeUtcTicks)
                    {
                        return null;
                    }
                }
                catch (Exception)
                {
                    return null;
                }

                return record.Md5;
            }
        }

        public bool RecordContentMetadata(ContentMetadataSnapshot snapshot) =>
            _apiCache.RecordContentMetadata(snapshot);

        public ResolvedTimestampRecord? GetResolvedTimestamp(
            ContentType type,
            int siteId,
            string? hash,
            string? fileName) =>
            _apiCache.GetResolvedTimestamp(
                ResolvedTimestampRecord.CreateKey(type, siteId, hash, fileName) ?? "");

        public List<ResolvedTimestampRecord> GetResolvedTimestampsCopy() =>
            _apiCache.GetResolvedTimestampsCopy();

        public bool RecordResolvedTimestamp(ResolvedTimestampRecord record) =>
            _apiCache.RecordResolvedTimestamp(record);

        public ContentOverride? GetContentOverride(ContentType type, int siteId) =>
            _apiCache.GetContentOverride(type, siteId);

        public List<ContentOverride> GetContentOverridesCopy() =>
            _apiCache.GetContentOverridesCopy();

        public bool SetContentOverride(ContentOverride contentOverride) =>
            _apiCache.SetContentOverride(contentOverride);

        public bool ClearContentOverride(ContentType type, int siteId) =>
            _apiCache.ClearContentOverride(type, siteId);

        public bool RecordCdnMetadata(
            ContentType contentType,
            int siteId,
            DateTimeOffset lastModifiedUtc,
            string? etag,
            long size,
            string? fileName) =>
            _apiCache.RecordCdnMetadata(contentType, siteId, lastModifiedUtc, etag, size, fileName);

        public ContentMetadataSnapshot? GetContentMetadata(string contentKey) =>
            _apiCache.GetContentMetadata(contentKey);

        public List<ContentMetadataSnapshot> GetContentMetadataCopy() =>
            _apiCache.GetContentMetadataCopy();

        public ContentMetadataSnapshot? FindPublishedReplacementByHash(
            int contentId,
            string? hash)
        {
            if (string.IsNullOrWhiteSpace(hash))
            {
                return null;
            }

            ContentMetadataSnapshot? cached = GetContentMetadataCopy()
                .Where(snapshot =>
                    snapshot.ContentType == ContentType.Map &&
                    snapshot.Published &&
                    !snapshot.IsDraft &&
                    snapshot.SiteId > 0 &&
                    snapshot.SiteId != contentId &&
                    string.Equals(snapshot.SiteHash, hash, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(snapshot => snapshot.PublishedAtUtc ?? snapshot.FetchedAtUtc)
                .FirstOrDefault();
            if (cached != null)
            {
                return cached;
            }

            MapMetadata? local = GetFromHashAll(hash)
                .Where(map =>
                    map.id > 0 &&
                    map.id != contentId &&
                    map.Published &&
                    !map.IsArchived)
                .OrderByDescending(map => map.id)
                .FirstOrDefault();
            return local == null
                ? null
                : new ContentMetadataSnapshot
                {
                    ContentKey = DownloadPolicy.FormatContentKey(ContentType.Map, local.id),
                    ContentType = ContentType.Map,
                    SiteId = local.id,
                    SiteHash = hash,
                    Published = true,
                    Filename = Path.GetFileName(local.FilePath),
                    FetchedAtUtc = DateTime.UtcNow,
                };
        }

        public bool RecordMapVersion(MapVersionRecord record, string? reason = null)
        {
            if (string.IsNullOrWhiteSpace(record.VersionId) ||
                string.IsNullOrWhiteSpace(record.FilePath))
            {
                return false;
            }

            lock (_sync)
            {
                string recordPath = Path.GetFullPath(record.FilePath);
                MapVersionRecord? existing = mapVersions.FirstOrDefault(version =>
                    string.Equals(version.VersionId, record.VersionId, StringComparison.OrdinalIgnoreCase) ||
                    (string.Equals(version.ContentKey, record.ContentKey, StringComparison.OrdinalIgnoreCase) &&
                     string.Equals(version.Hash, record.Hash, StringComparison.OrdinalIgnoreCase) &&
                     version.VersionNumber == record.VersionNumber &&
                     string.Equals(
                         Path.GetFullPath(version.FilePath),
                         recordPath,
                         StringComparison.OrdinalIgnoreCase)));
                if (existing == null)
                {
                    mapVersions.Add(record);
                    mapVersionEvents.Add(new MapVersionEvent
                    {
                        VersionId = record.VersionId,
                        FromState = "",
                        ToState = record.FolderState,
                        ChangedAtUtc = record.StateChangedAtUtc,
                        Reason = reason,
                    });
                    MarkDirty();
                    return true;
                }

                bool changed =
                    !string.Equals(existing.FolderState, record.FolderState, StringComparison.OrdinalIgnoreCase) ||
                    existing.IsActive != record.IsActive ||
                    !string.Equals(existing.ReplacedByPath, record.ReplacedByPath, StringComparison.OrdinalIgnoreCase);
                if (changed)
                {
                    mapVersionEvents.Add(new MapVersionEvent
                    {
                        VersionId = existing.VersionId,
                        FromState = existing.FolderState,
                        ToState = record.FolderState,
                        ChangedAtUtc = record.StateChangedAtUtc,
                        Reason = reason,
                    });
                }
                existing.ContentKey = record.ContentKey;
                existing.SiteId = record.SiteId;
                existing.Hash = record.Hash;
                existing.VersionNumber = record.VersionNumber;
                existing.FilePath = record.FilePath;
                existing.FileName = record.FileName;
                existing.FolderState = record.FolderState;
                existing.IsActive = record.IsActive;
                existing.LastSeenAtUtc = record.LastSeenAtUtc;
                existing.StateChangedAtUtc = record.StateChangedAtUtc;
                existing.ReplacedByPath = record.ReplacedByPath;
                if (changed)
                {
                    MarkDirty();
                }
                return changed;
            }
        }

        public List<MapVersionRecord> GetMapVersions(string contentKey)
        {
            lock (_sync)
            {
                return mapVersions
                    .Where(version => string.Equals(version.ContentKey, contentKey, StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }
        }

        public bool MarkMapVersionDeleted(string filePath, DateTime changedAtUtc)
        {
            string fullPath = Path.GetFullPath(filePath);
            lock (_sync)
            {
                MapVersionRecord? record = mapVersions.FirstOrDefault(version =>
                    string.Equals(
                        Path.GetFullPath(version.FilePath),
                        fullPath,
                        StringComparison.OrdinalIgnoreCase));
                if (record == null)
                {
                    return false;
                }

                mapVersionEvents.Add(new MapVersionEvent
                {
                    VersionId = record.VersionId,
                    FromState = record.FolderState,
                    ToState = ArchiveFolders.Deleted,
                    ChangedAtUtc = changedAtUtc,
                    Reason = "copy-only backup removed",
                });
                record.FolderState = ArchiveFolders.Deleted;
                record.IsActive = false;
                record.StateChangedAtUtc = changedAtUtc;
                MarkDirty();
                return true;
            }
        }

        public List<MapVersionEvent> GetMapVersionHistory(string versionId)
        {
            lock (_sync)
            {
                return mapVersionEvents
                    .Where(entry => string.Equals(entry.VersionId, versionId, StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }
        }

        public bool RecordVoteObservation(
            ContentItem item,
            ContentType type,
            DateTime observedAtUtc) =>
            _apiCache.RecordVoteObservation(item, type, observedAtUtc);

        public List<VoteIdentity> GetVoteIdentitiesCopy(string contentKey) =>
            _apiCache.GetVoteIdentitiesCopy(contentKey);

        public List<VoteHistoryBucket> GetVoteHistoryCopy(string contentKey) =>
            _apiCache.GetVoteHistoryCopy(contentKey);

        public bool RecordMapperObservation(MapperItem item, DateTime observedAtUtc) =>
            _apiCache.RecordMapperObservation(item, observedAtUtc);

        public List<MapperSnapshot> GetMapperSnapshotsCopy() =>
            _apiCache.GetMapperSnapshotsCopy();

        public MapperSnapshot? GetMapperSnapshotByUserId(int userId) =>
            _apiCache.GetMapperSnapshotByUserId(userId);

        public MapperSnapshot? GetMapperSnapshotByUsername(string? username) =>
            _apiCache.GetMapperSnapshotByUsername(username);

        public List<MapperSnapshot> GetMapperHistoryCopy(int userId) =>
            _apiCache.GetMapperHistoryCopy(userId);

        public bool SetSongMarkersForFileName(
            string fileName,
            IEnumerable<string> markers) =>
            _apiCache.SetSongMarkersForFileName(fileName, markers);

        public List<string> GetSongMarkersForFileName(string fileName) =>
            _apiCache.GetSongMarkersForFileName(fileName);

        public List<(MapMetadata Existing, MapMetadata Duplicate)> GetDuplicateHashConflictsCopy()
        {
            lock (_sync)
            {
                return new List<(MapMetadata Existing, MapMetadata Duplicate)>(_duplicateHashConflicts);
            }
        }

        /// Faster lookup of maps by path
        [JsonIgnore]
        private Dictionary<string, MapMetadata> localMapPathLookup = new(StringComparer.OrdinalIgnoreCase);

        /// Faster lookup of maps by hash; the first entry is the primary one.
        [JsonIgnore]
        private Dictionary<string, MapMetadata> localMapHashLookup = new(StringComparer.OrdinalIgnoreCase);

        /// Every map that shares a hash, including different IDs.
        [JsonIgnore]
        private Dictionary<string, List<MapMetadata>> localMapHashAllLookup = new(StringComparer.OrdinalIgnoreCase);

        /// Faster lookup of maps by beatmap ID
        [JsonIgnore]
        private Dictionary<int, List<MapMetadata>> localMapIdLookup = new();

        [JsonIgnore]
        private bool _isDirty;

        [JsonIgnore]
        private long _dirtyVersion;

        [JsonIgnore]
        private readonly object _sync = new();

        [JsonIgnore]
        private readonly SemaphoreSlim _saveGate = new(1, 1);
        private ProgressReporter? _saveProgress;

        [JsonIgnore]
        private bool _localDatabaseBackupCreated;

        [JsonIgnore]
        private DateTime _lastSaveLogUtc = DateTime.MinValue;

        [JsonIgnore]
        private readonly string? _databasePath;

        [JsonIgnore]
        private readonly List<(MapMetadata Existing, MapMetadata Duplicate)> _duplicateHashConflicts = new();

        [JsonIgnore]
        private readonly HashSet<string> _duplicateHashConflictKeys = new(StringComparer.OrdinalIgnoreCase);

        [JsonIgnore]
        public readonly string Id;

        // public LocalDatabase() { }

        public LocalDatabase(
            ILogHandler logger,
            string? databasePath = null,
            string? apiCachePath = null)
        {
            this.logger = logger;
            _databasePath = string.IsNullOrWhiteSpace(databasePath) ? null : Path.GetFullPath(databasePath);
            _apiCache = new ApiCache(
                logger,
                apiCachePath ??
                (_databasePath == null ? null : _databasePath + ".api-cache"));
            Id = Guid.NewGuid().ToString();
        }

        private void MarkDirty()
        {
            _isDirty = true;
            _dirtyVersion++;
        }

        /// Gets locally stored metadata based on file path.
        /// Returns null if not found
        public MapMetadata? GetFromPath(string filePath)
        {
            lock (_sync)
            {
                return localMapPathLookup.TryGetValue(filePath, out var metadata) ? metadata : null;
            }
        }

        public List<MapMetadata> GetLocalMapsByIdCopy(int id)
        {
            lock (_sync)
            {
                return localMapIdLookup.TryGetValue(id, out var maps)
                    ? new List<MapMetadata>(maps)
                    : new List<MapMetadata>();
            }
        }

        public bool SetApiMapStatus(
            string filePath,
            bool published,
            bool beatSaberConvert,
            bool automapper,
            bool isDraft = false)
        {
            lock (_sync)
            {
                if (!localMapPathLookup.TryGetValue(filePath, out var mapMeta))
                {
                    return false;
                }

                // Beat Saber convert and automapper are immutable map properties. Some
                // fallback APIs omit them, so preserve a confirmed true value.
                bool mergedBeatSaberConvert = beatSaberConvert || mapMeta.BeatSaberConvert;
                bool mergedAutomapper = automapper || mapMeta.Automapper;
                bool wasEverPublishedChanged = published && !mapMeta.WasEverPublished;
                if (mapMeta.HasApiStatus &&
                    mapMeta.Published == published &&
                    mapMeta.IsDraft == isDraft &&
                    mapMeta.BeatSaberConvert == mergedBeatSaberConvert &&
                    mapMeta.Automapper == mergedAutomapper &&
                    !wasEverPublishedChanged)
                {
                    return false;
                }

                mapMeta.HasApiStatus = true;
                mapMeta.Published = published;
                mapMeta.WasEverPublished |= published;
                mapMeta.IsDraft = isDraft;
                mapMeta.BeatSaberConvert = mergedBeatSaberConvert;
                mapMeta.Automapper = mergedAutomapper;
                MarkDirty();
                return true;
            }
        }

        public bool ReplaceMapByPath(string filePath, MapMetadata replacement)
        {
            lock (_sync)
            {
                if (!localMapPathLookup.TryGetValue(filePath, out var existingMap))
                {
                    return false;
                }

                if (ReferenceEquals(existingMap, replacement))
                {
                    return true;
                }

                if (localMapPathLookup.TryGetValue(replacement.FilePath, out var pathMap) &&
                    !ReferenceEquals(pathMap, existingMap))
                {
                    return false;
                }

                int metadataIndex = localMapMetadata.IndexOf(existingMap);
                localMapPathLookup.Remove(existingMap.FilePath);
                RemoveFromHashLookups(existingMap);
                if (localMapIdLookup.TryGetValue(existingMap.id, out var existingMapsById))
                {
                    existingMapsById.Remove(existingMap);
                    if (existingMapsById.Count == 0)
                    {
                        localMapIdLookup.Remove(existingMap.id);
                    }
                }

                if (metadataIndex >= 0)
                {
                    localMapMetadata[metadataIndex] = replacement;
                }
                else
                {
                    localMapMetadata.Add(replacement);
                }
                localMapPathLookup.Add(replacement.FilePath, replacement);
                AddToHashLookups(replacement);
                if (!localMapIdLookup.TryGetValue(replacement.id, out var replacementMapsById))
                {
                    replacementMapsById = new List<MapMetadata>();
                    localMapIdLookup.Add(replacement.id, replacementMapsById);
                }
                replacementMapsById.Add(replacement);
                MarkDirty();
                return true;
            }
        }

        public bool TryGetArchiveTimestampCache(
            string filePath,
            long fileLength,
            long lastWriteUtcTicks,
            out DateTime? timestampUtc)
        {
            lock (_sync)
            {
                timestampUtc = null;
                if (!localMapPathLookup.TryGetValue(filePath, out var mapMeta) ||
                    !mapMeta.HasCachedArchiveTimestamp ||
                    mapMeta.ArchiveTimestampFileLength != fileLength ||
                    mapMeta.ArchiveTimestampLastWriteUtcTicks != lastWriteUtcTicks)
                {
                    return false;
                }

                if (mapMeta.ArchiveTimestampUtcTicks > DateTime.MaxValue.Ticks)
                {
                    return false;
                }

                if (mapMeta.ArchiveTimestampUtcTicks > 0)
                {
                    timestampUtc = new DateTime(mapMeta.ArchiveTimestampUtcTicks, DateTimeKind.Utc);
                }
                return true;
            }
        }

        public bool SetArchiveTimestampCache(
            string filePath,
            long fileLength,
            long lastWriteUtcTicks,
            DateTime? timestampUtc)
        {
            lock (_sync)
            {
                if (!localMapPathLookup.TryGetValue(filePath, out var mapMeta))
                {
                    return false;
                }

                long timestampTicks = timestampUtc?.Ticks ?? 0;
                if (mapMeta.HasCachedArchiveTimestamp &&
                    mapMeta.ArchiveTimestampFileLength == fileLength &&
                    mapMeta.ArchiveTimestampLastWriteUtcTicks == lastWriteUtcTicks &&
                    mapMeta.ArchiveTimestampUtcTicks == timestampTicks)
                {
                    return false;
                }

                mapMeta.ArchiveTimestampFileLength = fileLength;
                mapMeta.ArchiveTimestampLastWriteUtcTicks = lastWriteUtcTicks;
                mapMeta.ArchiveTimestampUtcTicks = timestampTicks;
                mapMeta.HasCachedArchiveTimestamp = true;
                MarkDirty();
                return true;
            }
        }

        public bool RemoveMapByPath(string filePath)
        {
            lock (_sync)
            {
                if (!localMapPathLookup.TryGetValue(filePath, out var mapMeta))
                {
                    return false;
                }

                localMapPathLookup.Remove(mapMeta.FilePath);
                RemoveFromHashLookups(mapMeta);
                localMapMetadata.Remove(mapMeta);
                if (localMapIdLookup.TryGetValue(mapMeta.id, out var mapsById))
                {
                    mapsById.Remove(mapMeta);
                    if (mapsById.Count == 0)
                    {
                        localMapIdLookup.Remove(mapMeta.id);
                    }
                }
                MarkDirty();
                return true;
            }
        }

        /// Gets locally stored metadata based on map hash.
        /// Returns null if not found
        public MapMetadata? GetFromHash(string hash)
        {
            lock (_sync)
            {
                return localMapHashLookup.TryGetValue(hash, out var metadata) ? metadata : null;
            }
        }

        public List<MapMetadata> GetFromHashAll(string hash)
        {
            lock (_sync)
            {
                return localMapHashAllLookup.TryGetValue(hash, out var maps)
                    ? new List<MapMetadata>(maps)
                    : new List<MapMetadata>();
            }
        }

        private void AddToHashLookups(MapMetadata mapMeta)
        {
            if (!localMapHashAllLookup.TryGetValue(mapMeta.hash, out var maps))
            {
                maps = new List<MapMetadata>();
                localMapHashAllLookup[mapMeta.hash] = maps;
            }
            if (!maps.Contains(mapMeta))
            {
                maps.Add(mapMeta);
            }
            if (!localMapHashLookup.ContainsKey(mapMeta.hash))
            {
                localMapHashLookup[mapMeta.hash] = mapMeta;
            }
        }

        private void RemoveFromHashLookups(MapMetadata mapMeta)
        {
            if (localMapHashAllLookup.TryGetValue(mapMeta.hash, out var maps))
            {
                maps.Remove(mapMeta);
                if (maps.Count == 0)
                {
                    localMapHashAllLookup.Remove(mapMeta.hash);
                }
            }

            if (localMapHashLookup.TryGetValue(mapMeta.hash, out var primary) &&
                ReferenceEquals(primary, mapMeta))
            {
                if (maps != null && maps.Count > 0)
                {
                    localMapHashLookup[mapMeta.hash] = maps[0];
                }
                else
                {
                    localMapHashLookup.Remove(mapMeta.hash);
                }
            }
        }

        public int GetNumberOfMaps()
        {
            lock (_sync)
            {
                return localMapMetadata.Count;
            }
        }

        /// <summary>
        /// Adds map metadata to database.
        /// If the file path is already present or hash is already present, returns false (caller decides how to handle)
        /// </summary>
        /// <param name="mapMeta"></param>
        /// <param name="logger"></param>
        public bool TryAddMap(MapMetadata mapMeta, ILogHandler logger)
        {
            lock (_sync)
            {
                // Remove existing to replace with new
                if (localMapPathLookup.ContainsKey(mapMeta.FilePath))
                {
                    logger.DebugLog(
                        $"Map already exists at file path; skipping duplicate: " +
                        $"'{PathDisplay.Relative(mapMeta.FilePath)}'");
                    return false;
                    // logger.DebugLog($"Removing map with existing path {mapMeta.FilePath}");
                    // localMapMetadata.Remove(localMapPathLookup[mapMeta.FilePath]);
                    // localMapPathLookup.Remove(mapMeta.FilePath);
                }

                if (localMapHashLookup.TryGetValue(mapMeta.hash, out var existingMap))
                {
                    if (existingMap.id == mapMeta.id)
                    {
                        bool newIsActive = !MapVersionHelper.IsArchivePath(mapMeta.FilePath);
                        bool existingIsActive = !MapVersionHelper.IsArchivePath(existingMap.FilePath);
                        bool existingFileExists = File.Exists(existingMap.FilePath);
                        bool newFileExists = File.Exists(mapMeta.FilePath);
                        if ((!existingFileExists && newFileExists) ||
                            (newIsActive && !existingIsActive))
                        {
                            if (ReplaceMapByPath(existingMap.FilePath, mapMeta))
                            {
                                ArchivedToActiveReplacements++;
                                if (!SuppressDetailedPathLogs)
                                {
                                    logger.DebugLog(
                                        $"Replaced archived entry for beatmap ID {mapMeta.id}:\n" +
                                        $"  archived: {PathDisplay.Relative(existingMap.FilePath)}\n" +
                                        $"  active:   {PathDisplay.Relative(mapMeta.FilePath)}");
                                }
                                return true;
                            }

                            logger.ErrorLog(
                                $"Failed to replace archived entry for beatmap ID {mapMeta.id}:\n" +
                                $"  archived: {PathDisplay.Relative(existingMap.FilePath)}\n" +
                                $"  active:   {PathDisplay.Relative(mapMeta.FilePath)}");
                            return false;
                        }

                        // Versions of the same map often share a hash. Keep the first
                        // index entry and let the version history record the other file.
                        SameIdDuplicateHashSkipped++;
                        return true;
                    }

                    string conflictKey = $"{existingMap.FilePath}\0{mapMeta.FilePath}";
                    if (_duplicateHashConflictKeys.Add(conflictKey))
                    {
                        _duplicateHashConflicts.Add((existingMap, mapMeta));
                        CrossIdDuplicateHashConflicts++;
                    }

                    if (!SuppressDetailedPathLogs)
                    {
                        logger.DebugLog(
                            $"Shared hash for map IDs {existingMap.id} and {mapMeta.id}:\n" +
                            $"  {existingMap.id}: {PathDisplay.Relative(existingMap.FilePath)}\n" +
                            $"  {mapMeta.id}: {PathDisplay.Relative(mapMeta.FilePath)}");
                    }
                }

                if (_logVerbose)
                {
                    logger.DebugLog($"Adding map {Path.GetFileNameWithoutExtension(mapMeta.FilePath)}");
                }
                mapMeta.IsSynthriderzDistributed |= SynthriderzDistributionDetector.IsSynthriderzDistributed(
                    mapMeta.FilePath,
                    mapMeta.id,
                    mapMeta.hash);
                mapMeta.PublicationStatusUnknown |= !mapMeta.HasApiStatus && mapMeta.IsSynthriderzDistributed;
                if (mapMeta.VersionNumber <= 0)
                {
                    mapMeta.VersionNumber = MapVersionHelper.GetVersionNumber(mapMeta.FilePath);
                }
                localMapPathLookup.Add(mapMeta.FilePath, mapMeta);
                AddToHashLookups(mapMeta);
                localMapMetadata.Add(mapMeta);
                if (!localMapIdLookup.TryGetValue(mapMeta.id, out var mapsById))
                {
                    mapsById = new List<MapMetadata>();
                    localMapIdLookup.Add(mapMeta.id, mapsById);
                }
                mapsById.Add(mapMeta);

                MarkDirty();
                return true;
            }
        }

        /// Remove maps that aren't in the list of hashes
        public int RemoveMissingHashes(HashSet<string> savedHashes, bool reportEmpty = true)
        {
            const string title =
                "Removing database entries that aren't on the local file system";
            using var operation = new ProgressReporter(
                logger,
                liveProgress: !Console.IsOutputRedirected,
                infoWhenNotLive: true);
            int removed = 0;
            lock (_sync)
            {
                var toRemove = new List<MapMetadata>();
                foreach (var mapMeta in localMapMetadata)
                {
                    if (!savedHashes.Contains(mapMeta.hash))
                    {
                        toRemove.Add(mapMeta);
                    }
                }

                if (toRemove.Count > 0)
                {
                    operation.Start(title);
                }

                foreach (var mapMeta in toRemove)
                {
                    operation.Event(
                        $"Removing database entry for missing file: " +
                        PathDisplay.Relative(mapMeta.FilePath));
                    RemoveMapByPath(mapMeta.FilePath);
                    removed++;
                }
            }

            if (removed == 0 && !reportEmpty)
            {
                operation.SuppressCompletion();
                return removed;
            }

            string summary = removed == 0
                ? "No database entries removed from the local library"
                : $"Removed {Pluralize.Count(removed, "database entry", "database entries")} " +
                  "from the local library";
            operation.Complete(summary, includeElapsed: true);
            return removed;
        }

        private void InfoLog(string message)
        {
            if (logger is IInfoLogHandler info)
            {
                info.InfoLog(message);
            }
            else
            {
                logger.DebugLog(message);
            }
        }

        /// Loads db state from file.
        /// Note: Not done implicitly upon creation!
        public async Task Load()
        {
            await _apiCache.Load();

            if (!File.Exists(GetDbPath()))
            {
                logger.DebugLog("Local library database doesn't exist; creating...");
                if (!await Save(true))
                {
                    logger.ErrorLog("Failed to create a new local database.");
                    return;
                }
            }

            await LoadExisting(loadApiCache: false);
        }

        public async Task LoadExistingIfPresent()
        {
            if (!File.Exists(GetDbPath()))
            {
                return;
            }

            await LoadExisting();
        }

        public ContentRootState EnsureContentRootState(string? rootPath = null)
        {
            string fullPath = Path.GetFullPath(rootPath ?? FileUtils.SynthCustomContentDir);
            lock (_sync)
            {
                if (ContentRoot != null &&
                    string.Equals(ContentRoot.RootPath, fullPath, StringComparison.OrdinalIgnoreCase))
                {
                    return ContentRoot;
                }
            }

            ContentRootState state = ContentRootProbe.Probe(fullPath, logger);
            lock (_sync)
            {
                ContentRoot = state;
                MarkDirty();
            }
            return state;
        }

        public void InvalidateContentRootState()
        {
            lock (_sync)
            {
                if (ContentRoot != null)
                {
                    ContentRoot = null;
                    MarkDirty();
                }
            }
        }

        public Task<bool> LoadApiCacheExisting(bool logMessages = true) =>
            _apiCache.LoadExisting(logMessages);

        public Task<bool> SaveApiCache(bool force = false) =>
            _apiCache.Save(force);

        public async Task<bool> LoadExisting(
            bool logMessages = true,
            bool loadApiCache = true)
        {
            if (loadApiCache)
            {
                await _apiCache.LoadExisting(logMessages);
            }

            string dbPath = Path.GetFullPath(GetDbPath());
            string displayPath = PathDisplay.Abbreviate(dbPath);
            bool databaseExists = File.Exists(dbPath);
            using ProgressReporter? operation = logMessages
                ? new ProgressReporter(
                    logger,
                    liveProgress: !Console.IsOutputRedirected,
                    infoWhenNotLive: true)
                : null;
            bool loaded = false;
            await _saveGate.WaitAsync();
            try
            {
                if (File.Exists(dbPath))
                {
                    LibrarySnapshot? snapshot = SqliteDatabaseStore.ReadLibrary(dbPath, logger);
                    if (snapshot == null && File.Exists(dbPath + ".bak"))
                    {
                        snapshot = SqliteDatabaseStore.ReadLibrary(dbPath + ".bak", logger);
                        if (snapshot != null)
                        {
                            TryRestoreBackup(dbPath);
                        }
                    }

                    if (snapshot != null)
                    {
                        lock (_sync)
                        {
                            ApplyLoadedSnapshot(snapshot);
                            _isDirty = false;
                            _dirtyVersion = 0;
                        }
                        loaded = true;
                    }
                    else
                    {
                        logger.ErrorLog($"Failed to read local database {Path.GetFileName(dbPath)}.");
                    }
                }
            }
            finally
            {
                _saveGate.Release();
            }

            operation?.Complete(
                loaded
                    ? $"Loaded local library database from \"{displayPath}\""
                    : databaseExists
                        ? $"Failed to load local library database from \"{displayPath}\""
                        : $"Local library database not found at \"{displayPath}\"",
                includeElapsed: true);
            if (!loaded && databaseExists)
            {
                logger.ErrorLog("Failed to load local database and no backup is available.");
            }
            return loaded;
        }

        private void ApplyLoadedSnapshot(LibrarySnapshot snapshot)
        {
            localMapMetadata = snapshot.Maps ?? new List<MapMetadata>();
            contentFiles = snapshot.ContentFiles ?? new List<ContentFileRecord>();
            mapVersions = snapshot.MapVersions ?? new List<MapVersionRecord>();
            mapVersionEvents = snapshot.MapVersionEvents ?? new List<MapVersionEvent>();
            pendingSynthDbUpdates = snapshot.PendingSynthDbUpdates ?? new List<PendingSynthDbUpdate>();
            ContentRoot = snapshot.ContentRoot;
            int storedVersion = snapshot.SchemaVersion;
            SchemaVersion = StateSchema.Migrate(storedVersion);
            if (StateSchema.NeedsMigration(storedVersion))
            {
                MarkDirty();
                logger.DebugLog(
                    $"Migrated local database schema {storedVersion} -> {SchemaVersion}.");
            }
            RebuildLookups();
        }

        private static void TryRestoreBackup(string dbPath)
        {
            try
            {
                File.Copy(dbPath + ".bak", dbPath, overwrite: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        private void RebuildLookups()
        {
            localMapPathLookup.Clear();
            localMapHashLookup.Clear();
            localMapHashAllLookup.Clear();
            localMapIdLookup.Clear();
            foreach (var mapMeta in localMapMetadata)
            {
                localMapPathLookup[mapMeta.FilePath] = mapMeta;
                AddToHashLookups(mapMeta);
                if (!localMapIdLookup.TryGetValue(mapMeta.id, out var mapsById))
                {
                    mapsById = new List<MapMetadata>();
                    localMapIdLookup.Add(mapMeta.id, mapsById);
                }
                mapsById.Add(mapMeta);
            }

            RebuildContentFileIndexes();
        }

        private void RebuildContentFileIndexes()
        {
            contentFilesBySha256.Clear();
            contentFilesByMd5Length.Clear();
            foreach (ContentFileRecord file in contentFiles)
            {
                AddContentFileToIndex(file);
            }
        }

        private void AddContentFileToIndex(ContentFileRecord file)
        {
            if (!string.IsNullOrWhiteSpace(file.Sha256))
            {
                if (!contentFilesBySha256.TryGetValue(file.Sha256, out List<ContentFileRecord>? bySha))
                {
                    bySha = new List<ContentFileRecord>();
                    contentFilesBySha256[file.Sha256] = bySha;
                }
                bySha.Add(file);
            }

            if (!string.IsNullOrWhiteSpace(file.Md5))
            {
                var key = (file.ContentType, file.Md5, file.Length);
                if (!contentFilesByMd5Length.TryGetValue(key, out List<ContentFileRecord>? byMd5))
                {
                    byMd5 = new List<ContentFileRecord>();
                    contentFilesByMd5Length[key] = byMd5;
                }
                byMd5.Add(file);
            }
        }

        private void RemoveContentFileFromIndex(ContentFileRecord file)
        {
            if (!string.IsNullOrWhiteSpace(file.Sha256) &&
                contentFilesBySha256.TryGetValue(file.Sha256, out List<ContentFileRecord>? bySha))
            {
                bySha.Remove(file);
                if (bySha.Count == 0)
                {
                    contentFilesBySha256.Remove(file.Sha256);
                }
            }

            if (!string.IsNullOrWhiteSpace(file.Md5))
            {
                var key = (file.ContentType, file.Md5, file.Length);
                if (contentFilesByMd5Length.TryGetValue(key, out List<ContentFileRecord>? byMd5))
                {
                    byMd5.Remove(file);
                    if (byMd5.Count == 0)
                    {
                        contentFilesByMd5Length.Remove(key);
                    }
                }
            }
        }

        /// Saves db state to file
        /// Returns true if successful, false if not
        public async Task<bool> Save(bool force = false, bool reportProgress = true)
        {
            await _saveGate.WaitAsync();
            bool reportedSaveStatus = false;
            int reportedMapCount = 0;
            Stopwatch? saveTimer = null;
            try
            {
                bool writeSucceeded = true;
                lock (_sync)
                {
                    SchemaVersion = StateSchema.Migrate(SchemaVersion);
                    bool localDirty = force || _isDirty || !File.Exists(GetDbPath());
                    if (localDirty)
                    {
                        if (!_localDatabaseBackupCreated)
                        {
                            _localDatabaseBackupCreated = true;
                            DatabaseBackup.CreateIfChanged(GetDbPath(), logger);
                        }

                        long dirtyVersion = _dirtyVersion;
                        reportedMapCount = localMapMetadata.Count;
                        reportedSaveStatus = reportProgress && ReportSaveStatus(reportedMapCount);
                        saveTimer = Stopwatch.StartNew();
                        writeSucceeded = SqliteDatabaseStore.WriteLibrary(
                            GetDbPath(),
                            new LibrarySnapshot
                            {
                                Maps = new List<MapMetadata>(localMapMetadata),
                                ContentFiles = new List<ContentFileRecord>(contentFiles),
                                ContentRoot = ContentRoot,
                                MapVersions = new List<MapVersionRecord>(mapVersions),
                                MapVersionEvents = new List<MapVersionEvent>(mapVersionEvents),
                                PendingSynthDbUpdates = new List<PendingSynthDbUpdate>(pendingSynthDbUpdates),
                                SchemaVersion = SchemaVersion,
                            },
                            logger);
                        if (writeSucceeded && _dirtyVersion == dirtyVersion)
                        {
                            _isDirty = false;
                        }
                    }
                }

                if (!writeSucceeded)
                {
                    ReportSaveCompleted(reportedSaveStatus, reportedMapCount, saveTimer, success: false);
                    return false;
                }

                bool cacheSaved = await _apiCache.Save(force);
                ReportSaveCompleted(reportedSaveStatus, reportedMapCount, saveTimer, cacheSaved);
                return cacheSaved;
            }
            catch (Exception e)
            {
                logger.ErrorLog("Failed to save db: " + e.Message);
                ReportSaveCompleted(reportedSaveStatus, reportedMapCount, saveTimer, success: false);
                return false;
            }
            finally
            {
                _saveGate.Release();
            }
        }

        private bool ReportSaveStatus(int mapCount)
        {
#if UNITY_2021_3_OR_NEWER
            logger.DebugLog($"Saving db {Id} ({mapCount} beatmaps)");
            return false;
#else
            var progress = new ProgressReporter(logger);
            if (progress.IsLive)
            {
                _saveProgress = progress;
                progress.Status(
                    $"Saving local database ({NumberFormatter.FormatCount(mapCount)} beatmaps)...");
                return true;
            }

            if ((DateTime.UtcNow - _lastSaveLogUtc).TotalSeconds < 30)
            {
                return false;
            }
            logger.DebugLog($"Saving db {Id} ({mapCount} beatmaps)");
            _lastSaveLogUtc = DateTime.UtcNow;
            return false;
#endif
        }

        private void ReportSaveCompleted(
            bool reportedSaveStatus,
            int mapCount,
            Stopwatch? saveTimer,
            bool success)
        {
            ProgressReporter? progress = _saveProgress;
            _saveProgress = null;
            if (!reportedSaveStatus || progress == null)
            {
                return;
            }

            string elapsed = NumberFormatter.FormatDuration(saveTimer?.Elapsed ?? TimeSpan.Zero);
            string message = success
                ? $"Saved local database ({NumberFormatter.FormatCount(mapCount)} beatmaps) in {elapsed}s."
                : $"Failed to save local database ({NumberFormatter.FormatCount(mapCount)} beatmaps) after {elapsed}s.";
            progress.Complete(message);
        }

        private string GetDbPath()
        {
            return _databasePath ?? FileUtils.GetLocalDatabasePath();
        }

        public void SetLastDownloadedTime(DateTime lastDownloadedTime) =>
            _apiCache.SetLastDownloadedTime(lastDownloadedTime);

        public DateTime GetLastDownloadedTime() =>
            _apiCache.GetLastDownloadedTime();
    }
}
