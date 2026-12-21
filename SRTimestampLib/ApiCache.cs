using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SRTimestampLib.Models;

#nullable enable

namespace SRTimestampLib
{
    /// <summary>
    /// API responses that are not tied to one Synth Riders installation: which beatmap
    /// IDs were confirmed available or missing, cached marker sets, and the last download
    /// cutoff. Stored beside, not inside, the per-library map database.
    /// </summary>
    internal sealed class ApiCache
    {
        [JsonIgnore]
        private const string LEGACY_DATABASE_NAME = "SRQD_local.db";

        [JsonIgnore]
        private readonly ISRLogHandler _logger;

        [JsonIgnore]
        private readonly string _path;

        [JsonIgnore]
        private readonly bool _allowLegacyMigration;

        [JsonIgnore]
        private readonly object _sync = new();

        [JsonIgnore]
        private readonly SemaphoreSlim _saveGate = new(1, 1);

        [JsonIgnore]
        private bool _isDirty;

        [JsonIgnore]
        private long _dirtyVersion;

        [JsonProperty]
        private HashSet<int> confirmedMissingApiMapIds = new();

        [JsonProperty]
        private HashSet<int> confirmedAvailableApiMapIds = new();

        [JsonProperty]
        private Dictionary<string, List<string>> songMarkersByFileName =
            new(StringComparer.OrdinalIgnoreCase);

        [JsonProperty]
        public long LastFetchTimestampSec { get; private set; }

        [JsonProperty]
        public int SchemaVersion { get; private set; }

        [JsonProperty]
        private List<VoteIdentity> voteIdentities = new();

        [JsonProperty]
        private List<VoteHistoryBucket> voteHistory = new();

        [JsonProperty]
        private List<MapperSnapshot> mapperHistory = new();

        [JsonProperty]
        private List<ContentTombstone> removedContent = new();

        [JsonProperty]
        private List<ContentMetadataSnapshot> contentMetadata = new();

        [JsonProperty]
        private List<ResolvedTimestampRecord> resolvedTimestamps = new();

        [JsonProperty]
        private List<ContentOverride> contentOverrides = new();

        public ApiCache(ISRLogHandler logger, string? path = null)
        {
            _logger = logger;
            _path = string.IsNullOrWhiteSpace(path)
                ? FileUtils.GetApiCachePath()
                : Path.GetFullPath(path);
            _allowLegacyMigration = string.Equals(
                _path,
                Path.GetFullPath(FileUtils.GetApiCachePath()),
                StringComparison.OrdinalIgnoreCase);
        }

        public ContentMetadataSnapshot? GetContentMetadata(string contentKey)
        {
            lock (_sync)
            {
                ContentMetadataSnapshot? snapshot = contentMetadata.FirstOrDefault(candidate =>
                    string.Equals(candidate.ContentKey, contentKey, StringComparison.OrdinalIgnoreCase));
                return snapshot == null
                    ? null
                    : ApplyOverride(snapshot, GetContentOverrideUnsafe(
                        snapshot.ContentType,
                        snapshot.SiteId));
            }
        }

        public List<ContentMetadataSnapshot> GetContentMetadataCopy()
        {
            lock (_sync)
            {
                return contentMetadata
                    .Select(snapshot => ApplyOverride(snapshot, GetContentOverrideUnsafe(
                        snapshot.ContentType,
                        snapshot.SiteId)))
                    .ToList();
            }
        }

        public ResolvedTimestampRecord? GetResolvedTimestamp(string timestampKey)
        {
            if (string.IsNullOrWhiteSpace(timestampKey))
            {
                return null;
            }

            lock (_sync)
            {
                return resolvedTimestamps.FirstOrDefault(record =>
                    string.Equals(record.TimestampKey, timestampKey, StringComparison.OrdinalIgnoreCase));
            }
        }

        public List<ResolvedTimestampRecord> GetResolvedTimestampsCopy()
        {
            lock (_sync)
            {
                return new List<ResolvedTimestampRecord>(resolvedTimestamps);
            }
        }

        /// <summary>
        /// Stores the first resolved timestamp for a file. Existing records are immutable.
        /// </summary>
        public bool RecordResolvedTimestamp(ResolvedTimestampRecord record)
        {
            if (string.IsNullOrWhiteSpace(record.TimestampKey) ||
                record.TimestampUtc == default)
            {
                return false;
            }

            lock (_sync)
            {
                if (resolvedTimestamps.Any(existing =>
                        string.Equals(
                            existing.TimestampKey,
                            record.TimestampKey,
                            StringComparison.OrdinalIgnoreCase)))
                {
                    return false;
                }

                resolvedTimestamps.Add(record);
                MarkDirty();
                return true;
            }
        }

