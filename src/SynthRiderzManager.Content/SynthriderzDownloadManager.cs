using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;

// Avoid annoying warnings in Unity
#nullable enable

namespace SynthRiderzManager.Content
{
    /// <summary>
    /// Handles map downloads through the Z site
    /// </summary>
    public class SynthriderzDownloadManager
    {
        private bool _logVerbose = false;
        public ILogHandler logger;
        public CustomFileManager customFileManager;

        /// <summary>
        /// Allows library file deletion. Off unless the user passes --purge.
        /// </summary>
        public bool Purge { get; set; }

        protected const int GET_PAGE_TIMEOUT_SEC = 3; // In case the site is down, fail quick
        protected const int GET_MAP_TIMEOUT_SEC = 60;
        protected const int PARALLEL_DOWNLOAD_LIMIT = 10;
        private static readonly Regex ContentHashSuffixRegex = new(
            @"-[0-9a-f]{32}\.synth$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly ConcurrentDictionary<int, MapItem> _mapsByIdCache = new();
        private readonly ConcurrentDictionary<int, byte> _unavailableBeatmapIds = new();
        private readonly ConcurrentDictionary<int, byte> _downloadedBeatmapIds = new();
        private readonly ContentApiSource _contentApiSource;
        private readonly ProgressReporter _progress;

        public SynthriderzDownloadManager(
            ILogHandler logger,
            CustomFileManager customFileManager,
            ContentApiSource? contentApiSource = null)
        {
            this.logger = logger;
            this.customFileManager = customFileManager;
            _contentApiSource = contentApiSource ?? new ContentApiSource();
            _progress = new ProgressReporter(logger);
        }

        public virtual string GetDownloadUrl(MapItem map)
        {
            return _contentApiSource.BaseUrl + map.download_url;
        }

        public virtual string GetDownloadUrl(int id) =>
            $"{_contentApiSource.GetCollectionUrl(ContentType.Map)}/{id}/download";

        public virtual string MapPageUrl =>
            _contentApiSource.GetCollectionUrl(ContentType.Map);

        /// <summary>
        /// Gets the ID of the most recently published beatmap.
        /// </summary>
        public async Task<int?> GetLatestPublishedBeatmapId(CancellationToken cancellationToken = default)
        {
            MapPage? page = await GetMapPage(1, 1, DateTime.UnixEpoch, null, cancellationToken, applyMapFilters: false);
            if (page == null || page.data.Count == 0)
            {
                return null;
            }

            return page.data
                .Where(map => map.published && map.id > 0)
                .Select(map => map.id)
                .DefaultIfEmpty(0)
                .Max();
        }

        /// <summary>
        /// Gets the metadata for a beatmap ID, including unpublished maps when visible through the API.
        /// </summary>
        public async Task<MapItem?> GetMapById(int id, CancellationToken cancellationToken = default)
        {
            var lookup = await LookupMapAvailability(id, cancellationToken);
            return lookup.Map;
        }

        public async Task<Dictionary<int, bool?>> GetMapAvailability(
            IEnumerable<int> mapIds,
            CancellationToken cancellationToken = default,
            int? latestPublishedId = null)
        {
            int[] ids = mapIds.Where(id => id > 0).Distinct().ToArray();
            var availability = new Dictionary<int, bool?>();
            if (ids.Length == 0)
            {
                return availability;
            }

            int? maxPublicId = latestPublishedId;
            if (maxPublicId is int publicId && publicId > 0)
            {
                customFileManager.db.RemoveConfirmedMissingApiMapIdsAbove(publicId);
                ids = ids.Where(id => id <= publicId).ToArray();
                if (ids.Length == 0)
                {
                    return availability;
                }
            }

            int[] cachedMissingIds = ids
                .Where(customFileManager.db.IsApiMapConfirmedMissing)
                .ToArray();
            int[] idsToCheck = ids
                .Where(id => !customFileManager.db.IsApiMapConfirmedMissing(id))
                .ToArray();
            foreach (int cachedId in cachedMissingIds)
            {
                availability[cachedId] = false;
            }

            void ReportMissingIds()
            {
                foreach (int missingId in idsToCheck
                             .Where(id => availability.TryGetValue(id, out bool? available) &&
                                          available == false)
                             .OrderBy(id => id))
                {
                    logger.DebugLog(DescribeMissingBeatmap(missingId));
                }
            }

            if (idsToCheck.Length == 0)
            {
                logger.DebugLog(
                    $"Availability cache: all {Pluralize.Count(ids.Length, "map ID")} " +
                    "already confirmed missing; skipped network check.");
                ReportMissingIds();
                return availability;
            }

            int completed = 0;
            void ReportAvailabilityProgress()
            {
                LogProgress(
                    $"Checking SynthRiderz availability: {completed}/{idsToCheck.Length} " +
                    $"{Pluralize.Word(idsToCheck.Length, "map ID", "map IDs")}",
                    0);
                LogProgress(
                    $"Confirmed missing: {availability.Count(entry => entry.Value == false)}",
                    1);
            }

            ReportAvailabilityProgress();
            try
            {
                for (int offset = 0; offset < idsToCheck.Length; offset += PARALLEL_DOWNLOAD_LIMIT)
                {
                    var batch = idsToCheck.Skip(offset).Take(PARALLEL_DOWNLOAD_LIMIT);
                    var results = await Task.WhenAll(batch.Select(async id =>
                        (Id: id, Lookup: await LookupMapAvailability(id, cancellationToken))));
                    foreach (var result in results)
                    {
                        availability[result.Id] = result.Lookup.IsAvailable;
                    }

                    completed += results.Length;
                    ReportAvailabilityProgress();
                }
            }
            finally
            {
                int newlyMissing = idsToCheck.Count(id =>
                    availability.TryGetValue(id, out bool? available) && available == false);
                string cachedSuffix = cachedMissingIds.Length > 0
                    ? $"; {Pluralize.Count(cachedMissingIds.Length, "cached missing ID")}"
                    : "";
                LogProgress(
                    $"Checked SynthRiderz availability for {idsToCheck.Length} " +
                    $"{Pluralize.Word(idsToCheck.Length, "map ID", "map IDs")}; " +
                    $"{newlyMissing} confirmed missing{cachedSuffix}.",
                    0);
                LogProgress("", 1);
                CompleteProgressLog();
                ReportMissingIds();
            }

            return availability;
        }

        public async Task<HashSet<int>> GetConfirmedMissingMapIds(
            IEnumerable<int> mapIds,
            CancellationToken cancellationToken = default,
            int? latestPublishedId = null)
        {
            Dictionary<int, bool?> availability =
                await GetMapAvailability(mapIds, cancellationToken, latestPublishedId);
            return availability
                .Where(entry => entry.Value == false)
                .Select(entry => entry.Key)
                .ToHashSet();
        }

        private async Task PrefetchMapMetadataAsync(IEnumerable<int> ids, CancellationToken cancellationToken)
        {
            List<int> requestedIds = ids
                .Where(id => id > 0)
                .Distinct()
                .ToList();
            var requested = requestedIds.ToHashSet();
            foreach (MapItem cached in customFileManager.GetCachedApiMapMetadataFromCache()
                         .Where(map => requested.Contains(map.id)))
            {
                _mapsByIdCache.TryAdd(cached.id, cached);
            }
            foreach (int missingId in customFileManager.db.GetConfirmedMissingApiMapIdsCopy())
            {
                _unavailableBeatmapIds.TryAdd(missingId, 0);
            }

            int cacheCountBefore = _mapsByIdCache.Count;
            int unavailableBefore = _unavailableBeatmapIds.Count;
            var pending = requestedIds
                .Where(id => !_mapsByIdCache.ContainsKey(id) && !_unavailableBeatmapIds.ContainsKey(id))
                .ToList();
            if (pending.Count == 0)
            {
                return;
            }

            int completed = 0;
            DateTime lastReport = DateTime.MinValue;
            int NewlyCached() => Math.Max(0, _mapsByIdCache.Count - cacheCountBefore);
            void ReportPrefetchProgress(bool force = false)
            {
                if (!force &&
                    completed < pending.Count &&
                    (DateTime.UtcNow - lastReport).TotalSeconds < 1)
                {
                    return;
                }

                string prefetchStatus = completed >= pending.Count
                    ? $"Prefetched metadata for {pending.Count} {Pluralize.Word(pending.Count, "installed beatmap")}"
                    : $"Prefetching metadata: {completed}/{pending.Count} {Pluralize.Word(pending.Count, "installed beatmap")}";
                LogProgress(prefetchStatus, 0);
                LogProgress(
                    $"Cached map metadata: {_mapsByIdCache.Count} total " +
                    $"({cacheCountBefore} preloaded, {NewlyCached()} new)",
                    1);
                lastReport = DateTime.UtcNow;
            }

            ReportPrefetchProgress(force: true);
            try
            {
                for (int offset = 0; offset < pending.Count; offset += PARALLEL_DOWNLOAD_LIMIT)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        return;
                    }

                    var batch = pending.Skip(offset).Take(PARALLEL_DOWNLOAD_LIMIT).ToList();
                    await Task.WhenAll(batch.Select(id => LookupMapAvailability(id, cancellationToken)));
                    completed += batch.Count;
                    ReportPrefetchProgress();
                }
            }
            finally
            {
                ReportPrefetchProgress(force: true);
                CompleteProgressLog();
                int newlyCached = NewlyCached();
                int withoutMetadata = Math.Max(0, completed - newlyCached);
                int newlyUnavailable = Math.Max(0, _unavailableBeatmapIds.Count - unavailableBefore);
                int lookupErrors = Math.Max(0, withoutMetadata - newlyUnavailable);
                logger.DebugLog(
                    $"Metadata cache: {cacheCountBefore} preloaded + {newlyCached} newly cached " +
                    $"= {_mapsByIdCache.Count} total; {completed}/{pending.Count} IDs attempted, " +
                    $"{withoutMetadata} returned no map metadata " +
                    $"({newlyUnavailable} confirmed missing, {lookupErrors} lookup errors).");
                if (cacheCountBefore > 0)
                {
                    int[] preloadedIds = requestedIds
                        .Where(_mapsByIdCache.ContainsKey)
                        .OrderBy(id => id)
                        .ToArray();
                    string preloadedDetail = preloadedIds.Length > 0
                        ? $"in this scan: {string.Join(", ", preloadedIds.Take(20))}" +
                          (preloadedIds.Length > 20 ? ", ..." : "")
                        : "outside this scan range";
                    logger.DebugLog(
                        $"Preloaded map metadata {preloadedDetail} " +
                        $"({Pluralize.Count(cacheCountBefore, "entry", "entries")} total).");
                }
            }
        }

        private async Task<(MapItem? Map, bool? IsAvailable)> LookupMapAvailability(
            int id,
            CancellationToken cancellationToken)
        {
            if (_unavailableBeatmapIds.ContainsKey(id) ||
                customFileManager.db.IsApiMapConfirmedMissing(id))
            {
                return (null, false);
            }

            if (_mapsByIdCache.TryGetValue(id, out var cachedMap))
            {
                return (cachedMap, true);
            }

            ContentItemResult<MapItem> result = await ContentApiSource.GetItemAsync<MapItem>(
                new Uri($"{MapPageUrl}/{id}"),
                $"beatmap {id}",
                logger,
                cancellationToken,
                GET_PAGE_TIMEOUT_SEC);
            if (result.NotFound)
            {
                _unavailableBeatmapIds.TryAdd(id, 0);
                customFileManager.db.SetApiMapAvailability(id, false);
                return (null, false);
            }
            if (!result.Success || result.Item == null || result.Item.id != id)
            {
                if (result.StatusCode.HasValue)
                {
                    logger.ErrorLog($"Failed to read beatmap {id}: HTTP {(int)result.StatusCode.Value}");
                }
                return (null, null);
            }

            CacheApiMaps(new[] { result.Item });
            return (result.Item, true);
        }

        private void CacheApiMaps(IEnumerable<MapItem> maps)
        {
            var mapList = maps.ToList();
            foreach (var map in mapList)
            {
                if (map.id <= 0)
                {
                    continue;
                }

                if (_mapsByIdCache.TryGetValue(map.id, out MapItem? existing))
                {
                    map.beat_saber_convert |= existing.beat_saber_convert;
                    map.automapper |= existing.automapper;
                }
                _mapsByIdCache[map.id] = map;
                customFileManager.db?.RecordContentMetadata(
                    ContentMetadataSnapshot.FromContentItem(map, ContentType.Map, DateTime.UtcNow));
            }
            customFileManager.CacheApiMapMetadata(mapList);
        }

