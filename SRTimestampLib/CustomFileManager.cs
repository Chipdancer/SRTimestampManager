using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SQLite;
using SRTimestampLib.Models;

// Avoid annoying warnings in Unity
#nullable enable

namespace SRTimestampLib
{
    public class CustomFileManager
    {
        // Metadata is a small JSON object; reject zip entries that would expand into an
        // unbounded allocation before any parsing happens.
        private const long MaxMetadataEntryBytes = 1 * 1024 * 1024;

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
        private static readonly Regex SongMarkerRegex = new(
            @"\s*\((?:DRAFT|REMOVED|UNPUBLISHED|AUTOMAPPER|BEAT SABER CONVERT)\b[^)]*\)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public bool _logVerbose = false;

        public ISRLogHandler logger;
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

        public CustomFileManager(ISRLogHandler logger)
        {
            this.logger = logger;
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
                db.RecordVoteObservation(map, ContentType.Map, DateTime.UtcNow);
            }
        }

        public List<MapItem> GetCachedApiMapMetadata() =>
            _apiMapMetadata.Values.OrderBy(map => map.id).ToList();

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
        public async Task<bool> AddLocalMap(string mapPath, MapItem? mapFromZ)
        {
            var metadata = await ParseLocalMap(mapPath, logger, mapFromZ);
            if (metadata == null)
            {
                logger.ErrorLog("Failed to parse map " + Path.GetFileNameWithoutExtension(mapPath));
                return false;
            }

            _newlyAddedMapPaths.TryAdd(Path.GetFullPath(metadata.FilePath), 0);
            return db.TryAddMap(metadata, logger);
        }

        public string[] GetNewlyAddedMapPaths() => _newlyAddedMapPaths.Keys.ToArray();

        public string[] GetCustomMapPaths() => GetSynthriderzMapFiles(FileUtils.CustomSongsPath);

        /// Returns list of all maps downloaded from synthriderz.com located in the given directory.
        /// If none found or error occurs, returns empty array
        public string[] GetSynthriderzMapFiles(string rootDirectory)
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
                    return Directory.GetFiles(rootDirectory, $"*{MAP_EXTENSION}");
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

        /// Returns a new list with all maps in the source list that aren't contained in the user's custom song directory already
        public List<MapItem> FilterOutExistingMaps(List<MapItem> maps)
        {
            logger.DebugLog($"{db.GetNumberOfMaps()} local maps found");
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
                    : new List<MapZMetadata>();
                bool hasFilenameMismatch = existingMaps.Any(existingMap =>
                    !string.Equals(
                        Path.GetFileName(existingMap.FilePath),
                        mapItem.filename,
                        StringComparison.OrdinalIgnoreCase));

                if (matchingHashMap == null || hasFilenameMismatch)
                {
                    string? expectedFileName = string.IsNullOrWhiteSpace(mapItem.filename)
                        ? null
                        : Path.GetFileName(mapItem.filename);
                    string? expectedFilePath = expectedFileName == null
                        ? null
                        : Path.GetFullPath(Path.Combine(FileUtils.CustomSongsPath, expectedFileName));
                    bool expectedFileExists = expectedFilePath != null && File.Exists(expectedFilePath);
                    var expectedPathMap = expectedFilePath == null ? null : db.GetFromPath(expectedFilePath);
                    string reasons = string.Join(
                        "; ",
                        new[]
                        {
                            matchingHashMap == null ? "API hash is not in the local hash index" : null,
                            hasFilenameMismatch ? "an installed version has a different filename" : null
                        }.Where(reason => reason != null));
                    string installedVersions = existingMaps.Count == 0
                        ? "none"
                        : string.Join(", ", existingMaps.Select(existingMap =>
                            $"'{Path.GetFileName(existingMap.FilePath)}' hash='{existingMap.hash}'"));

                    logger.DebugLog(
                        $"Download candidate ID {mapItem.id} '{mapItem.title}': {reasons}. " +
                        $"API filename='{mapItem.filename}', API hash='{mapItem.hash}'. " +
                        $"Installed versions for ID: {installedVersions}. " +
                        $"Matching API hash file: {(matchingHashMap == null ? "none" : Path.GetFileName(matchingHashMap.FilePath))}. " +
                        $"API-named file exists on disk: {expectedFileExists}. " +
                        $"Local DB record at API path: {(expectedPathMap == null ? "none" : $"ID {expectedPathMap.id}, hash='{expectedPathMap.hash}'")}");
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
            int totalFiles = 0;
            int scannedCount = 0;
            bool scanCancelled = false;
            var progressLogger = logger as ISRProgressLogHandler;
            bool useLiveProgress = progressLogger != null && !Console.IsOutputRedirected;

            // Make sure local db state is up to date
            await db.Load();

            try
            {
                var mapsDir = FileUtils.CustomSongsPath;
                if (!Directory.Exists(mapsDir))
                {
                    logger.ErrorLog($"Custom maps directory doesn't exist at {mapsDir}! Creating...");
                    Directory.CreateDirectory(mapsDir);
                }

                var files = Directory.GetFiles(mapsDir, $"*{MAP_EXTENSION}");
                logger.DebugLog($"Updating database with map files ({files.Length} found on disk, {db.GetNumberOfMaps()} in db)...");
                // This will implicitly remove any entries that are only present in the db
                totalFiles = files.Length;
                var progressTimer = Stopwatch.StartNew();

                void ReportScanProgress(bool force = false)
                {
                    if (!force && progressTimer.Elapsed < TimeSpan.FromSeconds(1) && scannedCount % 100 != 0)
                    {
                        return;
                    }

                    string status = $"Scanned {scannedCount}/{totalFiles} | Indexed {count}";
                    if (useLiveProgress && progressLogger != null)
                    {
                        progressLogger.ProgressLog("Scanning installed beatmaps...", 0);
                        progressLogger.ProgressLog(status, 1);
                    }
                    else
                    {
                        logger.DebugLog(status);
                    }
                    progressTimer.Restart();
                }

                ReportScanProgress(force: true);
                foreach (var filePath in files)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        scanCancelled = true;
                        if (useLiveProgress && progressLogger != null)
                        {
                            progressLogger.ProgressLog(
                                $"Scan cancelled after {scannedCount}/{totalFiles} files",
                                1);
                        }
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
                    }
                    else
                    {
                        // DB doesn't have this version; parse and add
                        var metadata = await ParseLocalMap(filePath, logger);
                        if (metadata == null)
                        {
                            if (_logVerbose)
                            {
                                logger.DebugLog($"Skipping non-Synthriderz map {Path.GetFileName(filePath)}");
                            }
                            ReportScanProgress();
                            continue;
                        }

                        localHashes.Add(metadata.hash);
                        _ = db.TryAddMap(metadata, logger);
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
                            logger.DebugLog($"Processed {count}/{totalFiles}...");
                        }

                        // Save partial progress; ignore errors
                        await db.Save();
                    }
                }
                if (useLiveProgress && progressLogger != null)
                {
                    progressLogger.ProgressLog(
                        $"Installed beatmap scan complete: {scannedCount}/{totalFiles} files | Indexed {count}",
                        0);
                    progressLogger.ProgressLog("", 1);
                }
                else
                {
                    ReportScanProgress(force: true);
                }
                logger.DebugLog($"{totalFiles} local files processed");
            }
            catch (System.Exception e)
            {
                logger.ErrorLog($"Failed to get local maps: {e.Message}");
                return;
            }
            finally
            {
                if (useLiveProgress && progressLogger != null)
                {
                    if (scanCancelled)
                    {
                        progressLogger.ProgressLog(
                            $"Installed beatmap scan cancelled: {scannedCount}/{totalFiles} files | Indexed {count}",
                            0);
                    }
                    progressLogger.CompleteProgressLog();
                }
            }

