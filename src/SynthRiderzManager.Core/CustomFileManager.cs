using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SQLite;
using SynthRiderzManager.Core.Models;

// Avoid annoying warnings in Unity
#nullable enable

namespace SynthRiderzManager.Core
{
    public class CustomFileManager
    {
        // Metadata is a small JSON object; reject zip entries that would expand into an
        // unbounded allocation before any parsing happens.
        private const long MaxMetadataEntryBytes = 1 * 1024 * 1024;
        private readonly ProgressReporter _progress;

        private sealed class SynthDbMetadataTrackRow
        {
            [Column("id")]
            public int Id { get; set; }

            [Column("file_name")]
            public string? FileName { get; set; }

            [Column("leaderboard_hash")]
            public string? Hash { get; set; }

            [Column("song_name")]
            public string? SongName { get; set; }

            [Column("author")]
            public string? Author { get; set; }

            [Column("beatmapper")]
            public string? Beatmapper { get; set; }
        }

        private sealed class SynthDbMetadataStageRow
        {
            [Column("id")]
            public int Id { get; set; }

            [Column("file_name")]
            public string? FileName { get; set; }

            [Column("normStageName")]
            public string? NormStageName { get; set; }

            [Column("normStageAuthor")]
            public string? NormStageAuthor { get; set; }

            [Column("spinStageName")]
            public string? SpinStageName { get; set; }

            [Column("spinStageAuthor")]
            public string? SpinStageAuthor { get; set; }
        }

        private sealed class DraftTrackSongName
        {
            public DraftTrackSongName()
            {
            }

            [Column("id")]
            public int Id { get; set; }

            [Column("file_name")]
            public string FileName { get; set; } = "";

            [Column("leaderboard_hash")]
            public string? Hash { get; set; }

            [Column("song_name")]
            public string? SongName { get; set; }
        }

        private sealed class LocalSongFileMetadata
        {
            public string? Hash { get; init; }
            public int Id { get; init; } = -1;
            public string? SongName { get; init; }
            public bool IsUnpublished { get; init; }
        }

        private static readonly Regex DraftFilenameVersionRegex = new(
            @"^DRAFT-(?<id>\d+|XXXX)(?:-v(?<version>\d+))?-",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex MapIdFromFileNameRegex = new(
            @"^(?:DRAFT-)?(?<id>\d+)-",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);


        public bool _logVerbose = false;

        public ILogHandler logger;
        public LocalDatabase db;
        private readonly ConcurrentDictionary<int, MapItem> _apiMapMetadata = new();
        private readonly ConcurrentDictionary<string, byte> _newlyAddedMapPaths =
            new(StringComparer.OrdinalIgnoreCase);
        public bool SkipBeatSaberConvert { get; set; }
        public bool SkipAutomapper { get; set; }
        public bool DryRun { get; set; }
        public DownloadPolicy? DownloadPolicy { get; set; }
        public DownloadPolicyOptions DownloadPolicyOptions { get; set; } = new();
        public bool BypassDownloadPolicy { get; set; }

        private readonly string MAP_EXTENSION = ".synth";
        private readonly HashSet<string> STAGE_EXTENSIONS = new()
        {
            ".stagequest", // Old quest stages, still used for Q1 and Pico
            ".spinstagequest", // Old quest spin stages, still used for Q1 and Pico
            ".stagedroid" // Q2+ stage files, used for both spin and non-spin stages
        };
        private readonly string PLAYLIST_EXTENSION = ".playlist";

        public CustomFileManager(ILogHandler logger)
        {
            this.logger = logger;
            _progress = new ProgressReporter(logger);
            db = new LocalDatabase(logger);
        }

        public void CacheApiMapMetadata(IEnumerable<MapItem> maps)
        {
            foreach (var map in maps)
            {
                if (map.id <= 0)
                {
                    continue;
                }

                if (_apiMapMetadata.TryGetValue(map.id, out MapItem? existing))
                {
                    // Fallback APIs may omit immutable type flags. Never let a sparse
                    // response clear a flag that another source already confirmed.
                    map.beat_saber_convert |= existing.beat_saber_convert;
                    map.automapper |= existing.automapper;
                }
                _apiMapMetadata[map.id] = map;
                DateTime now = DateTime.UtcNow;
                db.RecordVoteObservation(map, ContentType.Map, now);
                db.RecordContentMetadata(
                    ContentMetadataSnapshot.FromContentItem(map, ContentType.Map, now));
            }
        }

        public List<MapItem> GetCachedApiMapMetadata() =>
            _apiMapMetadata.Values
                .Select(ApplyContentOverride)
                .OrderBy(map => map.id)
                .ToList();

        public List<MapItem> GetCachedApiMapMetadataFromCache() =>
            db.GetContentMetadataCopy()
                .Where(snapshot => snapshot.ContentType == ContentType.Map && snapshot.SiteId > 0)
                .Select(snapshot => snapshot.ToMapItem())
                .GroupBy(map => map.id)
                .Select(group => group.First())
                .OrderBy(map => map.id)
                .ToList();

        private MapItem ApplyContentOverride(MapItem map)
        {
            MapItem copy = map.Clone();
            ContentOverride? contentOverride = db.GetContentOverride(ContentType.Map, map.id);
            if (contentOverride == null)
            {
                return copy;
            }

            if (!string.IsNullOrWhiteSpace(contentOverride.Title))
            {
                copy.title = contentOverride.Title;
            }
            if (!string.IsNullOrWhiteSpace(contentOverride.Artist))
            {
                copy.artist = contentOverride.Artist;
            }
            if (!string.IsNullOrWhiteSpace(contentOverride.Mapper))
            {
                copy.mapper = contentOverride.Mapper;
            }
            return copy;
        }

        public HashSet<int> GetDraftTrackMapIds()
        {
            if (!File.Exists(FileUtils.SynthDBPath))
            {
                return new HashSet<int>();
            }

            try
            {
                using var connection = new SQLiteConnection(FileUtils.SynthDBPath, SQLiteOpenFlags.ReadOnly);
                return connection.Query<DraftTrackSongName>(
                        "SELECT id, file_name FROM TracksCache " +
                        "WHERE SUBSTR(UPPER(COALESCE(file_name, '')), 1, 6) = 'DRAFT-'")
                    .Select(track => GetMapIdFromFileName(track.FileName))
                    .Where(id => id > 0)
                    .ToHashSet();
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Failed to read DRAFT map IDs from SynthDB: {e.Message}");
                return new HashSet<int>();
            }
        }

        public bool ShouldSkipMap(MapItem map) =>
            ShouldSkipMap(map.beat_saber_convert, map.automapper);

        public bool ShouldSkipMap(bool beatSaberConvert, bool automapper) =>
            (SkipBeatSaberConvert && beatSaberConvert) ||
            (SkipAutomapper && automapper);

        public bool ShouldSkipByPolicy(MapItem map, bool bypassPolicy = false)
        {
            if (DownloadPolicy == null)
            {
                return false;
            }

            PolicyDecision decision = DownloadPolicy.Evaluate(
                map,
                ContentType.Map,
                bypassPolicy ? DownloadPolicyOptions.WithoutBypass() : DownloadPolicyOptions,
                GetMapperSnapshotForMap(db, map));
            if (bypassPolicy)
            {
                if (decision.Reasons.Count > 0)
                {
                    DownloadPolicy.LogReasons(
                        logger,
                        ContentType.Map,
                        map.id,
                        decision.Reasons,
                        "Would have failed policy");
                }
                return false;
            }

            if (decision.Bypassed)
            {
                if (decision.Reasons.Count > 0)
                {
                    DownloadPolicy.LogReasons(
                        logger,
                        ContentType.Map,
                        map.id,
                        decision.Reasons,
                        "Policy overridden");
                }
                return false;
            }

            if (!decision.Allowed)
            {
                DownloadPolicy.LogReasons(
                    logger,
                    ContentType.Map,
                    map.id,
                    decision.Reasons,
                    "Skipped by policy");
                return true;
            }
            return false;
        }

        public void ReportWouldFailPolicy(MapItem map)
        {
            if (DownloadPolicy == null)
            {
                return;
            }

            PolicyDecision decision = DownloadPolicy.Evaluate(
                map,
                ContentType.Map,
                DownloadPolicyOptions.WithoutBypass(),
                GetMapperSnapshotForMap(db, map));
            if (decision.Reasons.Count > 0)
            {
                DownloadPolicy.LogReasons(
                    logger,
                    ContentType.Map,
                    map.id,
                    decision.Reasons,
                    "Would have failed policy");
            }
        }

        public async Task Initialize(CancellationToken cancellationToken = default)
        {
            await RefreshLocalDatabase(cancellationToken);
        }

        /// Parses the map at the given path and adds it to the collection
        public async Task<bool> AddLocalMap(string mapPath, MapItem? apiMap)
        {
            var metadata = await ParseLocalMap(mapPath, logger, apiMap);
            if (metadata == null)
            {
                logger.ErrorLog("Failed to parse map " + Path.GetFileNameWithoutExtension(mapPath));
                return false;
            }

            _newlyAddedMapPaths.TryAdd(Path.GetFullPath(metadata.FilePath), 0);
            bool added = db.TryAddMap(metadata, logger);
            if (added)
            {
                DateTime now = DateTime.UtcNow;
                string contentKey = DownloadPolicy.FormatContentKey(ContentType.Map, metadata.id);
                db.RecordMapVersion(new MapVersionRecord
                {
                    VersionId = $"{contentKey}:{metadata.hash}:v{metadata.VersionNumber}",
                    ContentKey = contentKey,
                    SiteId = metadata.id,
                    Hash = metadata.hash,
                    VersionNumber = metadata.VersionNumber,
                    FilePath = Path.GetFullPath(metadata.FilePath),
                    FileName = Path.GetFileName(metadata.FilePath),
                    FolderState = metadata.ArchiveFolder ?? ArchiveFolders.Active,
                    IsActive = !metadata.IsArchived,
                    FirstSeenAtUtc = now,
                    LastSeenAtUtc = now,
                    StateChangedAtUtc = now,
                }, "added");
            }
            return added;
        }

        public string[] GetNewlyAddedMapPaths() => _newlyAddedMapPaths.Keys.ToArray();

        public List<PendingSynthDbUpdate> GetPendingSynthDbUpdates() =>
            db.GetPendingSynthDbUpdatesCopy();

        public int QueuePendingSynthDbUpdates(
            IEnumerable<string> filePaths,
            bool needsInsert,
            bool needsMarker,
            bool needsTimestamp)
        {
            int queued = 0;
            foreach (string filePath in filePaths
                         .Where(path => !string.IsNullOrWhiteSpace(path))
                         .Select(Path.GetFullPath)
                         .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                MapMetadata? localMap = db.GetFromPath(filePath);
                if (db.QueuePendingSynthDbUpdate(
                        filePath,
                        localMap?.id ?? 0,
                        localMap?.hash,
                        needsInsert,
                        needsMarker,
                        needsTimestamp))
                {
                    queued++;
                }
            }

            return queued;
        }

        public int RemovePendingSynthDbUpdates(IEnumerable<string> filePaths) =>
            db.RemovePendingSynthDbUpdates(filePaths);

        /// <summary>
        /// Map files whose SynthDB timestamp write did not complete in an earlier run, for
        /// example because Synth Riders was still open. These are safe to flush before a fix.
        /// </summary>
        public string[] GetOutstandingSynthDbMapPaths() => db.GetLocalMapsCopy()
            .Where(map => File.Exists(map.FilePath))
            .Where(map => map.Timestamp?.DesiredTimestampUtc != null)
            .Where(map => map.Timestamp!.SynthDbTimestampUtc == null ||
                map.Timestamp.State is TimestampStates.Pending or TimestampStates.Tracked or
                    TimestampStates.SynthDbOnly or TimestampStates.Failed)
            .Select(map => Path.GetFullPath(map.FilePath))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        public string[] GetCustomMapPaths() => GetSynthriderzMapFiles(FileUtils.CustomSongsPath);

        public string[] GetAllCustomMapPaths() =>
            GetSynthriderzMapFiles(FileUtils.CustomSongsPath, recursive: true);

        public string[] GetActiveCustomMapPaths() =>
            GetAllCustomMapPaths()
                .Where(path => !MapVersionHelper.IsArchivePath(path))
                .ToArray();

        /// Returns list of all maps downloaded from synthriderz.com located in the given directory.
        /// If none found or error occurs, returns empty array
        public string[] GetSynthriderzMapFiles(string rootDirectory, bool recursive = false)
        {
            try
            {
                var directoryExists = Directory.Exists(rootDirectory);

                if (_logVerbose)
                {
                    logger.DebugLog($"Getting map files from {rootDirectory}. Directory exists? {directoryExists}");
                }

                if (directoryExists)
                {
                    return Directory.GetFiles(
                        rootDirectory,
                        $"*{MAP_EXTENSION}",
                        new EnumerationOptions
                        {
                            RecurseSubdirectories = recursive,
                            IgnoreInaccessible = true,
                        });
                }
            }
            catch (System.Exception e)
            {
                logger.ErrorLog("Failed to get files: " + e.Message);
            }

            return Array.Empty<string>();
        }

        /// Returns list of all stages downloaded from synthriderz.com located in the given directory.
        /// If none found or error occurs, returns empty array
        public string[] GetSynthriderzStageFiles(string rootDirectory)
        {
            try
            {
                var directoryExists = Directory.Exists(rootDirectory);

                if (_logVerbose)
                {
                    logger.DebugLog($"Getting stage files from {rootDirectory}. Directory exists? {directoryExists}");
                }

                if (directoryExists)
                {
                    var filePaths = new List<string>();
                    foreach (var stageExtension in STAGE_EXTENSIONS)
                    {
                        filePaths.AddRange(Directory.GetFiles(rootDirectory, $"*{stageExtension}"));
                    }
                    return filePaths.ToArray();
                }
            }
            catch (System.Exception e)
            {
                logger.ErrorLog("Failed to get files: " + e.Message);
            }

            return Array.Empty<string>();
        }

        /// Returns list of all playlists downloaded from synthriderz.com located in the given directory.
        /// If none found or error occurs, returns empty array
        public string[] GetSynthriderzPlaylistFiles(string rootDirectory)
        {
            try
            {
                var directoryExists = Directory.Exists(rootDirectory);

                if (_logVerbose)
                {
                    logger.DebugLog($"Getting playlist files from {rootDirectory}. Directory exists? {directoryExists}");
                }

                if (directoryExists)
                {
                    var filePaths = new List<string>();
                    return Directory.GetFiles(rootDirectory, $"*{PLAYLIST_EXTENSION}");
                }
            }
            catch (System.Exception e)
            {
                logger.ErrorLog("Failed to get files: " + e.Message);
            }

            return Array.Empty<string>();
        }

        private void LogRow(string message) => _progress.Event(message, verboseOnly: true);

        /// Returns a new list with all maps in the source list that aren't contained in the user's custom song directory already
        public List<MapItem> FilterOutExistingMaps(List<MapItem> maps)
        {
            var localMapsById = db.GetLocalMapsCopy()
                .Where(map => map.id > 0)
                .GroupBy(map => map.id)
                .ToDictionary(group => group.Key, group => group.ToList());

            var mapsToDownload = new List<MapItem>();
            foreach (var mapItem in maps)
            {
                if (ShouldSkipMap(mapItem) ||
                    string.IsNullOrEmpty(mapItem.hash) ||
                    ShouldSkipByPolicy(mapItem, BypassDownloadPolicy))
                {
                    continue;
                }

                var matchingHashMap = db.GetFromHash(mapItem.hash);
                var existingMaps = mapItem.id > 0 && localMapsById.TryGetValue(mapItem.id, out var mapsForId)
                    ? mapsForId
                    : new List<MapMetadata>();
                bool hasFilenameMismatch = existingMaps.Any(existingMap =>
                    !string.Equals(
                        Path.GetFileName(existingMap.FilePath),
                        mapItem.filename,
                        StringComparison.OrdinalIgnoreCase));
                bool hasInstalledHashFile = db.GetFromHashAll(mapItem.hash)
                    .Any(existingMap => !existingMap.IsArchived && File.Exists(existingMap.FilePath));

                if (!hasInstalledHashFile)
                {
                    string? expectedFileName = string.IsNullOrWhiteSpace(mapItem.filename)
                        ? null
                        : Path.GetFileName(mapItem.filename);
                    string? expectedFilePath = expectedFileName == null
                        ? null
                        : Path.GetFullPath(Path.Combine(FileUtils.CustomSongsPath, expectedFileName));
                    bool expectedFileExists = expectedFilePath != null && File.Exists(expectedFilePath);
                    string reasons = string.Join(
                        "; ",
                        new[]
                        {
                            matchingHashMap == null
                                ? "API hash is not in the local hash index"
                                : "the matching API hash file is missing or archived",
                            hasFilenameMismatch
                                ? "an installed version has a different filename, but the hash is authoritative"
                                : null
                        }.Where(reason => reason != null));
                    string installedVersions = existingMaps.Count == 0
                        ? "none"
                        : string.Join(", ", existingMaps.Select(existingMap =>
                            $"'{Path.GetFileName(existingMap.FilePath)}' hash='{existingMap.hash}'"));

                    var details = new List<string> { $"Queued beatmap: ID {mapItem.id}" };
                    if (!string.IsNullOrWhiteSpace(mapItem.title))
                    {
                        details.Add($"Title: {mapItem.title}");
                    }
                    if (!string.IsNullOrWhiteSpace(mapItem.artist))
                    {
                        details.Add($"Artist: {mapItem.artist}");
                    }
                    if (!string.IsNullOrWhiteSpace(mapItem.mapper))
                    {
                        details.Add($"Mapper: {mapItem.mapper}");
                    }
                    details.Add($"File: {Path.GetFileName(mapItem.filename ?? "")}");
                    details.Add(reasons);
                    if (!string.Equals(installedVersions, "none", StringComparison.Ordinal))
                    {
                        details.Add($"Installed: {installedVersions}");
                    }
                    if (expectedFileExists)
                    {
                        details.Add("API-named file exists on disk");
                    }
                    LogRow(string.Join(" | ", details));
                    mapsToDownload.Add(mapItem);
                }
            }

            return mapsToDownload;
        }

        /// Refreshes local database metadata. Parses all missing custom map files.
        /// This saves the updated database.
        public async Task RefreshLocalDatabase(CancellationToken cancellationToken = default)
        {
            var localHashes = new HashSet<string>();
            int count = 0;
            int addedCount = 0;
            int existingCount = 0;
            int skippedCount = 0;
            int totalFiles = 0;
            int scannedCount = 0;
            int indexedCount = 0;
            int duplicateHashCount = 0;
            bool scanCancelled = false;

            // Make sure local db state is up to date
            await db.Load();
            int replacementsBefore = db.ArchivedToActiveReplacements;
            int sharedHashesBefore = db.CrossIdDuplicateHashConflicts;
            db.SuppressDetailedPathLogs = true;

            try
            {
                var mapsDir = FileUtils.CustomSongsPath;
                if (!Directory.Exists(mapsDir))
                {
                    logger.ErrorLog($"Custom maps directory doesn't exist at {mapsDir}! Creating...");
                    Directory.CreateDirectory(mapsDir);
                }

                var files = GetActiveCustomMapPaths();
                // This will implicitly remove any entries that are only present in the db.
                totalFiles = files.Length;
                using var operation = new ProgressReporter(
                    logger,
                    liveProgress: !Console.IsOutputRedirected,
                    infoWhenNotLive: true);
                operation.Start("Updating local library database with map files");
                operation.Event(
                    $"{Pluralize.Count(files.Length, "file")} found on disk, " +
                    $"{Pluralize.Count(db.GetNumberOfMaps(), "entry", "entries")} in database.");
                var progressTimer = Stopwatch.StartNew();

                void ReportScanProgress(bool force = false)
                {
                    if (!force && progressTimer.Elapsed < TimeSpan.FromSeconds(1) && scannedCount % 100 != 0)
                    {
                        return;
                    }

                    operation.Detail(
                        $"Scanning installed beatmaps... {NumberFormatter.FormatCount(scannedCount)}/" +
                        $"{NumberFormatter.FormatCount(totalFiles)} | Indexed {NumberFormatter.FormatCount(indexedCount)}");
                    progressTimer.Restart();
                }

                ReportScanProgress(force: true);
                foreach (var filePath in files)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        scanCancelled = true;
                        operation.Detail(
                            $"Scan cancelled after {NumberFormatter.FormatCount(scannedCount)}/" +
                            $"{NumberFormatter.FormatCount(totalFiles)} files");
                        return;
                    }

                    scannedCount++;
                    var dbMetadata = db.GetFromPath(filePath);
                    if (dbMetadata != null)
                    {
                        // DB has this version already - good to go
                        if (_logVerbose)
                        {
                            logger.DebugLog(Path.GetFileName(filePath) + " already in db");
                        }
                        localHashes.Add(dbMetadata.hash);
                        existingCount++;
                        indexedCount++;
                    }
                    else
                    {
                        // DB doesn't have this version; parse and add
                        var metadata = await ParseLocalMap(filePath, logger);
                        if (metadata == null)
                        {
                            skippedCount++;
                            if (_logVerbose)
                            {
                                logger.DebugLog($"Skipping non-Synthriderz map {Path.GetFileName(filePath)}");
                            }
                            ReportScanProgress();
                            continue;
                        }

                        localHashes.Add(metadata.hash);
                        if (db.TryAddMap(metadata, logger))
                        {
                            if (db.GetFromPath(filePath) != null)
                            {
                                addedCount++;
                                indexedCount++;
                                if (_logVerbose)
                                {
                                    logger.DebugLog(
                                        $"Added local map {Path.GetFileName(filePath)} " +
                                        $"(ID {metadata.id}, hash '{metadata.hash}').");
                                }
                            }
                            else
                            {
                                MapMetadata? existing = db.GetFromHash(metadata.hash);
                                duplicateHashCount++;
                                if (_logVerbose)
                                {
                                    logger.DebugLog(
                                        $"Skipping duplicate hash for beatmap ID {metadata.id}: " +
                                        $"'{Path.GetFileName(filePath)}' shares hash '{metadata.hash}' " +
                                        $"with '{Path.GetFileName(existing?.FilePath ?? "unknown")}'.");
                                }
                            }
                        }
                        else
                        {
                            existingCount++;
                            indexedCount++;
                        }
                    }

                    count++;
                    ReportScanProgress();

                    // Don't hog main thread
                    if (count % 20 == 0)
                    {
                        await Task.Yield();
                    }

                    if (count % 100 == 0)
                    {
                        if (_logVerbose)
                        {
                            logger.DebugLog(
                                $"Processed {NumberFormatter.FormatCount(count)}/" +
                                $"{NumberFormatter.FormatCount(totalFiles)}...");
                        }

                        // Save partial progress; ignore errors
                        await db.Save();
                    }
                }
                string duplicateSummary = duplicateHashCount > 0
                    ? $"{NumberFormatter.FormatCount(duplicateHashCount)} shared-hash, "
                    : "";
                operation.Complete(
                    $"Installed beatmap scan complete: {NumberFormatter.FormatCount(scannedCount)}/" +
                    $"{NumberFormatter.FormatCount(totalFiles)} files | " +
                    $"{NumberFormatter.FormatCount(indexedCount)} indexed, " +
                    $"{NumberFormatter.FormatCount(addedCount)} added, " +
                    duplicateSummary +
                    $"{NumberFormatter.FormatCount(skippedCount)} skipped",
                    includeElapsed: true);
            }
            catch (System.Exception e)
            {
                logger.ErrorLog($"Failed to get local maps: {e.Message}");
                return;
            }
            finally
            {
                db.SuppressDetailedPathLogs = false;
                if (scanCancelled)
                {
                    logger.DebugLog(
                        $"Installed beatmap scan cancelled: {NumberFormatter.FormatCount(scannedCount)}/" +
                        $"{NumberFormatter.FormatCount(totalFiles)} files | " +
                        $"Indexed {NumberFormatter.FormatCount(indexedCount)}");
                }

                int replacements = db.ArchivedToActiveReplacements - replacementsBefore;
                if (replacements > 0)
                {
                    logger.DebugLog(
                        $"Repointed {Pluralize.Count(replacements, "archived entry", "archived entries")} " +
                        "to active files.");
                }
                int sharedHashes = db.CrossIdDuplicateHashConflicts - sharedHashesBefore;
                if (sharedHashes > 0)
                {
                    logger.DebugLog(
                        $"Indexed {Pluralize.Count(sharedHashes, "multi-ID shared hash")}.");
                }
            }