        public async Task ResolveDuplicateHashConflicts(CancellationToken cancellationToken = default)
        {
            var conflicts = customFileManager.db.GetDuplicateHashConflictsCopy();
            if (conflicts.Count == 0)
            {
                return;
            }

            var availabilityById = new Dictionary<int, (MapItem? Map, bool? IsAvailable)>();
            int processedConflicts = 0;
            void ReportConflictProgress()
            {
                LogProgress(
                    $"Checking duplicate-hash conflicts: {processedConflicts}/{conflicts.Count}",
                    0);
                LogProgress($"Distinct map IDs checked: {availabilityById.Count}", 1);
            }

            async Task<(MapItem? Map, bool? IsAvailable)> GetAvailability(int id)
            {
                if (id <= 0)
                {
                    return (null, null);
                }
                if (!availabilityById.TryGetValue(id, out var availability))
                {
                    availability = await LookupMapAvailability(id, cancellationToken);
                    availabilityById[id] = availability;
                }
                return availability;
            }

            DateTime? GetPublishedAtUtc(MapMetadata localMap, MapItem? apiMap)
            {
                DateTime? publishedAt = apiMap?.GetPublishedAtUtc();
                if (publishedAt.HasValue)
                {
                    return publishedAt;
                }

                return customFileManager.db.GetContentMetadata(
                    DownloadPolicy.FormatContentKey(ContentType.Map, localMap.id))?.PublishedAtUtc;
            }

            bool databaseChanged = false;
            ReportConflictProgress();
            foreach (var conflict in conflicts)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                processedConflicts++;
                ReportConflictProgress();
                var existingAvailability = await GetAvailability(conflict.Existing.id);
                var duplicateAvailability = await GetAvailability(conflict.Duplicate.id);
                if (existingAvailability.IsAvailable == false && duplicateAvailability.IsAvailable == false)
                {
                    LogWarning(
                        $"Neither beatmap ID {conflict.Existing.id} nor ID {conflict.Duplicate.id} is available from the API. " +
                        "No files or database entries were changed. " +
                        $"Files: '{PathDisplay.Relative(conflict.Existing.FilePath)}' and " +
                        $"'{PathDisplay.Relative(conflict.Duplicate.FilePath)}'.");
                    continue;
                }

                var unavailableMaps = new List<MapMetadata>();
                if (existingAvailability.IsAvailable == false)
                {
                    unavailableMaps.Add(conflict.Existing);
                }
                if (duplicateAvailability.IsAvailable == false &&
                    !unavailableMaps.Any(item => string.Equals(
                        item.FilePath,
                        conflict.Duplicate.FilePath,
                        StringComparison.OrdinalIgnoreCase)))
                {
                    unavailableMaps.Add(conflict.Duplicate);
                }

                int movedCount = 0;
                foreach (var unavailable in unavailableMaps)
                {
                    if (MapVersionHelper.IsArchivePath(unavailable.FilePath))
                    {
                        continue;
                    }

                    if (!File.Exists(unavailable.FilePath))
                    {
                        continue;
                    }

                    if (customFileManager.DryRun)
                    {
                        LogWarning(
                            $"Beatmap ID {unavailable.id} is no longer available from the API; " +
                            $"dry run: would move '{PathDisplay.Relative(unavailable.FilePath)}' " +
                            $"to {ArchiveFolders.OldVersions} as an old version.");
                        continue;
                    }

                    bool updatesDatabase = customFileManager.db.GetFromPath(unavailable.FilePath) != null;
                    MapMetadata? replacementMap = ReferenceEquals(unavailable, conflict.Existing)
                        ? conflict.Duplicate
                        : conflict.Existing;
                    var replacementAvailability = ReferenceEquals(unavailable, conflict.Existing)
                        ? duplicateAvailability
                        : existingAvailability;
                    if (replacementAvailability.IsAvailable == false ||
                        !File.Exists(replacementMap.FilePath))
                    {
                        replacementMap = null;
                    }

                    if (MoveFileToArchive(unavailable.FilePath, ArchiveFolders.OldVersions, replacementMap))
                    {
                        movedCount++;
                        databaseChanged |= updatesDatabase;
                        LogWarning(
                            $"Beatmap ID {unavailable.id} is no longer available from the API; " +
                            $"moved '{Path.GetFileName(unavailable.FilePath)}' to {ArchiveFolders.OldVersions} " +
                            "as an old version.");
                        if (updatesDatabase && replacementMap != null)
                        {
                            LogWarning(
                                $"Local database now references surviving beatmap ID {replacementMap.id} at " +
                                $"'{PathDisplay.Relative(replacementMap.FilePath)}'.");
                        }
                    }
                }

                if (existingAvailability.IsAvailable == true && duplicateAvailability.IsAvailable == true)
                {
                    DateTime? existingPublishedAt = GetPublishedAtUtc(
                        conflict.Existing,
                        existingAvailability.Map);
                    DateTime? duplicatePublishedAt = GetPublishedAtUtc(
                        conflict.Duplicate,
                        duplicateAvailability.Map);
                    if (existingPublishedAt.HasValue &&
                        duplicatePublishedAt.HasValue &&
                        existingPublishedAt != duplicatePublishedAt)
                    {
                        MapMetadata keep = existingPublishedAt > duplicatePublishedAt
                            ? conflict.Existing
                            : conflict.Duplicate;
                        MapMetadata archive = ReferenceEquals(keep, conflict.Existing)
                            ? conflict.Duplicate
                            : conflict.Existing;
                        string destination = IsDraftFileName(archive.FilePath)
                            ? ArchiveFolders.OldDrafts
                            : ArchiveFolders.OldVersions;
                        if (!MapVersionHelper.IsArchivePath(archive.FilePath) &&
                            File.Exists(archive.FilePath))
                        {
                            if (customFileManager.DryRun)
                            {
                                LogWarning(
                                    $"Shared hash '{conflict.Existing.hash}': dry run would keep " +
                                    $"ID {keep.id} and move ID {archive.id} " +
                                    $"('{PathDisplay.Relative(archive.FilePath)}') to {destination}.");
                            }
                            else if (MoveFileToArchive(archive.FilePath, destination, keep))
                            {
                                movedCount++;
                                databaseChanged = true;
                                LogWarning(
                                    $"Shared hash '{conflict.Existing.hash}': kept most recently published " +
                                    $"ID {keep.id} and moved older ID {archive.id} " +
                                    $"('{Path.GetFileName(archive.FilePath)}') to {destination}.");
                            }
                        }
                    }
                    else
                    {
                        string existingApiFilename = existingAvailability.Map?.filename ?? "(unknown filename)";
                        string duplicateApiFilename = duplicateAvailability.Map?.filename ?? "(unknown filename)";
                        logger.DebugLog(
                            $"Keeping both available maps with shared hash '{conflict.Existing.hash}' because " +
                            $"publication dates are unavailable or equal: IDs {conflict.Existing.id} " +
                            $"('{existingApiFilename}') and {conflict.Duplicate.id} ('{duplicateApiFilename}').");
                    }
                }
                else if (existingAvailability.IsAvailable == null || duplicateAvailability.IsAvailable == null)
                {
                    string movedMessage = movedCount > 0
                        ? $" Confirmed-unavailable {Pluralize.Word(movedCount, "file")} moved: {movedCount}."
                        : " No files were moved.";
                    LogWarning(
                        $"Could not confirm API availability for both sides of duplicate hash '{conflict.Existing.hash}'. " +
                        $"No automatic decision was made for files with unknown status.{movedMessage} " +
                        $"Files: '{PathDisplay.Relative(conflict.Existing.FilePath)}' (ID {conflict.Existing.id}) and " +
                        $"'{PathDisplay.Relative(conflict.Duplicate.FilePath)}' (ID {conflict.Duplicate.id}).");
                }
            }

            LogProgress(
                $"Checked {processedConflicts}/{conflicts.Count} {Pluralize.Word(conflicts.Count, "duplicate-hash conflict")}",
                0);
            CompleteProgressLog();