            // Successfully loaded maps
            // Remove all db entries that are no longer on the local file system
            logger.DebugLog("Removing database entries that aren't on the local file system...");
            db.RemoveMissingHashes(localHashes);

            // Save to db for next run
            if (!await db.Save(true))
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
        /// <param name="mapFromZ"></param>
        /// <returns></returns>
        public static async Task<MapZMetadata?> ParseLocalMap(string filePath, ISRLogHandler logger, MapItem? mapFromZ = null)
        {
            // logger.DebugLog($"Parsing map at {filePath}");
            var metadataFileName = "synthriderz.meta.json";

            // Save original time, so if we modify it during reading we can still keep the original file time.
            bool hasOriginalTime = FileUtils.TryGetDateModifiedUtc(filePath, logger, out var originalDateModifiedUtc);

            try
            {
                string? metadataJson = null;
                MapZMetadata? metadata = null;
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
                        metadata = JsonConvert.DeserializeObject<MapZMetadata>(metadataJson);
                        break;
                    }
                }

                if (metadataJson != null && metadata != null)
                {
                    if (mapFromZ != null &&
                        mapFromZ.id > 0 &&
                        !string.IsNullOrWhiteSpace(mapFromZ.hash) &&
                        (metadata.id != mapFromZ.id ||
                         !string.Equals(metadata.hash, mapFromZ.hash, StringComparison.OrdinalIgnoreCase)))
                    {
                        await UpdateMapMetadata(filePath, metadataFileName, metadataJson, mapFromZ);
                        logger.DebugLog(
                            $"Updating stale map metadata for {Path.GetFileName(filePath)} to ID {mapFromZ.id} and API hash.");
                        metadata.id = mapFromZ.id;
                        metadata.hash = mapFromZ.hash;
                    }

                    metadata.FilePath = filePath;
                    return metadata;
                }

                var fileName = Path.GetFileName(filePath);
                if (mapFromZ == null)
                {
                    return null;
                }

                logger.DebugLog($"Missing {metadataFileName} in map {fileName}");
                if (mapFromZ.hash == null || mapFromZ.id <= 0)
                {
                    logger.ErrorLog($"Missing {metadataFileName}!");
                    return null;
                }