            // Remove all db entries that are no longer on the local file system.
            db.RemoveMissingHashes(localHashes);

            // Save to db for next run only when the scan changed something.
            if (!await db.Save())
            {
                logger.ErrorLog("Failed to save db");
                // ignore for now; we still loaded everything fine
            }
        }

        /// Moves a custom song to the proper synth directory
        /// Sets dateModified to the published date (if provided), for in-game time ordering.
        /// Returns the final path of the song
        public string MoveCustomSong(string filePath, DateTime? publishedAtUtc = null, string? destinationFileName = null)
        {
            var mapFileName = string.IsNullOrWhiteSpace(destinationFileName)
                ? Path.GetFileName(filePath)
                : Path.GetFileName(destinationFileName);
            var destPath = Path.Join(FileUtils.CustomSongsPath, mapFileName);
            if (!FileUtils.MoveFileOverwrite(filePath, destPath, logger))
            {
                throw new IOException($"Failed to move downloaded map to '{destPath}'.");
            }

            if (publishedAtUtc.HasValue)
            {
                // logger.DebugLog($"Setting {mapFileName} file time to {publishedAtUtc.GetValueOrDefault()}");
                FileUtils.TrySetDateModifiedUtcIfDifferent(destPath, publishedAtUtc.GetValueOrDefault(), logger);
            }

            return destPath;
        }

        /// <summary>
        /// Parses local map file. Returns null if can't parse or no metadata
        /// </summary>
        /// <param name="filePath"></param>
        /// <param name="logger"></param>
        /// <param name="apiMap"></param>
        /// <returns></returns>
        public static async Task<MapMetadata?> ParseLocalMap(string filePath, ILogHandler logger, MapItem? apiMap = null)
        {
            // logger.DebugLog($"Parsing map at {filePath}");
            var metadataFileName = "synthriderz.meta.json";

            // Save original time, so if we modify it during reading we can still keep the original file time.
            bool hasOriginalTime = FileUtils.TryGetDateModifiedUtc(filePath, logger, out var originalDateModifiedUtc);

            try
            {
                string? metadataJson = null;
                MapMetadata? metadata = null;
                using (var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        if (entry.FullName != metadataFileName)
                        {
                            continue;
                        }

                        if (entry.Length > MaxMetadataEntryBytes)
                        {
                            logger.ErrorLog(
                                $"Refusing oversized {metadataFileName} in map {Path.GetFileName(filePath)}: {entry.Length} bytes");
                            return null;
                        }

                        using var reader = new StreamReader(entry.Open());
                        metadataJson = await reader.ReadToEndAsync();
                        metadata = JsonConvert.DeserializeObject<MapMetadata>(metadataJson);
                        break;
                    }
                }

                if (metadataJson != null && metadata != null)
                {
                    if (apiMap != null &&
                        apiMap.id > 0 &&
                        !string.IsNullOrWhiteSpace(apiMap.hash) &&
                        (metadata.id != apiMap.id ||
                         !string.Equals(metadata.hash, apiMap.hash, StringComparison.OrdinalIgnoreCase)))
                    {
                        await UpdateMapMetadata(filePath, metadataFileName, metadataJson, apiMap);
                        logger.DebugLog(
                            $"Updating stale map metadata for {Path.GetFileName(filePath)} to ID {apiMap.id} and API hash.");
                        metadata.id = apiMap.id;
                        metadata.hash = apiMap.hash;
                    }

                    metadata.FilePath = filePath;
                    ApplyArchiveMetadata(metadata, filePath);
                    return metadata;
                }

                var fileName = Path.GetFileName(filePath);
                if (apiMap == null)
                {
                    return null;
                }

                logger.DebugLog($"Missing {metadataFileName} in map {fileName}");
                if (apiMap.hash == null || apiMap.id <= 0)
                {
                    logger.ErrorLog($"Missing {metadataFileName}!");
                    return null;
                }

                // We have information from Z to add this in ourselves
                logger.ErrorLog($"Creating missing {metadataFileName} for {fileName}");
                await CreateMapMetadata(filePath, metadataFileName, apiMap);
                var createdMetadata = new MapMetadata(apiMap.id, apiMap.hash, filePath);
                ApplyArchiveMetadata(createdMetadata, filePath);
                return createdMetadata;
            }
            catch (InvalidDataException)
            {
                FileUtils.QuarantineFile(filePath, "invalid zip archive", logger);
            }
            catch (JsonException e)
            {
                FileUtils.QuarantineFile(filePath, $"invalid metadata JSON: {e.Message}", logger);
            }
            catch (System.Exception e)
            {
                logger.ErrorLog($"Failed to parse local map {Path.GetFileNameWithoutExtension(filePath)}: {e.Message}");
            }
            finally
            {
                if (hasOriginalTime && File.Exists(filePath))
                {
                    // Restore initial time before we changed it by looking (and possibly changing the synth metadata)
                    FileUtils.TrySetDateModifiedUtcIfDifferent(filePath, originalDateModifiedUtc, logger);
                }
            }