            if (databaseChanged && !await customFileManager.db.Save())
            {
                logger.ErrorLog("Failed to save local database after archiving unavailable duplicate-hash maps");
            }
        }

        private void LogWarning(string message)
        {
            if (logger is IWarningLogHandler warningLogger)
            {
                warningLogger.WarningLog(message);
            }
            else
            {
                logger.DebugLog(message);
            }
        }

        public async Task RefreshCachedUnpublishedMapStatuses(CancellationToken cancellationToken = default)
        {
            var apiCachedIds = customFileManager.GetCachedApiMapMetadata()
                .Select(map => map.id)
                .ToHashSet();
            var unpublishedIds = customFileManager.db.GetLocalMapsCopy()
                .Where(map => map.id > 0 && map.HasApiStatus && !map.Published)
                .Select(map => map.id)
                .Distinct()
                .Where(id => !apiCachedIds.Contains(id))
                .ToList();

            if (unpublishedIds.Count == 0)
            {
                return;
            }

            int checkedIds = 0;
            void ReportRefreshProgress()
            {
                LogProgress(
                    $"Refreshing cached unpublished status: {checkedIds}/{unpublishedIds.Count} {Pluralize.Word(unpublishedIds.Count, "map ID", "map IDs")}",
                    0);
            }

            ReportRefreshProgress();
            try
            {
                foreach (int id in unpublishedIds)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        break;
                    }

                    await GetMapById(id, cancellationToken);
                    checkedIds++;
                    ReportRefreshProgress();
                }

                LogProgress(
                    $"Rechecked publication status for {checkedIds}/{unpublishedIds.Count} {Pluralize.Word(unpublishedIds.Count, "map ID", "map IDs")}",
                    0);
            }
            finally
            {
                CompleteProgressLog();
            }

            if (unpublishedIds.Count > 0)
            {
                logger.DebugLog($"Rechecked publication status for {Pluralize.Count(unpublishedIds.Count, "previously unpublished beatmap")}");
            }
        }

        private Task<HashSet<int>> LoadMissingBeatmapIdCache(bool forceProbe)
        {
            if (forceProbe)
            {
                customFileManager.db.ReplaceConfirmedMissingApiMapIds(Array.Empty<int>());
                logger.DebugLog("Reset confirmed missing beatmap ID cache in library.sqlite");
                return Task.FromResult(new HashSet<int>());
            }

            return Task.FromResult(customFileManager.db.GetConfirmedMissingApiMapIdsCopy());
        }

        private Task<bool> SaveMissingBeatmapIdCache(HashSet<int> missingIds)
        {
            customFileManager.db.ReplaceConfirmedMissingApiMapIds(missingIds);
            return Task.FromResult(true);
        }

        public List<(MapItem Draft, MapItem Published)> FindDownloadedDraftsWithPublishedMatches(IEnumerable<MapItem> publishedMaps)
        {
            var publishedByIdentity = new Dictionary<(string Title, string Artist, string Mapper), List<MapItem>>();
            foreach (var map in publishedMaps.Where(map => map.published))
            {
                var identity = GetBeatmapIdentity(map);
                if (!identity.HasValue)
                {
                    continue;
                }

                if (!publishedByIdentity.TryGetValue(identity.Value, out var matches))
                {
                    matches = new List<MapItem>();
                    publishedByIdentity.Add(identity.Value, matches);
                }
                matches.Add(map);
            }

            var duplicates = new List<(MapItem Draft, MapItem Published)>();
            var seenPairs = new HashSet<(int DraftId, int PublishedId)>();
            foreach (var draft in _mapsByIdCache.Values.Where(map =>
                         _downloadedBeatmapIds.ContainsKey(map.id) &&
                         IsDraftFileName(map.filename)))
            {
                var identity = GetBeatmapIdentity(draft);
                if (!identity.HasValue || !publishedByIdentity.TryGetValue(identity.Value, out var matches))
                {
                    continue;
                }

                foreach (var published in matches)
                {
                    if (published.id != draft.id && seenPairs.Add((draft.id, published.id)))
                    {
                        duplicates.Add((draft, published));
                    }
                }
            }

            return duplicates;
        }

        private static (string Title, string Artist, string Mapper)? GetBeatmapIdentity(MapItem map)
        {
            string title = NormalizeIdentityPart(map.title);
            string artist = NormalizeIdentityPart(map.artist);
            string mapper = NormalizeIdentityPart(map.mapper);
            return title.Length > 0 && artist.Length > 0 && mapper.Length > 0
                ? (title, artist, mapper)
                : null;
        }

        private static string NormalizeIdentityPart(string? value) =>
            string.Join(" ", (value ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                .ToUpperInvariant();

        private static bool IsDraftFileName(string? fileName) =>
            Path.GetFileName(fileName ?? "").StartsWith("DRAFT-", StringComparison.OrdinalIgnoreCase);

        private static bool IsMapUpdated(MapMetadata existingMap, MapItem currentMap) =>
            (!string.IsNullOrEmpty(currentMap.hash) &&
             !string.Equals(existingMap.hash, currentMap.hash, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrEmpty(currentMap.filename) &&
             !string.Equals(Path.GetFileName(existingMap.FilePath), currentMap.filename, StringComparison.OrdinalIgnoreCase));

        private static bool IsRetainedPublishedVersion(MapMetadata map) =>
            !IsDraftFileName(map.FilePath) &&
            (map.Published ||
             map.WasEverPublished ||
             (map.PublicationStatusUnknown && map.IsSynthriderzDistributed));

        private static int NextFreeVersionForMap(int mapId)
        {
            string[] names = Directory.GetFiles(FileUtils.CustomSongsPath, "*.synth")
                .Where(path => GetMapIdFromFileName(path) == mapId)
                .Select(Path.GetFileName)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name!)
                .ToArray();
            return MapVersionHelper.NextFreeVersion(names);
        }

        /// <summary>
        /// Downloads beatmaps in an inclusive ID range.
        /// </summary>
        public async Task<DownloadResult> DownloadBeatmapsInIdRange(int firstId, int lastId, CancellationToken cancellationToken = default)
        {
            if (firstId > lastId)
            {
                return DownloadResult.failure;
            }

            TempDirectoryScope? tempScope = null;
            var downloadTasks = new Queue<(MapItem Map, Task<bool> Task)>();

            try
            {
                List<MapItem>? maps = await GetMapsInIdRange(firstId, lastId, cancellationToken);
                if (maps == null || cancellationToken.IsCancellationRequested)
                {
                    return DownloadResult.failure;
                }

                var mapsToDownload = customFileManager.FilterOutExistingMaps(
                    maps.Where(map => map.published).ToList());
                int newMapsFound = mapsToDownload.Count;
                if (newMapsFound == 0)
                {
                    logger.DebugLog(
                        $"No new beatmaps found in ID range " +
                        $"{NumberFormatter.FormatCount(firstId)}-{NumberFormatter.FormatCount(lastId)}");
                    return new DownloadResult(true, 0);
                }

                tempScope = new TempDirectoryScope("Download", logger);
                var tempDir = tempScope.Path;
                tempScope.Announce();
                var downloadTimer = Stopwatch.StartNew();
                int completedDownloads = 0;
                int successfulDownloads = 0;
                int failedDownloads = 0;
                void ReportDownloadProgress()
                {
                    LogProgress(
                        $"Downloading beatmaps: {completedDownloads}/{newMapsFound} | " +
                        $"{downloadTimer.Elapsed.TotalSeconds:0.0}s",
                        0);
                }

                async Task CompleteOldestDownload()
                {
                    var pending = downloadTasks.Dequeue();
                    if (await pending.Task)
                    {
                        successfulDownloads++;
                        LogInfoRow(FormatBeatmap(pending.Map, "Downloaded"));
                    }
                    else
                    {
                        failedDownloads++;
                    }
                    completedDownloads++;
                    ReportDownloadProgress();
                }

                int count = 1;
                ReportDownloadProgress();
                foreach (MapItem map in mapsToDownload)
                {
                    downloadTasks.Enqueue((map, DownloadMap(map, tempDir, cancellationToken)));
                    count++;

                    while (downloadTasks.Count > PARALLEL_DOWNLOAD_LIMIT)
                    {
                        await CompleteOldestDownload();
                    }

                    if (count % 100 == 0)
                    {
                        while (downloadTasks.Count > 0)
                        {
                            await CompleteOldestDownload();
                        }
                        await customFileManager.db.Save();
                    }
                }

                while (downloadTasks.Count > 0)
                {
                    await CompleteOldestDownload();
                }

                downloadTimer.Stop();
                LogProgress(
                    $"Downloaded {Pluralize.Count(successfulDownloads, "beatmap")} | " +
                    $"Failed {failedDownloads} | " +
                    $"{downloadTimer.Elapsed.TotalSeconds:0.0}s",
                    0);
                CompleteProgressLog();
                await customFileManager.db.Save();
                return new DownloadResult(
                    failedDownloads == 0,
                    newMapsFound,
                    successfulDownloads,
                    failedDownloads);
            }
            catch (System.Exception e)
            {
                CompleteProgressLog();
                logger.ErrorLog($"Failed to download beatmap ID range: {e.Message}");
                return DownloadResult.failure;
            }
            finally
            {
                while (downloadTasks.Count > 0)
                {
                    try
                    {
                        await downloadTasks.Dequeue().Task;
                    }
                    catch (Exception)
                    {
                    }
                }

                tempScope?.Dispose();
            }
        }

        /// <summary>
        /// Probes each download endpoint in an inclusive beatmap ID range.
        /// </summary>
        public async Task<DownloadResult> DownloadBeatmapsByIdWalk(
            int firstId,
            int lastId,
            int latestPublishedId,
            CancellationToken cancellationToken = default,
            bool ignoreDrafts = false,
            bool forceProbe = false,
            bool recheckRemoved = false,
            bool includeDrafts = false,
            bool includeUnpublished = false)
        {
            if (firstId > lastId)
            {
                return DownloadResult.failure;
            }

            using var tempScope = new TempDirectoryScope("Download", logger);
            int scanLastId = latestPublishedId > 0
                ? Math.Min(lastId, latestPublishedId)
                : lastId;
            if (scanLastId < firstId)
            {
                return new DownloadResult(true, 0);
            }

            customFileManager.db.RemoveConfirmedMissingApiMapIdsAbove(latestPublishedId);
            var missingIds = await LoadMissingBeatmapIdCache(forceProbe && !customFileManager.DryRun);
            int futureMissingIdsRemoved = missingIds.RemoveWhere(id => id > latestPublishedId);
            bool missingCacheDirty = futureMissingIdsRemoved > 0 && !customFileManager.DryRun;
            if (futureMissingIdsRemoved > 0)
            {
                logger.DebugLog($"Ignoring {Pluralize.Count(futureMissingIdsRemoved, "cached missing ID", "cached missing IDs")} beyond latest published ID {latestPublishedId}");
            }
            var existingMapsById = customFileManager.db.GetLocalMapsCopy()
                .Where(map => !map.IsArchived && !MapVersionHelper.IsArchivePath(map.FilePath))
                .GroupBy(map => map.id)
                .ToDictionary(group => group.Key, group => group.ToList());
            await PrefetchMapMetadataAsync(
                existingMapsById.Keys.Where(id => id >= firstId && id <= scanLastId),
                cancellationToken);
            int downloadedCount = 0;
            int plannedCount = 0;
            int missingCount = 0;
            int skippedCount = 0;
            int filteredCount = 0;
            int failedCount = 0;
            int cachedMissingCount = 0;
            int newlyConfirmedMissingCount = 0;
            int publishedCount = 0;
            int unpublishedCount = 0;
            int draftCount = 0;
            int unclassifiedCount = 0;
            int removedCount = 0;
            int newlyRemovedCount = 0;
            int existingUnpublishedCount = existingMapsById.Count(pair =>
                pair.Value.Any(map => map.HasApiStatus && !map.Published && !map.IsDraft));
            var downloadTasks = new Queue<Task<IdDownloadResult>>();
            ReportWalkStatus(firstId);

            for (int id = firstId; id <= scanLastId; id++)
            {
                if (!recheckRemoved &&
                    customFileManager.db.IsContentRemoved(ContentType.Map, id))
                {
                    removedCount++;
                    if (ShouldReportWalkStatus(id))
                    {
                        ReportWalkStatus(id);
                    }
                    continue;
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    while (downloadTasks.Count > 0)
                    {
                        await CountResult(await downloadTasks.Dequeue());
                    }
                    if (missingCacheDirty)
                    {
                        missingCacheDirty = customFileManager.DryRun ||
                            !await SaveMissingBeatmapIdCache(missingIds);
                    }
                    CompleteProgressLog();
                    return DownloadResult.failure;
                }

                List<MapMetadata>? supersededMaps = null;
                if (existingMapsById.TryGetValue(id, out var installedMaps))
                {
                    var lookup = await LookupMapAvailability(id, cancellationToken);
                    if (lookup.IsAvailable == false)
                    {
                        await MarkMissingAsync(id, installedMaps);
                        if (ShouldReportWalkStatus(id))
                        {
                            ReportWalkStatus(id);
                        }
                        continue;
                    }
                    if (lookup.Map == null)
                    {
                        unclassifiedCount++;
                        if (ShouldReportWalkStatus(id))
                        {
                            ReportWalkStatus(id);
                        }
                        continue;
                    }

                    MapItem currentMap = lookup.Map;
                    supersededMaps = installedMaps
                        .Where(map => IsMapUpdated(map, currentMap))
                        .Where(map => !IsRetainedPublishedVersion(map))
                        .ToList();
                    bool currentVersionInstalled =
                        installedMaps.Any(map => !IsMapUpdated(map, currentMap));
                    if (currentVersionInstalled)
                    {
                        missingCacheDirty |= missingIds.Remove(id);
                        skippedCount++;
                        if (ShouldReportWalkStatus(id))
                        {
                            ReportWalkStatus(id);
                        }
                        continue;
                    }
                }

                if (existingMapsById.ContainsKey(id))
                {
                    missingCacheDirty |= missingIds.Remove(id);
                }
                else if (missingIds.Contains(id) && !(forceProbe && customFileManager.DryRun))
                {
                    missingCount++;
                    cachedMissingCount++;
                    if (ShouldReportWalkStatus(id))
                    {
                        ReportWalkStatus(id);
                    }
                    continue;
                }

                tempScope.Announce();
                downloadTasks.Enqueue(DownloadBeatmapById(
                    id,
                    tempScope.Path,
                    cancellationToken,
                    includeDrafts && !ignoreDrafts,
                    includeUnpublished,
                    supersededMaps?.Select(map => map.FilePath).ToList()));
                while (downloadTasks.Count >= PARALLEL_DOWNLOAD_LIMIT)
                {
                    await CountResult(await downloadTasks.Dequeue());
                    if (ShouldReportWalkStatus(id))
                    {
                        ReportWalkStatus(id);
                    }
                }
            }

            while (downloadTasks.Count > 0)
            {
                await CountResult(await downloadTasks.Dequeue());
            }

            if (missingCacheDirty && !customFileManager.DryRun)
            {
                missingCacheDirty = !await SaveMissingBeatmapIdCache(missingIds);
            }

            if (!customFileManager.DryRun)
            {
                RefreshLocalDatabaseHashes();
                if (!await customFileManager.db.Save())
                {
                    logger.ErrorLog("Failed to save database after walking beatmap IDs");
                    failedCount++;
                }
            }
            ReportWalkStatus(scanLastId, includeSummary: true);
            CompleteProgressLog();
            return new DownloadResult(
                failedCount == 0,
                customFileManager.DryRun ? plannedCount : downloadedCount,
                customFileManager.DryRun ? 0 : downloadedCount,
                failedCount);

            bool ShouldReportWalkStatus(int id) =>
                id != firstId && (id == scanLastId || (id - firstId + 1) % 25 == 0);

            void ReportWalkStatus(int id, bool includeSummary = false)
            {
                if (includeSummary)
                {
                    ReportWalkSummary();
                    return;
                }

                LogProgress(
                    $"Probing beatmap ID {NumberFormatter.FormatCount(id)} of " +
                    $"{NumberFormatter.FormatCount(scanLastId)}",
                    0);
            }

            void ReportWalkSummary()
            {
                EmitSummary(
                    new[]
                    {
                        Header("Installed: "),
                        Value($"{NumberFormatter.FormatCount(skippedCount)} "),
                        Header("Filtered: "),
                        Value($"{NumberFormatter.FormatCount(filteredCount)} "),
                        Header("Published: "),
                        Value($"{NumberFormatter.FormatCount(publishedCount)} "),
                        Header("Unpublished: "),
                        Value($"{NumberFormatter.FormatCount(unpublishedCount)} new / "),
                        Value($"{NumberFormatter.FormatCount(existingUnpublishedCount)} existing "),
                        Header("Draft: "),
                        Value($"{NumberFormatter.FormatCount(draftCount)} "),
                        Header("Other: "),
                        Value($"{NumberFormatter.FormatCount(unclassifiedCount)}"),
                    },
                    0);
                var removedSegments = new List<ProgressSegment>
                {
                    Header("Removed: "),
                    Value($"{NumberFormatter.FormatCount(newlyRemovedCount)} new / "),
                    Value($"{NumberFormatter.FormatCount(removedCount)} existing "),
                    Header("Missing: "),
                    Value($"{NumberFormatter.FormatCount(missingCount)} total "),
                    Value($"({NumberFormatter.FormatCount(newlyConfirmedMissingCount)} new / "),
                    Value($"{NumberFormatter.FormatCount(cachedMissingCount)} cached) "),
                };
                if (customFileManager.DryRun)
                {
                    removedSegments.Add(Header("Planned: "));
                    removedSegments.Add(Value($"{NumberFormatter.FormatCount(plannedCount)} "));
                }
                removedSegments.Add(Header("Errors: "));
                removedSegments.Add(Value($"{NumberFormatter.FormatCount(failedCount)}"));
                EmitSummary(removedSegments, 1);
                CompleteProgressLog();
            }

            void EmitSummary(IReadOnlyList<ProgressSegment> segments, int line) =>
                _progress.Summary(segments, line);

            async Task MarkMissingAsync(int id, IReadOnlyCollection<MapMetadata> installedMaps)
            {
                missingCount++;
                bool alreadyCached = missingIds.Contains(id);
                if (alreadyCached)
                {
                    cachedMissingCount++;
                }
                if (!alreadyCached)
                {
                    logger.DebugLog(DescribeMissingBeatmap(id, installedMaps));
                }
                if (!customFileManager.DryRun)
                {
                    customFileManager.db.SetApiMapAvailability(id, isAvailable: false);
                    foreach (var map in installedMaps)
                    {
                        customFileManager.db.SetApiMapStatus(
                            map.FilePath,
                            published: false,
                            beatSaberConvert: false,
                            automapper: false);
                        if (File.Exists(map.FilePath))
                        {
                            ContentMetadataSnapshot? replacement =
                                customFileManager.db.FindPublishedReplacementByHash(
                                    id,
                                    map.hash);
                            if (replacement != null)
                            {
                                logger.DebugLog(
                                    $"Beatmap ID {id} is no longer available but was republished as " +
                                    $"ID {replacement.SiteId} ({replacement.Filename}); " +
                                    $"moving the local copy to {ArchiveFolders.OldVersions}.");
                                MoveFileToArchive(map.FilePath, ArchiveFolders.OldVersions);
                            }
                            else
                            {
                                string destination = IsDraftFileName(map.FilePath)
                                    ? ArchiveFolders.OldDrafts
                                    : ArchiveFolders.Removed;
                                MoveFileToArchive(map.FilePath, destination);
                            }
                        }
                    }
                    customFileManager.db.MarkContentRemoved(
                        ContentType.Map,
                        id,
                        DateTime.UtcNow);
                    newlyRemovedCount++;
                }
                if (id <= latestPublishedId && !alreadyCached && missingIds.Add(id))
                {
                    missingCacheDirty = true;
                    newlyConfirmedMissingCount++;
                    if (!customFileManager.DryRun &&
                        newlyConfirmedMissingCount % 100 == 0)
                    {
                        missingCacheDirty = !await SaveMissingBeatmapIdCache(missingIds);
                    }
                }
            }

            async Task CountResult(IdDownloadResult result)
            {
                if (result.Status == IdDownloadStatus.Missing &&
                    result.Id > latestPublishedId)
                {
                    return;
                }

                if (recheckRemoved &&
                    result.Id > 0 &&
                    result.Status != IdDownloadStatus.Missing)
                {
                    customFileManager.db.ClearContentTombstone(ContentType.Map, result.Id);
                }
                if (result.Status == IdDownloadStatus.Downloaded || result.Status == IdDownloadStatus.Planned)
                {
                    bool planned = result.Status == IdDownloadStatus.Planned;
                    if (planned)
                    {
                        plannedCount++;
                    }
                    else
                    {
                        downloadedCount++;
                        if (result.Id > 0)
                        {
                            customFileManager.db.ClearContentTombstone(ContentType.Map, result.Id);
                        }
                    }
                    string message = $"{(planned ? "Would download" : "Downloaded")} {result.FileName}";
                    _progress.Event(message);

                    if (result.IsDraft)
                    {
                        draftCount++;
                    }
                    else if (result.IsPublished == true)
                    {
                        publishedCount++;
                    }
                    else if (result.IsPublished == false)
                    {
                        unpublishedCount++;
                    }
                    else
                    {
                        unclassifiedCount++;
                    }

                }
                else if (result.Status == IdDownloadStatus.Missing)
                {
                    missingCount++;
                    bool alreadyCached = missingIds.Contains(result.Id);
                    if (alreadyCached)
                    {
                        cachedMissingCount++;
                    }
                    if (!alreadyCached)
                    {
                        logger.DebugLog(DescribeMissingBeatmap(
                            result.Id,
                            existingMapsById.TryGetValue(result.Id, out var localMaps)
                                ? localMaps
                                : null));
                    }
                    if (!customFileManager.DryRun &&
                        result.Id > 0 &&
                        (existingMapsById.ContainsKey(result.Id) ||
                         customFileManager.db.IsApiMapConfirmedAvailable(result.Id)))
                    {
                        customFileManager.db.MarkContentRemoved(
                            ContentType.Map,
                            result.Id,
                            DateTime.UtcNow);
                        newlyRemovedCount++;
                    }
                    if (!customFileManager.DryRun &&
                        result.Id > 0 &&
                        result.Id <= latestPublishedId &&
                        !alreadyCached &&
                        missingIds.Add(result.Id))
                    {
                        missingCacheDirty = true;
                        newlyConfirmedMissingCount++;
                        if (newlyConfirmedMissingCount % 100 == 0)
                        {
                            missingCacheDirty = !await SaveMissingBeatmapIdCache(missingIds);
                        }
                    }
                }
                else if (result.Status == IdDownloadStatus.Filtered)
                {
                    filteredCount++;
                }
                else if (result.Status == IdDownloadStatus.Failed)
                {
                    failedCount++;
                }
            }
        }

        private enum IdDownloadStatus
        {
            Missing,
            Filtered,
            Planned,
            Downloaded,
            Failed,
            Cancelled
        }

        private sealed record IdDownloadResult(
            IdDownloadStatus Status,
            string? FileName = null,
            bool? IsPublished = null,
            bool IsDraft = false,
            int Id = 0);

        private async Task<IdDownloadResult> DownloadBeatmapById(
            int id,
            string tempDir,
            CancellationToken cancellationToken,
            bool includeDrafts,
            bool includeUnpublished,
            List<string>? supersededMapPaths)
        {
            var requestUri = new Uri(GetDownloadUrl(id));
            string? tempPath = null;
            try
            {
                if (customFileManager.DryRun)
                {
                    using var response = await HttpUtils.Instance.GetHeadersOnlyAsync(
                        requestUri,
                        GET_MAP_TIMEOUT_SEC,
                        logger,
                        cancellationToken);
                    if (response == null)
                    {
                        if (cancellationToken.IsCancellationRequested)
                        {
                            return new IdDownloadResult(IdDownloadStatus.Cancelled);
                        }
                        logger.ErrorLog($"Failed to request beatmap {id}");
                        return new IdDownloadResult(IdDownloadStatus.Failed);
                    }
                    if (response.StatusCode == HttpStatusCode.NotFound || response.StatusCode == HttpStatusCode.Gone)
                    {
                        return new IdDownloadResult(IdDownloadStatus.Missing, Id: id);
                    }
                    if (!response.IsSuccessStatusCode)
                    {
                        if (cancellationToken.IsCancellationRequested)
                        {
                            return new IdDownloadResult(IdDownloadStatus.Cancelled);
                        }
                        logger.ErrorLog($"Failed to download beatmap {id}: HTTP {(int)response.StatusCode}");
                        return new IdDownloadResult(IdDownloadStatus.Failed);
                    }

                    var dryRunFileName = GetDownloadedFileName(response, id);
                    var dryRunMap = await GetMapById(id, cancellationToken);
                    bool dryRunIsDraft = dryRunMap?.is_draft == true ||
                        IsDraftFileName(dryRunMap?.filename ?? dryRunFileName);
                    bool dryRunIsUnpublished = dryRunMap != null &&
                        !dryRunMap.is_draft &&
                        !dryRunMap.published;
                    if ((!includeDrafts && dryRunIsDraft) ||
                        (!includeUnpublished && dryRunIsUnpublished) ||
                        (dryRunMap != null && customFileManager.ShouldSkipMap(dryRunMap)))
                    {
                        return new IdDownloadResult(IdDownloadStatus.Filtered);
                    }
                    if (dryRunMap != null)
                    {
                        if (customFileManager.BypassDownloadPolicy)
                        {
                            customFileManager.ReportWouldFailPolicy(dryRunMap);
                        }
                        else if (customFileManager.ShouldSkipByPolicy(dryRunMap))
                        {
                            return new IdDownloadResult(IdDownloadStatus.Filtered);
                        }
                    }

                    return new IdDownloadResult(
                        IdDownloadStatus.Planned,
                        dryRunFileName,
                        dryRunMap?.published,
                        dryRunIsDraft,
                        id);
                }

                tempPath = CreateTempDownloadPath(tempDir, $"{id}.synth");
                if (tempPath == null)
                {
                    return new IdDownloadResult(IdDownloadStatus.Failed);
                }

                var download = await HttpUtils.Instance.DownloadToFileAsync(
                    requestUri,
                    tempPath,
                    GET_MAP_TIMEOUT_SEC,
                    logger,
                    cancellationToken);
                if (!download.Success)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        return new IdDownloadResult(IdDownloadStatus.Cancelled);
                    }
                    if (download.StatusCode == HttpStatusCode.NotFound ||
                        download.StatusCode == HttpStatusCode.Gone)
                    {
                        return new IdDownloadResult(IdDownloadStatus.Missing, Id: id);
                    }
                    if (download.StatusCode.HasValue)
                    {
                        logger.ErrorLog($"Failed to download beatmap {id}: HTTP {(int)download.StatusCode.Value}");
                    }
                    else
                    {
                        logger.ErrorLog($"Failed to download beatmap {id}");
                    }
                    return new IdDownloadResult(IdDownloadStatus.Failed);
                }

                var map = await GetMapById(id, cancellationToken);
                string fileName = GetSafeDownloadFileName(download.FileName ?? map?.filename, id);
                bool isDraft = map?.is_draft == true || IsDraftFileName(map?.filename ?? fileName);
                bool isUnpublished = map != null && !map.is_draft && !map.published;
                if ((!includeDrafts && isDraft) ||
                    (!includeUnpublished && isUnpublished) ||
                    (map != null && customFileManager.ShouldSkipMap(map)))
                {
                    return new IdDownloadResult(IdDownloadStatus.Filtered);
                }
                if (map != null)
                {
                    if (customFileManager.BypassDownloadPolicy)
                    {
                        customFileManager.ReportWouldFailPolicy(map);
                    }
                    else if (customFileManager.ShouldSkipByPolicy(map))
                    {
                        return new IdDownloadResult(IdDownloadStatus.Filtered);
                    }
                }

                if (!await InstallDownloadedMap(tempPath, fileName, map, supersededMapPaths))
                {
                    return new IdDownloadResult(IdDownloadStatus.Failed);
                }

                _downloadedBeatmapIds.TryAdd(id, 0);
                return new IdDownloadResult(IdDownloadStatus.Downloaded, fileName, map?.published, isDraft, id);
            }
            catch (OperationCanceledException)
            {
                return new IdDownloadResult(IdDownloadStatus.Cancelled);
            }
            catch (System.Exception e)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return new IdDownloadResult(IdDownloadStatus.Cancelled);
                }
                logger.ErrorLog($"Failed to download beatmap {id}: {e.Message}");
                return new IdDownloadResult(IdDownloadStatus.Failed);
            }
            finally
            {
                if (tempPath != null)
                {
                    DeleteTempDownload(tempPath);
                }
            }
        }

        public int ReclassifyRepublishedRemovedMaps()
        {
            string removedDirectory = Path.Combine(
                FileUtils.CustomSongsPath,
                ArchiveFolders.Removed);
            int movedCount = 0;
            var republished = new Dictionary<int, int>();
            if (Directory.Exists(removedDirectory))
            {
                foreach (string filePath in Directory.GetFiles(removedDirectory, "*.synth"))
                {
                    SynthArchiveInfo archiveInfo = SynthArchiveReader.Read(filePath);
                    SynthriderzMetadata? metadata = archiveInfo.SynthriderzMetadata;
                    int metadataId = metadata?.Id ?? 0;
                    int mapId = metadataId > 0
                        ? metadataId
                        : GetMapIdFromFileName(filePath) ?? -1;
                    string? hash = metadata?.Hash;
                    if (mapId <= 0 || string.IsNullOrWhiteSpace(hash))
                    {
                        continue;
                    }

                    ContentMetadataSnapshot? replacement =
                        customFileManager.db.FindPublishedReplacementByHash(mapId, hash);
                    if (replacement == null)
                    {
                        continue;
                    }

                    republished[mapId] = replacement.SiteId;
                    if (customFileManager.DryRun)
                    {
                        LogRow(
                            $"Dry run: would move republished map ID {mapId} " +
                            $"({PathDisplay.Relative(filePath)}) to {ArchiveFolders.OldVersions} " +
                            $"because it is published as ID {replacement.SiteId}.");
                        movedCount++;
                        continue;
                    }

                    if (MoveFileToArchive(filePath, ArchiveFolders.OldVersions))
                    {
                        movedCount++;
                        LogRow(
                            $"Moved republished map ID {mapId} to {ArchiveFolders.OldVersions} " +
                            $"because it is published as ID {replacement.SiteId}.");
                    }
                }
            }

            movedCount += MoveActiveRepublishedCopies(republished);
            return movedCount;
        }

        private int MoveActiveRepublishedCopies(IReadOnlyDictionary<int, int> republished)
        {
            var activePaths = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (int mapId in republished.Keys)
            {
                foreach (MapMetadata map in customFileManager.db.GetLocalMapsByIdCopy(mapId))
                {
                    if (!map.IsArchived &&
                        !MapVersionHelper.IsArchivePath(map.FilePath) &&
                        File.Exists(map.FilePath))
                    {
                        activePaths[Path.GetFullPath(map.FilePath)] = mapId;
                    }
                }
            }

            Dictionary<string, int> publishedReplacementByHash = BuildPublishedReplacementByHash();
            HashSet<int> cachedApiIds = customFileManager.GetCachedApiMapMetadataFromCache()
                .Where(map => map.id > 0)
                .Select(map => map.id)
                .ToHashSet();

            foreach (string filePath in Directory.GetFiles(FileUtils.CustomSongsPath, "*.synth"))
            {
                MapMetadata? localMap = customFileManager.db.GetFromPath(filePath);
                int mapId = localMap?.id ?? 0;
                string? hash = localMap?.hash;
                if (mapId <= 0 || string.IsNullOrWhiteSpace(hash))
                {
                    SynthriderzMetadata? metadata = SynthArchiveReader.Read(filePath).SynthriderzMetadata;
                    if (metadata != null)
                    {
                        if (mapId <= 0)
                        {
                            mapId = metadata.Id;
                        }
                        hash ??= metadata.Hash;
                    }
                    if (mapId <= 0)
                    {
                        mapId = GetMapIdFromFileName(filePath) ?? 0;
                    }
                }

                bool shouldArchive = republished.ContainsKey(mapId);
                if (!shouldArchive &&
                    mapId > 0 &&
                    !string.IsNullOrWhiteSpace(hash) &&
                    publishedReplacementByHash.TryGetValue(hash, out int replacementId) &&
                    replacementId != mapId)
                {
                    shouldArchive = customFileManager.db.IsContentRemoved(ContentType.Map, mapId) ||
                        !cachedApiIds.Contains(mapId);
                }

                if (shouldArchive)
                {
                    activePaths[Path.GetFullPath(filePath)] = mapId;
                }
            }

            int movedCount = 0;
            foreach ((string filePath, int mapId) in activePaths)
            {
                if (!File.Exists(filePath) || MapVersionHelper.IsArchivePath(filePath))
                {
                    continue;
                }

                string archiveFolder = IsDraftFileName(filePath)
                    ? ArchiveFolders.OldDrafts
                    : ArchiveFolders.OldVersions;
                if (customFileManager.DryRun)
                {
                    LogRow(
                        $"Dry run: would move active republished map ID {mapId} " +
                        $"({PathDisplay.Relative(filePath)}) to {archiveFolder}.");
                    movedCount++;
                    continue;
                }

                if (MoveFileToArchive(filePath, archiveFolder))
                {
                    movedCount++;
                    LogRow(
                        $"Moved active republished map ID {mapId} to {archiveFolder}.");
                }
            }

            return movedCount;
        }

        private Dictionary<string, int> BuildPublishedReplacementByHash()
        {
            var byHash = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (ContentMetadataSnapshot snapshot in customFileManager.db.GetContentMetadataCopy()
                         .Where(snapshot =>
                             snapshot.ContentType == ContentType.Map &&
                             snapshot.Published &&
                             !snapshot.IsDraft &&
                             snapshot.SiteId > 0 &&
                             !string.IsNullOrWhiteSpace(snapshot.SiteHash))
                         .OrderBy(snapshot => snapshot.PublishedAtUtc ?? snapshot.FetchedAtUtc))
            {
                byHash[snapshot.SiteHash!] = snapshot.SiteId;
            }

            foreach (MapMetadata map in customFileManager.db.GetLocalMapsCopy()
                         .Where(map =>
                             map.id > 0 &&
                             map.Published &&
                             !map.IsDraft &&
                             !map.IsArchived &&
                             !string.IsNullOrWhiteSpace(map.hash))
                         .OrderBy(map => map.id))
            {
                if (!byHash.ContainsKey(map.hash))
                {
                    byHash[map.hash] = map.id;
                }
            }

            return byHash;
        }

        public async Task<int> RemoveDownloadedDraftDuplicates(
            IReadOnlyCollection<(MapItem Draft, MapItem Published)> duplicates,
            bool archiveInsteadOfDeleting)
        {
            int filesChanged = 0;
            foreach (var duplicate in duplicates)
            {
                var localMap = string.IsNullOrEmpty(duplicate.Draft.hash)
                    ? null
                    : customFileManager.db.GetFromHash(duplicate.Draft.hash);
                if (localMap == null || !File.Exists(localMap.FilePath))
                {
                    continue;
                }

                LogRow(
                    $"Planned deletion of duplicate draft: {PathDisplay.Relative(localMap.FilePath)} " +
                    $"(draft ID {duplicate.Draft.id}, published ID {duplicate.Published.id})");

                if (customFileManager.DryRun)
                {
                    LogRow(
                        $"Dry run: would {(archiveInsteadOfDeleting ? "move to OLD_DRAFTS" : "delete")} " +
                        $"{PathDisplay.Relative(localMap.FilePath)}");
                    continue;
                }

                if (archiveInsteadOfDeleting)
                {
                    if (MoveFileToArchive(localMap.FilePath, "OLD_DRAFTS"))
                    {
                        filesChanged++;
                    }
                }
                else
                {
                    if (!Purge)
                    {
                        LogRow(
                            $"Keeping duplicate draft {PathDisplay.Relative(localMap.FilePath)}; " +
                            "pass --purge to delete it.");
                        continue;
                    }
                    try
                    {
                        File.Delete(localMap.FilePath);
                        LogRow($"Deleted duplicate draft {PathDisplay.Relative(localMap.FilePath)}");
                        filesChanged++;
                    }
                    catch (System.Exception e)
                    {
                        logger.ErrorLog(
                        $"Failed to delete duplicate draft {PathDisplay.Relative(localMap.FilePath)}: {e.Message}");
                    }
                }
            }

            if (filesChanged > 0)
            {
                RefreshLocalDatabaseHashes();
                if (!await customFileManager.db.Save(true))
                {
                    logger.ErrorLog("Failed to save local database after removing duplicate drafts");
                }
            }

            return filesChanged;
        }

        public Task SyncUnpublishedCopies(IEnumerable<MapItem> apiMaps)
        {
            var maps = apiMaps.Where(map => map.id > 0).ToList();
            if (maps.Count == 0)
            {
                return Task.CompletedTask;
            }

            var requests = new List<ArchiveCopyRequest>();
            foreach (MapItem map in maps)
            {
                var localMap = FindLocalMapForApiMap(map);
                string sourcePath = localMap != null && File.Exists(localMap.FilePath)
                    ? localMap.FilePath
                    : "";
                if (sourcePath.Length == 0 && !map.published)
                {
                    continue;
                }
                requests.Add(new ArchiveCopyRequest(
                    map.id,
                    sourcePath,
                    MapArchiveClassifier.Classify(
                        isDraft: false,
                        map.published ? MapArchiveState.Active : MapArchiveState.Unpublished),
                    map.hash ?? ""));
            }

            var publishedIdentities = maps
                .Where(map => map.published)
                .Select(GetBeatmapIdentity)
                .Where(identity => identity.HasValue)
                .Select(identity => identity!.Value)
                .ToHashSet();
            if (Purge)
            {
                foreach (MapItem unpublishedMap in maps.Where(map => !map.published))
                {
                    var identity = GetBeatmapIdentity(unpublishedMap);
                    if (identity.HasValue && publishedIdentities.Contains(identity.Value))
                    {
                        requests.Add(new ArchiveCopyRequest(
                            unpublishedMap.id,
                            "",
                            ArchiveDestination.DuplicateOfPublished,
                            unpublishedMap.hash ?? ""));
                    }
                }
            }

            new ArchiveCopyManager(FileUtils.CustomSongsPath, logger, customFileManager.db)
            {
                DryRun = customFileManager.DryRun,
                Purge = Purge,
            }.Reconcile(requests);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Copies local maps that have never appeared on the site into PRIVATE. Maps with
        /// Z metadata or a cached API status are not private.
        /// </summary>
        public Task SyncPrivateCopies(IEnumerable<MapItem> apiMaps)
        {
            var apiIds = apiMaps
                .Where(map => map.id > 0)
                .Select(map => map.id)
                .ToHashSet();
            var requests = customFileManager.db.GetLocalMapsCopy()
                .Where(map =>
                    map.id > 0 &&
                    File.Exists(map.FilePath) &&
                    !map.IsArchived &&
                    !MapVersionHelper.IsArchivePath(map.FilePath) &&
                    !apiIds.Contains(map.id) &&
                    !IsDraftFileName(map.FilePath) &&
                    !map.HasApiStatus &&
                    !SynthriderzDistributionDetector.IsSynthriderzDistributed(map.FilePath, map.id, map.hash))
                .Select(map => new ArchiveCopyRequest(
                    map.id,
                    map.FilePath,
                    MapArchiveClassifier.Classify(false, MapArchiveState.NeverOnSite),
                    map.hash))
                .ToList();

            new ArchiveCopyManager(FileUtils.CustomSongsPath, logger, customFileManager.db)
            {
                DryRun = customFileManager.DryRun,
                Purge = Purge,
            }.Reconcile(requests);
            return Task.CompletedTask;
        }

        private MapMetadata? FindLocalMapForApiMap(MapItem map) =>
            customFileManager.db.GetLocalMapsByIdCopy(map.id).FirstOrDefault(local =>
                !local.IsArchived &&
                !MapVersionHelper.IsArchivePath(local.FilePath) &&
                ((!string.IsNullOrEmpty(map.hash) &&
                  string.Equals(local.hash, map.hash, StringComparison.OrdinalIgnoreCase)) ||
                 (!string.IsNullOrEmpty(map.filename) &&
                  string.Equals(Path.GetFileName(local.FilePath), map.filename, StringComparison.OrdinalIgnoreCase))));

        private static DateTime? GetLocalTimestampUtc(MapMetadata map) =>
            map.Timestamp?.DesiredTimestampUtc ??
            (File.Exists(map.FilePath) ? File.GetLastWriteTimeUtc(map.FilePath) : null);

        public async Task<int> ArchiveDraftsWithPublishedVersions(
            CancellationToken cancellationToken = default)
        {
            using var progress = new ProgressReporter(
                logger,
                liveProgress: !Console.IsOutputRedirected,
                infoWhenNotLive: true);
            string scanTitle = "Scanning installed beatmaps...";
            progress.Start(scanTitle);
            if (!progress.IsLive)
            {
                progress.Info(scanTitle);
            }

            MapAvailabilityReport report = MapAvailabilityReport.Scan(
                FileUtils.CustomSongsPath,
                customFileManager.db,
                progress);
            List<MapAvailabilityEntry> drafts = report.DraftsWithPublishedVersion;
            progress.Status(
                $"Archiving drafts with published versions: " +
                $"{Pluralize.Count(drafts.Count, "candidate")}...");
            int movedCount = 0;
            int checkedCount = 0;
            foreach (MapAvailabilityEntry draft in drafts)
            {
                cancellationToken.ThrowIfCancellationRequested();
                checkedCount++;
                progress.Status(
                    $"Archiving drafts with published versions: " +
                    $"{NumberFormatter.FormatCount(checkedCount)}/" +
                    $"{NumberFormatter.FormatCount(drafts.Count)}...");
                progress.Detail(
                    $"{NumberFormatter.FormatCount(movedCount)} moved");
                if (draft.SiteId is not > 0)
                {
                    continue;
                }

                MapMetadata? published = customFileManager.db.GetLocalMapsByIdCopy(draft.SiteId.Value)
                    .Where(map =>
                        !map.IsArchived &&
                        !MapVersionHelper.IsArchivePath(map.FilePath) &&
                        !IsDraftFileName(map.FilePath) &&
                        File.Exists(map.FilePath))
                    .OrderByDescending(map => File.GetLastWriteTimeUtc(map.FilePath))
                    .FirstOrDefault();
                if (published == null)
                {
                    continue;
                }

                DateTime draftTimestamp = File.GetLastWriteTimeUtc(draft.FilePath);
                DateTime publishedTimestamp = File.GetLastWriteTimeUtc(published.FilePath);
                if (draftTimestamp > publishedTimestamp)
                {
                    logger.DebugLog(
                        $"Keeping newer draft {PathDisplay.Relative(draft.FilePath)} " +
                        $"beside published version {PathDisplay.Relative(published.FilePath)}.");
                    continue;
                }

                if (customFileManager.DryRun)
                {
                    progress.Event(
                        $"Dry run: would move draft {PathDisplay.Relative(draft.FilePath)} " +
                        $"to {ArchiveFolders.OldDrafts}.");
                    movedCount++;
                    continue;
                }

                if (MoveFileToArchive(draft.FilePath, ArchiveFolders.OldDrafts))
                {
                    movedCount++;
                }
            }

            if (movedCount > 0 && !customFileManager.DryRun &&
                !await customFileManager.db.Save(true))
            {
                logger.ErrorLog("Failed to save database after archiving drafts");
            }
            progress.Complete(
                $"Draft archive pass complete: {Pluralize.Count(movedCount, "file")} moved.");
            return movedCount;
        }

        public async Task ArchiveSupersededInstalledVersions(IEnumerable<MapItem> apiMaps)
        {
            bool databaseChanged = false;
            foreach (var map in apiMaps.Where(map => map.id > 0))
            {
                var installedMaps = customFileManager.db.GetLocalMapsByIdCopy(map.id)
                    .Where(existingMap =>
                        !existingMap.IsArchived &&
                        !MapVersionHelper.IsArchivePath(existingMap.FilePath))
                    .ToList();
                var supersededMaps = installedMaps
                    .Where(existingMap => IsMapUpdated(existingMap, map))
                    .ToList();
                if (map.is_draft)
                {
                    supersededMaps = supersededMaps
                        .Where(existingMap =>
                            existingMap.IsDraft ||
                            IsDraftFileName(existingMap.FilePath))
                        .ToList();
                }
                else
                {
                    DateTime? publishedAtUtc = map.GetBestAvailableTimestampUtc();
                    supersededMaps = supersededMaps
                        .Where(existingMap =>
                            !IsDraftFileName(existingMap.FilePath) ||
                            !publishedAtUtc.HasValue ||
                            GetLocalTimestampUtc(existingMap) <= publishedAtUtc)
                        .ToList();
                }
                if (customFileManager.DryRun)
                {
                    foreach (var oldMap in supersededMaps)
                    {
                        string archiveFolder = GetUpdatedMapArchiveFolder(oldMap.FilePath);
                        LogRow(
                        $"Dry run: would move superseded version {PathDisplay.Relative(oldMap.FilePath)} " +
                        $"to {archiveFolder}");
                    }
                    continue;
                }

                if (supersededMaps.Count > 0)
                {
                    databaseChanged = true;
                    if (!MoveUpdatedMapsToArchive(
                            supersededMaps.Select(existingMap => existingMap.FilePath)))
                    {
                        logger.ErrorLog($"Failed to archive superseded local versions of beatmap {map.id}");
                    }
                }
            }

            if (databaseChanged && !customFileManager.DryRun && !await customFileManager.db.Save())
            {
                logger.ErrorLog("Failed to save database after archiving superseded map versions");
            }
        }

        private void PreviewUnpublishedCopies(IEnumerable<MapItem> apiMaps, string unpublishedDirectory)
        {
            var existingCopies = Directory.Exists(unpublishedDirectory)
                ? Directory.GetFiles(unpublishedDirectory, "*.synth")
                    .Select(path => (Path: path, Id: GetMapIdFromFileName(path)))
                    .Where(item => item.Id.HasValue)
                    .GroupBy(item => item.Id!.Value)
                    .ToDictionary(group => group.Key, group => group.Select(item => item.Path).ToList())
                : new Dictionary<int, List<string>>();

            foreach (var map in apiMaps.Where(map => map.id > 0))
            {
                existingCopies.TryGetValue(map.id, out var copies);
                copies ??= new List<string>();
                if (map.published)
                {
                    foreach (string copyPath in copies)
                    {
                        LogRow($"Dry run: would remove published map copy {copyPath}");
                    }
                    continue;
                }

                var localMap = customFileManager.db.GetLocalMapsByIdCopy(map.id).FirstOrDefault(local =>
                    ((!string.IsNullOrEmpty(map.hash) &&
                      string.Equals(local.hash, map.hash, StringComparison.OrdinalIgnoreCase)) ||
                     (!string.IsNullOrEmpty(map.filename) &&
                      string.Equals(Path.GetFileName(local.FilePath), map.filename, StringComparison.OrdinalIgnoreCase))));
                if (localMap == null || !File.Exists(localMap.FilePath))
                {
                    continue;
                }

                bool alreadyCurrent = copies.Any(copyPath =>
                    string.Equals(Path.GetFileName(copyPath), Path.GetFileName(localMap.FilePath), StringComparison.OrdinalIgnoreCase) &&
                    FilesAreIdentical(copyPath, localMap.FilePath));
                if (!alreadyCurrent)
                {
                    logger.DebugLog(
                        $"Dry run: would copy or update unpublished map {PathDisplay.Relative(localMap.FilePath)}");
                }
            }
        }

        public async Task<int> RemoveIdenticalMapCopies()
        {
            using var progress = new ProgressReporter(
                logger,
                liveProgress: !Console.IsOutputRedirected,
                infoWhenNotLive: true);
            string title = "Checking for identical duplicate map copies...";
            progress.Start(title);
            if (!progress.IsLive)
            {
                progress.Info(title);
            }

            int removed = 0;
            foreach (string folder in new[]
                     {
                         ArchiveFolders.Active,
                         ArchiveFolders.OldDrafts,
                         ArchiveFolders.OldVersions,
                     })
            {
                string directory = string.Equals(
                    folder,
                    ArchiveFolders.Active,
                    StringComparison.OrdinalIgnoreCase)
                    ? Path.GetFullPath(FileUtils.CustomSongsPath)
                    : Path.Combine(FileUtils.CustomSongsPath, folder);
                removed += await RemoveIdenticalMapCopiesInDirectory(directory, progress);
            }

            progress.Complete(
                $"Identical duplicate map check complete: " +
                $"{Pluralize.Count(removed, "file")} removed.");
            if (!customFileManager.DryRun &&
                removed > 0 &&
                !await customFileManager.db.Save(true))
            {
                logger.ErrorLog("Failed to save local database after removing identical map copies");
            }

            return removed;
        }

        private async Task<int> RemoveIdenticalMapCopiesInDirectory(
            string directory,
            ProgressReporter progress)
        {
            if (!Directory.Exists(directory))
            {
                return 0;
            }

            string[] paths;
            try
            {
                paths = Directory.GetFiles(
                    directory,
                    "*.synth",
                    SearchOption.TopDirectoryOnly);
            }
            catch (Exception e)
            {
                logger.ErrorLog(
                    $"Failed to scan {PathDisplay.Relative(directory)} for duplicate maps: {e.Message}");
                return 0;
            }

            var groups = paths
                .Select(path => (Path: path, Id: GetMapIdFromFileName(path)))
                .Where(entry => entry.Id.HasValue)
                .GroupBy(entry => entry.Id!.Value)
                .ToList();
            int removed = 0;
            int checkedGroups = 0;
            int totalGroups = groups.Count;
            progress.Status("Checking for identical duplicate map copies...");
            progress.Detail(
                $"Scanning {NumberFormatter.FormatCount(paths.Length)} files in " +
                $"{PathDisplay.Relative(directory)}");
            bool headerWritten = false;
            void EnsureHeader()
            {
                if (headerWritten)
                {
                    return;
                }

                LogRow(
                    $"Checking {PathDisplay.Relative(directory)} for identical duplicate maps...");
                headerWritten = true;
            }

            foreach (var group in groups)
            {
                checkedGroups++;
                if (checkedGroups == totalGroups || checkedGroups % 100 == 0)
                {
                    progress.Status("Checking for identical duplicate map copies...");
                    progress.Detail(
                        $"Checked {NumberFormatter.FormatCount(checkedGroups)}/" +
                        $"{NumberFormatter.FormatCount(totalGroups)} map IDs | " +
                        $"{NumberFormatter.FormatCount(removed)} removed");
                }
                List<string> ordered = group
                    .Select(entry => entry.Path)
                    .OrderBy(path => HasContentHashSuffix(path) ? 1 : 0)
                    .ThenBy(path => customFileManager.db.GetFromPath(path) == null ? 1 : 0)
                    .ThenBy(path => Path.GetFileName(path).Length)
                    .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                for (int i = 0; i < ordered.Count; i++)
                {
                    string keepPath = ordered[i];
                    if (!File.Exists(keepPath))
                    {
                        continue;
                    }

                    for (int j = i + 1; j < ordered.Count; j++)
                    {
                        string duplicatePath = ordered[j];
                        if (!File.Exists(duplicatePath))
                        {
                            continue;
                        }

                        bool identical;
                        try
                        {
                            identical = FilesAreIdentical(keepPath, duplicatePath);
                        }
                        catch (Exception e)
                        {
                            EnsureHeader();
                            logger.ErrorLog(
                                $"Failed to compare duplicate maps {Path.GetFileName(keepPath)} and " +
                                $"{Path.GetFileName(duplicatePath)}: {e.Message}");
                            continue;
                        }

                        if (!identical)
                        {
                            continue;
                        }

                        if (customFileManager.DryRun)
                        {
                            EnsureHeader();
                            LogRow(
                                $"Dry run: would remove identical duplicate " +
                                $"{Path.GetFileName(duplicatePath)}; kept {Path.GetFileName(keepPath)}.");
                            continue;
                        }

                        MapMetadata? duplicateMap = customFileManager.db.GetFromPath(duplicatePath);
                        bool movedDatabaseEntry = false;
                        if (duplicateMap != null && customFileManager.db.GetFromPath(keepPath) == null)
                        {
                            MapMetadata? keepMetadata = await CustomFileManager.ParseLocalMap(
                                keepPath,
                                logger,
                                apiMap: null);
                            if (keepMetadata == null ||
                                !customFileManager.db.ReplaceMapByPath(
                                    duplicateMap.FilePath,
                                    keepMetadata))
                            {
                                EnsureHeader();
                                logger.ErrorLog(
                                    $"Failed to move the database entry from identical duplicate " +
                                    $"{Path.GetFileName(duplicatePath)} to {Path.GetFileName(keepPath)}; " +
                                    "keeping both files.");
                                continue;
                            }

                            movedDatabaseEntry = true;
                        }

                        if (!Purge)
                        {
                            EnsureHeader();
                            LogRow(
                                $"Keeping identical duplicate {Path.GetFileName(duplicatePath)}; " +
                                "pass --purge to remove it.");
                            continue;
                        }

                        try
                        {
                            File.Delete(duplicatePath);
                        }
                        catch (Exception e)
                        {
                            EnsureHeader();
                            logger.ErrorLog(
                                $"Failed to remove identical duplicate " +
                                $"{Path.GetFileName(duplicatePath)}: {e.Message}");
                            continue;
                        }

                        if (!movedDatabaseEntry &&
                            duplicateMap != null &&
                            !customFileManager.db.RemoveMapByPath(duplicateMap.FilePath))
                        {
                            EnsureHeader();
                            logger.ErrorLog(
                                $"Failed to remove duplicate map database entry: " +
                                $"{Path.GetFileName(duplicateMap.FilePath)}");
                        }

                        EnsureHeader();
                        LogRow(
                            $"Removed identical duplicate {Path.GetFileName(duplicatePath)}; " +
                            $"kept {Path.GetFileName(keepPath)}.");
                        removed++;
                    }
                }
            }

            return removed;
        }

        private static bool HasContentHashSuffix(string path) =>
            ContentHashSuffixRegex.IsMatch(Path.GetFileName(path));

        public void RemoveIdenticalArchivedVersions()
        {
            var activeFilesByName = customFileManager.GetCustomMapPaths()
                .GroupBy(path => Path.GetFileName(path) ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.OrdinalIgnoreCase);

            foreach (string archiveName in new[] { "OLD_DRAFTS", "OLD_VERSIONS" })
            {
                string archiveDirectory = Path.Combine(FileUtils.CustomSongsPath, archiveName);
                if (!Directory.Exists(archiveDirectory))
                {
                    continue;
                }

                foreach (string archivedPath in Directory.GetFiles(archiveDirectory, "*.synth"))
                {
                    string fileName = Path.GetFileName(archivedPath);
                    if (!activeFilesByName.TryGetValue(fileName, out var activePaths))
                    {
                        continue;
                    }

                    foreach (string activePath in activePaths)
                    {
                        try
                        {
                            if (!FilesAreIdentical(archivedPath, activePath))
                            {
                                continue;
                            }

                            if (customFileManager.DryRun)
                            {
                                LogRow($"Dry run: would remove identical archived copy {archivedPath}");
                            }
                            else if (!Purge)
                            {
                                LogRow(
                                    $"Keeping identical archived copy {archivedPath}; " +
                                    "pass --purge to remove it.");
                            }
                            else
                            {
                                File.Delete(archivedPath);
                                LogRow($"Removed identical archived copy {archivedPath}");
                            }
                            break;
                        }
                        catch (Exception e)
                        {
                            logger.ErrorLog($"Failed to compare archived map {archivedPath}: {e.Message}");
                            break;
                        }
                    }
                }
            }
        }

        private async Task<Dictionary<int, List<string>>> GetUnpublishedCopiesById(string unpublishedDirectory)
        {
            var copiesById = new Dictionary<int, List<string>>();
            if (!Directory.Exists(unpublishedDirectory))
            {
                return copiesById;
            }

            foreach (string filePath in Directory.GetFiles(unpublishedDirectory, "*.synth"))
            {
                int? mapId = GetMapIdFromFileName(filePath);
                if (!mapId.HasValue)
                {
                    var metadata = await CustomFileManager.ParseLocalMap(filePath, logger);
                    if (metadata != null && metadata.id > 0)
                    {
                        mapId = metadata.id;
                    }
                }

                if (mapId.HasValue)
                {
                    if (!copiesById.TryGetValue(mapId.Value, out var copies))
                    {
                        copies = new List<string>();
                        copiesById.Add(mapId.Value, copies);
                    }
                    copies.Add(filePath);
                }
            }

            return copiesById;
        }

        private bool DeleteUnpublishedCopies(int mapId, Dictionary<int, List<string>> copiesById)
        {
            if (!copiesById.TryGetValue(mapId, out var copies))
            {
                return true;
            }

            bool succeeded = true;
            foreach (string copyPath in copies)
            {
                try
                {
                    if (File.Exists(copyPath))
                    {
                        File.Delete(copyPath);
                    }
                }
                catch (Exception e)
                {
                    logger.ErrorLog($"Failed to remove unpublished copy {copyPath}: {e.Message}");
                    succeeded = false;
                }
            }

            if (succeeded)
            {
                copiesById.Remove(mapId);
            }
            return succeeded;
        }

        private void StoreUnpublishedCopy(
            int mapId,
            string sourcePath,
            string unpublishedDirectory,
            Dictionary<int, List<string>> copiesById)
        {
            string tempPath = Path.Combine(unpublishedDirectory, $".{Guid.NewGuid():N}.tmp");
            string copyPath = Path.Combine(unpublishedDirectory, Path.GetFileName(sourcePath));
            try
            {
                Directory.CreateDirectory(unpublishedDirectory);
                File.Copy(sourcePath, tempPath);
                File.Move(tempPath, copyPath, true);

                var previousCopies = copiesById.TryGetValue(mapId, out var copies)
                    ? copies
                    : new List<string>();
                var retainedCopies = new List<string> { copyPath };
                foreach (string previousCopy in previousCopies)
                {
                    if (string.Equals(previousCopy, copyPath, StringComparison.OrdinalIgnoreCase) ||
                        !File.Exists(previousCopy))
                    {
                        continue;
                    }

                    if (!Purge)
                    {
                        logger.DebugLog(
                            $"Keeping previous unpublished copy {previousCopy}; pass --purge to remove it.");
                        retainedCopies.Add(previousCopy);
                        continue;
                    }
                    try
                    {
                        File.Delete(previousCopy);
                    }
                    catch (Exception e)
                    {
                        logger.ErrorLog($"Failed to remove outdated unpublished copy {previousCopy}: {e.Message}");
                        retainedCopies.Add(previousCopy);
                    }
                }

                copiesById[mapId] = retainedCopies;
                logger.DebugLog($"Updated unpublished copy for beatmap {mapId}");
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Failed to copy unpublished beatmap {mapId}: {e.Message}");
                if (File.Exists(tempPath))
                {
                    FileUtils.DeleteFile(tempPath, logger);
                }
            }
        }

        private static int? GetMapIdFromFileName(string filePath)
        {
            string name = Path.GetFileNameWithoutExtension(filePath);
            if (name.StartsWith("DRAFT-", StringComparison.OrdinalIgnoreCase))
            {
                name = name.Substring("DRAFT-".Length);
            }

            int separator = name.IndexOf('-');
            string idText = separator >= 0 ? name.Substring(0, separator) : name;
            return int.TryParse(idText, out int id) && id > 0 ? id : null;
        }

        private static bool FilesAreIdentical(string firstPath, string secondPath)
        {
            var firstInfo = new FileInfo(firstPath);
            var secondInfo = new FileInfo(secondPath);
            if (firstInfo.Length != secondInfo.Length)
            {
                return false;
            }

            using var sha256 = SHA256.Create();
            using var firstStream = File.OpenRead(firstPath);
            byte[] firstHash = sha256.ComputeHash(firstStream);
            using var secondStream = File.OpenRead(secondPath);
            byte[] secondHash = sha256.ComputeHash(secondStream);
            return firstHash.SequenceEqual(secondHash);
        }

        private bool MoveUpdatedMapsToArchive(IEnumerable<string> oldMapPaths)
        {
            foreach (var oldMapPath in oldMapPaths)
            {
                string destinationFolder = GetUpdatedMapArchiveFolder(oldMapPath);

                if (!MoveFileToArchive(oldMapPath, destinationFolder))
                {
                    return false;
                }
            }

            return true;
        }

        private static string GetUpdatedMapArchiveFolder(string oldMapPath) =>
            IsDraftFileName(Path.GetFileName(oldMapPath))
                ? ArchiveFolders.OldDrafts
                : ArchiveFolders.OldVersions;

        internal static bool IsPathInside(string root, string path) => FileUtils.IsPathInside(root, path);

        internal static string GetSafeDownloadFileName(string? fileName, int id)
        {
            string safeName = Path.GetFileName(fileName ?? "");
            if (string.IsNullOrWhiteSpace(safeName) ||
                string.Equals(safeName, ".", StringComparison.Ordinal) ||
                string.Equals(safeName, "..", StringComparison.Ordinal) ||
                !safeName.EndsWith(".synth", StringComparison.OrdinalIgnoreCase))
            {
                return $"{id}.synth";
            }
            return safeName;
        }

        private void DeleteTempDownload(string tempPath)
        {
            if (File.Exists(tempPath))
            {
                FileUtils.DeleteFile(tempPath, logger);
            }

            string? directory = Path.GetDirectoryName(tempPath);
            if (directory == null || !Directory.Exists(directory))
            {
                return;
            }

            try
            {
                if (!Directory.EnumerateFileSystemEntries(directory).Any())
                {
                    Directory.Delete(directory);
                }
            }
            catch (Exception e)
            {
                logger.DebugLog($"Failed to remove temporary download directory {directory}: {e.Message}");
            }
        }

        private string? CreateTempDownloadPath(string tempDirectory, string fileName)
        {
            string safeName = Path.GetFileName(fileName);
            if (string.IsNullOrWhiteSpace(safeName) ||
                string.Equals(safeName, ".", StringComparison.Ordinal) ||
                string.Equals(safeName, "..", StringComparison.Ordinal))
            {
                logger.ErrorLog($"Refusing unsafe download file name: '{fileName}'");
                return null;
            }

            string tempRoot = Path.GetFullPath(tempDirectory);
            string tempPath = Path.GetFullPath(
                Path.Combine(tempRoot, Guid.NewGuid().ToString("N"), safeName));
            if (!IsPathInside(tempRoot, tempPath))
            {
                logger.ErrorLog($"Refusing download path outside the temporary directory: {fileName}");
                return null;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(tempPath)!);
            return tempPath;
        }

        private async Task<bool> InstallDownloadedMap(
            string tempPath,
            string fileName,
            MapItem? map,
            List<string>? supersededMapPaths)
        {
            tempPath = Path.GetFullPath(tempPath);
            fileName = Path.GetFileName(fileName);
            if (string.IsNullOrWhiteSpace(fileName) ||
                string.Equals(fileName, ".", StringComparison.Ordinal) ||
                string.Equals(fileName, "..", StringComparison.Ordinal))
            {
                logger.ErrorLog($"Refusing unsafe download file name: '{fileName}'");
                return false;
            }

            string? tempRoot = Path.GetDirectoryName(tempPath);
            if (tempRoot == null || !IsPathInside(Path.GetFullPath(tempRoot), tempPath))
            {
                logger.ErrorLog($"Refusing download path outside the temporary directory: {fileName}");
                return false;
            }

            if (!File.Exists(tempPath))
            {
                logger.ErrorLog($"Downloaded file is missing: {Path.GetFileName(tempPath)}");
                return false;
            }
            if (new FileInfo(tempPath).Length == 0)
            {
                logger.ErrorLog($"Downloaded beatmap {map?.id} was empty");
                return false;
            }

            try
            {
                var mapPathsToRemove = supersededMapPaths?
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList() ?? new List<string>();
                if (IsDraftFileName(fileName))
                {
                    mapPathsToRemove = mapPathsToRemove
                        .Where(IsDraftFileName)
                        .ToList();
                }
                if (map != null &&
                    map.id > 0 &&
                    !string.IsNullOrWhiteSpace(map.hash))
                {
                    foreach (MapMetadata sameHashMap in customFileManager.db.GetFromHashAll(map.hash))
                    {
                        if (sameHashMap.id == map.id ||
                            !File.Exists(sameHashMap.FilePath) ||
                            MapVersionHelper.IsArchivePath(sameHashMap.FilePath) ||
                            !(customFileManager.db.IsContentRemoved(ContentType.Map, sameHashMap.id) ||
                              customFileManager.db.IsApiMapConfirmedMissing(sameHashMap.id)))
                        {
                            continue;
                        }

                        if (!mapPathsToRemove.Contains(
                                sameHashMap.FilePath,
                                StringComparer.OrdinalIgnoreCase))
                        {
                            mapPathsToRemove.Add(sameHashMap.FilePath);
                        }
                    }
                }
                var mapPathsToArchive = mapPathsToRemove.Where(File.Exists).ToList();
                string customSongsRoot = Path.GetFullPath(FileUtils.CustomSongsPath);
                string destinationPath = Path.GetFullPath(Path.Combine(customSongsRoot, fileName));
                if (!IsPathInside(customSongsRoot, destinationPath))
                {
                    logger.ErrorLog($"Refusing download destination outside CustomSongs: {fileName}");
                    return false;
                }

                var destinationMap = customFileManager.db.GetFromPath(destinationPath);

                bool keepExistingPublishedDestination = false;
                string installFileName = fileName;
                if (map != null &&
                    map.id > 0 &&
                    map.published &&
                    !map.is_draft &&
                    destinationMap != null &&
                    IsRetainedPublishedVersion(destinationMap) &&
                    File.Exists(destinationPath) &&
                    !FilesAreIdentical(tempPath, destinationPath))
                {
                    int nextVersion = NextFreeVersionForMap(map.id);
                    installFileName = Path.GetFileName(
                        MapVersionHelper.CreateVersionedFileName(fileName, nextVersion));
                    destinationPath = Path.GetFullPath(Path.Combine(customSongsRoot, installFileName));
                    if (!IsPathInside(customSongsRoot, destinationPath))
                    {
                        logger.ErrorLog(
                            $"Refusing retained-version destination outside CustomSongs: {installFileName}");
                        return false;
                    }

                    keepExistingPublishedDestination = true;
                    logger.DebugLog(
                        $"Keeping published version {PathDisplay.Relative(destinationMap.FilePath)} " +
                        $"and installing the new version as {installFileName}.");
                }

                if (mapPathsToRemove.Count == 0 &&
                    File.Exists(destinationPath) &&
                    map != null &&
                    map.id > 0 &&
                    !string.IsNullOrWhiteSpace(map.hash) &&
                    FilesAreIdentical(tempPath, destinationPath))
                {
                    var refreshedMetadata = await CustomFileManager.ParseLocalMap(destinationPath, logger, map);
                    if (refreshedMetadata == null)
                    {
                        return false;
                    }

                    if (destinationMap != null &&
                        (destinationMap.id != refreshedMetadata.id ||
                         !string.Equals(destinationMap.hash, refreshedMetadata.hash, StringComparison.OrdinalIgnoreCase)))
                    {
                        if (!customFileManager.db.RemoveMapByPath(destinationMap.FilePath))
                        {
                            logger.ErrorLog($"Failed to refresh local database entry for identical map: {destinationPath}");
                            return false;
                        }

                        if (!customFileManager.db.TryAddMap(refreshedMetadata, logger))
                        {
                            logger.ErrorLog($"Failed to register refreshed metadata for identical map: {destinationPath}");
                            return false;
                        }
                    }
                    else if (destinationMap == null &&
                             !customFileManager.db.TryAddMap(refreshedMetadata, logger))
                    {
                        logger.ErrorLog($"Failed to register identical map in the local database: {destinationPath}");
                        return false;
                    }

                    File.Delete(tempPath);
                    logger.DebugLog(
                        $"Downloaded payload for beatmap {map.id} matches the installed file; refreshed metadata without archiving or replacing it.");
                    return true;
                }

                if (!keepExistingPublishedDestination &&
                    destinationMap != null &&
                    !mapPathsToRemove.Any(path => string.Equals(
                        Path.GetFullPath(path),
                        destinationPath,
                        StringComparison.OrdinalIgnoreCase)))
                {
                    mapPathsToRemove.Add(destinationMap.FilePath);
                }
                if (!keepExistingPublishedDestination &&
                    File.Exists(destinationPath) &&
                    !mapPathsToArchive.Any(path => string.Equals(
                        Path.GetFullPath(path),
                        destinationPath,
                        StringComparison.OrdinalIgnoreCase)))
                {
                    mapPathsToArchive.Add(destinationPath);
                }

                if (mapPathsToArchive.Count > 0 && !MoveUpdatedMapsToArchive(mapPathsToArchive))
                {
                    return false;
                }

                DateTime? apiTimestampUtc = map?.GetBestAvailableTimestampUtc();
                string finalPath = customFileManager.MoveCustomSong(tempPath, apiTimestampUtc, installFileName);
                if (mapPathsToRemove.Count > 0)
                {
                    foreach (var supersededMapPath in mapPathsToRemove)
                    {
                        var existingMap = customFileManager.db.GetFromPath(supersededMapPath);
                        if (existingMap != null &&
                            !customFileManager.db.RemoveMapByPath(existingMap.FilePath))
                        {
                            logger.ErrorLog($"Failed to remove superseded map database entry: {supersededMapPath}");
                            return false;
                        }
                    }
                }

                if (!await customFileManager.AddLocalMap(finalPath, map))
                {
                    logger.ErrorLog($"Failed to register downloaded beatmap {map?.id}: {installFileName}");
                    return false;
                }

                await Task.Yield();
                TimestampState timestampState = map != null
                    ? TimestampSelector.FromContentItem(map, DateTime.UtcNow)
                    : new TimestampState();
                SynthArchiveInfo archiveInfo = SynthArchiveReader.Read(finalPath);
                ArchiveTimestampInfo archiveTimestamp = SynthArchiveReader.SelectTimestamp(
                    archiveInfo,
                    timestampState.SiteUploadedAtUtc,
                    removedFromSite: map == null);
                DateTime? fileTimestampUtc = TimestampResolver.Resolve(
                    customFileManager.db,
                    ContentType.Map,
                    map?.id ?? 0,
                    map?.hash,
                    finalPath,
                    timestampState,
                    archive: archiveTimestamp);

                if (fileTimestampUtc.HasValue)
                {
                    FileUtils.TrySetDateModifiedUtcIfDifferent(finalPath, fileTimestampUtc.Value, logger);
                    timestampState.FilesystemTimestampUtc = fileTimestampUtc;
                    timestampState.FilesystemTimestampSetAtUtc = DateTime.UtcNow;
                    timestampState.State = TimestampStates.Applied;
                }
                else
                {
                    timestampState.State = TimestampStates.Tracked;
                }

                MapMetadata? downloadedMap = customFileManager.db.GetFromPath(finalPath);
                if (downloadedMap != null)
                {
                    downloadedMap.Timestamp = timestampState;
                    downloadedMap.IsSynthriderzDistributed = SynthriderzDistributionDetector.IsSynthriderzDistributed(
                        finalPath,
                        downloadedMap.id,
                        downloadedMap.hash);
                    downloadedMap.VersionNumber = MapVersionHelper.GetVersionNumber(finalPath);
                    downloadedMap.ArchiveFolder = MapVersionHelper.GetArchiveFolder(finalPath);
                    downloadedMap.IsArchived = false;
                    timestampState.PublicationStatusUnknown = downloadedMap.PublicationStatusUnknown;
                }

                return true;
            }
            finally
            {
                DeleteTempDownload(tempPath);
            }
        }

        private bool MoveFileToArchive(
            string sourcePath,
            string folderName,
            MapMetadata? replacementMap = null)
        {
            try
            {
                string customSongsRoot = Path.GetFullPath(FileUtils.CustomSongsPath);
                string fullSourcePath = Path.GetFullPath(sourcePath);
                if (!IsPathInside(customSongsRoot, fullSourcePath))
                {
                    logger.ErrorLog($"Refusing to archive file outside CustomSongs: {sourcePath}");
                    return false;
                }

                string archiveDirectory = Path.Combine(customSongsRoot, folderName);
                string destinationPath = Path.Combine(archiveDirectory, Path.GetFileName(fullSourcePath));
                if (string.Equals(fullSourcePath, destinationPath, StringComparison.OrdinalIgnoreCase))
                {
                    LogRow(
                        $"Skipping {PathDisplay.Relative(fullSourcePath)}; it is already in {folderName}.");
                    return true;
                }

                Directory.CreateDirectory(archiveDirectory);
                bool copyOnly = ArchiveFolders.IsCopyOnly(folderName);
                bool destinationAlreadyIdentical = false;
                if (File.Exists(destinationPath) && !copyOnly)
                {
                    if (FilesAreIdentical(fullSourcePath, destinationPath))
                    {
                        destinationAlreadyIdentical = true;
                    }
                    else
                    {
                        string name = Path.GetFileNameWithoutExtension(destinationPath);
                        string extension = Path.GetExtension(destinationPath);
                        destinationPath = Path.Combine(archiveDirectory, $"{name}-{Guid.NewGuid():N}{extension}");
                    }
                }

                if (destinationAlreadyIdentical)
                {
                    var duplicateMap = customFileManager.db.GetFromPath(sourcePath) ??
                        customFileManager.db.GetFromPath(fullSourcePath);
                    if (duplicateMap != null && !customFileManager.db.RemoveMapByPath(duplicateMap.FilePath))
                    {
                        logger.ErrorLog(
                            $"Failed to remove duplicate map database entry: " +
                            $"{PathDisplay.Relative(duplicateMap.FilePath)}");
                        return false;
                    }

                    try
                    {
                        File.Delete(fullSourcePath);
                    }
                    catch (Exception e)
                    {
                        logger.ErrorLog(
                            $"Failed to remove duplicate map {PathDisplay.Relative(fullSourcePath)}: {e.Message}");
                        return false;
                    }

                    if (duplicateMap != null && ArchiveFolders.IsMoveOnly(folderName))
                    {
                        customFileManager.DeleteSynthDbRowsForFileName(
                            Path.GetFileName(fullSourcePath),
                            duplicateMap.hash);
                    }
                    LogRow(
                        $"Removed duplicate {Path.GetFileName(fullSourcePath)}; " +
                        $"an identical copy is already in {folderName}.");
                    return true;
                }

                LogRow(
                    $"{(copyOnly ? "Copying" : "Moving")} {Path.GetFileName(fullSourcePath)} to {folderName}");
                if (copyOnly)
                {
                    File.Copy(fullSourcePath, destinationPath, overwrite: true);
                }
                else
                {
                    File.Move(fullSourcePath, destinationPath);
                }

                var existingMap = customFileManager.db.GetFromPath(sourcePath) ??
                    customFileManager.db.GetFromPath(fullSourcePath);
                if (existingMap != null)
                {
                    bool replacementAlreadyIndexed = replacementMap != null &&
                        customFileManager.db.GetFromPath(replacementMap.FilePath) != null;
                    if (copyOnly)
                    {
                        if (replacementMap != null)
                        {
                            bool replaced = replacementAlreadyIndexed
                                ? customFileManager.db.RemoveMapByPath(existingMap.FilePath)
                                : customFileManager.db.ReplaceMapByPath(existingMap.FilePath, replacementMap);
                            if (!replaced)
                            {
                                FileUtils.DeleteFile(destinationPath, logger);
                                logger.ErrorLog(
                                    $"Failed to replace archived map database entry: " +
                                    $"{PathDisplay.Relative(existingMap.FilePath)} -> " +
                                    $"{PathDisplay.Relative(replacementMap.FilePath)}");
                                return false;
                            }
                        }
                    }
                    else
                    {
                        bool databaseUpdated = replacementMap == null
                            ? customFileManager.db.RemoveMapByPath(existingMap.FilePath)
                            : replacementAlreadyIndexed
                                ? customFileManager.db.RemoveMapByPath(existingMap.FilePath)
                                : customFileManager.db.ReplaceMapByPath(existingMap.FilePath, replacementMap);
                        if (!databaseUpdated)
                        {
                            try
                            {
                                File.Move(destinationPath, fullSourcePath);
                            }
                            catch (System.Exception rollbackException)
                            {
                                logger.ErrorLog(
                                    $"Failed to restore '{fullSourcePath}' after its database update failed: {rollbackException.Message}");
                            }
                            logger.ErrorLog(
                                replacementMap != null
                                    ? $"Failed to replace archived map database entry: " +
                                        $"{PathDisplay.Relative(existingMap.FilePath)} -> " +
                                        $"{PathDisplay.Relative(replacementMap.FilePath)}"
                                    : $"Failed to remove archived map database entry: " +
                                        $"{PathDisplay.Relative(existingMap.FilePath)}");
                            return false;
                        }
                    }

                    DateTime now = DateTime.UtcNow;
                    string contentKey = DownloadPolicy.FormatContentKey(ContentType.Map, existingMap.id);
                    int version = MapVersionHelper.GetVersionNumber(fullSourcePath);
                    customFileManager.db.RecordMapVersion(new MapVersionRecord
                    {
                        VersionId = $"{contentKey}:{existingMap.hash}:v{version}",
                        ContentKey = contentKey,
                        SiteId = existingMap.id,
                        Hash = existingMap.hash,
                        VersionNumber = version,
                        FilePath = Path.GetFullPath(destinationPath),
                        FileName = Path.GetFileName(destinationPath),
                        FolderState = folderName,
                        IsActive = false,
                        FirstSeenAtUtc = now,
                        LastSeenAtUtc = now,
                        StateChangedAtUtc = now,
                    }, $"{(copyOnly ? "copied" : "moved")} to {folderName}");

                    if (!copyOnly && ArchiveFolders.IsMoveOnly(folderName))
                    {
                        customFileManager.DeleteSynthDbRowsForFileName(
                            Path.GetFileName(fullSourcePath),
                            existingMap.hash);
                    }
                }

                return true;
            }
            catch (System.Exception e)
            {
                logger.ErrorLog($"Failed to move {sourcePath} to {folderName}: {e.Message}");
                return false;
            }
        }

        private void RefreshLocalDatabaseHashes()
        {
            var savedHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var filePath in customFileManager.GetCustomMapPaths())
            {
                var metadata = customFileManager.db.GetFromPath(filePath);
                if (metadata != null)
                {
                    savedHashes.Add(metadata.hash);
                }
            }

            customFileManager.db.RemoveMissingHashes(savedHashes, reportEmpty: false);
        }

        private static string GetDownloadedFileName(HttpResponseMessage response, int id)
        {
            string? fileName = response.Content.Headers.ContentDisposition?.FileNameStar
                ?? response.Content.Headers.ContentDisposition?.FileName;
            fileName = fileName?.Trim('"');

            if (string.IsNullOrWhiteSpace(fileName) && response.RequestMessage?.RequestUri != null)
            {
                string finalUriFileName = response.RequestMessage.RequestUri.Segments.LastOrDefault() ?? "";
                fileName = Uri.UnescapeDataString(finalUriFileName);
            }

            if (!string.IsNullOrWhiteSpace(fileName))
            {
                return GetSafeDownloadFileName(fileName, id);
            }

            return $"{id}.synth";
        }

        /// <summary>
        /// Gets all beatmap metadata visible in an inclusive ID range.
        /// </summary>
        public async Task<List<MapItem>?> GetMapsInIdRange(int firstId, int lastId, CancellationToken cancellationToken = default)
        {
            var maps = new List<MapItem>();
            int pageSize = 50;
            int pageIndex = 1;
            int pageCount = 1;

            try
            {
                do
                {
                    LogProgress($"Retrieving beatmap ID range: page {pageIndex}", 0);
                    var idRange = new JObject(
                        new JProperty("id",
                            new JObject(
                                new JProperty("$gte", firstId),
                                new JProperty("$lte", lastId)
                            )
                        )
                    );
                    var searchFilter = new JObject(
                        new JProperty("$and",
                            new JArray(idRange)
                        )
                    );

                    string request = $"{MapPageUrl}?sort=id,DESC&limit={pageSize}&page={pageIndex}&s={searchFilter.ToString(Formatting.None)}";
                    string? rawPage = await HttpUtils.Instance.GetStringAsync(new Uri(request), GET_PAGE_TIMEOUT_SEC, logger, cancellationToken);
                    if (string.IsNullOrEmpty(rawPage))
                    {
                        logger.ErrorLog($"Failed to get beatmap ID range page {pageIndex}");
                        return null;
                    }

                    try
                    {
                        MapPage? page = JsonConvert.DeserializeObject<MapPage>(rawPage);
                        if (page == null)
                        {
                            return null;
                        }

                        maps.AddRange(page.data);
                        CacheApiMaps(page.data);
                        pageCount = page.pagecount > 0 ? page.pagecount : 1;
                        LogProgress(
                            $"Retrieved beatmap ID range page {pageIndex}/{pageCount} ({Pluralize.Count(maps.Count, "map")})",
                            1);
                        pageIndex++;
                    }
                    catch (System.Exception e)
                    {
                        logger.ErrorLog($"Failed to deserialize beatmap ID range page: {e.Message}");
                        return null;
                    }
                }
                while (pageIndex <= pageCount && !cancellationToken.IsCancellationRequested);

                string result = cancellationToken.IsCancellationRequested
                    ? $"Stopped retrieving after {Pluralize.Count(maps.Count, "map")}"
                    : $"Retrieved {Pluralize.Count(maps.Count, "map")} in the requested ID range";
                LogProgress(result, 0);
                return maps;
            }
            finally
            {
                CompleteProgressLog();
            }
        }

        /// <summary>
        /// Tries to download all songs from Z with any of the given difficulties and published after the given time.
        /// </summary>
        /// <param name="sinceTime"></param>
        /// <param name="selectedDifficulties"></param>
        /// <returns>True if successfully downloaded (or attempted but none to download). False on failure (i.e. Z is down)</returns>
        public async Task<DownloadResult> DownloadSongsSinceTime(
            DateTimeOffset sinceTime,
            List<string>? selectedDifficulties,
            CancellationToken cancellationToken,
            bool suppressDatabaseSave = false,
            bool finalizeProgress = true,
            string? sourceLabel = null)
        {
            if (customFileManager.DryRun)
            {
                List<MapItem>? previewMaps = await GetMapsSinceTimeForDifficulties(
                    sinceTime,
                    selectedDifficulties,
                    cancellationToken);
                if (previewMaps == null || cancellationToken.IsCancellationRequested)
                {
                    return DownloadResult.failure;
                }

                var plannedMaps = customFileManager.FilterOutExistingMaps(previewMaps);
                if (plannedMaps.Count > 0 && !string.IsNullOrWhiteSpace(sourceLabel))
                {
                    LogRow($"Attempting to download from {sourceLabel}...");
                }
                logger.DebugLog($"Dry run: {Pluralize.Count(plannedMaps.Count, "published beatmap")} would be downloaded.");
                return new DownloadResult(true, plannedMaps.Count);
            }

            int newMapsFound = 0;
            int successfulDownloads = 0;
            int failedDownloads = 0;
            TempDirectoryScope? tempScope = null;
            var downloadTasks = new Queue<(MapItem Map, Task<bool> Task)>();
            try
            {
                List<MapItem>? mapsFromSite = await GetMapsSinceTimeForDifficulties(
                    sinceTime,
                    selectedDifficulties,
                    cancellationToken,
                    finalizeProgress: false);
                if (mapsFromSite == null || cancellationToken.IsCancellationRequested)
                {
                    if (finalizeProgress)
                    {
                        CompleteProgressLog();
                    }
                    return DownloadResult.failure;
                }

                var mapsToDownload = customFileManager.FilterOutExistingMaps(mapsFromSite);
                newMapsFound = mapsToDownload.Count;
                LogProgress(
                    $"{NumberFormatter.FormatCount(customFileManager.db.GetNumberOfMaps())} local beatmaps | " +
                    $"{Pluralize.Count(newMapsFound, "new beatmap")} to download since " +
                    $"{sinceTime.ToLocalTime():yyyy-MM-dd HH:mm:ss zzz}",
                    0);
                if (newMapsFound > 0 && !string.IsNullOrWhiteSpace(sourceLabel))
                {
                    LogRow($"Attempting to download from {sourceLabel}...");
                }
                if (newMapsFound == 0)
                {
                    // Keep the zero-download summary visible; later timestamp finalization
                    // owns a new live block instead of overwriting this row.
                    CompleteProgressLog();
                    return new DownloadResult(true, 0);
                }

                tempScope = new TempDirectoryScope("Download", logger);
                var tempDir = tempScope.Path;
                tempScope.Announce();
                var downloadTimer = Stopwatch.StartNew();
                int completedDownloads = 0;

                void ReportDownloadProgress()
                {
                    LogProgress(
                        $"Downloading beatmaps: {completedDownloads}/{newMapsFound} | " +
                        $"{downloadTimer.Elapsed.TotalSeconds:0.0}s",
                        0);
                }

                async Task CompleteOldestDownload()
                {
                    var pending = downloadTasks.Dequeue();
                    if (await pending.Task)
                    {
                        successfulDownloads++;
                        LogInfoRow(FormatBeatmap(pending.Map, "Downloaded"));
                    }
                    else
                    {
                        failedDownloads++;
                    }

                    completedDownloads++;
                    ReportDownloadProgress();
                }

                int count = 1;
                ReportDownloadProgress();
                foreach (MapItem map in mapsToDownload)
                {
                    downloadTasks.Enqueue((map, DownloadMap(map, tempDir, cancellationToken)));
                    count++;

                    // Limit the number of simultaneous downloads
                    while (downloadTasks.Count > PARALLEL_DOWNLOAD_LIMIT)
                    {
                        // logger.DebugLog($"More than {PARALLEL_DOWNLOAD_LIMIT} downloads queued, waiting...");
                        // This is safe since we aren't adding any more to this while we wait
                        await CompleteOldestDownload();
                    }

                    // Every so often for bulk downloads, save the database
                    if (count % 100 == 0)
                    {
                        while (downloadTasks.Count > 0)
                        {
                            await CompleteOldestDownload();
                        }

                        await customFileManager.db.Save();
                    }
                }

                while (downloadTasks.Count > 0)
                {
                    await CompleteOldestDownload();
                }

                downloadTimer.Stop();
                LogProgress(
                    $"Downloaded {Pluralize.Count(successfulDownloads, "beatmap")} | " +
                    $"Failed {failedDownloads} | " +
                    $"{downloadTimer.Elapsed.TotalSeconds:0.0}s",
                    0);
                CompleteProgressLog();
                if (!suppressDatabaseSave && !await customFileManager.db.Save())
                {
                    logger.ErrorLog("Failed to save database after downloads.");
                }
            }
            catch (System.Exception e)
            {
                CompleteProgressLog();
                logger.ErrorLog($"Failed to download maps: {e.Message}");
                return DownloadResult.failure;
            }
            finally
            {
                while (downloadTasks.Count > 0)
                {
                    try
                    {
                        await downloadTasks.Dequeue().Task;
                    }
                    catch (Exception)
                    {
                    }
                }

                tempScope?.Dispose();
            }

            return new DownloadResult(
                failedDownloads == 0,
                newMapsFound,
                successfulDownloads,
                failedDownloads);
        }

        /// <summary>
        /// Downloads the given MapItem to the destination directory
        /// Returns true if successful, false if not
        /// </summary>
        /// <param name="map"></param>
        /// <param name="destDir"></param>
        /// <param name="cancellationToken"></param>
        /// <returns></returns>
        public async Task<bool> DownloadMap(MapItem map, string destDir, CancellationToken cancellationToken = default)
        {
            CancellationContext.SetItem(FormatBeatmap(map, "Downloading"));
            if (customFileManager.ShouldSkipMap(map) ||
                customFileManager.ShouldSkipByPolicy(map, customFileManager.BypassDownloadPolicy))
            {
                return false;
            }

            var fullUrl = GetDownloadUrl(map);

            string? tempPath = null;
            try
            {
                string fileName = GetSafeDownloadFileName(map.filename, map.id);
                tempPath = CreateTempDownloadPath(destDir, fileName);
                if (tempPath == null)
                {
                    return false;
                }

                var download = await HttpUtils.Instance.DownloadToFileAsync(
                    new Uri(fullUrl),
                    tempPath,
                    GET_MAP_TIMEOUT_SEC,
                    logger,
                    cancellationToken);
                if (!download.Success)
                {
                    logger.ErrorLog($"Error getting map data from {fullUrl}");
                    return false;
                }

                var supersededMapPaths = customFileManager.db.GetLocalMapsByIdCopy(map.id)
                    .Where(existingMap => IsMapUpdated(existingMap, map))
                    .Where(existingMap => !IsRetainedPublishedVersion(existingMap))
                    .Select(existingMap => existingMap.FilePath)
                    .ToList();
                return await InstallDownloadedMap(
                    tempPath,
                    fileName,
                    map,
                    supersededMapPaths.Count == 0 ? null : supersededMapPaths);
            }
            catch (System.Exception e)
            {
                logger.ErrorLog($"Failed to download map {map.id} ({map.title}): {e.Message}");
            }
            finally
            {
                if (tempPath != null)
                {
                    DeleteTempDownload(tempPath);
                }
            }

            return false;
        }

        private static string FormatBeatmap(MapItem map, string action)
        {
            string fileName = Path.GetFileName(map.filename ?? "");
            if (string.IsNullOrWhiteSpace(fileName))
            {
                fileName = $"{map.id}.synth";
            }

            var details = new List<string> { $"ID {map.id}" };
            if (!string.IsNullOrWhiteSpace(map.title))
            {
                details.Add($"Title: {map.title}");
            }
            if (!string.IsNullOrWhiteSpace(map.artist))
            {
                details.Add($"Artist: {map.artist}");
            }
            if (!string.IsNullOrWhiteSpace(map.mapper))
            {
                details.Add($"Mapper: {map.mapper}");
            }
            details.Add($"File: {fileName}");

            return $"{action} beatmap: {string.Join(" | ", details)}";
        }

        /// <summary>
        /// Gets one page of map metdata, with the given filters
        /// </summary>
        /// <param name="pageSize"></param>
        /// <param name="pageIndex"></param>
        /// <param name="sinceTime"></param>
        /// <param name="includedDifficulties"></param>
        /// <returns></returns>
        public virtual async Task<MapPage?> GetMapPage(
            int pageSize,
            int pageIndex,
            DateTimeOffset sinceTime,
            List<string>? includedDifficulties,
            CancellationToken cancellationToken = default,
            bool applyMapFilters = true)
        {
            var apiEndpoint = MapPageUrl;
            var sort = "published_at,DESC";

            JArray searchParameters = new JArray();

            var publishedDateRange = new JObject(
                new JProperty("published_at",
                    new JObject(
                        new JProperty("$gt",
                            new JValue(sinceTime.UtcDateTime)
                        )
                    )
                )
            );

            searchParameters.Add(publishedDateRange);
            if (applyMapFilters && customFileManager.SkipBeatSaberConvert)
            {
                searchParameters.Add(new JObject(
                    new JProperty("beat_saber_convert",
                        new JObject(new JProperty("$ne", new JValue(true))))));
            }
            if (applyMapFilters && customFileManager.SkipAutomapper)
            {
                searchParameters.Add(new JObject(
                    new JProperty("automapper",
                        new JObject(new JProperty("$ne", new JValue(true))))));
            }

            if (includedDifficulties != null)
            {
                var difficultyFilter = new JObject(
                    new JProperty("difficulties",
                        new JObject(
                            new JProperty("$jsonContainsAny",
                                new JArray(includedDifficulties)
                            )
                        )
                    )
                );
                searchParameters.Add(difficultyFilter);
            }

            var searchFilter = new JObject(
                new JProperty("$and", searchParameters)
            );

            string request = $"{apiEndpoint}?sort={sort}&limit={pageSize}&page={pageIndex}&s={searchFilter.ToString(Formatting.None)}";
            var requestUri = new Uri(request);
            string? rawPage = await HttpUtils.Instance.GetStringAsync(requestUri, GET_PAGE_TIMEOUT_SEC, logger, cancellationToken);
            if (string.IsNullOrEmpty(rawPage))
            {
                logger.ErrorLog($"Failed to get page at uri {requestUri}");
                return null;
            }

            // logger.DebugLog("Deserializing page...");
            try
            {
                MapPage? page = JsonConvert.DeserializeObject<MapPage>(rawPage);
                if (page != null)
                {
                    CacheApiMaps(page.data);
                }
                return page;
            }
            catch (System.Exception e)
            {
                logger.ErrorLog($"Failed to deserialize map page: {e.Message}");
                return null;
            }
        }

        /// <summary>
        /// Gets all maps since the given time with one of the given difficulties.
        /// Returns an empty list if none found, and null if an error occurred.
        /// </summary>
        /// <param name="sinceTime"></param>
        /// <param name="selectedDifficulties"></param>
        /// <param name="cancellationToken"></param>
        /// <returns></returns>
        public async Task<List<MapItem>?> GetMapsSinceTimeForDifficulties(
            DateTimeOffset sinceTime,
            List<string>? selectedDifficulties,
            CancellationToken cancellationToken = default,
            bool finalizeProgress = true)
        {
            var maps = new List<MapItem>();

            int numPages = 1;
            int pageSize = 50;
            int pageIndex = 1;

            do
            {
                if (!Console.IsOutputRedirected)
                {
                    LogProgress($"Requesting published beatmaps: page {pageIndex}/{numPages}", 0);
                }

                MapPage? page = await GetMapPage(pageSize, pageIndex, sinceTime, selectedDifficulties, cancellationToken);
                if (page == null)
                {
                    CompleteProgressLog();
                    logger.ErrorLog($"Returned null page {pageIndex}! Aborting.");
                    return null;
                }

                foreach (MapItem item in page.data)
                {
                    // For now, don't care about existing files, just overwrite them
                    maps.Add(item);
                }
                LogProgress(
                    $"Page {pageIndex}/{numPages}: " +
                    $"{Pluralize.Count(maps.Count, "published beatmap")}",
                    0);

                // Set total page count from responses
                numPages = page.pagecount;

                pageIndex++;
            }
            while (pageIndex <= numPages && !cancellationToken.IsCancellationRequested);

            if (finalizeProgress)
            {
                CompleteProgressLog();
            }
            return maps;
        }

        private string DescribeMissingBeatmap(
            int id,
            IReadOnlyCollection<MapMetadata>? localMaps = null)
        {
            var details = new List<string> { $"ID {id}" };
            if (_mapsByIdCache.TryGetValue(id, out MapItem? apiMap))
            {
                details.Add($"title='{apiMap.title ?? apiMap.name ?? "unknown"}'");
                details.Add($"artist='{apiMap.artist ?? "unknown"}'");
                details.Add($"mapper='{apiMap.mapper ?? apiMap.user?.username ?? "unknown"}'");
                details.Add($"API status={apiMap.Status}");
                details.Add($"API filename='{apiMap.filename ?? "unknown"}'");
                details.Add($"API hash='{apiMap.hash ?? "unknown"}'");
                if (apiMap.GetBestAvailableTimestampUtc() is DateTime timestamp)
                {
                    details.Add($"API timestamp={timestamp:u}");
                }
                if (apiMap.download_count > 0)
                {
                    details.Add($"downloads={apiMap.download_count}");
                }
            }
            else
            {
                details.Add("API metadata=none");
            }

            localMaps ??= customFileManager.db.GetLocalMapsByIdCopy(id);
            if (localMaps.Count == 0)
            {
                details.Add("local=none");
            }
            else
            {
                foreach (MapMetadata map in localMaps)
                {
                    string state = map.IsArchived
                        ? $"archived:{map.ArchiveFolder ?? "unknown"}"
                        : map.IsDraft
                            ? "draft"
                            : map.Published
                                ? "published"
                                : "unpublished";
                    details.Add(
                        $"local path='{map.FilePath}' hash='{map.hash}' " +
                        $"version={map.VersionNumber} state={state}");
                }
            }

            return $"Confirmed missing beatmap {string.Join(" | ", details)}.";
        }

        private void LogProgress(string message, int line)
        {
            if (line == 0)
            {
                _progress.Status(message);
            }
            else
            {
                _progress.Detail(message);
            }
        }

        private void LogProgress(IReadOnlyList<ProgressSegment> segments, int line) =>
            _progress.Summary(segments, line);

        private static ProgressSegment Header(string text) =>
            new(text, ConsoleOutput.InfoColor);

        private static ProgressSegment Value(string text) =>
            new(text, ConsoleOutput.BodyColor);

        private void CompleteProgressLog()
        {
            _progress.Close();
            _progress.Reset();
        }

        private void LogRow(string message) => _progress.Event(message, verboseOnly: true);

        private void LogInfoRow(string message) => _progress.Event(message);

        /// <summary>
        /// Gets all map metadata from the site and uses that to fix local timestamps
        /// </summary>
        /// <param name="selectedDifficulties"></param>
        /// <param name="cancellationToken"></param>
        /// <returns>False on failure, true on success (even if none were changed)</returns>
        public async Task<bool> ApplyTimestampFixes(List<string> selectedDifficulties, CancellationToken cancellationToken = default)
        {
            try
            {
                var sinceTime = DateTime.UnixEpoch;

                logger.DebugLog("Getting all map metadata from site");
                var mapsFromZ = await GetMapsSinceTimeForDifficulties(sinceTime, selectedDifficulties, cancellationToken);
                await Task.Yield();

                // Couldn't get Z data
                if (mapsFromZ == null || cancellationToken.IsCancellationRequested)
                {
                    return false;
                }

                logger.DebugLog("Fixing local files...");
                var notFoundLocally = 0;
                var numProcessed = 0;
                var numScanned = 0;
                LogProgress($"Applying timestamp updates: 0/{mapsFromZ.Count} {Pluralize.Word(mapsFromZ.Count, "map")}", 0);
                foreach (var apiMap in mapsFromZ)
                {
                    numScanned++;
                    var localMetadata = string.IsNullOrEmpty(apiMap.hash) ? null : customFileManager.db.GetFromHash(apiMap.hash);
                    if (localMetadata == null || string.IsNullOrEmpty(localMetadata.FilePath))
                    {
                        notFoundLocally++;
                        if (numScanned % 100 == 0 || numScanned == mapsFromZ.Count)
                        {
                            LogProgress(
                                $"Applying timestamp updates: {numScanned}/{mapsFromZ.Count} {Pluralize.Word(mapsFromZ.Count, "map")}",
                                0);
                            LogProgress($"Updated local timestamps: {numProcessed}", 1);
                        }
                        continue;
                    }

                    var fileName = Path.GetFileName(localMetadata.FilePath);
                    var publishedAtUtc = apiMap.GetPublishedAtUtc();
                    if (publishedAtUtc == null)
                    {
                        logger.DebugLog($"Couldn't parse published_at timestamp {apiMap.published_at}");
                    }
                    else
                    {
                        if (FileUtils.TryGetDateModifiedUtc(localMetadata.FilePath, logger, out var originalTimeUtc))
                        {
                            if (_logVerbose || originalTimeUtc != publishedAtUtc)
                            {
                                logger.DebugLog($"{Path.GetFileNameWithoutExtension(fileName)}: {originalTimeUtc} => {publishedAtUtc}");
                            }
                        }
                        FileUtils.TrySetDateModifiedUtcIfDifferent(localMetadata.FilePath, publishedAtUtc.GetValueOrDefault(), logger);
                    }

                    numProcessed++;

                    // Don't hog main thread
                    if (numProcessed % 20 == 0)
                    {
                        await Task.Yield();
                    }

                    // Let user know work is happening
                    if (numScanned % 100 == 0 || numScanned == mapsFromZ.Count)
                    {
                        LogProgress(
                            $"Applying timestamp updates: {numScanned}/{mapsFromZ.Count} {Pluralize.Word(mapsFromZ.Count, "map")}",
                            0);
                        LogProgress($"Updated local timestamps: {numProcessed}", 1);
                    }
                }

                LogProgress($"Updated timestamps for {Pluralize.Count(numProcessed, "local map")}", 0);
                CompleteProgressLog();
                logger.DebugLog($"{notFoundLocally} files from Z not found locally and skipped");
                logger.DebugLog("Finished correcting timestamps");

                return true;
            }
            catch (Exception e)
            {
                CompleteProgressLog();
                logger.ErrorLog("Failed to fix timestamps: " + e.Message);
                return false;
            }
        }
    }
}