                // We have information from Z to add this in ourselves
                logger.ErrorLog($"Creating missing {metadataFileName} for {fileName}");
                await CreateMapMetadata(filePath, metadataFileName, mapFromZ);
                return new MapZMetadata(mapFromZ.id, mapFromZ.hash, filePath);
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
            MapItem mapFromZ)
        {
            JObject updatedMetadata = JObject.Parse(metadataJson);
            updatedMetadata["id"] = mapFromZ.id;
            updatedMetadata["hash"] = mapFromZ.hash;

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

        private static async Task CreateMapMetadata(
            string filePath,
            string metadataFileName,
            MapItem mapFromZ)
        {
            JObject zMetadata = new JObject(
                new JProperty("id", mapFromZ.id),
                new JProperty("hash", mapFromZ.hash)
            );

            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Update);
            var newEntry = archive.CreateEntry(metadataFileName);
            using var writer = new StreamWriter(newEntry.Open());
            await writer.WriteAsync(zMetadata.ToString(Formatting.None));
        }

        /// <summary>
        /// Loads the local hash => timestamp mappings from local file.
        /// Returns a non-null mapping w/ no pairs on failure.
        /// </summary>
        /// <returns></returns>
        public async Task<LocalMapTimestampMappings> GetLocalTimestampMappings()
        {
            var mappings = new LocalMapTimestampMappings();

#if UNITY_2021_3_OR_NEWER
            var localTimestampMapping = await Unity.Template.VR.AddressableUtil.LoadAndParseText<List<MapItem>>("sr_timestamp_mapping");
            if (localTimestampMapping == null || localTimestampMapping.Count == 0)
            {
                logger.ErrorLog("Failed to read mappings from file!");
                return mappings;
            }

            foreach (var mapping in localTimestampMapping)
            {
                mappings.Add(mapping);
            }
#else
            var localTimestampMapFile = FileUtils.MappingFilePath;
            if (!File.Exists(localTimestampMapFile))
            {
                logger.ErrorLog("No mapping file found!");
                return mappings;
            }

            JArray localTimestampMapping;
            try
            {
                localTimestampMapping = JArray.Parse(File.ReadAllText(localTimestampMapFile));
            }
            catch (JsonException e)
            {
                logger.ErrorLog($"Failed to read mappings from file: {e.Message}");
                return mappings;
            }

            if (localTimestampMapping.Count == 0)
            {
                logger.ErrorLog("Failed to read mappings from file!");
                return mappings;
            }

            foreach (var entry in localTimestampMapping.OfType<JObject>())
            {
                string? hash = entry.Value<string>("hash");
                if (string.IsNullOrEmpty(hash))
                {
                    continue;
                }

                string? filename = entry.Value<string>("filename");
                DateTime? dateModifiedUtc = null;
                string? publishedAt = entry.Value<string>("published_at");
                if (!string.IsNullOrWhiteSpace(publishedAt))
                {
                    dateModifiedUtc = new MapItem { published_at = publishedAt }.GetPublishedAtUtc();
                }

                if (!dateModifiedUtc.HasValue &&
                    long.TryParse(entry["modified_time"]?.ToString(), out long modifiedTime) &&
                    modifiedTime > 0 &&
                    modifiedTime <= DateTimeOffset.MaxValue.ToUnixTimeSeconds())
                {
                    dateModifiedUtc = DateTime.UnixEpoch.AddSeconds(modifiedTime);
                }

                if (!dateModifiedUtc.HasValue)
                {
                    continue;
                }

                mappings.Add(new MapItem
                {
                    hash = hash,
                    filename = filename,
                    published_at = dateModifiedUtc.Value.ToString("O"),
                });
            }
#endif

            await Task.CompletedTask;
            return mappings;
        }

        /// <summary>
        /// Applies the given timestamp corrections to all found local files.
        /// </summary>
        /// <param name="mappings"></param>
        public async Task ApplyLocalMappings(
            LocalMapTimestampMappings mappings,
            CancellationToken cancellationToken = default)
        {
            int numProcessed = 0;
            int numUpdated = 0;
            int numArchiveFallbacks = 0;
            int totalMappings = mappings.MapTimestamps.Count;
            var mappedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var progressLogger = logger as ISRProgressLogHandler;
            bool useLiveProgress = progressLogger != null && !Console.IsOutputRedirected;
            var progressTimer = Stopwatch.StartNew();

            void ReportProgress(bool force = false)
            {
                if (!force && progressTimer.Elapsed < TimeSpan.FromSeconds(1) && numProcessed % 100 != 0)
                {
                    return;
                }

                string status = $"Applied {numProcessed}/{totalMappings} timestamp mappings | Updated {numUpdated}";
                if (useLiveProgress && progressLogger != null)
                {
                    progressLogger.ProgressLog("Applying local timestamp mappings...", 0);
                    progressLogger.ProgressLog(status, 1);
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
                foreach (var mapping in mappings.MapTimestamps)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        logger.DebugLog("Timestamp mapping application cancelled.");
                        return;
                    }

                    numProcessed++;
                    if (string.IsNullOrEmpty(mapping.hash))
                    {
                        ReportProgress();
                        continue;
                    }

                    // If we have a local file for this mapping, apply the fix
                    var localMap = db.GetFromHash(mapping.hash);
                    if (localMap == null && !string.IsNullOrEmpty(mapping.filename))
                    {
                        string mappedPath = Path.GetFullPath(
                            Path.Combine(FileUtils.CustomSongsPath, Path.GetFileName(mapping.filename)));
                        localMap = db.GetFromPath(mappedPath);
                    }

                    if (localMap != null)
                    {
                        bool hasDateModified = mappings.TryGetDateModified(localMap.hash, out var dateModifiedUtc);
                        if (!hasDateModified)
                        {
                            hasDateModified = mappings.TryGetPublishedAtForFilename(
                                Path.GetFileName(localMap.FilePath),
                                out dateModifiedUtc);
                        }

                        if (!hasDateModified)
                        {
                            logger.ErrorLog($"Couldn't get date modified for {localMap.hash}");
                            ReportProgress();
                            continue;
                        }

                        if (!string.IsNullOrEmpty(localMap.FilePath))
                        {
                            mappedPaths.Add(Path.GetFullPath(localMap.FilePath));
                        }

                        if (!FileUtils.TrySetDateModifiedUtcIfDifferent(
                                localMap.FilePath,
                                dateModifiedUtc,
                                logger,
                                out bool mappingChanged))
                        {
                            logger.ErrorLog($"Failed to update date modified for {localMap.FilePath} to {dateModifiedUtc} ({localMap.hash})");
                        }
                        else if (mappingChanged)
                        {
                            numUpdated++;
                        }
                    }

                    if (numProcessed % 20 == 0)
                    {
                        await Task.Yield();
                    }
                    ReportProgress();
                }

                // Draft and unpublished maps often have no mapping entry, and may not be
                // indexed. Fall back to the newest timestamp inside each .synth archive.
                foreach (string mapPath in GetCustomMapPaths())
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        logger.DebugLog("Timestamp mapping archive fallback cancelled.");
                        return;
                    }

                    if (mappedPaths.Contains(Path.GetFullPath(mapPath)))
                    {
                        continue;
                    }

                    DateTime? archiveTimestampUtc = GetLatestArchiveFileTimestampUtc(mapPath);
                    if (!archiveTimestampUtc.HasValue)
                    {
                        continue;
                    }

                    if (FileUtils.TrySetDateModifiedUtcIfDifferent(
                            mapPath,
                            archiveTimestampUtc.Value,
                            logger,
                            out bool archiveChanged) &&
                        archiveChanged)
                    {
                        numUpdated++;
                        numArchiveFallbacks++;
                    }
                }

                ReportProgress(force: true);
                if (useLiveProgress && progressLogger != null)
                {
                    progressLogger.ProgressLog(
                        $"Finished applying local timestamp mappings: updated {numUpdated} " +
                        $"({numArchiveFallbacks} from archives)",
                        0);
                }
                logger.DebugLog(
                    $"Finished applying local timestamp mappings: updated {numUpdated} " +
                    $"({numArchiveFallbacks} from archives)");
            }
            finally
            {
                if (useLiveProgress && progressLogger != null)
                {
                    progressLogger.CompleteProgressLog();
                }
            }
        }

        /// <summary>
        /// Use the local song info to generate a fake, but ordered, timestamp based on the song's id.
        /// Ending timestamp is Jan 2, 2019 (before any maps were uploaded) + id minutes
        /// Note - this was meant to be a workaround for not having Z times for a while. This is no longer needed, but left for posterity
        /// </summary>
        public void ApplyTimestampsFromIds(CancellationToken cancellationToken = default)
        {
            var localMaps = db.GetLocalMapsCopy();
            int processed = 0;
            int updated = 0;
            int total = localMaps.Count;
            var progressLogger = logger as ISRProgressLogHandler;
            bool useLiveProgress = progressLogger != null && !Console.IsOutputRedirected;
            var progressTimer = Stopwatch.StartNew();

            void ReportProgress(bool force = false)
            {
                if (!force && progressTimer.Elapsed < TimeSpan.FromSeconds(1) && processed % 100 != 0)
                {
                    return;
                }

                string status = $"Processed {processed}/{total} beatmaps | Updated {updated}";
                if (useLiveProgress && progressLogger != null)
                {
                    progressLogger.ProgressLog("Applying fake timestamps from beatmap IDs...", 0);
                    progressLogger.ProgressLog(status, 1);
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
                // Use Jan 2, 2019 so that time offsets at most go to Jan 1 and not a diff year,
                // and so Windows actually shows the timestamp since it's sane/recent
                var startTime = new DateTime(2019, 1, 2);

                foreach (var map in localMaps)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        logger.DebugLog("Fake timestamp update cancelled.");
                        return;
                    }

                    processed++;
                    var fileName = Path.GetFileNameWithoutExtension(map.FilePath);

                    // Skip drafts
                    if (fileName.StartsWith("DRAFT"))
                    {
                        ReportProgress();
                        continue;
                    }

                    var fakeTimestamp = startTime + TimeSpan.FromMinutes(map.id);
                    logger.DebugLog($"Song {fileName}, id {map.id}, fake time {fakeTimestamp}");
                    if (FileUtils.TrySetDateModifiedUtcIfDifferent(
                            map.FilePath,
                            fakeTimestamp,
                            logger,
                            out bool changed) &&
                        changed)
                    {
                        updated++;
                    }
                    ReportProgress();
                }

                ReportProgress(force: true);
                if (useLiveProgress && progressLogger != null)
                {
                    progressLogger.ProgressLog($"Finished fake timestamp updates: {updated} beatmaps", 0);
                }
            }
            finally
            {
                if (useLiveProgress && progressLogger != null)
                {
                    progressLogger.CompleteProgressLog();
                }
            }
        }

        /// <summary>
        /// Since the Z site is currently down, use this method to generate a local file that can be used initially to fix map timestamps.
        /// </summary>
        public void RefreshLocalMapTimestampMapping()
        {
            var mapTimestamps = GetLocalMapTimestamps();
            if (mapTimestamps.Count == 0)
            {
                logger.ErrorLog("No map timestamps found!");
                return;
            }

            var mappingFilePath = FileUtils.MappingFilePath;
            try
            {
                File.WriteAllText(mappingFilePath, JsonConvert.SerializeObject(mapTimestamps, Formatting.Indented));
                logger.DebugLog($"Updated mapping file at {mappingFilePath}");
            }
            catch (Exception e)
            {
                logger.ErrorLog("Failed to write timestamp mapping: " + e.Message);
            }
        }

        /// <summary>
        /// Updates the SynthDB file with timestamp info for each of the given maps
        /// </summary>
        public async Task UpdateSynthDBTimestamps(
            IEnumerable<MapItem>? apiMaps = null,
            bool useArchiveFallback = false,
            IEnumerable<string>? filePathsToUpdate = null,
            CancellationToken cancellationToken = default)
        {
            if (DryRun)
            {
                logger.DebugLog("Dry run: skipping SynthDB timestamp updates");
                return;
            }

            if (!SynthRidersProcessGuard.EnsureNotRunning(logger, "update SynthDB timestamps"))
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

            var apiTimestampsByHash = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            var apiTimestampsByFileName = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            if (apiMaps != null)
            {
                foreach (var apiMap in apiMaps)
                {
                    var apiTimestampUtc = apiMap.GetBestAvailableTimestampUtc();
                    if (apiTimestampUtc == null)
                    {
                        continue;
                    }

                    var timestamp = apiTimestampUtc.Value;
                    if (!string.IsNullOrEmpty(apiMap.hash))
                    {
                        if (!apiTimestampsByHash.TryGetValue(apiMap.hash, out var existingHashTimestamp) ||
                            timestamp > existingHashTimestamp)
                        {
                            apiTimestampsByHash[apiMap.hash] = timestamp;
                        }
                    }
                    if (!string.IsNullOrEmpty(apiMap.filename))
                    {
                        if (!apiTimestampsByFileName.TryGetValue(apiMap.filename, out var existingFileTimestamp) ||
                            timestamp > existingFileTimestamp)
                        {
                            apiTimestampsByFileName[apiMap.filename] = timestamp;
                        }
                    }
                }
            }

            var indexedPaths = new HashSet<string>(
                localMaps.Select(map => Path.GetFullPath(map.FilePath)),
                StringComparer.OrdinalIgnoreCase);
            var unindexedPaths = new List<string>();
            try
            {
                if (useArchiveFallback && requestedPaths != null)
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
                else if (useArchiveFallback && Directory.Exists(FileUtils.CustomSongsPath))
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
            int numFromArchiveCache = 0;
            bool archiveCacheChanged = false;
            bool timestampStateChanged = false;
            var progressLogger = logger as ISRProgressLogHandler;
            bool useLiveProgress = progressLogger != null && !Console.IsOutputRedirected;

            void ReportStatus()
            {
                string status =
                    $"Scanned {scannedCount}/{totalCount} | Updated {numProcessed} | API {numFromApi} | Archive {numFromArchives} | Cached {numFromArchiveCache} | Missing {missingCount}";
                if (useLiveProgress && progressLogger != null)
                {
                    progressLogger.ProgressLog("Updating SynthDB timestamps...", 0);
                    progressLogger.ProgressLog(status, 1);
                }
                else if (scannedCount == 0 || scannedCount % 500 == 0 || scannedCount == totalCount)
                {
                    logger.DebugLog(status);
                }
            }

            bool updateSucceeded = TryBackupSynthDb();
            if (updateSucceeded)
            {
                try
                {
                    using var conn = OpenSynthDbForWrite();
                    var cmdUpdateByHash = conn.CreateCommand(
                        @"UPDATE TracksCache SET date_created = @date_created WHERE leaderboard_hash = @leaderboard_hash AND (date_created IS NULL OR date_created <> @date_created)");
                    var cmdUpdateByFileName = conn.CreateCommand(
                        @"UPDATE TracksCache SET date_created = @date_created WHERE file_name = @file_name AND (date_created IS NULL OR date_created <> @date_created)");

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

                            DateTime? timestamp = null;
                            if (apiTimestampsByHash.TryGetValue(map.hash, out var apiTimestamp) ||
                                apiTimestampsByFileName.TryGetValue(Path.GetFileName(map.FilePath), out apiTimestamp))
                            {
                                timestamp = apiTimestamp;
                                numFromApi++;
                            }
                            else if (useArchiveFallback)
                            {
                                if (db.TryGetArchiveTimestampCache(
                                        map.FilePath,
                                        fileLength,
                                        lastWriteUtcTicks,
                                        out timestamp))
                                {
                                    numFromArchiveCache++;
                                    if (timestamp.HasValue)
                                    {
                                        numFromArchives++;
                                    }
                                }
                                else
                                {
                                    timestamp = GetLatestArchiveFileTimestampUtc(map.FilePath);
                                    if (File.Exists(map.FilePath) &&
                                        db.SetArchiveTimestampCache(
                                            map.FilePath,
                                            fileLength,
                                            lastWriteUtcTicks,
                                            timestamp))
                                    {
                                        archiveCacheChanged = true;
                                    }
                                    if (timestamp.HasValue)
                                    {
                                        numFromArchives++;
                                    }
                                }
                            }
                            else
                            {
                                timestamp = lastWriteUtc;
                            }

                            if (!timestamp.HasValue)
                            {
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
                                if (useArchiveFallback &&
                                    TryGetFileFingerprint(
                                        map.FilePath,
                                        out long updatedFileLength,
                                        out long updatedLastWriteUtcTicks,
                                        out _) &&
                                    db.SetArchiveTimestampCache(
                                        map.FilePath,
                                        updatedFileLength,
                                        updatedLastWriteUtcTicks,
                                        timestamp))
                                {
                                    archiveCacheChanged = true;
                                }
                            }

                            cmdUpdateByHash.Bind("@date_created", (int)(timestamp.Value - DateTime.UnixEpoch).TotalSeconds);
                            cmdUpdateByHash.Bind("@leaderboard_hash", map.hash);
                            numProcessed += cmdUpdateByHash.ExecuteNonQuery();

                            DateTime checkedAtUtc = DateTime.UtcNow;
                            DateTime? filesystemTimestampUtc =
                                FileUtils.TryGetDateModifiedUtc(
                                    map.FilePath,
                                    logger,
                                    out DateTime currentFilesystemTimestamp)
                                    ? currentFilesystemTimestamp
                                    : null;
                            bool filesystemMatches = filesystemTimestampUtc == timestamp.Value;
                            map.Timestamp = new TimestampState
                            {
                                DesiredTimestampUtc = timestamp.Value,
                                FilesystemTimestampUtc = filesystemTimestampUtc,
                                FilesystemTimestampSetAtUtc = fileTimestampApplied && filesystemMatches
                                    ? checkedAtUtc
                                    : map.Timestamp?.FilesystemTimestampSetAtUtc,
                                SynthDbTimestampUtc = timestamp.Value,
                                SynthDbTimestampAppliedAtUtc = checkedAtUtc,
                                LastTimestampCheckUtc = checkedAtUtc,
                                State = !canWriteFilesystem
                                    ? TimestampStates.SynthDbOnly
                                    : !fileTimestampApplied
                                        ? TimestampStates.Failed
                                        : filesystemMatches
                                            ? TimestampStates.Applied
                                            : TimestampStates.SynthDbOnly,
                            };
                            timestampStateChanged = true;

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

                            DateTime? timestamp = null;
                            if (apiTimestampsByFileName.TryGetValue(Path.GetFileName(filePath), out var apiTimestamp))
                            {
                                timestamp = apiTimestamp;
                                numFromApi++;
                            }
                            else
                            {
                                timestamp = GetLatestArchiveFileTimestampUtc(filePath);
                                if (timestamp.HasValue)
                                {
                                    numFromArchives++;
                                }
                            }

                            if (timestamp.HasValue)
                            {
                                if (File.GetLastWriteTimeUtc(filePath) != timestamp.Value)
                                {
                                    FileUtils.TrySetDateModifiedUtc(filePath, timestamp.Value, logger);
                                }

                                cmdUpdateByFileName.Bind("@date_created", (int)(timestamp.Value - DateTime.UnixEpoch).TotalSeconds);
                                cmdUpdateByFileName.Bind("@file_name", Path.GetFileName(filePath));
                                numProcessed += cmdUpdateByFileName.ExecuteNonQuery();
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
                finally
                {
                    if (useLiveProgress && progressLogger != null)
                    {
                        progressLogger.CompleteProgressLog();
                    }
                }
            }

            if ((staleMapsRemoved > 0 || archiveCacheChanged || timestampStateChanged) &&
                !await db.Save())
            {
                logger.ErrorLog("Failed to save local database after timestamp cache or missing-map updates");
            }

            logger.DebugLog(
                $"{(updateSucceeded ? "Finished" : "Stopped")} updating SynthDB timestamps: " +
                $"{numProcessed} updated, API timestamps {numFromApi}, archive timestamps {numFromArchives} " +
                $"({numFromArchiveCache} cached), missing {missingCount}");
        }

        private bool _synthDbBackupCreated;

        private bool TryBackupSynthDb()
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
                logger.ErrorLog($"Failed to back up SynthDB to '{backupPath}'; skipping SynthDB writes.");
                return false;
            }

            _synthDbBackupCreated = true;
            logger.DebugLog($"Backed up SynthDB to {backupPath}");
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

        private bool HandleMissingLocalMap(string filePath)
        {
            bool wasArchived = IsArchivedMap(filePath);
            bool removed = db.RemoveMapByPath(filePath);
            if (wasArchived)
            {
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
            foreach (string archiveName in new[] { "OLD_DRAFTS", "OLD_VERSIONS" })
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

        public async Task UpdateSynthDBMapSongNames(
            IEnumerable<MapItem>? apiMaps,
            bool updateAllMaps = false,
            IEnumerable<MapZMetadata>? unpublishedMaps = null,
            IEnumerable<int>? confirmedMissingApiMapIds = null,
            CancellationToken cancellationToken = default)
        {
            if (DryRun)
            {
                return;
            }

            if (!SynthRidersProcessGuard.EnsureNotRunning(logger, "update SynthDB song markers"))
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
            bool markerProgressStarted = false;
            var markerProgressLogger = logger as ISRProgressLogHandler;
            bool useLiveMarkerProgress = markerProgressLogger != null && !Console.IsOutputRedirected;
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
                if (useLiveMarkerProgress && markerProgressLogger != null)
                {
                    markerProgressLogger.ProgressLog("Updating SynthDB song markers...", 0);
                    markerProgressLogger.ProgressLog(status, 1);
                }
                else
                {
                    logger.DebugLog(status);
                }
                markerProgressStarted = true;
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

            if (TryBackupSynthDb())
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
                    foreach (var unpublishedMap in unpublishedMaps ?? Enumerable.Empty<MapZMetadata>())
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
                                    fileMetadata = ReadLocalSongFileMetadata(filePath);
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
                            bool markerAutomapper = cachedMarkers.Any(marker =>
                                marker.Contains("AUTOMAPPER", StringComparison.OrdinalIgnoreCase)) ||
                                SongMarkerRegex.Matches(track.SongName ?? "").Cast<Match>().Any(match =>
                                    match.Value.Contains("AUTOMAPPER", StringComparison.OrdinalIgnoreCase));
                            bool markerBeatSaberConvert = cachedMarkers.Any(marker =>
                                marker.Contains("BEAT SABER CONVERT", StringComparison.OrdinalIgnoreCase)) ||
                                SongMarkerRegex.Matches(track.SongName ?? "").Cast<Match>().Any(match =>
                                    match.Value.Contains("BEAT SABER CONVERT", StringComparison.OrdinalIgnoreCase));
                            bool isAutomapper = apiMap?.automapper == true ||
                                localMap?.Automapper == true ||
                                markerAutomapper;
                            bool isBeatSaberConvert =
                                apiMap?.beat_saber_convert == true ||
                                localMap?.BeatSaberConvert == true ||
                                markerBeatSaberConvert;

                            var markerTokens = new List<string>();
                            if (isRemoved)
                            {
                                markerTokens.Add("REMOVED");
                            }
                            if (isRemovedDraft)
                            {
                                markerTokens.Add("REMOVED");
                                markerTokens.Add("DRAFT");
                            }
                            if (isUnpublished)
                            {
                                markerTokens.Add("UNPUBLISHED");
                            }
                            if (isDraft && !isRemovedDraft)
                            {
                                markerTokens.Add("DRAFT");
                            }
                            if ((isRemoved || isRemovedDraft || isUnpublished || isDraft) &&
                                mapId > 0)
                            {
                                markerTokens.Add(mapId.ToString());
                            }
                            var draftVersion = isDraft ? DraftFilenameVersionRegex.Match(fileName) : Match.Empty;
                            if (draftVersion.Success && draftVersion.Groups["version"].Success)
                            {
                                markerTokens.Add($"v{draftVersion.Groups["version"].Value}");
                            }
                            if (isAutomapper)
                            {
                                markerTokens.Add("AUTOMAPPER");
                            }
                            if (isBeatSaberConvert)
                            {
                                markerTokens.Add("BEAT SABER CONVERT");
                            }

                            string marker = markerTokens.Count > 0
                                ? $"({string.Join(" ", markerTokens)})"
                                : "";
                            var existingMarkers = SongMarkerRegex.Matches(track.SongName ?? "")
                                .Cast<Match>()
                                .Select(match => Regex.Replace(match.Value.Trim(), @"\s+", " "))
                                .ToList();
                            bool markerChanged = marker.Length == 0
                                ? existingMarkers.Count > 0
                                : existingMarkers.Count != 1 ||
                                  !string.Equals(
                                      existingMarkers[0],
                                      marker,
                                      StringComparison.Ordinal);
                            if (!markerChanged)
                            {
                                cacheChanged |= db.SetSongMarkersForFileName(
                                    fileName,
                                    marker.Length > 0 ? new[] { marker } : Array.Empty<string>());
                                TrackProcessed();
                                continue;
                            }

                            string baseTitle = fileMetadata?.SongName ?? apiMap?.title ?? track.SongName ?? "";
                            baseTitle = SongMarkerRegex.Replace(baseTitle, " ");
                            baseTitle = Regex.Replace(baseTitle, @"\s+", " ").Trim();
                            if (string.IsNullOrWhiteSpace(baseTitle))
                            {
                                logger.ErrorLog($"Could not determine a song name for SynthDB track '{fileName}'.");
                                TrackProcessed();
                                continue;
                            }

                            string updatedSongName = marker.Length > 0
                                ? $"{baseTitle} {marker}"
                                : baseTitle;
                            if (!string.Equals(track.SongName, updatedSongName, StringComparison.Ordinal))
                            {
                                cmdUpdateSongName.Bind("@song_name", updatedSongName);
                                cmdUpdateSongName.Bind("@id", track.Id);
                                numUpdated += cmdUpdateSongName.ExecuteNonQuery();
                            }

                            cacheChanged |= db.SetSongMarkersForFileName(
                                fileName,
                                marker.Length > 0 ? new[] { marker } : Array.Empty<string>());
                            TrackProcessed();
                        }

                        if (!SynthRidersProcessGuard.EnsureNotRunning(logger, "commit SynthDB song-marker updates"))
                        {
                            throw new InvalidOperationException("SynthRiders started during the song-marker update.");
                        }

                        cancellationToken.ThrowIfCancellationRequested();
                    });

                    logger.DebugLog($"Updated SynthDB song markers for {numUpdated} map(s)");
                    if (numDeleted > 0)
                    {
                        logger.DebugLog(
                            $"Deleted {numDeleted} SynthDB track(s) whose files are no longer present.");
                    }
                    if (useLiveMarkerProgress && markerProgressLogger != null)
                    {
                        markerProgressLogger.ProgressLog(
                            $"SynthDB song-marker update complete: {processedTracks}/{totalTracks} tracks | Updated {numUpdated}",
                            0);
                        markerProgressLogger.ProgressLog("", 1);
                    }
                    else
                    {
                        ReportMarkerProgress(force: true);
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
                    if (markerProgressStarted && useLiveMarkerProgress && markerProgressLogger != null)
                    {
                        markerProgressLogger.CompleteProgressLog();
                    }
                }
            }

            if (cacheChanged && !await db.Save())
            {
                logger.ErrorLog("Failed to save API map status cache");
            }
        }

        private Dictionary<string, string> GetLocalMapFilePathsByName(out bool complete)
        {
            complete = Directory.Exists(FileUtils.CustomSongsPath);
            var pathsByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string directory in new[]
                     {
                         FileUtils.CustomSongsPath,
                         Path.Combine(FileUtils.CustomSongsPath, "OLD_DRAFTS"),
                         Path.Combine(FileUtils.CustomSongsPath, "OLD_VERSIONS"),
                         Path.Combine(FileUtils.CustomSongsPath, "UNPUBLISHED")
                     })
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

        private LocalSongFileMetadata? ReadLocalSongFileMetadata(string filePath)
        {
            if (!File.Exists(filePath))
            {
                return null;
            }

            try
            {
                using var archive = System.IO.Compression.ZipFile.OpenRead(filePath);
                int id = -1;
                string? hash = null;
                string? songName = null;
                foreach (var entry in archive.Entries)
                {
                    if (entry.Length > MaxMetadataEntryBytes)
                    {
                        continue;
                    }

                    string entryName = Path.GetFileName(entry.FullName);
                    if (string.Equals(entryName, "beatmap.meta.json", StringComparison.OrdinalIgnoreCase))
                    {
                        using var reader = new StreamReader(entry.Open());
                        var metadata = JObject.Parse(reader.ReadToEnd());
                        songName = metadata["Name"]?.Value<string>();
                    }
                    else if (string.Equals(entryName, "synthriderz.meta.json", StringComparison.OrdinalIgnoreCase))
                    {
                        using var reader = new StreamReader(entry.Open());
                        var metadata = JObject.Parse(reader.ReadToEnd());
                        id = metadata["id"]?.Value<int>() ?? id;
                        hash = metadata["hash"]?.Value<string>();
                    }
                    else if (songName == null &&
                             string.Equals(Path.GetExtension(entryName), ".ogg", StringComparison.OrdinalIgnoreCase))
                    {
                        songName = Path.GetFileNameWithoutExtension(entryName);
                    }
                }

                return new LocalSongFileMetadata
                {
                    Hash = hash,
                    Id = id,
                    SongName = string.IsNullOrWhiteSpace(songName) ? null : songName.Trim(),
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

        private static int GetMapIdFromFileName(string fileName)
        {
            var match = MapIdFromFileNameRegex.Match(Path.GetFileName(fileName));
            return match.Success && int.TryParse(match.Groups["id"].Value, out int id) ? id : -1;
        }

        private static bool IsDraftMapFileName(string fileName) =>
            fileName.StartsWith("DRAFT-", StringComparison.OrdinalIgnoreCase);

        private List<MapTimestamp> GetLocalMapTimestamps()
        {
            logger.DebugLog("Getting map timestamps...");

            var mapTimestamps = new List<MapTimestamp>();
            string[] mapPaths = Array.Empty<string>();
            int processed = 0;
            var progressLogger = logger as ISRProgressLogHandler;
            bool useLiveProgress = progressLogger != null && !Console.IsOutputRedirected;
            var progressTimer = Stopwatch.StartNew();

            void ReportProgress(bool force = false)
            {
                if (!force &&
                    progressTimer.Elapsed < TimeSpan.FromSeconds(1) &&
                    processed % 100 != 0)
                {
                    return;
                }

                string status = $"Scanned {processed}/{mapPaths.Length} | Timestamp mappings {mapTimestamps.Count}";
                if (useLiveProgress && progressLogger != null)
                {
                    progressLogger.ProgressLog("Reading installed beatmap timestamps...", 0);
                    progressLogger.ProgressLog(status, 1);
                }
                else
                {
                    logger.DebugLog(status);
                }
                progressTimer.Restart();
            }

            try
            {
                mapPaths = GetCustomMapPaths();
                ReportProgress(force: true);
                foreach (var mapPath in mapPaths)
                {
                    processed++;
                    var mapMetadata = db.GetFromPath(mapPath);
                    if (mapMetadata == null)
                    {
                        logger.DebugLog($"No local map metadata for {mapPath}; skipping");
                        ReportProgress();
                        continue;
                    }

                    if (FileUtils.TryGetDateModifiedUtc(mapPath, logger, out var dateModifiedUtc))
                    {
                        var mapHash = mapMetadata.hash;
                        mapTimestamps.Add(new MapTimestamp
                        {
                            hash = mapHash,
                            filename = Path.GetFileName(mapPath),
                            modified_time = (long)((dateModifiedUtc - DateTime.UnixEpoch).TotalSeconds),
                            modified_time_formatted = dateModifiedUtc.ToString(),
                        });
                    }
                    ReportProgress();
                }
                ReportProgress(force: true);
                if (useLiveProgress && progressLogger != null)
                {
                    progressLogger.ProgressLog(
                        $"Read timestamps for {mapTimestamps.Count}/{mapPaths.Length} installed beatmaps",
                        0);
                }
            }
            catch (Exception e)
            {
                logger.ErrorLog("Getting map timestamps failed: " + e.Message);
                return new List<MapTimestamp>();
            }
            finally
            {
                if (useLiveProgress && progressLogger != null)
                {
                    progressLogger.CompleteProgressLog();
                }
            }

            return mapTimestamps;
        }
    }
}