            return null;
        }

        private static void ApplyArchiveMetadata(MapMetadata metadata, string filePath)
        {
            metadata.VersionNumber = MapVersionHelper.GetVersionNumber(filePath);
            metadata.ArchiveFolder = MapVersionHelper.GetArchiveFolder(filePath);
            metadata.IsArchived = !string.Equals(
                metadata.ArchiveFolder,
                ArchiveFolders.Active,
                StringComparison.OrdinalIgnoreCase);
            metadata.IsSynthriderzDistributed = true;
            metadata.PublicationStatusUnknown = !metadata.HasApiStatus;
            SynthArchiveInfo archiveInfo = SynthArchiveReader.Read(filePath);
            metadata.Timestamp ??= new TimestampState();
            metadata.Timestamp.ArchiveMetadataPresent = archiveInfo.MetadataPresent;
            metadata.Timestamp.ArchiveMetadataEncrypted = archiveInfo.MetadataEncrypted;
            metadata.Timestamp.ArchiveMetadataTimestampUtc = archiveInfo.MetadataTimestampUtc;
            metadata.Timestamp.ArchiveMetadataSource = archiveInfo.MetadataTimestampUtc.HasValue
                ? TimestampSources.SynthriderzMetaUploadedAt
                : null;
            metadata.Timestamp.ArchiveMetadataField = archiveInfo.MetadataTimestampField;
            metadata.Timestamp.ArchiveFallbackTimestampUtc = archiveInfo.FallbackTimestampUtc;
            metadata.Timestamp.ArchiveFallbackSource = archiveInfo.FallbackSource;
            metadata.Timestamp.ArchiveFallbackEntry = archiveInfo.FallbackEntry;
            metadata.Timestamp.ArchiveFallbackComputedAtUtc = archiveInfo.ComputedAtUtc;
            metadata.Timestamp.PublicationStatusUnknown = metadata.PublicationStatusUnknown;
        }

        private static MapperSnapshot? GetMapperSnapshotForMap(LocalDatabase database, MapItem map)
        {
            if (map.user?.id > 0)
            {
                return database.GetMapperSnapshotByUserId(map.user.id);
            }
            return database.GetMapperSnapshotByUsername(
                string.IsNullOrWhiteSpace(map.mapper) ? map.user?.username : map.mapper);
        }

        private static async Task UpdateMapMetadata(
            string filePath,
            string metadataFileName,
            string metadataJson,
            MapItem apiMap)
        {
            JObject updatedMetadata = JObject.Parse(metadataJson);
            updatedMetadata["id"] = apiMap.id;
            updatedMetadata["hash"] = apiMap.hash;

            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Update);
            var entry = archive.Entries.FirstOrDefault(candidate => candidate.FullName == metadataFileName);
            if (entry == null)
            {
                throw new InvalidDataException($"Missing {metadataFileName} while updating map metadata.");
            }

            entry.Delete();
            var updatedEntry = archive.CreateEntry(metadataFileName);
            using var writer = new StreamWriter(updatedEntry.Open());
            await writer.WriteAsync(updatedMetadata.ToString(Formatting.None));
        }

        /// <summary>
        /// Adds synthriderz.meta.json when a downloaded archive is missing it. Existing
        /// metadata is left untouched so an old version keeps its own site hash.
        /// </summary>
        public static async Task<bool> EnsureMapMetadataAsync(
            string filePath,
            int id,
            string hash,
            ILogHandler logger)
        {
            if (id <= 0 || string.IsNullOrWhiteSpace(hash))
            {
                return false;
            }

            bool hasOriginalTime = FileUtils.TryGetDateModifiedUtc(
                filePath,
                logger,
                out DateTime originalDateModifiedUtc);
            try
            {
                using (var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    bool hasMetadata = archive.Entries.Any(entry =>
                        string.Equals(
                            Path.GetFileName(entry.FullName),
                            "synthriderz.meta.json",
                            StringComparison.OrdinalIgnoreCase));
                    if (hasMetadata)
                    {
                        return true;
                    }
                }

                await CreateMapMetadata(
                    filePath,
                    "synthriderz.meta.json",
                    new MapItem { id = id, hash = hash });
                logger.DebugLog(
                    $"Created missing synthriderz.meta.json for {Path.GetFileName(filePath)} " +
                    $"with ID {id}.");
                return true;
            }
            catch (InvalidDataException)
            {
                FileUtils.QuarantineFile(filePath, "invalid zip archive", logger);
                return false;
            }
            catch (Exception e)
            {
                logger.ErrorLog(
                    $"Failed to create synthriderz.meta.json for " +
                    $"{Path.GetFileNameWithoutExtension(filePath)}: {e.Message}");
                return false;
            }
            finally
            {
                if (hasOriginalTime && File.Exists(filePath))
                {
                    FileUtils.TrySetDateModifiedUtcIfDifferent(
                        filePath,
                        originalDateModifiedUtc,
                        logger);
                }
            }
        }

        private static async Task CreateMapMetadata(
            string filePath,
            string metadataFileName,
            MapItem apiMap)
        {
            JObject zMetadata = new JObject(
                new JProperty("id", apiMap.id),
                new JProperty("hash", apiMap.hash)
            );

            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Update);
            var newEntry = archive.CreateEntry(metadataFileName);
            using var writer = new StreamWriter(newEntry.Open());
            await writer.WriteAsync(zMetadata.ToString(Formatting.None));
        }

        /// <summary>
        /// Applies the resolved timestamp to every local map file. Returns the number of
        /// files that were updated, or would be updated during a dry run.
        /// </summary>
        public async Task<int> ApplyResolvedTimestamps(CancellationToken cancellationToken = default)
        {
            int numProcessed = 0;
            int numUpdated = 0;
            var cachedMetadataByHash = db.GetContentMetadataCopy()
                .Where(snapshot => !string.IsNullOrWhiteSpace(snapshot.SiteHash))
                .GroupBy(snapshot => snapshot.SiteHash!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
            ContentMetadataSnapshot? GetCachedMetadata(
                int mapId,
                string? hash,
                string? fileName)
            {
                string baseName = Path.GetFileName(fileName ?? "");
                bool MatchesInstalledFile(ContentMetadataSnapshot snapshot) =>
                    string.IsNullOrWhiteSpace(snapshot.Filename) ||
                    string.IsNullOrWhiteSpace(baseName) ||
                    string.Equals(
                        Path.GetFileName(snapshot.Filename),
                        baseName,
                        StringComparison.OrdinalIgnoreCase);

                if (mapId > 0)
                {
                    ContentMetadataSnapshot? byId = db.GetContentMetadata(
                        DownloadPolicy.FormatContentKey(ContentType.Map, mapId));
                    if (byId != null && MatchesInstalledFile(byId))
                    {
                        return byId;
                    }
                }
                return !string.IsNullOrWhiteSpace(hash) &&
                    cachedMetadataByHash.TryGetValue(hash, out ContentMetadataSnapshot? byHash) &&
                    MatchesInstalledFile(byHash)
                    ? byHash
                    : null;
            }
            var progress = new ProgressReporter(
                logger,
                liveProgress: !Console.IsOutputRedirected);
            var progressTimer = Stopwatch.StartNew();
            List<string> mapPaths = GetAllCustomMapPaths().ToList();
            int total = mapPaths.Count;
            string? lastStatus = null;
            void ReportProgress(bool force = false)
            {
                if (!force && progressTimer.Elapsed < TimeSpan.FromSeconds(1) && numProcessed % 100 != 0)
                {
                    return;
                }

                string status = $"Checked {numProcessed}/{total} local map files | Updated {numUpdated}";
                if (status == lastStatus)
                {
                    return;
                }
                lastStatus = status;
                if (progress.IsLive)
                {
                    progress.Status("Applying resolved timestamps...");
                    progress.Detail(status);
                }
                else
                {
                    logger.DebugLog(status);
                }
                progressTimer.Restart();
            }

            ReportProgress(force: true);
            try
            {
                foreach (string mapPath in mapPaths)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        logger.DebugLog("Timestamp update cancelled.");
                        return numUpdated;
                    }

                    numProcessed++;
                    SynthArchiveInfo archiveInfo = SynthArchiveReader.Read(mapPath);
                    MapMetadata? localMap = db.GetFromPath(mapPath);
                    int mapId = localMap?.id is > 0
                        ? localMap.id
                        : archiveInfo.SynthriderzMetadata?.Id is > 0
                            ? archiveInfo.SynthriderzMetadata.Id
                            : GetMapIdFromFileName(mapPath);
                    ContentMetadataSnapshot? cachedMetadata = GetCachedMetadata(
                        mapId,
                        localMap?.hash ?? archiveInfo.SynthriderzMetadata?.Hash,
                        mapPath);
                    var timestampState = new TimestampState
                    {
                        SitePublishedAtUtc = cachedMetadata?.PublishedAtUtc,
                        SiteUpdatedAtUtc = cachedMetadata?.UpdatedAtUtc,
                        SiteCreatedAtUtc = cachedMetadata?.CreatedAtUtc,
                        SiteUploadedAtUtc = cachedMetadata?.UploadedAtUtc,
                        SiteMetadataFetchedAtUtc = cachedMetadata?.FetchedAtUtc,
                        CdnLastModifiedUtc = cachedMetadata?.CdnLastModifiedUtc,
                        LastTimestampCheckUtc = DateTime.UtcNow,
                    };
                    ArchiveTimestampInfo archiveTimestamp = SynthArchiveReader.SelectTimestamp(
                        archiveInfo,
                        cachedMetadata?.UploadedAtUtc,
                        removedFromSite: IsRemovedFromSite(localMap));
                    DateTime? selectedTimestamp = TimestampResolver.Resolve(
                        db,
                        ContentType.Map,
                        mapId,
                        localMap?.hash ?? archiveInfo.SynthriderzMetadata?.Hash,
                        mapPath,
                        timestampState,
                        archive: archiveTimestamp);
                    if (!selectedTimestamp.HasValue)
                    {
                        ReportProgress();
                        continue;
                    }

                    if (DryRun)
                    {
                        if (FileUtils.TryGetDateModifiedUtc(
                                mapPath,
                                logger,
                                out DateTime currentTimestamp) &&
                            currentTimestamp != selectedTimestamp.Value)
                        {
                            numUpdated++;
                        }
                        ReportProgress();
                        continue;
                    }

                    if (FileUtils.TrySetDateModifiedUtcIfDifferent(
                            mapPath,
                            selectedTimestamp.Value,
                            logger,
                            out bool timestampChanged) &&
                        timestampChanged)
                    {
                        numUpdated++;
                        if (localMap != null)
                        {
                            timestampState.FilesystemTimestampUtc = selectedTimestamp;
                            timestampState.FilesystemTimestampSetAtUtc = DateTime.UtcNow;
                            timestampState.State = TimestampStates.Applied;
                            localMap.Timestamp = timestampState;
                        }
                    }

                    if (numProcessed % 20 == 0)
                    {
                        await Task.Yield();
                    }
                    ReportProgress();
                }

                ReportProgress(force: true);
                progress.Complete(DryRun
                    ? $"Dry run: {total} local map files checked " +
                      $"({numUpdated} would be updated)."
                    : $"Timestamp update complete: {total} local map files checked " +
                      $"({numUpdated} updated).");
            }
            finally
            {
                progress.Close();
            }

            return numUpdated;
        }

        /// <summary>
        /// Updates the SynthDB file with timestamp info for each of the given maps
        /// </summary>
        public async Task UpdateSynthDBTimestamps(
            IEnumerable<MapItem>? apiMaps = null,
            bool scanUnindexed = false,
            IEnumerable<string>? filePathsToUpdate = null,
            CancellationToken cancellationToken = default,
            bool skipInitialProcessGuard = false,
            bool suppressDatabaseSave = false,
            bool reportProgress = true,
            Action<string>? status = null,
            bool suppressSynthDbWrites = false,
            Action<string>? progressStatus = null,
            Action<string>? progressSummary = null)
        {
            if (DryRun)
            {
                logger.DebugLog("Dry run: skipping SynthDB timestamp updates");
                return;
            }

            if (!skipInitialProcessGuard &&
                !SynthRidersProcessGuard.EnsureNotRunning(logger, "update SynthDB timestamps"))
            {
                return;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                logger.DebugLog("SynthDB timestamp update cancelled.");
                return;
            }

            HashSet<string>? requestedPaths = filePathsToUpdate?
                .Select(Path.GetFullPath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (requestedPaths is { Count: 0 })
            {
                logger.DebugLog("No newly added maps; skipping SynthDB timestamp updates");
                return;
            }

            ContentRootState rootState = db.EnsureContentRootState();
            bool canWriteFilesystem =
                rootState.TimestampCapability != TimestampCapabilities.Unsupported;
            var localMaps = db.GetLocalMapsCopy();
            if (requestedPaths != null)
            {
                localMaps = localMaps
                    .Where(map => requestedPaths.Contains(Path.GetFullPath(map.FilePath)))
                    .ToList();
            }

            int staleMapsRemoved = 0;
            int missingCount = 0;
            var reportedMissingPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void HandleMissingPath(string filePath)
            {
                string fullPath = Path.GetFullPath(filePath);
                if (reportedMissingPaths.Add(fullPath))
                {
                    missingCount++;
                    if (HandleMissingLocalMap(filePath))
                    {
                        staleMapsRemoved++;
                    }
                }
            }

            var missingMaps = localMaps.Where(map => !File.Exists(map.FilePath)).ToList();
            foreach (var missingMap in missingMaps)
            {
                HandleMissingPath(missingMap.FilePath);
            }
            localMaps = localMaps.Where(map => File.Exists(map.FilePath)).ToList();

            var apiMapsByHash = new Dictionary<string, MapItem>(StringComparer.OrdinalIgnoreCase);
            var apiMapsByFileName = new Dictionary<string, MapItem>(StringComparer.OrdinalIgnoreCase);
            if (apiMaps != null)
            {
                foreach (var apiMap in apiMaps)
                {
                    if (!string.IsNullOrEmpty(apiMap.hash))
                    {
                        apiMapsByHash[apiMap.hash] = apiMap;
                    }
                    if (!string.IsNullOrEmpty(apiMap.filename))
                    {
                        apiMapsByFileName[apiMap.filename] = apiMap;
                    }
                }
            }

            var indexedPaths = new HashSet<string>(
                localMaps.Select(map => Path.GetFullPath(map.FilePath)),
                StringComparer.OrdinalIgnoreCase);
            var unindexedPaths = new List<string>();
            try
            {
                if (scanUnindexed && requestedPaths != null)
                {
                    unindexedPaths = requestedPaths
                        .Where(filePath =>
                            !indexedPaths.Contains(filePath) &&
                            File.Exists(filePath) &&
                            string.Equals(
                                Path.GetDirectoryName(filePath),
                                Path.GetFullPath(FileUtils.CustomSongsPath),
                                StringComparison.OrdinalIgnoreCase))
                        .ToList();
                }
                else if (scanUnindexed && Directory.Exists(FileUtils.CustomSongsPath))
                {
                    unindexedPaths = Directory.GetFiles(FileUtils.CustomSongsPath, $"*{MAP_EXTENSION}")
                        .Where(filePath => !indexedPaths.Contains(Path.GetFullPath(filePath)))
                        .ToList();
                }
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Failed to enumerate custom maps for timestamp updates: {e.Message}");
                return;
            }
            int totalCount = localMaps.Count + unindexedPaths.Count;
            int scannedCount = 0;
            int numProcessed = 0;
            int numFromApi = 0;
            int numFromArchives = 0;
            bool timestampStateChanged = false;
            var progress = new ProgressReporter(
                logger,
                liveProgress: !Console.IsOutputRedirected);
            bool useLiveProgress = reportProgress && progress.IsLive;
            var timestampTimer = Stopwatch.StartNew();

            void ReportStatus()
            {
                string status =
                    $"Scanned {NumberFormatter.FormatCount(scannedCount)}/{NumberFormatter.FormatCount(totalCount)} | " +
                    $"Updated {NumberFormatter.FormatCount(numProcessed)} | " +
                    $"API {NumberFormatter.FormatCount(numFromApi)} | " +
                    $"Archive {NumberFormatter.FormatCount(numFromArchives)} | " +
                    $"Missing {NumberFormatter.FormatCount(missingCount)}";
                if (useLiveProgress)
                {
                    progress.Status("Updating SynthDB timestamps...");
                    progress.Detail(status);
                }
                else if (progressStatus != null)
                {
                    progressStatus(status);
                }
                else if (scannedCount == 0 || scannedCount % 500 == 0 || scannedCount == totalCount)
                {
                    logger.DebugLog(status);
                }
            }

            bool updateSucceeded = true;
            var pendingTimestampUpdates = new List<(
                MapMetadata? Map,
                string? Hash,
                string FileName,
                DateTime TimestampUtc,
                bool FileTimestampApplied,
                DateTime CheckedAtUtc)>();
            try
            {
                using (var conn = OpenSynthDbForWrite())
                {
                    ReportStatus();
                    conn.RunInTransaction(() =>
                    {
                        if (!SynthRidersProcessGuard.EnsureNotRunning(logger, "update SynthDB timestamps"))
                        {
                            throw new InvalidOperationException("SynthRiders started during the timestamp update.");
                        }

                        foreach (var map in localMaps)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            scannedCount++;
                            if (!TryGetFileFingerprint(
                                    map.FilePath,
                                    out long fileLength,
                                    out long lastWriteUtcTicks,
                                    out DateTime lastWriteUtc))
                            {
                                HandleMissingPath(map.FilePath);
                                ReportStatus();
                                continue;
                            }

                            MapItem? apiMap = null;
                            if (apiMapsByHash.TryGetValue(map.hash, out var hashMap))
                            {
                                apiMap = hashMap;
                            }
                            else if (apiMapsByFileName.TryGetValue(
                                         Path.GetFileName(map.FilePath),
                                         out var fileNameMap))
                            {
                                apiMap = fileNameMap;
                            }

                            TimestampState timestampState = apiMap != null
                                ? TimestampSelector.FromContentItem(apiMap, DateTime.UtcNow)
                                : map.Timestamp ?? new TimestampState();
                            if (apiMap != null)
                            {
                                numFromApi++;
                            }
                            else if (IsArchivedOrDraft(map))
                            {
                                // A stored site timestamp belongs to the current version, not an
                                // archived version or draft. Use that file's own archive/CDN time.
                                timestampState.SitePublishedAtUtc = null;
                                timestampState.SiteUpdatedAtUtc = null;
                                timestampState.SiteCreatedAtUtc = null;
                                timestampState.SiteUploadedAtUtc = null;
                            }

                            SynthArchiveInfo archiveInfo = SynthArchiveReader.Read(map.FilePath);
                            ArchiveTimestampInfo archiveTimestamp = SynthArchiveReader.SelectTimestamp(
                                archiveInfo,
                                timestampState.SiteUploadedAtUtc,
                                removedFromSite: apiMap == null && IsRemovedFromSite(map));
                            if (archiveTimestamp.TimestampUtc.HasValue)
                            {
                                numFromArchives++;
                            }

                            DateTime? timestamp = TimestampResolver.Resolve(
                                db,
                                ContentType.Map,
                                map.id,
                                map.hash,
                                map.FilePath,
                                timestampState,
                                archive: archiveTimestamp);

                            map.IsSynthriderzDistributed = SynthriderzDistributionDetector.IsSynthriderzDistributed(
                                map.FilePath,
                                map.id,
                                map.hash);
                            map.PublicationStatusUnknown = apiMap == null &&
                                !map.HasApiStatus &&
                                map.IsSynthriderzDistributed;
                            map.VersionNumber = MapVersionHelper.GetVersionNumber(map.FilePath);
                            map.ArchiveFolder = MapVersionHelper.GetArchiveFolder(map.FilePath);
                            map.IsArchived = !string.Equals(
                                map.ArchiveFolder,
                                ArchiveFolders.Active,
                                StringComparison.OrdinalIgnoreCase);
                            timestampState.PublicationStatusUnknown = map.PublicationStatusUnknown;

                            if (!timestamp.HasValue)
                            {
                                timestampState.State = TimestampStates.Tracked;
                                timestampState.LastTimestampCheckUtc = DateTime.UtcNow;
                                map.Timestamp = timestampState;
                                timestampStateChanged = true;
                                if (scannedCount % 250 == 0)
                                {
                                    ReportStatus();
                                }
                                continue;
                            }

                            bool fileTimestampApplied = true;
                            if (canWriteFilesystem && timestamp.Value != lastWriteUtc)
                            {
                                fileTimestampApplied = FileUtils.TrySetDateModifiedUtc(
                                    map.FilePath,
                                    timestamp.Value,
                                    logger);
                                if (!fileTimestampApplied)
                                {
                                    // The root may have become read-only or changed filesystem.
                                    // Re-probe on the next timestamp pass instead of trusting the
                                    // cached capability forever.
                                    db.InvalidateContentRootState();
                                }
                            }

                            DateTime checkedAtUtc = DateTime.UtcNow;
                            DateTime? filesystemTimestampUtc =
                                FileUtils.TryGetDateModifiedUtc(
                                    map.FilePath,
                                    logger,
                                    out DateTime currentFilesystemTimestamp)
                                    ? currentFilesystemTimestamp
                                    : null;
                            bool filesystemMatches = filesystemTimestampUtc == timestamp.Value;
                            timestampState.DesiredTimestampUtc = timestamp.Value;
                            timestampState.FilesystemTimestampUtc = filesystemTimestampUtc;
                            timestampState.FilesystemTimestampSetAtUtc =
                                fileTimestampApplied && filesystemMatches
                                    ? checkedAtUtc
                                    : timestampState.FilesystemTimestampSetAtUtc;
                            timestampState.LastTimestampCheckUtc = checkedAtUtc;
                            timestampState.State = !canWriteFilesystem
                                ? TimestampStates.Tracked
                                : !fileTimestampApplied
                                    ? TimestampStates.Failed
                                    : TimestampStates.Applied;
                            map.Timestamp = timestampState;
                            timestampStateChanged = true;
                            pendingTimestampUpdates.Add((
                                map,
                                map.hash,
                                Path.GetFileName(map.FilePath),
                                timestamp.Value,
                                fileTimestampApplied,
                                checkedAtUtc));

                            if (scannedCount % 250 == 0)
                            {
                                ReportStatus();
                            }
                        }

                        foreach (var filePath in unindexedPaths)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            scannedCount++;
                            if (!File.Exists(filePath))
                            {
                                string fullPath = Path.GetFullPath(filePath);
                                if (reportedMissingPaths.Add(fullPath))
                                {
                                    missingCount++;
                                    ReportMissingUnindexedMap(filePath);
                                }
                                ReportStatus();
                                continue;
                            }

                            MapItem? apiMap = apiMapsByFileName.TryGetValue(
                                Path.GetFileName(filePath),
                                out var apiMapByFileName)
                                ? apiMapByFileName
                                : null;
                            TimestampState timestampState = apiMap != null
                                ? TimestampSelector.FromContentItem(apiMap, DateTime.UtcNow)
                                : new TimestampState();
                            if (apiMap != null)
                            {
                                numFromApi++;
                            }

                            SynthArchiveInfo archiveInfo = SynthArchiveReader.Read(filePath);
                            int? unindexedMapId = apiMap?.id;
                            if (!unindexedMapId.HasValue)
                            {
                                int filenameId = GetMapIdFromFileName(Path.GetFileName(filePath));
                                unindexedMapId = filenameId > 0 ? filenameId : null;
                            }
                            ArchiveTimestampInfo archiveTimestamp = SynthArchiveReader.SelectTimestamp(
                                archiveInfo,
                                timestampState.SiteUploadedAtUtc,
                                removedFromSite: IsRemovedFromSite(unindexedMapId));
                            DateTime? timestamp = TimestampResolver.Resolve(
                                db,
                                ContentType.Map,
                                unindexedMapId ?? 0,
                                apiMap?.hash,
                                filePath,
                                timestampState,
                                archive: archiveTimestamp);
                            if (timestamp.HasValue)
                            {
                                numFromArchives++;
                            }

                            if (timestamp.HasValue)
                            {
                                if (File.GetLastWriteTimeUtc(filePath) != timestamp.Value)
                                {
                                    FileUtils.TrySetDateModifiedUtc(filePath, timestamp.Value, logger);
                                }

                                pendingTimestampUpdates.Add((
                                    null,
                                    apiMap?.hash,
                                    Path.GetFileName(filePath),
                                    timestamp.Value,
                                    true,
                                    DateTime.UtcNow));
                            }

                            if (scannedCount % 250 == 0)
                            {
                                ReportStatus();
                            }
                        }

                        foreach (var map in localMaps.Where(map => !File.Exists(map.FilePath)))
                        {
                            HandleMissingPath(map.FilePath);
                        }

                        foreach (var filePath in unindexedPaths.Where(filePath => !File.Exists(filePath)))
                        {
                            string fullPath = Path.GetFullPath(filePath);
                            if (reportedMissingPaths.Add(fullPath))
                            {
                                missingCount++;
                                ReportMissingUnindexedMap(filePath);
                            }
                        }

                        if (!SynthRidersProcessGuard.EnsureNotRunning(logger, "commit SynthDB timestamp updates"))
                        {
                            throw new InvalidOperationException("SynthRiders started during the timestamp update.");
                        }

                        cancellationToken.ThrowIfCancellationRequested();
                        ReportStatus();
                    });
                }

                if (pendingTimestampUpdates.Count > 0 && !suppressSynthDbWrites)
                {
                    if (!_synthDbBackupCreated)
                    {
                        status?.Invoke("Backing up SynthDB...");
                    }
                    if (!TryBackupSynthDb(logSuccess: status == null))
                    {
                        updateSucceeded = false;
                    }
                    else
                    {
                        progressStatus?.Invoke("Backed up SynthDB.");
                        using var conn = OpenSynthDbForWrite();
                        var cmdUpdateByHash = conn.CreateCommand(
                            @"UPDATE TracksCache SET date_created = @date_created WHERE leaderboard_hash = @leaderboard_hash AND (date_created IS NULL OR date_created <> @date_created)");
                        var cmdUpdateByFileName = conn.CreateCommand(
                            @"UPDATE TracksCache SET date_created = @date_created WHERE file_name = @file_name AND (date_created IS NULL OR date_created <> @date_created)");
                        int timestampUpdatesApplied = 0;
                        int timestampUpdateTotal = pendingTimestampUpdates.Count;
                        var timestampUpdateTimer = Stopwatch.StartNew();
                        void ReportTimestampUpdateProgress(bool force = false)
                        {
                            if (progressStatus == null)
                            {
                                return;
                            }

                            if (!force &&
                                timestampUpdatesApplied % 100 != 0 &&
                                timestampUpdateTimer.Elapsed < TimeSpan.FromSeconds(1))
                            {
                                return;
                            }

                            progressStatus(
                                $"Updating SynthDB timestamps: {timestampUpdatesApplied}/{timestampUpdateTotal}");
                            timestampUpdateTimer.Restart();
                        }

                        conn.RunInTransaction(() =>
                        {
                            if (!SynthRidersProcessGuard.EnsureNotRunning(logger, "update SynthDB timestamps"))
                            {
                                throw new InvalidOperationException("SynthRiders started during the timestamp update.");
                            }

                            ReportTimestampUpdateProgress(force: true);
                            foreach (var pending in pendingTimestampUpdates)
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                int synthDbRows = 0;
                                string? synthDbKey = null;
                                int unixSeconds = (int)(pending.TimestampUtc - DateTime.UnixEpoch).TotalSeconds;
                                if (!string.IsNullOrWhiteSpace(pending.Hash))
                                {
                                    cmdUpdateByHash.Bind("@date_created", unixSeconds);
                                    cmdUpdateByHash.Bind("@leaderboard_hash", pending.Hash);
                                    synthDbRows = cmdUpdateByHash.ExecuteNonQuery();
                                    if (synthDbRows > 0)
                                    {
                                        synthDbKey = pending.Hash;
                                    }
                                }

                                if (synthDbRows == 0)
                                {
                                    cmdUpdateByFileName.Bind("@date_created", unixSeconds);
                                    cmdUpdateByFileName.Bind("@file_name", pending.FileName);
                                    synthDbRows = cmdUpdateByFileName.ExecuteNonQuery();
                                    if (synthDbRows > 0)
                                    {
                                        synthDbKey = pending.FileName;
                                    }
                                }

                                numProcessed += synthDbRows;
                                timestampUpdatesApplied++;
                                ReportTimestampUpdateProgress();
                                if (pending.Map?.Timestamp is not { } timestampState)
                                {
                                    continue;
                                }

                                DateTime? filesystemTimestampUtc =
                                    FileUtils.TryGetDateModifiedUtc(
                                        pending.Map.FilePath,
                                        logger,
                                        out DateTime currentFilesystemTimestamp)
                                        ? currentFilesystemTimestamp
                                        : null;
                                bool filesystemMatches = filesystemTimestampUtc == pending.TimestampUtc;
                                timestampState.SynthDbTimestampUtc =
                                    synthDbRows > 0 ? pending.TimestampUtc : null;
                                timestampState.SynthDbTimestampAppliedAtUtc =
                                    synthDbRows > 0 ? pending.CheckedAtUtc : null;
                                timestampState.SynthDbTable =
                                    synthDbRows > 0 ? "TracksCache" : null;
                                timestampState.SynthDbColumn =
                                    synthDbRows > 0 ? "date_created" : null;
                                timestampState.SynthDbKey = synthDbKey;
                                timestampState.State = !canWriteFilesystem
                                    ? (synthDbRows > 0 ? TimestampStates.SynthDbOnly : TimestampStates.Tracked)
                                    : !pending.FileTimestampApplied
                                        ? (synthDbRows > 0 ? TimestampStates.SynthDbOnly : TimestampStates.Failed)
                                        : filesystemMatches
                                            ? TimestampStates.Applied
                                            : (synthDbRows > 0 ? TimestampStates.SynthDbOnly : TimestampStates.Applied);
                            }

                            ReportTimestampUpdateProgress(force: true);
                            if (!SynthRidersProcessGuard.EnsureNotRunning(logger, "commit SynthDB timestamp updates"))
                            {
                                throw new InvalidOperationException("SynthRiders started during the timestamp update.");
                            }

                            cancellationToken.ThrowIfCancellationRequested();
                            ReportStatus();
                        });
                    }
                }
            }
            catch (OperationCanceledException)
            {
                updateSucceeded = false;
                logger.DebugLog("SynthDB timestamp update cancelled.");
            }
            catch (Exception e)
            {
                updateSucceeded = false;
                logger.ErrorLog($"Failed to update SynthDB timestamps: {e.Message}");
            }

            if (!suppressDatabaseSave &&
                (staleMapsRemoved > 0 || timestampStateChanged) &&
                !await db.Save(reportProgress: false))
            {
                logger.ErrorLog("Failed to save local database after timestamp cache or missing-map updates");
            }

            timestampTimer.Stop();
            string timestampSummary = suppressSynthDbWrites
                ? $"{(updateSucceeded ? "Finished" : "Stopped")} applying filesystem timestamps: " +
                  $"{NumberFormatter.FormatCount(totalCount)} checked, " +
                  $"API timestamps {NumberFormatter.FormatCount(numFromApi)}, " +
                  $"archive timestamps {NumberFormatter.FormatCount(numFromArchives)} " +
                  $"missing {NumberFormatter.FormatCount(missingCount)} " +
                  $"({timestampTimer.Elapsed.TotalSeconds:0.0}s)"
                : $"{(updateSucceeded ? "Finished" : "Stopped")} updating SynthDB timestamps: " +
                  $"{NumberFormatter.FormatCount(numProcessed)} updated, " +
                  $"API timestamps {NumberFormatter.FormatCount(numFromApi)}, " +
                  $"archive timestamps {NumberFormatter.FormatCount(numFromArchives)} " +
                  $"missing {NumberFormatter.FormatCount(missingCount)} " +
                  $"({timestampTimer.Elapsed.TotalSeconds:0.0}s)";
            if (reportProgress)
            {
                progress.Complete(timestampSummary);
            }
            else if (progressSummary != null)
            {
                progressSummary(timestampSummary);
            }
            else if (progressStatus != null)
            {
                progressStatus(timestampSummary);
            }
        }

        private sealed class SynthDbContentTimestampRow
        {
            [Column("id")]
            public int Id { get; set; }

            [Column("file_name")]
            public string FileName { get; set; } = "";

            [Column("date_created")]
            public long? DateCreated { get; set; }
        }

        /// <summary>
        /// Applies resolved content timestamps to installed stage, avatar, and playlist
        /// files. Downloads already do this; fix re-runs it after external file changes.
        /// </summary>
        public int ApplyResolvedContentTimestamps(
            IEnumerable<ContentFileRecord> contentFiles,
            CancellationToken cancellationToken = default)
        {
            int updated = 0;
            foreach (ContentFileRecord file in contentFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!File.Exists(file.FilePath))
                {
                    continue;
                }

                TimestampState state = file.Timestamp ?? new TimestampState();
                DateTime? selected = state.DesiredTimestampUtc;
                if (!selected.HasValue)
                {
                    ContentMetadataSnapshot? metadata = db.GetContentMetadata(file.ContentKey);
                    if (metadata != null)
                    {
                        state.SitePublishedAtUtc = metadata.PublishedAtUtc;
                        state.SiteUpdatedAtUtc = metadata.UpdatedAtUtc;
                        state.SiteCreatedAtUtc = metadata.CreatedAtUtc;
                        state.SiteUploadedAtUtc = metadata.UploadedAtUtc;
                        state.CdnLastModifiedUtc = metadata.CdnLastModifiedUtc;
                    }
                    selected = TimestampResolver.Resolve(
                        db,
                        file.ContentType,
                        file.ContentId,
                        metadata?.SiteHash,
                        file.FilePath,
                        state);
                }

                if (DryRun)
                {
                    if (selected.HasValue &&
                        FileUtils.TryGetDateModifiedUtc(
                            file.FilePath,
                            logger,
                            out DateTime currentTimestamp) &&
                        currentTimestamp != selected.Value)
                    {
                        updated++;
                    }
                    continue;
                }

                if (selected.HasValue &&
                    FileUtils.TrySetDateModifiedUtcIfDifferent(
                        file.FilePath,
                        selected.Value,
                        logger,
                        out _))
                {
                    state.FilesystemTimestampUtc = selected;
                    state.FilesystemTimestampSetAtUtc = DateTime.UtcNow;
                    state.State = TimestampStates.Applied;
                    updated++;
                }
                else
                {
                    state.State = selected.HasValue
                        ? TimestampStates.Failed
                        : TimestampStates.Tracked;
                }

                file.Timestamp = state;
                file.LastSeenAtUtc = DateTime.UtcNow;
                db.RecordContentFile(file);
            }
            return updated;
        }

        /// <summary>
        /// Writes content timestamps to the SynthDB table named by the content type.
        /// Types without an approved table stay tracked locally.
        /// </summary>
        public SynthDbUpdateResult UpdateSynthDbContentTimestamps(
            IEnumerable<ContentFileRecord> contentFiles,
            CancellationToken cancellationToken = default)
        {
            if (DryRun)
            {
                return new SynthDbUpdateResult(0, 0, 0, true);
            }

            List<ContentFileRecord> candidates = contentFiles
                .Where(file =>
                    ContentTypeCatalog.UsesSynthDbTimestamps(file.ContentType) &&
                    file.Timestamp?.DesiredTimestampUtc.HasValue == true &&
                    File.Exists(file.FilePath))
                .ToList();
            if (candidates.Count == 0)
            {
                return new SynthDbUpdateResult(0, 0, 0, true);
            }

            string table = ContentTypeCatalog.Get(candidates[0].ContentType).SynthDbTimestampTable!;
            if (candidates.Any(file =>
                    !string.Equals(
                        ContentTypeCatalog.Get(file.ContentType).SynthDbTimestampTable,
                        table,
                        StringComparison.Ordinal)))
            {
                logger.ErrorLog("Refusing to mix content types in one SynthDB timestamp update.");
                return new SynthDbUpdateResult(0, 0, 0, false);
            }

            if (!SynthRidersProcessGuard.EnsureNotRunning(logger, "update SynthDB content timestamps"))
            {
                QueuePendingSynthDbTimestampUpdates(candidates);
                return new SynthDbUpdateResult(0, 0, 0, false);
            }

            if (!TryBackupSynthDb())
            {
                QueuePendingSynthDbTimestampUpdates(candidates);
                return new SynthDbUpdateResult(0, 0, 0, false);
            }

            int updated = 0;
            var applied = new List<(ContentFileRecord File, string Key, DateTime Desired, bool Changed)>();
            try
            {
                using var conn = OpenSynthDbForWrite();
                if (!TableExists(conn, table))
                {
                    logger.DebugLog(
                        $"SynthDB has no {table} table; content timestamps stay tracked without a SynthDB write.");
                    db.RemovePendingSynthDbUpdates(candidates.Select(file => file.FilePath));
                    return new SynthDbUpdateResult(0, 0, 0, true);
                }

                List<SynthDbContentTimestampRow> rows = conn.Query<SynthDbContentTimestampRow>(
                    $"SELECT id, file_name, date_created FROM {table}");
                var rowsByName = new Dictionary<string, SynthDbContentTimestampRow>(
                    StringComparer.OrdinalIgnoreCase);
                foreach (SynthDbContentTimestampRow row in rows)
                {
                    if (string.IsNullOrWhiteSpace(row.FileName))
                    {
                        continue;
                    }

                    rowsByName.TryAdd(row.FileName, row);
                    rowsByName.TryAdd(Path.GetFileName(row.FileName), row);
                }

                var command = conn.CreateCommand(
                    $"UPDATE {table} SET date_created = @date_created " +
                    "WHERE id = @id AND (date_created IS NULL OR date_created <> @date_created)");
                conn.RunInTransaction(() =>
                {
                    foreach (ContentFileRecord file in candidates)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        string fullName = Path.GetFileName(file.FilePath);
                        string relativeName = Path.GetRelativePath(
                                FileUtils.SynthCustomContentDir,
                                file.FilePath)
                            .Replace(Path.DirectorySeparatorChar, '/');
                        if (!rowsByName.TryGetValue(relativeName, out var row) &&
                            !rowsByName.TryGetValue(fullName, out row))
                        {
                            ContentMetadataSnapshot? metadata =
                                db?.GetContentMetadata(file.ContentKey);
                            string creator = metadata?.Username ??
                                metadata?.Mapper ??
                                "unknown creator";
                            string template = file.StageTemplateVersion switch
                            {
                                StageTemplateVersion.V1 => "template v1 (legacy)",
                                StageTemplateVersion.V2 => "template v2",
                                _ => "template unknown",
                            };
                            logger.DebugLog(
                                $"No {table} row for {fullName} " +
                                $"({ContentTypeCatalog.Get(file.ContentType).DisplayNameLower} " +
                                $"{file.ContentId}, creator {creator}, {template}); " +
                                "timestamp stays tracked only.");
                            continue;
                        }

                        DateTime desired = file.Timestamp!.DesiredTimestampUtc!.Value;
                        long unixSeconds = (long)(desired - DateTime.UnixEpoch).TotalSeconds;
                        command.Bind("@date_created", unixSeconds);
                        command.Bind("@id", row.Id);
                        int affected = command.ExecuteNonQuery();
                        applied.Add((file, row.FileName, desired, affected > 0 || row.DateCreated != unixSeconds));
                    }

                    if (!SynthRidersProcessGuard.EnsureNotRunning(
                            logger,
                            "update SynthDB content timestamps"))
                    {
                        throw new InvalidOperationException(
                            "SynthRiders started during the content timestamp update.");
                    }
                });
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Failed to update SynthDB content timestamps: {e.Message}");
                QueuePendingSynthDbTimestampUpdates(candidates);
                return new SynthDbUpdateResult(0, 0, 0, false);
            }

            foreach (var entry in applied)
            {
                entry.File.Timestamp!.SynthDbTable = table;
                entry.File.Timestamp.SynthDbColumn = "date_created";
                entry.File.Timestamp.SynthDbKey = entry.Key;
                entry.File.Timestamp.SynthDbTimestampUtc = entry.Desired;
                entry.File.Timestamp.SynthDbTimestampAppliedAtUtc = DateTime.UtcNow;
                if (entry.Changed)
                {
                    updated++;
                }
            }

            foreach (var entry in applied)
            {
                db.RecordContentFile(entry.File);
            }
            db.RemovePendingSynthDbUpdates(candidates.Select(file => file.FilePath));
            return new SynthDbUpdateResult(0, 0, updated, true);
        }

        private void QueuePendingSynthDbTimestampUpdates(IEnumerable<ContentFileRecord> files)
        {
            foreach (ContentFileRecord file in files)
            {
                db.QueuePendingSynthDbUpdate(
                    file.FilePath,
                    file.ContentId,
                    hash: null,
                    needsInsert: false,
                    needsMarker: false,
                    needsTimestamp: true,
                    contentType: file.ContentType);
            }
        }

        private static bool TableExists(SQLiteConnection connection, string tableName) =>
            connection.ExecuteScalar<int>(
                "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=?",
                tableName) > 0;

        private bool _synthDbBackupCreated;


        private bool TryBackupSynthDb(bool logSuccess = true)
        {
            if (_synthDbBackupCreated)
            {
                return true;
            }

            string dbPath = FileUtils.SynthDBPath;
            if (!File.Exists(dbPath))
            {
                logger.ErrorLog($"SynthDB not found at '{dbPath}'.");
                return false;
            }

            string backupPath = dbPath + ".srm.bak";
            if (!FileUtils.TryCopyFileDurable(dbPath, backupPath, logger))
            {
                logger.ErrorLog(
                    $"Failed to back up SynthDB to '{PathDisplay.Relative(backupPath)}'; skipping SynthDB writes.");
                return false;
            }

            _synthDbBackupCreated = true;
            if (logSuccess)
            {
                logger.DebugLog($"Backed up SynthDB to {PathDisplay.Relative(backupPath)}");
            }
            return true;
        }

        private static SQLiteConnection OpenSynthDbForWrite()
        {
            var connection = new SQLiteConnection(
                FileUtils.SynthDBPath,
                SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.FullMutex);
            connection.BusyTimeout = TimeSpan.FromSeconds(5);
            return connection;
        }

        /// <summary>
        /// Deletes the SynthDB rows for a map that has moved to a move-only archive folder.
        /// Copy-only backups keep the active row.
        /// </summary>
        public bool DeleteSynthDbRowsForFileName(string fileName, string? hash)
        {
            if (string.IsNullOrWhiteSpace(fileName) || DryRun)
            {
                return false;
            }
            if (!SynthRidersProcessGuard.EnsureNotRunning(logger, "delete archived map SynthDB rows"))
            {
                return false;
            }
            if (!TryBackupSynthDb())
            {
                return false;
            }

            try
            {
                using var conn = OpenSynthDbForWrite();
                int deleted = 0;
                var byName = conn.CreateCommand("DELETE FROM TracksCache WHERE file_name = @file_name");
                byName.Bind("@file_name", fileName);
                deleted += byName.ExecuteNonQuery();
                if (deleted == 0 && !string.IsNullOrWhiteSpace(hash))
                {
                    var byHash = conn.CreateCommand(
                        "DELETE FROM TracksCache WHERE leaderboard_hash = @hash");
                    byHash.Bind("@hash", hash);
                    deleted += byHash.ExecuteNonQuery();
                }

                if (deleted > 0)
                {
                    logger.DebugLog($"Deleted {Pluralize.Count(deleted, "SynthDB row")} for archived map {fileName}");
                }
                return true;
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Failed to delete SynthDB rows for archived map {fileName}: {e.Message}");
                return false;
            }
        }

        private bool HandleMissingLocalMap(string filePath)
        {
            bool wasArchived = IsArchivedMap(filePath);
            string? hash = db.GetFromPath(filePath)?.hash;
            bool removed = db.RemoveMapByPath(filePath);
            if (wasArchived)
            {
                DeleteSynthDbRowsForFileName(Path.GetFileName(filePath), hash);
                logger.DebugLog($"Removed archived map from active database: {Path.GetFileName(filePath)}");
            }
            else
            {
                logger.ErrorLog($"Map disappeared from CustomSongs and archive folders during timestamp processing: {filePath}");
            }

            return removed;
        }

        private void ReportMissingUnindexedMap(string filePath)
        {
            if (IsArchivedMap(filePath))
            {
                logger.DebugLog($"Map was moved to an archive during timestamp processing: {Path.GetFileName(filePath)}");
            }
            else
            {
                logger.ErrorLog($"Map disappeared from CustomSongs during timestamp processing: {filePath}");
            }
        }

        private static bool TryGetFileFingerprint(
            string filePath,
            out long fileLength,
            out long lastWriteUtcTicks,
            out DateTime lastWriteUtc)
        {
            fileLength = 0;
            lastWriteUtcTicks = 0;
            lastWriteUtc = default;

            try
            {
                var fileInfo = new FileInfo(filePath);
                if (!fileInfo.Exists)
                {
                    return false;
                }

                fileLength = fileInfo.Length;
                lastWriteUtc = fileInfo.LastWriteTimeUtc;
                lastWriteUtcTicks = lastWriteUtc.Ticks;
                return true;
            }
            catch (FileNotFoundException)
            {
                return false;
            }
            catch (DirectoryNotFoundException)
            {
                return false;
            }
        }

        private static bool IsArchivedMap(string filePath)
        {
            string fileName = Path.GetFileName(filePath);
            string fileNameWithoutExtension = Path.GetFileNameWithoutExtension(fileName);
            string extension = Path.GetExtension(fileName);
            foreach (string archiveName in ArchiveFolders.All)
            {
                string archiveDirectory = Path.Combine(FileUtils.CustomSongsPath, archiveName);
                if (!Directory.Exists(archiveDirectory))
                {
                    continue;
                }

                if (File.Exists(Path.Combine(archiveDirectory, fileName)))
                {
                    return true;
                }

                string searchPattern = $"{fileNameWithoutExtension}-*{extension}";
                foreach (string candidatePath in Directory.GetFiles(archiveDirectory, searchPattern))
                {
                    string candidateName = Path.GetFileNameWithoutExtension(candidatePath);
                    string suffix = candidateName.Substring(fileNameWithoutExtension.Length + 1);
                    if (Guid.TryParseExact(suffix, "N", out _))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        public DateTime? GetArchiveFileTimestampUtc(string filePath) =>
            GetLatestArchiveFileTimestampUtc(filePath);

        private DateTime? GetLatestArchiveFileTimestampUtc(string filePath)
        {
            if (!File.Exists(filePath))
            {
                return null;
            }

            try
            {
                using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
                DateTime? latestTimestampUtc = null;

                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name) ||
                        string.Equals(entry.Name, "synthriderz.meta.json", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    try
                    {
                        var entryTimestampUtc = entry.LastWriteTime.UtcDateTime;
                        if (entryTimestampUtc > DateTime.UtcNow.AddDays(1) || entryTimestampUtc < DateTime.UnixEpoch)
                        {
                            continue;
                        }

                        if (!latestTimestampUtc.HasValue || entryTimestampUtc > latestTimestampUtc.Value)
                        {
                            latestTimestampUtc = entryTimestampUtc;
                        }
                    }
                    catch (ArgumentOutOfRangeException)
                    {
                        continue;
                    }
                }

                return latestTimestampUtc;
            }
            catch (FileNotFoundException)
            {
                return null;
            }
            catch (DirectoryNotFoundException)
            {
                return null;
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Failed to read timestamps from {Path.GetFileName(filePath)}: {e.Message}");
                return null;
            }
        }

        /// <summary>
        /// Finds SynthDB metadata that no longer matches the cached API values. The caller
        /// decides whether to promote each file's manual values into local overrides.
        /// </summary>
        public List<SynthDbMetadataReview> FindSynthDbMetadataChanges(
            IEnumerable<MapItem>? apiMaps = null,
            CancellationToken cancellationToken = default)
        {
            var reviews = new List<SynthDbMetadataReview>();
            if (!File.Exists(FileUtils.SynthDBPath))
            {
                return reviews;
            }

            List<MapItem> apiMapList = (apiMaps ?? GetCachedApiMapMetadataFromCache())
                .Where(map => map.id > 0)
                .ToList();
            var apiMapsById = apiMapList
                .GroupBy(map => map.id)
                .ToDictionary(group => group.Key, group => group.First());
            var apiMapsByHash = apiMapList
                .Where(map => !string.IsNullOrWhiteSpace(map.hash))
                .GroupBy(map => map.hash!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
            var apiMapsByFileName = apiMapList
                .Where(map => !string.IsNullOrWhiteSpace(map.filename))
                .GroupBy(map => Path.GetFileName(map.filename!), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

            List<MapMetadata> localMaps = db.GetLocalMapsCopy();
            var localMapsByHash = localMaps
                .Where(map => !string.IsNullOrWhiteSpace(map.hash))
                .GroupBy(map => map.hash, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
            var localMapsById = localMaps
                .Where(map => map.id > 0)
                .GroupBy(map => map.id)
                .ToDictionary(group => group.Key, group => group.First());
            var localMapPathsByName = GetLocalMapFilePathsByName(out _);

            List<ContentFileRecord> stageFiles = db.GetAllContentFilesCopy()
                .Where(file => file.ContentType == ContentType.Stage)
                .ToList();
            var stageFilesByName = new Dictionary<string, ContentFileRecord>(StringComparer.OrdinalIgnoreCase);
            foreach (ContentFileRecord file in stageFiles)
            {
                string name = Path.GetFileName(file.FilePath);
                if (!string.IsNullOrWhiteSpace(name))
                {
                    stageFilesByName.TryAdd(name, file);
                }
                string relative = Path.GetRelativePath(FileUtils.SynthCustomContentDir, file.FilePath);
                stageFilesByName.TryAdd(relative.Replace(Path.DirectorySeparatorChar, '/'), file);
            }

            List<ContentMetadataSnapshot> stageSnapshots = db.GetContentMetadataCopy()
                .Where(snapshot => snapshot.ContentType == ContentType.Stage)
                .ToList();
            var stageSnapshotsById = stageSnapshots
                .Where(snapshot => snapshot.SiteId > 0)
                .GroupBy(snapshot => snapshot.SiteId)
                .ToDictionary(group => group.Key, group => group.First());
            var stageSnapshotsByName = new Dictionary<string, ContentMetadataSnapshot>(StringComparer.OrdinalIgnoreCase);
            foreach (ContentMetadataSnapshot snapshot in stageSnapshots)
            {
                foreach (string? name in new[] { snapshot.Filename, snapshot.FilenameOriginal })
                {
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        stageSnapshotsByName.TryAdd(Path.GetFileName(name), snapshot);
                    }
                }
            }

            try
            {
                using var connection = new SQLiteConnection(FileUtils.SynthDBPath, SQLiteOpenFlags.ReadOnly);
                if (TableExists(connection, "TracksCache"))
                {
                    foreach (SynthDbMetadataTrackRow row in connection.Query<SynthDbMetadataTrackRow>(
                                 "SELECT id, file_name, leaderboard_hash, song_name, author, beatmapper FROM TracksCache"))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        string fileName = Path.GetFileName(row.FileName ?? "");
                        if (string.IsNullOrWhiteSpace(fileName))
                        {
                            continue;
                        }

                        int mapId = GetMapIdFromFileName(fileName);
                        localMapsByHash.TryGetValue(row.Hash ?? "", out MapMetadata? localMap);
                        if (localMap == null)
                        {
                            localMapsById.TryGetValue(mapId, out localMap);
                        }

                        MapItem? apiMap = null;
                        if (!string.IsNullOrWhiteSpace(row.Hash) &&
                            apiMapsByHash.TryGetValue(row.Hash, out MapItem? byHash))
                        {
                            apiMap = byHash;
                        }
                        else if (apiMapsByFileName.TryGetValue(fileName, out MapItem? byFileName))
                        {
                            apiMap = byFileName;
                        }
                        else if (mapId > 0 &&
                                 apiMapsById.TryGetValue(mapId, out MapItem? byId) &&
                                 (localMap == null ||
                                  string.IsNullOrWhiteSpace(localMap.hash) ||
                                  string.Equals(localMap.hash, byId.hash, StringComparison.OrdinalIgnoreCase)))
                        {
                            apiMap = byId;
                        }

                        if (apiMap == null)
                        {
                            continue;
                        }

                        var changes = new List<SynthDbMetadataChange>();
                        AddSynthDbMetadataChange(
                            changes,
                            "song_name",
                            "title",
                            SongMarker.Strip(row.SongName ?? ""),
                            apiMap.title);
                        AddSynthDbMetadataChange(changes, "author", "artist", row.Author, apiMap.artist);
                        AddSynthDbMetadataChange(changes, "beatmapper", "mapper", row.Beatmapper, apiMap.mapper);
                        if (changes.Count == 0)
                        {
                            continue;
                        }

                        reviews.Add(new SynthDbMetadataReview
                        {
                            ContentType = ContentType.Map,
                            ContentId = localMap?.id > 0 ? localMap.id : apiMap.id,
                            FileName = fileName,
                            FilePath = localMapPathsByName.TryGetValue(fileName, out string? path) ? path : null,
                            Changes = changes,
                        });
                    }
                }

                if (TableExists(connection, "StagesCache"))
                {
                    foreach (SynthDbMetadataStageRow row in connection.Query<SynthDbMetadataStageRow>(
                                 "SELECT id, file_name, normStageName, normStageAuthor, " +
                                 "spinStageName, spinStageAuthor FROM StagesCache"))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        string fileName = Path.GetFileName(row.FileName ?? "");
                        if (string.IsNullOrWhiteSpace(fileName))
                        {
                            continue;
                        }

                        stageFilesByName.TryGetValue(fileName, out ContentFileRecord? stageFile);
                        if (stageFile == null && !string.IsNullOrWhiteSpace(row.FileName))
                        {
                            stageFilesByName.TryGetValue(
                                row.FileName.Replace('\\', '/'),
                                out stageFile);
                        }

                        ContentMetadataSnapshot? snapshot = null;
                        if (stageFile != null)
                        {
                            stageSnapshotsById.TryGetValue(stageFile.ContentId, out snapshot);
                        }
                        if (snapshot == null)
                        {
                            stageSnapshotsByName.TryGetValue(fileName, out snapshot);
                        }
                        if (snapshot == null)
                        {
                            continue;
                        }

                        string extension = Path.GetExtension(fileName);
                        bool isSpinFile =
                            string.Equals(extension, ".spinstage", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(extension, ".spinstagequest", StringComparison.OrdinalIgnoreCase);
                        bool hasNorm = !string.IsNullOrWhiteSpace(row.NormStageName) ||
                                       !string.IsNullOrWhiteSpace(row.NormStageAuthor);
                        bool hasSpin = !string.IsNullOrWhiteSpace(row.SpinStageName) ||
                                       !string.IsNullOrWhiteSpace(row.SpinStageAuthor);
                        bool preferSpin = isSpinFile || (!hasNorm && hasSpin);

                        var changes = new List<SynthDbMetadataChange>();
                        AddSynthDbMetadataChange(
                            changes,
                            "normStageName",
                            "name",
                            row.NormStageName,
                            snapshot.Name,
                            preferred: !preferSpin);
                        AddSynthDbMetadataChange(
                            changes,
                            "normStageAuthor",
                            "author",
                            row.NormStageAuthor,
                            snapshot.Username,
                            preferred: !preferSpin);
                        AddSynthDbMetadataChange(
                            changes,
                            "spinStageName",
                            "name",
                            row.SpinStageName,
                            snapshot.Name,
                            preferred: preferSpin);
                        AddSynthDbMetadataChange(
                            changes,
                            "spinStageAuthor",
                            "author",
                            row.SpinStageAuthor,
                            snapshot.Username,
                            preferred: preferSpin);
                        if (changes.Count == 0)
                        {
                            continue;
                        }

                        reviews.Add(new SynthDbMetadataReview
                        {
                            ContentType = ContentType.Stage,
                            ContentId = snapshot.SiteId,
                            FileName = fileName,
                            FilePath = stageFile?.FilePath,
                            Changes = changes,
                        });
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e) when (e is IOException || e is SQLiteException || e is UnauthorizedAccessException)
            {
                logger.ErrorLog($"Failed to read SynthDB metadata: {e.Message}");
            }

            return reviews;
        }

        /// <summary>
        /// Stores the preferred SynthDB values from one review as local API-cache overrides.
        /// </summary>
        public bool ApplySynthDbMetadataReview(SynthDbMetadataReview review)
        {
            if (review.ContentId <= 0 || !review.HasChanges)
            {
                return false;
            }

            List<SynthDbMetadataChange> changes = review.Changes
                .Where(change => change.Preferred)
                .ToList();
            if (changes.Count == 0)
            {
                changes = review.Changes;
            }

            var contentOverride = new ContentOverride
            {
                ContentType = review.ContentType,
                SiteId = review.ContentId,
            };
            foreach (SynthDbMetadataChange change in changes)
            {
                string value = (change.SynthDbValue ?? "").Trim();
                if (string.IsNullOrWhiteSpace(value))
                {
                    continue;
                }

                switch (change.ApiField)
                {
                    case "title":
                        contentOverride.Title = value;
                        break;
                    case "artist":
                        contentOverride.Artist = value;
                        break;
                    case "mapper":
                        contentOverride.Mapper = value;
                        break;
                    case "name":
                        contentOverride.Name = value;
                        break;
                    case "author":
                        contentOverride.Author = value;
                        break;
                }
            }

            return db.SetContentOverride(contentOverride);
        }

        private static void AddSynthDbMetadataChange(
            List<SynthDbMetadataChange> changes,
            string synthDbColumn,
            string apiField,
            string? synthDbValue,
            string? apiValue,
            bool preferred = true)
        {
            if (string.IsNullOrWhiteSpace(synthDbValue))
            {
                return;
            }

            string normalizedSynthDbValue = NormalizeMetadataValue(synthDbValue);
            string normalizedApiValue = NormalizeMetadataValue(apiValue);
            if (string.Equals(normalizedSynthDbValue, normalizedApiValue, StringComparison.Ordinal))
            {
                return;
            }

            changes.Add(new SynthDbMetadataChange
            {
                SynthDbColumn = synthDbColumn,
                ApiField = apiField,
                SynthDbValue = normalizedSynthDbValue,
                ApiValue = normalizedApiValue,
                Preferred = preferred,
            });
        }

        private static string NormalizeMetadataValue(string? value) =>
            Regex.Replace((value ?? "").Trim(), @"\s+", " ");

        public Task FixSynthDBSongNames(
            IEnumerable<MapItem>? apiMaps,
            CancellationToken cancellationToken = default) =>
            UpdateSynthDBMapSongNames(
                apiMaps,
                updateAllMaps: true,
                deleteMissingTracks: false,
                repairSongNames: true,
                reportUnknownSongNames: true,
                cancellationToken: cancellationToken);

        /// <summary>
        /// Inserts SynthDB rows for downloaded map files or updates rows the game scanned
        /// before the deferred write ran. Each write carries the final marker and timestamp.
        /// </summary>
        public async Task<SynthDbUpdateResult> InsertSynthDbTracksForDownloadedMaps(
            IEnumerable<MapItem>? apiMaps,
            IEnumerable<string> newlyAddedMapPaths,
            IEnumerable<string>? outstandingMapPaths = null,
            CancellationToken cancellationToken = default,
            bool skipInitialProcessGuard = false,
            bool suppressDatabaseSave = false,
            bool reportProgress = true,
            Action<string>? status = null,
            Action<string>? progressStatus = null,
            Action<string>? progressSummary = null)
        {
            if (DryRun)
            {
                logger.DebugLog("Dry run: skipping SynthDB track inserts");
                return new SynthDbUpdateResult(0, 0, 0, true);
            }

            if (!skipInitialProcessGuard &&
                !SynthRidersProcessGuard.EnsureNotRunning(logger, "insert downloaded SynthDB tracks"))
            {
                return new SynthDbUpdateResult(0, 0, 0, false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var paths = newlyAddedMapPaths
                .Select(Path.GetFullPath)
                .Where(File.Exists)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var outstandingPaths = (outstandingMapPaths ?? Enumerable.Empty<string>())
                .Select(Path.GetFullPath)
                .Where(File.Exists)
                .Where(path => !paths.Contains(path, StringComparer.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (paths.Count == 0 && outstandingPaths.Count == 0)
            {
                return new SynthDbUpdateResult(0, 0, 0, true);
            }

            var mapsById = (apiMaps ?? Enumerable.Empty<MapItem>())
                .Where(map => map.id > 0)
                .GroupBy(map => map.id)
                .ToDictionary(group => group.Key, group => group.ToList());
            var apiMapsByHash = mapsById.Values
                .SelectMany(maps => maps)
                .Where(map => !string.IsNullOrWhiteSpace(map.hash))
                .GroupBy(map => map.hash!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
            var apiMapsByFileName = mapsById.Values
                .SelectMany(maps => maps)
                .Where(map => !string.IsNullOrWhiteSpace(map.filename))
                .GroupBy(map => Path.GetFileName(map.filename!), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

            if (!_synthDbBackupCreated)
            {
                status?.Invoke("Backing up SynthDB...");
            }
            if (!TryBackupSynthDb(logSuccess: status == null))
            {
                return new SynthDbUpdateResult(0, 0, 0, false);
            }
            progressStatus?.Invoke("Backed up SynthDB.");

            int inserted = 0;
            int updated = 0;
            int timestampsUpdated = 0;
            bool success = true;
            try
            {
                using var conn = OpenSynthDbForWrite();
                if (!TableExists(conn, "TracksCache"))
                {
                    logger.DebugLog("SynthDB has no TracksCache table; skipping downloaded track inserts.");
                    return new SynthDbUpdateResult(0, 0, 0, false);
                }

                conn.RunInTransaction(() =>
                {
                    if (!SynthRidersProcessGuard.EnsureNotRunning(logger, "commit downloaded SynthDB track inserts"))
                    {
                        throw new InvalidOperationException("SynthRiders started during the SynthDB insert.");
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    progressStatus?.Invoke(
                        $"Inserting SynthDB tracks: {NumberFormatter.FormatCount(paths.Count)} new | " +
                        $"{NumberFormatter.FormatCount(outstandingPaths.Count)} existing");
                    SynthDbTrackWriteResult writeResult = InsertDownloadedTracks(
                        conn,
                        paths,
                        mapsById,
                        apiMapsByHash,
                        apiMapsByFileName);
                    inserted = writeResult.Inserted;
                    updated = writeResult.Updated;
                    if (outstandingPaths.Count > 0)
                    {
                        timestampsUpdated = UpdateSynthDbTrackTimestamps(conn, outstandingPaths);
                    }
                });
            }
            catch (OperationCanceledException)
            {
                success = false;
                logger.DebugLog("SynthDB track insert cancelled.");
            }
            catch (Exception e)
            {
                success = false;
                logger.ErrorLog($"Failed to insert downloaded SynthDB tracks: {e.Message}");
            }

            string insertSummary =
                $"SynthDB update complete: {inserted} inserted | {updated} updated | " +
                $"{timestampsUpdated} timestamps updated";
            if (reportProgress)
            {
                using var progress = new ProgressReporter(
                    logger,
                    liveProgress: !Console.IsOutputRedirected);
                progress.Complete(insertSummary);
            }
            else if (progressSummary != null)
            {
                progressSummary(insertSummary);
            }
            else if (progressStatus != null)
            {
                progressStatus(insertSummary);
            }
            if (!suppressDatabaseSave && !await db.Save())
            {
                success = false;
                logger.ErrorLog("Failed to save local database after SynthDB track inserts.");
            }

            return new SynthDbUpdateResult(inserted, updated, timestampsUpdated, success);
        }

        /// <summary>
        /// Replays deferred SynthDB writes from <c>library.sqlite</c>. Map rows keep their
        /// upsert rules; other content types apply the timestamp table in their descriptor.
        /// </summary>
        public async Task<int> ApplyPendingSynthDbUpdates(
            IEnumerable<MapItem>? apiMaps = null,
            CancellationToken cancellationToken = default,
            bool suppressDatabaseSave = false,
            bool reportProgress = true,
            Action<string>? status = null,
            Action<string>? progressStatus = null,
            IReadOnlyCollection<ContentType>? contentTypes = null)
        {
            List<PendingSynthDbUpdate> pending = db.GetPendingSynthDbUpdatesCopy();
            if (contentTypes != null)
            {
                pending = pending
                    .Where(update => contentTypes.Contains(update.ContentType))
                    .ToList();
            }
            if (pending.Count == 0)
            {
                return 0;
            }

            int cleared = 0;
            List<PendingSynthDbUpdate> mapPending = pending
                .Where(update => update.ContentType == ContentType.Map)
                .ToList();
            if (mapPending.Count > 0)
            {
                SynthDbUpdateResult mapResult = await InsertSynthDbTracksForDownloadedMaps(
                    apiMaps,
                    mapPending
                        .Where(update => update.NeedsInsert || update.NeedsMarker)
                        .Select(update => update.FilePath),
                    mapPending
                        .Where(update => update.NeedsTimestamp)
                        .Select(update => update.FilePath),
                    cancellationToken: cancellationToken,
                    suppressDatabaseSave: true,
                    reportProgress: false,
                    status: status,
                    progressStatus: progressStatus);
                if (mapResult.Success)
                {
                    cleared += db.RemovePendingSynthDbUpdates(
                        mapPending.Select(update => update.FilePath));
                }
            }

            List<PendingSynthDbUpdate> contentPending = pending
                .Where(update =>
                    !ContentTypeCatalog.Get(update.ContentType).UsesArchiveLayout &&
                    ContentTypeCatalog.UsesSynthDbTimestamps(update.ContentType))
                .ToList();
            if (contentPending.Count > 0)
            {
                List<ContentFileRecord> files = db.GetAllContentFilesCopy();
                var filesByPath = files
                    .Where(file => !string.IsNullOrWhiteSpace(file.FilePath))
                    .GroupBy(file => Path.GetFullPath(file.FilePath), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
                var records = new List<ContentFileRecord>();
                var obsolete = new List<string>();
                foreach (PendingSynthDbUpdate update in contentPending)
                {
                    string path = Path.GetFullPath(update.FilePath);
                    if (!File.Exists(path) || !filesByPath.TryGetValue(path, out ContentFileRecord? file))
                    {
                        obsolete.Add(update.FilePath);
                        continue;
                    }
                    records.Add(file);
                }
                if (obsolete.Count > 0)
                {
                    cleared += db.RemovePendingSynthDbUpdates(obsolete);
                }
                if (records.Count > 0)
                {
                    SynthDbUpdateResult contentResult = UpdateSynthDbContentTimestamps(
                        records,
                        cancellationToken);
                    if (contentResult.Success)
                    {
                        cleared += records.Count;
                        db.RemovePendingSynthDbUpdates(records.Select(file => file.FilePath));
                    }
                }
            }

            if (reportProgress && cleared > 0)
            {
                logger.DebugLog(
                    $"Applied {Pluralize.Count(cleared, "pending SynthDB update")}.");
            }
            if (!suppressDatabaseSave && cleared > 0 && !await db.Save(reportProgress: false))
            {
                logger.ErrorLog("Failed to save local database after applying pending SynthDB updates.");
            }
            return cleared;
        }

        public async Task UpdateSynthDBMapSongNames(
            IEnumerable<MapItem>? apiMaps,
            bool updateAllMaps = false,
            IEnumerable<MapMetadata>? unpublishedMaps = null,
            IEnumerable<int>? confirmedMissingApiMapIds = null,
            bool deleteMissingTracks = true,
            bool repairSongNames = false,
            bool reportUnknownSongNames = false,
            CancellationToken cancellationToken = default,
            bool skipInitialProcessGuard = false,
            bool suppressDatabaseSave = false,
            bool reportProgress = true,
            Action<string>? status = null)
        {
            if (DryRun)
            {
                logger.DebugLog("Dry run: skipping SynthDB song-marker updates");
                return;
            }

            // Capture the password before any await so a later reset cannot make the
            // metadata read depend on the caller's async context.
            string? synthPassword = SynthPasswordStore.Current;

            if (!skipInitialProcessGuard &&
                !SynthRidersProcessGuard.EnsureNotRunning(logger, "update SynthDB song markers"))
            {
                return;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                logger.DebugLog("SynthDB song-marker update cancelled.");
                return;
            }

            var mapsById = (apiMaps ?? Enumerable.Empty<MapItem>())
                .Where(map => map.id > 0)
                .GroupBy(map => map.id)
                .ToDictionary(group => group.Key, group => group.ToList());
            var apiMapsByHash = mapsById.Values
                .SelectMany(maps => maps)
                .Where(map => !string.IsNullOrWhiteSpace(map.hash))
                .GroupBy(map => map.hash!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
            var apiMapsByFileName = mapsById.Values
                .SelectMany(maps => maps)
                .Where(map => !string.IsNullOrWhiteSpace(map.filename))
                .GroupBy(map => Path.GetFileName(map.filename!), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
            var confirmedMissingIds = (confirmedMissingApiMapIds ?? Enumerable.Empty<int>())
                .Where(id => id > 0)
                .ToHashSet();
            bool cacheChanged = false;
            int processedTracks = 0;
            int totalTracks = 0;
            int numUpdated = 0;
            int numDeleted = 0;
            var unknownSongNames = new List<(string FileName, string? CurrentSongName)>();
            var markerProgress = new ProgressReporter(
                logger,
                liveProgress: !Console.IsOutputRedirected);
            var markerProgressTimer = Stopwatch.StartNew();

            void ReportMarkerProgress(bool force = false)
            {
                if (!force &&
                    markerProgressTimer.Elapsed < TimeSpan.FromSeconds(1) &&
                    processedTracks % 100 != 0)
                {
                    return;
                }

                string status = $"Processed {processedTracks}/{totalTracks} tracks | Updated {numUpdated}";
                if (markerProgress.IsLive)
                {
                    markerProgress.Status("Updating SynthDB song markers...");
                    markerProgress.Detail(status);
                }
                else if (reportProgress)
                {
                    logger.DebugLog(status);
                }
                markerProgressTimer.Restart();
            }

            void TrackProcessed()
            {
                processedTracks++;
                ReportMarkerProgress();
            }

            foreach (var mapsForId in mapsById)
            {
                cacheChanged |= db.SetApiMapAvailability(mapsForId.Key, isAvailable: true);
                foreach (var localMap in db.GetLocalMapsByIdCopy(mapsForId.Key))
                {
                    var matchingMap = mapsForId.Value.FirstOrDefault(map =>
                        !string.IsNullOrEmpty(map.hash) &&
                        string.Equals(localMap.hash, map.hash, StringComparison.OrdinalIgnoreCase))
                        ?? mapsForId.Value.FirstOrDefault();
                    if (matchingMap == null)
                    {
                        continue;
                    }

                    cacheChanged |= db.SetApiMapStatus(
                        localMap.FilePath,
                        matchingMap.published,
                        matchingMap.beat_saber_convert,
                        matchingMap.automapper,
                        matchingMap.is_draft);
                }
            }

            foreach (int missingMapId in confirmedMissingIds)
            {
                cacheChanged |= db.SetApiMapAvailability(missingMapId, isAvailable: false);
                cacheChanged |= db.MarkContentRemoved(
                    ContentType.Map,
                    missingMapId,
                    DateTime.UtcNow);
                foreach (var localMap in db.GetLocalMapsByIdCopy(missingMapId))
                {
                    cacheChanged |= db.SetApiMapStatus(
                        localMap.FilePath,
                        published: false,
                        beatSaberConvert: false,
                        automapper: false);
                }
            }

            if (!_synthDbBackupCreated)
            {
                status?.Invoke("Backing up SynthDB...");
            }
            if (TryBackupSynthDb(logSuccess: status == null))
            {
                try
                {
                    using var conn = OpenSynthDbForWrite();
                    var apiMapIds = mapsById.Keys.ToHashSet();
                    var apiMapHashes = apiMapsByHash.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var apiMapFileNames = apiMapsByFileName.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var localMaps = db.GetLocalMapsCopy();
                    var localMapsByHash = localMaps
                        .Where(map => !string.IsNullOrWhiteSpace(map.hash))
                        .GroupBy(map => map.hash, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
                    var localMapsById = localMaps
                        .Where(map => map.id > 0)
                        .GroupBy(map => map.id)
                        .ToDictionary(group => group.Key, group => group.First());
                    bool completeFileIndex;
                    var filePathsByName = GetLocalMapFilePathsByName(out completeFileIndex);
                    foreach (var unpublishedMap in unpublishedMaps ?? Enumerable.Empty<MapMetadata>())
                    {
                        string name = Path.GetFileName(unpublishedMap.FilePath);
                        if (!string.IsNullOrWhiteSpace(name))
                        {
                            filePathsByName[name] = unpublishedMap.FilePath;
                        }
                    }
                    var tracks = conn.Query<DraftTrackSongName>(
                        "SELECT id, file_name, leaderboard_hash, song_name FROM TracksCache");
                    var cmdUpdateSongName = conn.CreateCommand(
                        "UPDATE TracksCache SET song_name = @song_name WHERE id = @id");
                    var cmdDeleteTrack = conn.CreateCommand(
                        "DELETE FROM TracksCache WHERE id = @id");
                    var metadataByPath = new Dictionary<string, LocalSongFileMetadata?>(StringComparer.OrdinalIgnoreCase);
                    totalTracks = tracks.Count;
                    ReportMarkerProgress(force: true);
                    conn.RunInTransaction(() =>
                    {
                        if (!SynthRidersProcessGuard.EnsureNotRunning(logger, "update SynthDB song markers"))
                        {
                            throw new InvalidOperationException("SynthRiders started during the song-marker update.");
                        }

                        foreach (var track in tracks)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            string fileName = Path.GetFileName(track.FileName ?? "");
                            if (updateAllMaps &&
                                deleteMissingTracks &&
                                completeFileIndex &&
                                (string.IsNullOrWhiteSpace(fileName) ||
                                 !filePathsByName.ContainsKey(fileName)))
                            {
                                cmdDeleteTrack.Bind("@id", track.Id);
                                numDeleted += cmdDeleteTrack.ExecuteNonQuery();
                                cacheChanged |= db.SetSongMarkersForFileName(
                                    fileName,
                                    Array.Empty<string>());
                                TrackProcessed();
                                continue;
                            }

                            int filenameId = GetMapIdFromFileName(fileName);
                            string hash = track.Hash ?? "";
                            if (!updateAllMaps &&
                                !repairSongNames &&
                                !apiMapIds.Contains(filenameId) &&
                                !apiMapIds.Contains(localMapsByHash.TryGetValue(hash, out var hashedMap) ? hashedMap.id : -1) &&
                                !apiMapIds.Contains(localMapsById.TryGetValue(filenameId, out var idMap) ? idMap.id : -1) &&
                                !apiMapHashes.Contains(hash) &&
                                !apiMapFileNames.Contains(fileName))
                            {
                                TrackProcessed();
                                continue;
                            }

                            int mapId = filenameId;
                            if (localMapsByHash.TryGetValue(hash, out hashedMap) && hashedMap.id > 0)
                            {
                                mapId = hashedMap.id;
                            }
                            MapItem? apiMap = apiMapsByHash.TryGetValue(hash, out var apiMapByHash)
                                ? apiMapByHash
                                : (mapId > 0 && mapsById.TryGetValue(mapId, out var mapsForMapId)
                                    ? mapsForMapId.FirstOrDefault()
                                    : (apiMapsByFileName.TryGetValue(fileName, out var apiMapByFileName)
                                        ? apiMapByFileName
                                        : null));
                            if (apiMap?.id > 0)
                            {
                                mapId = apiMap.id;
                            }

                            string? filePath = filePathsByName.TryGetValue(fileName, out var foundPath)
                                ? foundPath
                                : null;
                            if (filePath == null && !string.IsNullOrWhiteSpace(hash) &&
                                localMapsByHash.TryGetValue(hash, out hashedMap))
                            {
                                filePath = hashedMap.FilePath;
                            }
                            if (filePath == null && mapId > 0 && localMapsById.TryGetValue(mapId, out idMap))
                            {
                                filePath = idMap.FilePath;
                            }

                            LocalSongFileMetadata? fileMetadata = null;
                            if (filePath != null)
                            {
                                if (!metadataByPath.TryGetValue(filePath, out fileMetadata))
                                {
                                    fileMetadata = ReadLocalSongFileMetadata(
                                        filePath,
                                        synthPassword);
                                    metadataByPath[filePath] = fileMetadata;
                                }
                            }

                            mapId = fileMetadata?.Id > 0
                                ? fileMetadata.Id
                                : mapId;
                            if (mapId <= 0)
                            {
                                mapId = apiMap?.id ?? filenameId;
                            }

                            var localMap = filePath == null ? null : db.GetFromPath(filePath);
                            localMap ??= !string.IsNullOrWhiteSpace(fileMetadata?.Hash) &&
                                         localMapsByHash.TryGetValue(fileMetadata.Hash, out var fileHashedMap)
                                ? fileHashedMap
                                : (!string.IsNullOrWhiteSpace(hash) &&
                                   localMapsByHash.TryGetValue(hash, out var trackHashedMap)
                                    ? trackHashedMap
                                    : (mapId > 0 && localMapsById.TryGetValue(mapId, out var fileIdMap)
                                        ? fileIdMap
                                        : null));
                            bool isDraft = updateAllMaps &&
                                (IsDraftMapFileName(fileName) || localMap?.IsDraft == true);
                            bool isCachedUnpublished = fileMetadata?.IsUnpublished == true ||
                                (filePath != null &&
                                 string.Equals(
                                     Path.GetFileName(Path.GetDirectoryName(filePath)),
                                     "UNPUBLISHED",
                                     StringComparison.OrdinalIgnoreCase)) ||
                                (localMap?.HasApiStatus == true && !localMap.Published);
                            bool hasCachedPublicationStatus = apiMap != null || localMap?.HasApiStatus == true;
                            bool isApiUnpublished = hasCachedPublicationStatus &&
                                !(apiMap?.published ?? localMap!.Published);
                            bool isMissing = mapId > 0 &&
                                (confirmedMissingIds.Contains(mapId) ||
                                 db.IsApiMapConfirmedMissing(mapId) ||
                                 db.IsContentRemoved(ContentType.Map, mapId));
                            bool wasPublished = apiMap?.published == true ||
                                localMap?.WasEverPublished == true ||
                                localMap?.Published == true;
                            bool hasPublishedVersion = localMap?.Published == true ||
                                localMap?.WasEverPublished == true ||
                                (mapId > 0 &&
                                 db.GetLocalMapsByIdCopy(mapId).Any(map =>
                                     map.Published && !IsDraftMapFileName(map.FilePath)));
                            bool isOnSite = db.IsApiMapConfirmedAvailable(mapId) ||
                                (localMap?.HasApiStatus == true && !isMissing);
                            bool isRemovedDraft = updateAllMaps &&
                                isDraft &&
                                mapId > 0 &&
                                !isOnSite &&
                                !hasPublishedVersion;
                            bool isRemoved = updateAllMaps &&
                                !isDraft &&
                                isMissing &&
                                (wasPublished ||
                                 localMap?.HasApiStatus == true ||
                                 db.IsContentRemoved(ContentType.Map, mapId));
                            bool isUnpublished = updateAllMaps &&
                                !isRemoved &&
                                !isRemovedDraft &&
                                !isDraft &&
                                (isApiUnpublished ||
                                 (!db.IsApiMapConfirmedAvailable(mapId) &&
                                  !hasCachedPublicationStatus &&
                                  isCachedUnpublished));
                            bool hasApiStatus = apiMap != null || localMap?.HasApiStatus == true;
                            var cachedMarkers = db.GetSongMarkersForFileName(fileName);
                            string cachedMarkerText = string.Join(" ", cachedMarkers);
                            bool markerAutomapper =
                                SongMarker.ContainsAutomapper(cachedMarkerText) ||
                                SongMarker.ContainsAutomapper(track.SongName);
                            bool markerBeatSaberConvert =
                                SongMarker.ContainsBeatSaberConvert(cachedMarkerText) ||
                                SongMarker.ContainsBeatSaberConvert(track.SongName);
                            bool isAutomapper = apiMap?.automapper == true ||
                                localMap?.Automapper == true ||
                                markerAutomapper;
                            bool isBeatSaberConvert =
                                apiMap?.beat_saber_convert == true ||
                                localMap?.BeatSaberConvert == true ||
                                markerBeatSaberConvert;

                            var activeMaps = mapId > 0
                                ? db.GetLocalMapsByIdCopy(mapId)
                                    .Where(candidate =>
                                        File.Exists(candidate.FilePath) &&
                                        !MapVersionHelper.IsArchivePath(candidate.FilePath))
                                    .ToList()
                                : new List<MapMetadata>();
                            var activePublishedVersions = activeMaps
                                .Where(candidate =>
                                    !IsDraftMapFileName(Path.GetFileName(candidate.FilePath)) &&
                                    (candidate.Published ||
                                     candidate.WasEverPublished ||
                                     (candidate.PublicationStatusUnknown && candidate.IsSynthriderzDistributed)))
                                .ToList();

                            ContentMetadataSnapshot? apiSnapshot = mapId > 0
                                ? db.GetContentMetadata(
                                    DownloadPolicy.FormatContentKey(ContentType.Map, mapId))
                                : null;
                            bool apiMapMatchesFile = ApiMetadataMatchesFile(
                                apiMap?.hash ?? apiSnapshot?.SiteHash,
                                apiMap?.filename ?? apiSnapshot?.Filename,
                                hash,
                                fileMetadata?.Hash,
                                fileName);
                            int? siteVersion = apiMapMatchesFile
                                ? (apiMap != null && apiMap.version > 0
                                    ? apiMap.version
                                    : apiSnapshot?.SiteVersion)
                                : null;
                            MapVersionResolution versionResolution = MapVersionResolver.Resolve(
                                siteVersion,
                                fileName,
                                isCurrentApiFile: apiMapMatchesFile);

                            bool hasZMetadata = apiMap != null ||
                                localMap?.IsSynthriderzDistributed == true ||
                                localMap?.HasApiStatus == true ||
                                localMap?.WasEverPublished == true ||
                                fileMetadata?.Id > 0 ||
                                !string.IsNullOrWhiteSpace(fileMetadata?.Hash) ||
                                (!string.IsNullOrWhiteSpace(hash) && mapId > 0);
                            SongMarkerStatus? markerStatus = null;
                            if (isDraft)
                            {
                                markerStatus = SongMarkerStatus.Draft;
                            }
                            else if (isRemoved)
                            {
                                markerStatus = SongMarkerStatus.Removed;
                            }
                            else if (isUnpublished)
                            {
                                markerStatus = SongMarkerStatus.Unpublished;
                            }
                            else if (activePublishedVersions.Count > 0)
                            {
                                markerStatus = SongMarkerStatus.Published;
                            }
                            else if (!hasZMetadata)
                            {
                                markerStatus = SongMarkerStatus.NotOnSite;
                            }
                            else
                            {
                                markerStatus = SongMarkerStatus.Published;
                            }

                            bool needsVersion = activeMaps.Count > 1 ||
                                MapVersionHelper.HasVersionSuffix(fileName) ||
                                (isDraft && DraftFilenameVersionRegex.Match(fileName).Success);
                            int? markerVersion = markerStatus.HasValue &&
                                markerStatus != SongMarkerStatus.Published &&
                                markerStatus != SongMarkerStatus.NotOnSite &&
                                needsVersion
                                ? versionResolution.EffectiveVersion ??
                                  MapVersionHelper.GetVersionNumber(fileName)
                                : null;
                            string marker = markerStatus.HasValue
                                ? new SongMarker(
                                    markerStatus.Value,
                                    mapId,
                                    markerVersion,
                                    isAutomapper,
                                    isBeatSaberConvert).Format()
                                : "";
                            if (marker.Length > 13)
                            {
                                logger.DebugLog(
                                    $"Song marker '{marker.Trim()}' for '{fileName}' is " +
                                    $"{marker.Length} characters; identity values were not truncated.");
                            }
                            string markerCacheValue = marker.Trim();
                            var existingMarkers = SongMarker.GetMarkers(track.SongName);
                            bool markerChanged = markerCacheValue.Length == 0
                                ? existingMarkers.Count > 0
                                : existingMarkers.Count != 1 ||
                                  !string.Equals(
                                      existingMarkers[0],
                                      markerCacheValue,
                                      StringComparison.Ordinal);

                            string? apiTitle = IsUsableSongName(apiMap?.title)
                                ? apiMap!.title!.Trim()
                                : null;
                            string? fileTitle = IsUsableSongName(fileMetadata?.SongName)
                                ? fileMetadata!.SongName!.Trim()
                                : null;
                            string? currentTitle = StripSongMarkers(track.SongName, mapId);
                            if (reportUnknownSongNames && apiTitle == null)
                            {
                                unknownSongNames.Add((fileName, track.SongName));
                            }

                            string? baseTitle = apiTitle ?? fileTitle ?? currentTitle ??
                                (apiMap != null ? GetSongNameFromFileName(fileName) : null);
                            if (string.IsNullOrWhiteSpace(baseTitle))
                            {
                                logger.ErrorLog($"Could not determine a song name for SynthDB track '{fileName}'.");
                                TrackProcessed();
                                continue;
                            }

                            string updatedSongName = marker.Length > 0
                                ? SongMarker.AppendToTitle(baseTitle, marker)
                                : baseTitle;
                            bool songNameChanged = !string.Equals(
                                track.SongName,
                                updatedSongName,
                                StringComparison.Ordinal);
                            if (!markerChanged && !songNameChanged)
                            {
                                cacheChanged |= db.SetSongMarkersForFileName(
                                    fileName,
                                    markerCacheValue.Length > 0
                                        ? new[] { markerCacheValue }
                                        : Array.Empty<string>());
                                TrackProcessed();
                                continue;
                            }

                            if (songNameChanged)
                            {
                                cmdUpdateSongName.Bind("@song_name", updatedSongName);
                                cmdUpdateSongName.Bind("@id", track.Id);
                                numUpdated += cmdUpdateSongName.ExecuteNonQuery();
                            }

                            cacheChanged |= db.SetSongMarkersForFileName(
                                fileName,
                                markerCacheValue.Length > 0
                                    ? new[] { markerCacheValue }
                                    : Array.Empty<string>());
                            TrackProcessed();
                        }

                        if (!SynthRidersProcessGuard.EnsureNotRunning(logger, "commit SynthDB song-marker updates"))
                        {
                            throw new InvalidOperationException("SynthRiders started during the song-marker update.");
                        }

                        cancellationToken.ThrowIfCancellationRequested();
                    });

                    if (reportUnknownSongNames && unknownSongNames.Count > 0)
                    {
                        logger.DebugLog(
                            $"Song names not validated against the API cache: " +
                            $"{Pluralize.Count(unknownSongNames.Count, "track")}");
                        foreach ((string unknownFile, string? currentSongName) in unknownSongNames)
                        {
                            logger.DebugLog(
                                $"  {unknownFile}: '{currentSongName ?? ""}'");
                        }
                    }
                    if (numDeleted > 0)
                    {
                        logger.DebugLog(
                            $"Deleted {Pluralize.Count(numDeleted, "SynthDB track")} whose files are no longer present.");
                    }
                    string markerSummary =
                        $"SynthDB song-marker update complete: {processedTracks}/{totalTracks} tracks | " +
                        $"Updated {numUpdated} | Deleted {numDeleted}";
                    if (reportProgress)
                    {
                        markerProgress.Complete(markerSummary);
                    }
                }
                catch (OperationCanceledException)
                {
                    logger.DebugLog("SynthDB song-marker update cancelled.");
                }
                catch (Exception e)
                {
                    logger.ErrorLog($"Failed to update SynthDB song markers: {e.Message}");
                }
                finally
                {
                    markerProgress.Close();
                }
            }

            if (!suppressDatabaseSave && cacheChanged && !await db.Save())
            {
                logger.ErrorLog("Failed to save API map status cache");
            }
        }

        private SynthDbTrackWriteResult InsertDownloadedTracks(
            SQLiteConnection conn,
            IReadOnlyCollection<string> paths,
            IReadOnlyDictionary<int, List<MapItem>> mapsById,
            IReadOnlyDictionary<string, MapItem> apiMapsByHash,
            IReadOnlyDictionary<string, MapItem> apiMapsByFileName)
        {
            int inserted = 0;
            int updated = 0;
            foreach (string path in paths)
            {
                string fileName = Path.GetFileName(path);
                int existingRows = conn.ExecuteScalar<int>(
                    "SELECT COUNT(*) FROM TracksCache WHERE file_name = ? COLLATE NOCASE",
                    fileName);
                MapMetadata? localMap = db.GetFromPath(path);
                SynthArchiveInfo archiveInfo = SynthArchiveReader.Read(path);
                int mapId = localMap?.id is > 0
                    ? localMap.id
                    : archiveInfo.SynthriderzMetadata?.Id is > 0
                        ? archiveInfo.SynthriderzMetadata.Id
                        : GetMapIdFromFileName(fileName);
                string hash = localMap?.hash ?? archiveInfo.SynthriderzMetadata?.Hash ?? "";
                MapItem? apiMap = null;
                if (!string.IsNullOrWhiteSpace(hash))
                {
                    apiMapsByHash.TryGetValue(hash, out apiMap);
                }
                if (apiMap == null && mapId > 0 && mapsById.TryGetValue(mapId, out var mapsForId))
                {
                    apiMap = mapsForId.FirstOrDefault();
                }
                if (apiMap == null)
                {
                    apiMapsByFileName.TryGetValue(fileName, out apiMap);
                }

                bool isDraft = IsDraftMapFileName(fileName) || localMap?.IsDraft == true;
                bool hasApiStatus = apiMap != null || localMap?.HasApiStatus == true;
                bool isPublished = apiMap?.published ?? localMap?.Published ?? true;
                SongMarkerStatus status = isDraft
                    ? SongMarkerStatus.Draft
                    : hasApiStatus && !isPublished
                        ? SongMarkerStatus.Unpublished
                        : SongMarkerStatus.Published;
                MapVersionResolution version = MapVersionResolver.Resolve(
                    apiMap?.version,
                    fileName,
                    isCurrentApiFile: true);
                bool needsVersion = localMap?.VersionNumber > 1 ||
                    MapVersionHelper.HasVersionSuffix(fileName) ||
                    (isDraft && DraftFilenameVersionRegex.IsMatch(fileName));
                int? markerVersion = status is SongMarkerStatus.Draft or SongMarkerStatus.Unpublished or SongMarkerStatus.Removed &&
                    needsVersion
                        ? version.EffectiveVersion ?? MapVersionHelper.GetVersionNumber(fileName)
                        : null;
                bool automapper = apiMap?.automapper == true || localMap?.Automapper == true;
                bool beatSaberConvert = apiMap?.beat_saber_convert == true || localMap?.BeatSaberConvert == true;
                string marker = new SongMarker(
                    status,
                    mapId,
                    markerVersion,
                    automapper,
                    beatSaberConvert).Format();
                string? title = IsUsableSongName(apiMap?.title)
                    ? apiMap!.title!.Trim()
                    : IsUsableSongName(archiveInfo.BeatmapMetadata?.Name)
                        ? archiveInfo.BeatmapMetadata!.Name!.Trim()
                        : GetSongNameFromFileName(fileName);
                title ??= Path.GetFileNameWithoutExtension(fileName);
                string songName = marker.Length > 0
                    ? SongMarker.AppendToTitle(title, marker)
                    : title;
                DateTime timestamp = localMap?.Timestamp?.DesiredTimestampUtc ?? File.GetLastWriteTimeUtc(path);
                long dateCreated = (long)(timestamp - DateTime.UnixEpoch).TotalSeconds;
                object? bpm = ParseSynthDbNumber(apiMap?.bpm ?? archiveInfo.BeatmapMetadata?.Bpm);
                object? duration = ParseSynthDbNumber(
                    apiMap?.duration ?? archiveInfo.BeatmapMetadata?.Duration);
                if (existingRows > 0)
                {
                    updated += conn.Execute(
                        "UPDATE TracksCache SET song_name = ?, author = ?, beatmapper = ?, bpm = ?, " +
                        "leaderboard_hash = ?, duration = ?, date_created = ? " +
                        "WHERE file_name = ? COLLATE NOCASE",
                        songName,
                        apiMap?.artist ?? archiveInfo.BeatmapMetadata?.Artist ?? "",
                        apiMap?.mapper ?? archiveInfo.BeatmapMetadata?.Mapper ?? "",
                        bpm,
                        hash,
                        duration,
                        dateCreated,
                        fileName) > 0
                        ? 1
                        : 0;
                }
                else
                {
                    conn.Execute(
                        "INSERT INTO TracksCache (file_name, song_name, author, beatmapper, bpm, leaderboard_hash, duration, date_created) " +
                        "VALUES (?, ?, ?, ?, ?, ?, ?, ?)",
                        fileName,
                        songName,
                        apiMap?.artist ?? archiveInfo.BeatmapMetadata?.Artist ?? "",
                        apiMap?.mapper ?? archiveInfo.BeatmapMetadata?.Mapper ?? "",
                        bpm,
                        hash,
                        duration,
                        dateCreated);
                    inserted++;
                }

                db.SetSongMarkersForFileName(
                    fileName,
                    marker.Length > 0 ? new[] { marker.Trim() } : Array.Empty<string>());
            }

            return new SynthDbTrackWriteResult(inserted, updated);
        }

        private readonly record struct SynthDbTrackWriteResult(int Inserted, int Updated);

        private int UpdateSynthDbTrackTimestamps(
            SQLiteConnection conn,
            IReadOnlyCollection<string> paths)
        {
            int updated = 0;
            var cmdUpdateByHash = conn.CreateCommand(
                "UPDATE TracksCache SET date_created = @date_created WHERE leaderboard_hash = @leaderboard_hash " +
                "AND (date_created IS NULL OR date_created <> @date_created)");
            var cmdUpdateByFileName = conn.CreateCommand(
                "UPDATE TracksCache SET date_created = @date_created WHERE file_name = @file_name " +
                "AND (date_created IS NULL OR date_created <> @date_created)");
            foreach (string path in paths)
            {
                MapMetadata? localMap = db.GetFromPath(path);
                DateTime? timestamp = localMap?.Timestamp?.DesiredTimestampUtc ??
                    (File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null);
                if (!timestamp.HasValue || timestamp.Value <= DateTime.UnixEpoch)
                {
                    continue;
                }

                int unixSeconds = (int)(timestamp.Value - DateTime.UnixEpoch).TotalSeconds;
                int changed = 0;
                if (!string.IsNullOrWhiteSpace(localMap?.hash))
                {
                    cmdUpdateByHash.Bind("@date_created", unixSeconds);
                    cmdUpdateByHash.Bind("@leaderboard_hash", localMap!.hash);
                    changed = cmdUpdateByHash.ExecuteNonQuery();
                }
                if (changed == 0)
                {
                    cmdUpdateByFileName.Bind("@date_created", unixSeconds);
                    cmdUpdateByFileName.Bind("@file_name", Path.GetFileName(path));
                    changed = cmdUpdateByFileName.ExecuteNonQuery();
                }
                updated += changed;
            }

            return updated;
        }

        private static double? ParseSynthDbNumber(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            if (double.TryParse(
                    value,
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out double parsed))
            {
                return parsed;
            }

            return TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out TimeSpan duration)
                ? duration.TotalSeconds
                : null;
        }

        private Dictionary<string, string> GetLocalMapFilePathsByName(out bool complete)
        {
            complete = Directory.Exists(FileUtils.CustomSongsPath);
            var pathsByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string directory in new[] { FileUtils.CustomSongsPath })
            {
                if (!Directory.Exists(directory))
                {
                    continue;
                }

                try
                {
                    foreach (string path in Directory.GetFiles(directory, "*.synth"))
                    {
                        string fileName = Path.GetFileName(path);
                        if (!pathsByName.ContainsKey(fileName))
                        {
                            pathsByName[fileName] = path;
                        }
                    }
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    complete = false;
                    logger.ErrorLog($"Failed to enumerate map files in '{directory}': {e.Message}");
                }
            }

            return pathsByName;
        }

        private LocalSongFileMetadata? ReadLocalSongFileMetadata(
            string filePath,
            string? password)
        {
            if (!File.Exists(filePath))
            {
                return null;
            }

            try
            {
                SynthArchiveInfo archive = SynthArchiveReader.Read(
                    filePath,
                    password,
                    contentFilter: SynthArchiveReader.IsMetadataEntry);
                int id = archive.SynthriderzMetadata?.Id ?? -1;
                string? hash = archive.SynthriderzMetadata?.Hash;
                string? songName = archive.BeatmapMetadata?.Name;

                return new LocalSongFileMetadata
                {
                    Hash = hash,
                    Id = id,
                    SongName = IsUsableSongName(songName) ? songName!.Trim() : null,
                    IsUnpublished = string.Equals(
                        Path.GetFileName(Path.GetDirectoryName(filePath)),
                        "UNPUBLISHED",
                        StringComparison.OrdinalIgnoreCase)
                };
            }
            catch (Exception e) when (
                e is IOException ||
                e is UnauthorizedAccessException ||
                e is InvalidDataException ||
                e is JsonException)
            {
                if (_logVerbose)
                {
                    logger.DebugLog($"Unable to read song metadata from '{Path.GetFileName(filePath)}': {e.Message}");
                }
                return null;
            }
        }

        private static bool IsUsableSongName(string? songName) =>
            !string.IsNullOrWhiteSpace(songName) &&
            songName.Any(char.IsLetterOrDigit);

        private static string? StripSongMarkers(string? songName, int fallbackMapId = 0)
        {
            if (string.IsNullOrWhiteSpace(songName))
            {
                return null;
            }

            string stripped = SongMarker.Strip(songName, fallbackMapId);
            return IsUsableSongName(stripped) ? stripped : null;
        }

        private static bool ApiMetadataMatchesFile(
            string? apiHash,
            string? apiFileName,
            string? trackHash,
            string? metadataHash,
            string fileName)
        {
            if (!string.IsNullOrWhiteSpace(apiHash) &&
                (string.Equals(apiHash, trackHash, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(apiHash, metadataHash, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            return !string.IsNullOrWhiteSpace(apiFileName) &&
                string.Equals(
                    Path.GetFileName(apiFileName),
                    fileName,
                    StringComparison.OrdinalIgnoreCase);
        }

        private static int GetMapIdFromFileName(string fileName)
        {
            var match = MapIdFromFileNameRegex.Match(Path.GetFileName(fileName));
            return match.Success && int.TryParse(match.Groups["id"].Value, out int id) ? id : -1;
        }

        internal static string? GetSongNameFromFileName(string fileName)
        {
            string stem = Path.GetFileNameWithoutExtension(fileName);
            Match match = Regex.Match(
                stem,
                @"^(?:DRAFT-)?(?:\d+|XXXX)(?:-v\d+)?-(?<name>.+)$",
                RegexOptions.IgnoreCase);
            string candidate = match.Success ? match.Groups["name"].Value : stem;
            candidate = Regex.Replace(candidate, @"[-_]+", " ").Trim();
            return IsUsableSongName(candidate) ? candidate : null;
        }

        private bool IsRemovedFromSite(MapMetadata? map) =>
            map != null && IsRemovedFromSite(map.id);

        private bool IsRemovedFromSite(int? mapId) =>
            mapId is > 0 &&
            (db.IsContentRemoved(ContentType.Map, mapId.Value) ||
             db.IsApiMapConfirmedMissing(mapId.Value));

        private static bool IsArchivedOrDraft(MapMetadata map) =>
            !string.Equals(
                MapVersionHelper.GetArchiveFolder(map.FilePath),
                ArchiveFolders.Active,
                StringComparison.OrdinalIgnoreCase) ||
            map.IsDraft ||
            IsDraftMapFileName(Path.GetFileName(map.FilePath));

        private static bool IsDraftMapFileName(string fileName) =>
            fileName.StartsWith("DRAFT-", StringComparison.OrdinalIgnoreCase);
    }
}