        public ContentOverride? GetContentOverride(ContentType type, int siteId)
        {
            lock (_sync)
            {
                return GetContentOverrideUnsafe(type, siteId);
            }
        }

        public List<ContentOverride> GetContentOverridesCopy()
        {
            lock (_sync)
            {
                return new List<ContentOverride>(contentOverrides);
            }
        }

        public bool SetContentOverride(ContentOverride contentOverride)
        {
            if (contentOverride.SiteId <= 0 ||
                (string.IsNullOrWhiteSpace(contentOverride.Title) &&
                 string.IsNullOrWhiteSpace(contentOverride.Artist) &&
                 string.IsNullOrWhiteSpace(contentOverride.Mapper) &&
                 string.IsNullOrWhiteSpace(contentOverride.Name) &&
                 string.IsNullOrWhiteSpace(contentOverride.Author)))
            {
                return false;
            }

            string contentKey = DownloadPolicy.FormatContentKey(
                contentOverride.ContentType,
                contentOverride.SiteId);
            contentOverride.ContentKey = contentKey;
            contentOverride.UpdatedAtUtc = DateTime.UtcNow;
            lock (_sync)
            {
                ContentOverride? existing = contentOverrides.FirstOrDefault(candidate =>
                    string.Equals(candidate.ContentKey, contentKey, StringComparison.OrdinalIgnoreCase));
                if (existing == null)
                {
                    contentOverrides.Add(contentOverride);
                }
                else
                {
                    existing.Title = contentOverride.Title ?? existing.Title;
                    existing.Artist = contentOverride.Artist ?? existing.Artist;
                    existing.Mapper = contentOverride.Mapper ?? existing.Mapper;
                    existing.Name = contentOverride.Name ?? existing.Name;
                    existing.Author = contentOverride.Author ?? existing.Author;
                    existing.UpdatedAtUtc = contentOverride.UpdatedAtUtc;
                }
                MarkDirty();
                return true;
            }
        }

        public bool ClearContentOverride(ContentType type, int siteId)
        {
            string contentKey = DownloadPolicy.FormatContentKey(type, siteId);
            lock (_sync)
            {
                int removed = contentOverrides.RemoveAll(candidate =>
                    string.Equals(candidate.ContentKey, contentKey, StringComparison.OrdinalIgnoreCase));
                if (removed > 0)
                {
                    MarkDirty();
                }
                return removed > 0;
            }
        }

        private ContentOverride? GetContentOverrideUnsafe(ContentType type, int siteId)
        {
            if (siteId <= 0)
            {
                return null;
            }

            string contentKey = DownloadPolicy.FormatContentKey(type, siteId);
            return contentOverrides.FirstOrDefault(candidate =>
                string.Equals(candidate.ContentKey, contentKey, StringComparison.OrdinalIgnoreCase));
        }

        private static ContentMetadataSnapshot ApplyOverride(
            ContentMetadataSnapshot snapshot,
            ContentOverride? contentOverride)
        {
            ContentMetadataSnapshot copy = snapshot.Clone();
            if (contentOverride == null)
            {
                return copy;
            }

            if (!string.IsNullOrWhiteSpace(contentOverride.Title))
            {
                copy.Title = contentOverride.Title;
            }
            if (!string.IsNullOrWhiteSpace(contentOverride.Artist))
            {
                copy.Artist = contentOverride.Artist;
            }
            if (!string.IsNullOrWhiteSpace(contentOverride.Mapper))
            {
                copy.Mapper = contentOverride.Mapper;
            }
            if (!string.IsNullOrWhiteSpace(contentOverride.Name))
            {
                copy.Name = contentOverride.Name;
            }
            if (!string.IsNullOrWhiteSpace(contentOverride.Author))
            {
                copy.Username = contentOverride.Author;
            }
            return copy;
        }

        public bool RecordContentMetadata(ContentMetadataSnapshot snapshot)
        {
            if (string.IsNullOrWhiteSpace(snapshot.ContentKey) || snapshot.SiteId <= 0)
            {
                return false;
            }

            lock (_sync)
            {
                ContentMetadataSnapshot? existing = contentMetadata.FirstOrDefault(candidate =>
                    string.Equals(candidate.ContentKey, snapshot.ContentKey, StringComparison.OrdinalIgnoreCase));
                if (existing == null)
                {
                    contentMetadata.Add(snapshot);
                    MarkDirty();
                    return true;
                }

                bool changed =
                    existing.SiteVersion != snapshot.SiteVersion ||
                    !string.Equals(existing.SiteHash, snapshot.SiteHash, StringComparison.OrdinalIgnoreCase) ||
                    existing.Published != snapshot.Published ||
                    existing.IsDraft != snapshot.IsDraft ||
                    existing.UpdatedAtUtc != snapshot.UpdatedAtUtc ||
                    (snapshot.CdnLastModifiedUtc.HasValue &&
                     existing.CdnLastModifiedUtc != snapshot.CdnLastModifiedUtc) ||
                    (snapshot.CdnNewestLastModifiedUtc.HasValue &&
                     existing.CdnNewestLastModifiedUtc != snapshot.CdnNewestLastModifiedUtc) ||
                    (snapshot.CdnSize.HasValue && existing.CdnSize != snapshot.CdnSize) ||
                    (!string.IsNullOrEmpty(snapshot.CdnETag) &&
                     !string.Equals(existing.CdnETag, snapshot.CdnETag, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrEmpty(snapshot.CdnFileName) &&
                     !string.Equals(existing.CdnFileName, snapshot.CdnFileName, StringComparison.OrdinalIgnoreCase)) ||
                    existing.FetchedAtUtc != snapshot.FetchedAtUtc ||
                    !string.Equals(existing.MetadataJson, snapshot.MetadataJson, StringComparison.Ordinal);
                existing.ContentType = snapshot.ContentType;
                existing.SiteVersion = snapshot.SiteVersion;
                existing.SiteHash = snapshot.SiteHash;
                existing.Published = snapshot.Published;
                existing.IsDraft = snapshot.IsDraft;
                existing.BeatSaberConvert = snapshot.BeatSaberConvert;
                existing.Automapper = snapshot.Automapper;
                existing.Title = snapshot.Title;
                existing.Name = snapshot.Name;
                existing.Artist = snapshot.Artist;
                existing.Mapper = snapshot.Mapper;
                existing.Duration = snapshot.Duration;
                existing.Difficulties = snapshot.Difficulties;
                existing.Filename = snapshot.Filename;
                existing.FilenameOriginal = snapshot.FilenameOriginal;
                existing.Description = snapshot.Description;
                existing.YoutubeUrl = snapshot.YoutubeUrl;
                existing.CoverUrl = snapshot.CoverUrl;
                existing.CoverVersion = snapshot.CoverVersion;
                existing.DownloadCount = snapshot.DownloadCount;
                existing.UpvoteCount = snapshot.UpvoteCount;
                existing.DownvoteCount = snapshot.DownvoteCount;
                existing.VoteDiff = snapshot.VoteDiff;
                existing.Score = snapshot.Score;
                existing.Rating = snapshot.Rating;
                existing.UserId = snapshot.UserId;
                existing.Username = snapshot.Username;
                existing.PublishedAtUtc = snapshot.PublishedAtUtc;
                existing.UpdatedAtUtc = snapshot.UpdatedAtUtc;
                existing.CreatedAtUtc = snapshot.CreatedAtUtc;
                existing.UploadedAtUtc = snapshot.UploadedAtUtc;
                existing.CdnLastModifiedUtc = snapshot.CdnLastModifiedUtc ?? existing.CdnLastModifiedUtc;
                existing.CdnNewestLastModifiedUtc =
                    snapshot.CdnNewestLastModifiedUtc ?? existing.CdnNewestLastModifiedUtc;
                existing.CdnETag = snapshot.CdnETag ?? existing.CdnETag;
                existing.CdnSize = snapshot.CdnSize ?? existing.CdnSize;
                existing.CdnFileName = snapshot.CdnFileName ?? existing.CdnFileName;
                existing.FetchedAtUtc = snapshot.FetchedAtUtc;
                existing.MetadataJson = snapshot.MetadataJson;
                if (changed)
                {
                    MarkDirty();
                }
                return changed;
            }
        }

        public ContentTombstone? GetContentTombstone(ContentType type, int id)
        {
            lock (_sync)
            {
                return removedContent.FirstOrDefault(entry =>
                    entry.ContentType == type && entry.ContentId == id);
            }
        }

        public bool IsContentRemoved(ContentType type, int id)
        {
            lock (_sync)
            {
                return removedContent.Any(entry =>
                    entry.ContentType == type && entry.ContentId == id && entry.DoNotCheck);
            }
        }

        public bool MarkContentRemoved(ContentType type, int id, DateTime removedAtUtc)
        {
            if (id <= 0)
            {
                return false;
            }

            removedAtUtc = DateTime.SpecifyKind(removedAtUtc, DateTimeKind.Utc);
            lock (_sync)
            {
                ContentTombstone? existing = removedContent.FirstOrDefault(entry =>
                    entry.ContentType == type && entry.ContentId == id);
                if (existing != null)
                {
                    existing.RemovedAtUtc = removedAtUtc;
                    existing.DoNotCheck = true;
                }
                else
                {
                    removedContent.Add(new ContentTombstone
                    {
                        ContentType = type,
                        ContentId = id,
                        RemovedAtUtc = removedAtUtc,
                        DoNotCheck = true,
                    });
                }
                MarkDirty();
                return true;
            }
        }

        public bool ClearContentTombstone(ContentType type, int id)
        {
            lock (_sync)
            {
                int removed = removedContent.RemoveAll(entry =>
                    entry.ContentType == type && entry.ContentId == id);
                if (removed > 0)
                {
                    MarkDirty();
                    return true;
                }
                return false;
            }
        }

        public int ClearContentTombstones(ContentType type)
        {
            lock (_sync)
            {
                int removed = removedContent.RemoveAll(entry => entry.ContentType == type);
                if (removed > 0)
                {
                    MarkDirty();
                }
                return removed;
            }
        }

        public bool ReplaceConfirmedMissingApiMapIds(IEnumerable<int> ids)
        {
            lock (_sync)
            {
                var next = ids.Where(id => id > 0).ToHashSet();
                if (next.SetEquals(confirmedMissingApiMapIds))
                {
                    return false;
                }

                confirmedMissingApiMapIds.Clear();
                confirmedMissingApiMapIds.UnionWith(next);
                confirmedAvailableApiMapIds.ExceptWith(next);
                MarkDirty();
                return true;
            }
        }

        public HashSet<int> GetConfirmedMissingApiMapIdsCopy()
        {
            lock (_sync)
            {
                return new HashSet<int>(confirmedMissingApiMapIds);
            }
        }

        public bool IsApiMapConfirmedMissing(int id)
        {
            lock (_sync)
            {
                return id > 0 && confirmedMissingApiMapIds.Contains(id);
            }
        }

        public bool IsApiMapConfirmedAvailable(int id)
        {
            lock (_sync)
            {
                return id > 0 && confirmedAvailableApiMapIds.Contains(id);
            }
        }

        public bool RecordCdnMetadata(
            ContentType contentType,
            int siteId,
            DateTimeOffset lastModifiedUtc,
            string? etag,
            long size,
            string? fileName)
        {
            if (siteId <= 0)
            {
                return false;
            }

            string contentKey = DownloadPolicy.FormatContentKey(contentType, siteId);
            DateTime timestampUtc = lastModifiedUtc.UtcDateTime;
            lock (_sync)
            {
                ContentMetadataSnapshot? existing = contentMetadata.FirstOrDefault(candidate =>
                    string.Equals(candidate.ContentKey, contentKey, StringComparison.OrdinalIgnoreCase));
                bool changed = false;
                if (existing == null)
                {
                    existing = new ContentMetadataSnapshot
                    {
                        ContentKey = contentKey,
                        ContentType = contentType,
                        SiteId = siteId,
                        FetchedAtUtc = DateTime.UtcNow,
                    };
                    contentMetadata.Add(existing);
                    changed = true;
                }

                if (!existing.CdnLastModifiedUtc.HasValue ||
                    timestampUtc < existing.CdnLastModifiedUtc.Value)
                {
                    existing.CdnLastModifiedUtc = timestampUtc;
                    changed = true;
                }
                if (!existing.CdnNewestLastModifiedUtc.HasValue ||
                    timestampUtc > existing.CdnNewestLastModifiedUtc.Value)
                {
                    existing.CdnNewestLastModifiedUtc = timestampUtc;
                    changed = true;
                }
                if (!string.Equals(existing.CdnETag, etag, StringComparison.OrdinalIgnoreCase))
                {
                    existing.CdnETag = etag;
                    changed = true;
                }
                if (existing.CdnSize != size)
                {
                    existing.CdnSize = size;
                    changed = true;
                }
                if (!string.Equals(existing.CdnFileName, fileName, StringComparison.OrdinalIgnoreCase))
                {
                    existing.CdnFileName = fileName;
                    changed = true;
                }

                if (changed)
                {
                    MarkDirty();
                }
                return changed;
            }
        }

        public bool RecordVoteObservation(
            ContentItem item,
            ContentType type,
            DateTime observedAtUtc)
        {
            if (item.id <= 0)
            {
                return false;
            }

            observedAtUtc = DateTime.SpecifyKind(observedAtUtc, DateTimeKind.Utc);
            string contentKey = DownloadPolicy.FormatContentKey(type, item.id);
            string voteIdentityId = VoteIdentityKey.Create(
                contentKey,
                item.version,
                item.hash,
                item.updated_at);
            DateTime bucketStartUtc = VoteIdentityKey.GetBucketStartUtc(observedAtUtc);

            lock (_sync)
            {
                VoteIdentity? identity = voteIdentities.FirstOrDefault(entry =>
                    entry.VoteIdentityId == voteIdentityId);
                if (identity == null)
                {
                    identity = new VoteIdentity
                    {
                        VoteIdentityId = voteIdentityId,
                        ContentKey = contentKey,
                        ContentType = type,
                        SiteId = item.id,
                        SiteVersion = item.version,
                        SiteHash = item.hash,
                        SiteUpdatedAtUtc = item.updated_at,
                        FirstSeenAtUtc = observedAtUtc,
                    };
                    voteIdentities.Add(identity);
                }

                identity.LastSeenAtUtc = observedAtUtc;
                foreach (VoteIdentity other in voteIdentities.Where(entry =>
                    entry.ContentKey == contentKey && entry != identity && entry.IsCurrent))
                {
                    other.IsCurrent = false;
                }
                identity.IsCurrent = true;

                VoteHistoryBucket? bucket = voteHistory.FirstOrDefault(entry =>
                    entry.ContentKey == contentKey &&
                    entry.VoteIdentityId == voteIdentityId &&
                    entry.BucketStartUtc == bucketStartUtc);
                if (bucket == null)
                {
                    bucket = new VoteHistoryBucket
                    {
                        ContentKey = contentKey,
                        VoteIdentityId = voteIdentityId,
                        BucketStartUtc = bucketStartUtc,
                        PreviousCheckedAtUtc = observedAtUtc,
                        ObservedAtUtc = observedAtUtc,
                        LastObservedAtUtc = observedAtUtc,
                    };
                    voteHistory.Add(bucket);
                }
                else
                {
                    bucket.PreviousCheckedAtUtc = bucket.LastObservedAtUtc;
                }

                bucket.UpvoteCount = item.upvote_count;
                bucket.DownvoteCount = item.downvote_count;
                bucket.VoteDiff = item.vote_diff;
                bucket.DownloadCount = item.download_count;
                bucket.Rating = double.TryParse(
                    item.rating,
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out double rating)
                    ? rating
                    : null;
                bucket.Score = item.score;
                bucket.LastObservedAtUtc = observedAtUtc;
                MarkDirty();
                return true;
            }
        }

        public List<VoteIdentity> GetVoteIdentitiesCopy(string contentKey)
        {
            lock (_sync)
            {
                return voteIdentities
                    .Where(entry => string.Equals(
                        entry.ContentKey,
                        contentKey,
                        StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(entry => entry.IsCurrent)
                    .ThenByDescending(entry => entry.LastSeenAtUtc)
                    .ToList();
            }
        }

        public List<VoteHistoryBucket> GetVoteHistoryCopy(string contentKey)
        {
            lock (_sync)
            {
                return voteHistory
                    .Where(entry => string.Equals(
                        entry.ContentKey,
                        contentKey,
                        StringComparison.OrdinalIgnoreCase))
                    .OrderBy(entry => entry.BucketStartUtc)
                    .ToList();
            }
        }

        public bool RecordMapperObservation(MapperItem item, DateTime observedAtUtc)
        {
            int userId = item.user?.id ?? 0;
            if (userId <= 0)
            {
                return false;
            }

            observedAtUtc = DateTime.SpecifyKind(observedAtUtc, DateTimeKind.Utc);
            DateTime bucketStartUtc = VoteIdentityKey.GetBucketStartUtc(observedAtUtc);
            lock (_sync)
            {
                MapperSnapshot? snapshot = mapperHistory.FirstOrDefault(entry =>
                    entry.UserId == userId && entry.BucketStartUtc == bucketStartUtc);
                if (snapshot == null)
                {
                    snapshot = new MapperSnapshot
                    {
                        UserId = userId,
                        BucketStartUtc = bucketStartUtc,
                        ObservedAtUtc = observedAtUtc,
                    };
                    mapperHistory.Add(snapshot);
                }

                snapshot.Username = item.user?.username;
                snapshot.MapperId = item.id;
                snapshot.BeatmapCount = item.beatmap_count;
                snapshot.PlayCount = item.play_count;
                snapshot.PlayCountDaily = item.play_count_daily;
                snapshot.DownloadCount = item.download_count;
                snapshot.UpvoteCount = item.upvote_count;
                snapshot.DownvoteCount = item.downvote_count;
                snapshot.VoteDiff = item.vote_diff;
                snapshot.Rating = double.TryParse(
                    item.rating,
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out double rating)
                    ? rating
                    : null;
                snapshot.Score = item.score;
                snapshot.IsCurated = item.is_curated;
                snapshot.IsHot = item.is_hot;
                snapshot.LastBeatmapAtUtc = ParseUtc(item.last_beatmap_at);
                snapshot.CuratedQualifiedAtUtc = ParseUtc(item.curated_qualified_at);
                snapshot.LastObservedAtUtc = observedAtUtc;
                MarkDirty();
                return true;
            }
        }

        public List<MapperSnapshot> GetMapperSnapshotsCopy()
        {
            lock (_sync)
            {
                return mapperHistory
                    .GroupBy(entry => entry.UserId)
                    .Select(group => group
                        .OrderByDescending(entry => entry.LastObservedAtUtc)
                        .First())
                    .OrderByDescending(entry => entry.IsCurated)
                    .ThenByDescending(entry => entry.IsHot)
                    .ThenBy(entry => entry.Username ?? "")
                    .ToList();
            }
        }

        public MapperSnapshot? GetMapperSnapshotByUserId(int userId)
        {
            if (userId <= 0)
            {
                return null;
            }
            lock (_sync)
            {
                return mapperHistory
                    .Where(entry => entry.UserId == userId)
                    .OrderByDescending(entry => entry.LastObservedAtUtc)
                    .FirstOrDefault();
            }
        }

        public MapperSnapshot? GetMapperSnapshotByUsername(string? username)
        {
            if (string.IsNullOrWhiteSpace(username))
            {
                return null;
            }
            lock (_sync)
            {
                return mapperHistory
                    .Where(entry => string.Equals(
                        entry.Username,
                        username,
                        StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(entry => entry.LastObservedAtUtc)
                    .FirstOrDefault();
            }
        }

        public List<MapperSnapshot> GetMapperHistoryCopy(int userId)
        {
            lock (_sync)
            {
                return mapperHistory
                    .Where(entry => entry.UserId == userId)
                    .OrderBy(entry => entry.BucketStartUtc)
                    .ToList();
            }
        }

        private static DateTime? ParseUtc(string? value) =>
            DateTimeOffset.TryParse(
                value,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal,
                out DateTimeOffset parsed)
                ? parsed.UtcDateTime
                : null;

        public bool SetApiMapAvailability(int id, bool isAvailable)
        {
            lock (_sync)
            {
                if (id <= 0)
                {
                    return false;
                }

                bool changed;
                if (isAvailable)
                {
                    changed = confirmedMissingApiMapIds.Remove(id);
                    changed |= confirmedAvailableApiMapIds.Add(id);
                }
                else
                {
                    changed = confirmedAvailableApiMapIds.Remove(id);
                    changed |= confirmedMissingApiMapIds.Add(id);
                }
                if (changed)
                {
                    MarkDirty();
                }

                return changed;
            }
        }

        public bool SetSongMarkersForFileName(string fileName, IEnumerable<string> markers)
        {
            lock (_sync)
            {
                if (string.IsNullOrWhiteSpace(fileName))
                {
                    return false;
                }

                var existing = songMarkersByFileName.TryGetValue(fileName, out var cachedMarkers)
                    ? cachedMarkers
                    : new List<string>();
                var updated = markers
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (existing.SequenceEqual(updated, StringComparer.OrdinalIgnoreCase))
                {
                    return false;
                }

                if (updated.Count == 0)
                {
                    songMarkersByFileName.Remove(fileName);
                }
                else
                {
                    songMarkersByFileName[fileName] = updated;
                }

                MarkDirty();
                return true;
            }
        }

        public List<string> GetSongMarkersForFileName(string fileName)
        {
            lock (_sync)
            {
                return songMarkersByFileName.TryGetValue(fileName, out var markers)
                    ? new List<string>(markers)
                    : new List<string>();
            }
        }

        public void SetLastDownloadedTime(DateTime lastDownloadedTime)
        {
            lock (_sync)
            {
                DateTimeOffset dto = lastDownloadedTime;
                LastFetchTimestampSec = dto.ToUnixTimeSeconds();
                MarkDirty();
            }
        }

        public DateTime GetLastDownloadedTime()
        {
            lock (_sync)
            {
                return DateTimeOffset.FromUnixTimeSeconds(LastFetchTimestampSec).UtcDateTime;
            }
        }

        public async Task Load()
        {
            if (!File.Exists(_path))
            {
                TryMigrateLegacyCache();
                if (!File.Exists(_path))
                {
                    await Save(force: true);
                }
            }

            await LoadExisting();
        }

        public async Task<bool> LoadExisting(bool logMessages = true)
        {
            bool migrated = false;
            bool loadedSuccessfully = false;
            await _saveGate.WaitAsync();
            try
            {
                ApiCacheSnapshot? snapshot = SqliteDatabaseStore.ReadApiCache(_path, _logger);
                if (snapshot == null && File.Exists(_path + ".bak"))
                {
                    snapshot = SqliteDatabaseStore.ReadApiCache(_path + ".bak", _logger);
                    if (snapshot != null)
                    {
                        TryRestoreBackup();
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
                    loadedSuccessfully = true;
                }
                else
                {
                    ApiCache? loaded = await JsonStateFile.ReadWithBackupAsync<ApiCache>(
                        _path,
                        _logger,
                        restorePrimary: true);
                    if (loaded == null)
                    {
                        if (!TryMigrateLegacyCache())
                        {
                            return false;
                        }
                        loaded = this;
                    }
                    else
                    {
                        migrated = true;
                    }

                    lock (_sync)
                    {
                        ApplyLoadedCache(loaded);
                        _isDirty = false;
                        _dirtyVersion = 0;
                    }
                    loadedSuccessfully = true;
                }
            }
            finally
            {
                _saveGate.Release();
            }

            if (migrated)
            {
                loadedSuccessfully = await Save(force: true);
            }
            if (loadedSuccessfully && logMessages)
            {
                _logger.DebugLog("Loading API cache... API cache loaded");
            }
            return loadedSuccessfully;
        }

        public async Task<bool> Save(bool force = false)
        {
            await _saveGate.WaitAsync();
            try
            {
                bool writeSucceeded;
                lock (_sync)
                {
                    if (!force && !_isDirty)
                    {
                        return true;
                    }
                    SchemaVersion = StateSchema.Migrate(SchemaVersion);
                    long dirtyVersion = _dirtyVersion;
                    writeSucceeded = SqliteDatabaseStore.WriteApiCache(
                        _path,
                        new ApiCacheSnapshot
                        {
                            ConfirmedMissingApiMapIds = new HashSet<int>(confirmedMissingApiMapIds),
                            ConfirmedAvailableApiMapIds = new HashSet<int>(confirmedAvailableApiMapIds),
                            SongMarkersByFileName = new Dictionary<string, List<string>>(
                                songMarkersByFileName,
                                StringComparer.OrdinalIgnoreCase),
                            LastFetchTimestampSec = LastFetchTimestampSec,
                            SchemaVersion = SchemaVersion,
                            VoteIdentities = new List<VoteIdentity>(voteIdentities),
                            VoteHistory = new List<VoteHistoryBucket>(voteHistory),
                            MapperHistory = new List<MapperSnapshot>(mapperHistory),
                            RemovedContent = new List<ContentTombstone>(removedContent),
                            ContentMetadata = new List<ContentMetadataSnapshot>(contentMetadata),
                            ResolvedTimestamps = new List<ResolvedTimestampRecord>(resolvedTimestamps),
                            ContentOverrides = new List<ContentOverride>(contentOverrides),
                        },
                        _logger);
                    if (writeSucceeded && _dirtyVersion == dirtyVersion)
                    {
                        _isDirty = false;
                    }
                }
                return writeSucceeded;
            }
            finally
            {
                _saveGate.Release();
            }
        }

        private void ApplyLoadedSnapshot(ApiCacheSnapshot snapshot)
        {
            confirmedMissingApiMapIds = new(snapshot.ConfirmedMissingApiMapIds);
            confirmedAvailableApiMapIds = new(snapshot.ConfirmedAvailableApiMapIds);
            songMarkersByFileName = new(
                snapshot.SongMarkersByFileName,
                StringComparer.OrdinalIgnoreCase);
            LastFetchTimestampSec = snapshot.LastFetchTimestampSec;
            int storedVersion = snapshot.SchemaVersion;
            SchemaVersion = StateSchema.Migrate(storedVersion);
            if (StateSchema.NeedsMigration(storedVersion))
            {
                MarkDirty();
            }
            voteIdentities = new(snapshot.VoteIdentities);
            voteHistory = new(snapshot.VoteHistory);
            mapperHistory = new(snapshot.MapperHistory);
            removedContent = new(snapshot.RemovedContent);
            contentMetadata = new(snapshot.ContentMetadata);
            resolvedTimestamps = new(snapshot.ResolvedTimestamps);
            contentOverrides = new(snapshot.ContentOverrides);
        }

        private void ApplyLoadedCache(ApiCache loaded)
        {
            ApplyLoadedSnapshot(new ApiCacheSnapshot
            {
                ConfirmedMissingApiMapIds = loaded.confirmedMissingApiMapIds ?? new HashSet<int>(),
                ConfirmedAvailableApiMapIds = loaded.confirmedAvailableApiMapIds ?? new HashSet<int>(),
                SongMarkersByFileName = loaded.songMarkersByFileName ??
                    new Dictionary<string, List<string>>(),
                LastFetchTimestampSec = loaded.LastFetchTimestampSec,
                SchemaVersion = loaded.SchemaVersion,
                VoteIdentities = loaded.voteIdentities ?? new List<VoteIdentity>(),
                VoteHistory = loaded.voteHistory ?? new List<VoteHistoryBucket>(),
                MapperHistory = loaded.mapperHistory ?? new List<MapperSnapshot>(),
                RemovedContent = loaded.removedContent ?? new List<ContentTombstone>(),
                ContentMetadata = loaded.contentMetadata ?? new List<ContentMetadataSnapshot>(),
                ResolvedTimestamps = loaded.resolvedTimestamps ?? new List<ResolvedTimestampRecord>(),
                ContentOverrides = loaded.contentOverrides ?? new List<ContentOverride>(),
            });
        }

        private void TryRestoreBackup()
        {
            try
            {
                File.Copy(_path + ".bak", _path, overwrite: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        private bool TryMigrateLegacyCache()
        {
            if (!_allowLegacyMigration)
            {
                return false;
            }

            string legacyManagerRoot = FileUtils.GetLegacyManagerRoot();
            string legacyManagerCache = string.IsNullOrEmpty(legacyManagerRoot)
                ? ""
                : Path.Combine(legacyManagerRoot, "api-cache.sqlite");
            if (!string.IsNullOrEmpty(legacyManagerCache) &&
                File.Exists(legacyManagerCache))
            {
                try
                {
                    string? directory = Path.GetDirectoryName(_path);
                    if (!string.IsNullOrEmpty(directory))
                    {
                        Directory.CreateDirectory(directory);
                    }
                    File.Copy(legacyManagerCache, _path);
                    _logger.DebugLog($"Copied manager API cache from {legacyManagerCache}.");
                    return true;
                }
                catch (Exception e)
                {
                    _logger.ErrorLog($"Failed to copy the legacy manager API cache: {e.Message}");
                }
            }
            string[] candidates =
            {
                Path.Combine(FileUtils.GetPersistentFolder(), "SRQD_api_cache.db"),
                Path.Combine(FileUtils.GetLegacyPersistentFolder(), "SRQD_api_cache.db"),
                Path.Combine(FileUtils.GetPersistentFolder(), LEGACY_DATABASE_NAME),
                Path.Combine(FileUtils.GetLegacyPersistentFolder(), LEGACY_DATABASE_NAME),
                FileUtils.GetLegacyLocalDatabasePath(),
            };
            foreach (string legacyPath in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!File.Exists(legacyPath))
                {
                    continue;
                }

                try
                {
                    JObject legacy = JObject.Parse(File.ReadAllText(legacyPath));
                    var missing = legacy["confirmedMissingApiMapIds"]?.ToObject<HashSet<int>>()
                        ?? new HashSet<int>();
                    var available = legacy["confirmedAvailableApiMapIds"]?.ToObject<HashSet<int>>()
                        ?? new HashSet<int>();
                    var markers = legacy["songMarkersByFileName"]
                        ?.ToObject<Dictionary<string, List<string>>>()
                        ?? new Dictionary<string, List<string>>();
                    var tombstones = legacy["removedContent"]?.ToObject<List<ContentTombstone>>()
                        ?? new List<ContentTombstone>();
                    long lastFetch = legacy.Value<long?>("LastFetchTimestampSec") ?? 0;

                    if (missing.Count == 0 && available.Count == 0 &&
                        markers.Count == 0 && lastFetch == 0 && tombstones.Count == 0)
                    {
                        continue;
                    }

                    lock (_sync)
                    {
                        confirmedMissingApiMapIds = missing;
                        confirmedAvailableApiMapIds = available;
                        songMarkersByFileName = new(markers, StringComparer.OrdinalIgnoreCase);
                        removedContent = tombstones;
                        LastFetchTimestampSec = lastFetch;
                        MarkDirty();
                    }
                    _logger.DebugLog($"Migrated API cache from {legacyPath}.");
                    return true;
                }
                catch (Exception e)
                {
                    _logger.ErrorLog($"Failed to migrate API cache from legacy database: {e.Message}");
                }
            }
            return false;
        }

        private void MarkDirty()
        {
            _isDirty = true;
            _dirtyVersion++;
        }
    }
}
