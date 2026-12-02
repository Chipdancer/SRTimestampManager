using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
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
        public bool _logVerbose = false;

        public ISRLogHandler logger;
        public LocalDatabase db;
        private readonly ConcurrentDictionary<int, MapItem> _apiMapMetadata = new();
        private readonly ConcurrentDictionary<string, byte> _newlyAddedMapPaths =
            new(StringComparer.OrdinalIgnoreCase);
        public bool SkipBeatSaberConvert { get; set; }
        public bool SkipAutomapper { get; set; }
        public bool DryRun { get; set; }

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
                if (map.id > 0)
                {
                    _apiMapMetadata[map.id] = map;
                }
            }
        }

        public List<MapItem> GetCachedApiMapMetadata() =>
            _apiMapMetadata.Values.OrderBy(map => map.id).ToList();

        public bool ShouldSkipMap(MapItem map) =>
            ShouldSkipMap(map.beat_saber_convert, map.automapper);

        public bool ShouldSkipMap(bool beatSaberConvert, bool automapper) =>
            (SkipBeatSaberConvert && beatSaberConvert) ||
            (SkipAutomapper && automapper);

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

            return new string[] { };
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

            return new string[] { };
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

            return new string[] { };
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
                if (ShouldSkipMap(mapItem) || string.IsNullOrEmpty(mapItem.hash))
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
                int count = 0;
                int totalFiles = files.Length;
                foreach (var filePath in files)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        return;
                    }
                    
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
                            continue;
                        }

                        localHashes.Add(metadata.hash);
                        _ = db.TryAddMap(metadata, logger);
                    }

                    count++;
                    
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
                logger.DebugLog($"{totalFiles} local files processed");
            }
            catch (System.Exception e)
            {
                logger.ErrorLog($"Failed to get local maps: {e.Message}");
                return;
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
        public string MoveCustomSong(string filePath, DateTime? publishedAtUtc = null)
        {
            var mapFileName = Path.GetFileName(filePath);
            var destPath = Path.Join(FileUtils.CustomSongsPath, mapFileName);
            FileUtils.MoveFileOverwrite(filePath, destPath, logger);

            if (publishedAtUtc.HasValue) {
                // logger.DebugLog($"Setting {mapFileName} file time to {publishedAtUtc.GetValueOrDefault()}");
                FileUtils.TrySetDateModifiedUtc(destPath, publishedAtUtc.GetValueOrDefault(), logger);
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
                using (Stream stream = new FileStream(filePath, FileMode.Open, FileAccess.ReadWrite))
                using (BufferedStream bufferedStream = new BufferedStream(stream))
                using (ZipArchive archive = new ZipArchive(bufferedStream, ZipArchiveMode.Update))
                {
                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        if (entry.FullName == metadataFileName)
                        {
                            string metadataJson;
                            MapZMetadata? metadata;
                            using (BufferedStream entryBufferStream = new BufferedStream(entry.Open()))
                            using (System.IO.StreamReader sr = new System.IO.StreamReader(entryBufferStream))
                            {
                                metadataJson = await sr.ReadToEndAsync();
                                metadata = JsonConvert.DeserializeObject<MapZMetadata>(metadataJson);
                            }

                            if (metadata != null)
                            {
                                if (mapFromZ != null &&
                                    mapFromZ.id > 0 &&
                                    !string.IsNullOrWhiteSpace(mapFromZ.hash) &&
                                    (metadata.id != mapFromZ.id ||
                                     !string.Equals(metadata.hash, mapFromZ.hash, StringComparison.OrdinalIgnoreCase)))
                                {
                                    JObject updatedMetadata = JObject.Parse(metadataJson);
                                    updatedMetadata["id"] = mapFromZ.id;
                                    updatedMetadata["hash"] = mapFromZ.hash;
                                    entry.Delete();
                                    var updatedEntry = archive.CreateEntry(metadataFileName);
                                    using (StreamWriter streamWriter = new StreamWriter(updatedEntry.Open()))
                                    {
                                        await streamWriter.WriteAsync(updatedMetadata.ToString(Formatting.None));
                                    }

                                    logger.DebugLog(
                                        $"Updating stale map metadata for {Path.GetFileName(filePath)} to ID {mapFromZ.id} and API hash.");
                                    metadata.id = mapFromZ.id;
                                    metadata.hash = mapFromZ.hash;
                                }

                                metadata.FilePath = filePath;
                                return metadata;
                            }
                        }
                    }

                    // No return, so missing metadata file.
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
                    try
                    {
                        JObject zMetadata = new JObject(
                            new JProperty("id", mapFromZ.id),
                            new JProperty("hash", mapFromZ.hash)
                        );

                        var newEntry = archive.CreateEntry(metadataFileName);
                        using StreamWriter streamWriter = new StreamWriter(newEntry.Open());
                        await streamWriter.WriteAsync(zMetadata.ToString(Formatting.None));

                        return new MapZMetadata(mapFromZ.id, mapFromZ.hash, filePath);
                    }
                    catch (Exception e)
                    {
                        logger.ErrorLog("Failed to create missing metadata entry: " + e.Message);
                    }
                }
            }
            catch (System.IO.InvalidDataException)
            {
                // The file is somehow corrupted; delete to allow retry
                logger.ErrorLog($"Invalid local map file {Path.GetFileNameWithoutExtension(filePath)}; deleting");
                FileUtils.DeleteFile(filePath, logger);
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
                    FileUtils.TrySetDateModifiedUtc(filePath, originalDateModifiedUtc, logger);
                }
            }

            return null;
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
#else
            var localTimestampMapFile = FileUtils.MappingFilePath;
            if (!File.Exists(localTimestampMapFile))
            {
                logger.ErrorLog("No mapping file found!");
                return mappings;
            }

            var localTimestampMapping = JsonConvert.DeserializeObject<List<MapItem>>(File.ReadAllText(localTimestampMapFile));
            await Task.CompletedTask;
#endif
            
            if (localTimestampMapping == null || localTimestampMapping.Count == 0)
            {
                logger.ErrorLog("Failed to read mappings from file!");
                return mappings;
            }

            foreach (var mapping in localTimestampMapping)
            {
                //logger.DebugLog($"Mapping {mapping.hash} {mapping.modified_time} {mapping.modified_time_formatted}");
                mappings.Add(mapping);
            }

            await Task.CompletedTask;
            return mappings;
        }

        /// <summary>
        /// Applies the given timestamp corrections to all found local files.
        /// </summary>
        /// <param name="mappings"></param>
        public async Task ApplyLocalMappings(LocalMapTimestampMappings mappings)
        {
            var numProcessed = 0;
            foreach (var mapping in mappings.MapTimestamps)
            {
                if (string.IsNullOrEmpty(mapping.hash))
                    continue;
                
                numProcessed++;
                
                // If we have a local file for this mapping, apply the fix
                var localMap = db.GetFromHash(mapping.hash);
                if (localMap != null)
                {
                    if (!mappings.TryGetDateModified(localMap.hash, out var dateModifiedUtc))
                    {
                        logger.ErrorLog($"Couldn't get date modified for {localMap.hash}");
                        continue;
                    }

                    if (FileUtils.TrySetDateModifiedUtc(localMap.FilePath, dateModifiedUtc, logger))
                    {
                        // logger.DebugLog($"Updated date modified for {Path.GetFileNameWithoutExtension(localMap.FilePath)} to {dateModifiedUtc}");
                    }
                    else
                    {
                        logger.ErrorLog($"Failed to update date modified for {localMap.FilePath} to {dateModifiedUtc.ToString()} ({localMap.hash})");
                    }
                }
                else
                {
                    //logger.DebugLog("No local map found for mapping " + mapping.hash);
                }
                
                // Don't hog the main thread
                if (numProcessed % 20 == 0)
                {
                    await Task.Yield();
                }
                
                // Let user know work is being done
                if (numProcessed % 500 == 0)
                {
                    logger.DebugLog($"Processed {numProcessed} / {mappings.MapTimestamps.Count}...");
                }
            }
            
            logger.DebugLog($"Processed {mappings.MapTimestamps.Count} / {mappings.MapTimestamps.Count}...");
            logger.DebugLog("Finished applying local timestamp mappings");
        }

        /// <summary>
        /// Use the local song info to generate a fake, but ordered, timestamp based on the song's id.
        /// Ending timestamp is Jan 2, 2019 (before any maps were uploaded) + id minutes
        /// Note - this was meant to be a workaround for not having Z times for a while. This is no longer needed, but left for posterity
        /// </summary>
        public void ApplyTimestampsFromIds()
        {
            var localMaps = db.GetLocalMapsCopy();
            
            // Use Jan 2, 2019 so that time offsets at most go to Jan 1 and not a diff year,
            // and so Windows actually shows the timestamp since it's sane/recent
            var startTime = new DateTime(2019, 1, 2);
            
            foreach (var map in localMaps)
            {
                var fileName = Path.GetFileNameWithoutExtension(map.FilePath);

                // Skip drafts
                if (fileName.StartsWith("DRAFT"))
                    continue;
                
                var fakeTimestamp = startTime + TimeSpan.FromMinutes(map.id);
                logger.DebugLog($"Song {fileName}, id {map.id}, fake time {fakeTimestamp}");
                FileUtils.TrySetDateModifiedUtc(map.FilePath, fakeTimestamp, logger);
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
            IEnumerable<string>? filePathsToUpdate = null)
        {
            if (DryRun)
            {
                logger.DebugLog("Dry run: skipping SynthDB timestamp updates");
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

            bool updateSucceeded = true;
            try
            {
                using var conn = new SQLiteConnection(FileUtils.SynthDBPath, SQLiteOpenFlags.ReadWrite);
                var cmdUpdateByHash = conn.CreateCommand(
                    @"UPDATE TracksCache SET date_created = @date_created WHERE leaderboard_hash = @leaderboard_hash AND (date_created IS NULL OR date_created <> @date_created)");
                var cmdUpdateByFileName = conn.CreateCommand(
                    @"UPDATE TracksCache SET date_created = @date_created WHERE file_name = @file_name AND (date_created IS NULL OR date_created <> @date_created)");

                ReportStatus();

                foreach (var map in localMaps)
                {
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
                            await Task.Yield();
                        }
                        continue;
                    }

                    cmdUpdateByHash.Bind("@date_created", (int)(timestamp.Value - DateTime.UnixEpoch).TotalSeconds);
                    cmdUpdateByHash.Bind("@leaderboard_hash", map.hash);
                    cmdUpdateByHash.ExecuteNonQuery();
                    numProcessed++;

                    if (scannedCount % 250 == 0)
                    {
                        ReportStatus();
                        await Task.Yield();
                    }
                }

                foreach (var filePath in unindexedPaths)
                {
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
                        cmdUpdateByFileName.Bind("@date_created", (int)(timestamp.Value - DateTime.UnixEpoch).TotalSeconds);
                        cmdUpdateByFileName.Bind("@file_name", Path.GetFileName(filePath));
                        numProcessed += cmdUpdateByFileName.ExecuteNonQuery();
                    }

                    if (scannedCount % 250 == 0)
                    {
                        ReportStatus();
                        await Task.Yield();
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

                ReportStatus();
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

            if ((staleMapsRemoved > 0 || archiveCacheChanged) && !await db.Save())
            {
                logger.ErrorLog("Failed to save local database after timestamp cache or missing-map updates");
            }

            logger.DebugLog(
                $"{(updateSucceeded ? "Finished" : "Stopped")} updating SynthDB timestamps: " +
                $"{numProcessed} updated, API timestamps {numFromApi}, archive timestamps {numFromArchives} " +
                $"({numFromArchiveCache} cached), missing {missingCount}");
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

        public async Task UpdateSynthDBMapSongNames(IEnumerable<MapItem>? apiMaps)
        {
            if (DryRun)
            {
                return;
            }

            var mapsById = (apiMaps ?? Enumerable.Empty<MapItem>())
                .Where(map => map.id > 0)
                .GroupBy(map => map.id)
                .ToDictionary(group => group.Key, group => group.ToList());
            if (mapsById.Count == 0)
            {
                return;
            }

            var localMaps = mapsById.Keys
                .SelectMany(db.GetLocalMapsByIdCopy)
                .ToList();
            bool cacheChanged = false;

            foreach (var localMap in localMaps)
            {
                if (!mapsById.TryGetValue(localMap.id, out var candidates))
                {
                    continue;
                }

                var matchingMap = candidates.FirstOrDefault(map =>
                    !string.IsNullOrEmpty(map.hash) &&
                    string.Equals(localMap.hash, map.hash, StringComparison.OrdinalIgnoreCase))
                    ?? candidates.FirstOrDefault();
                if (matchingMap != null)
                {
                    cacheChanged |= db.SetApiMapStatus(
                        localMap.FilePath,
                        matchingMap.published,
                        matchingMap.beat_saber_convert,
                        matchingMap.automapper);
                }
            }

            try
            {
                using var conn = new SQLiteConnection(FileUtils.SynthDBPath, SQLiteOpenFlags.ReadWrite);
                const string cleanSongName =
                    "TRIM(REPLACE(REPLACE(REPLACE(REPLACE(COALESCE(song_name, ''), " +
                    "'(DRAFT)', ''), '(UNPUBLISHED)', ''), '(BEAT SABER CONVERT)', ''), '(AUTOMAPPER)', ''))";
                string updatedSongName =
                    $"CASE WHEN {cleanSongName} = '' THEN @annotations " +
                    $"WHEN @annotations = '' THEN {cleanSongName} " +
                    $"ELSE {cleanSongName} || ' ' || @annotations END";
                var cmdUpdateName = conn.CreateCommand(
                    $"UPDATE TracksCache SET song_name = {updatedSongName} " +
                    $"WHERE leaderboard_hash = @leaderboard_hash AND COALESCE(song_name, '') <> {updatedSongName}");

                int numUpdated = 0;
                foreach (var map in localMaps)
                {
                    var annotations = new List<string>();
                    if (Path.GetFileName(map.FilePath).StartsWith("DRAFT-", StringComparison.OrdinalIgnoreCase))
                    {
                        annotations.Add("(DRAFT)");
                    }
                    if (map.HasApiStatus && !map.Published)
                    {
                        annotations.Add("(UNPUBLISHED)");
                    }
                    if (map.HasApiStatus && map.BeatSaberConvert)
                    {
                        annotations.Add("(BEAT SABER CONVERT)");
                    }
                    if (map.HasApiStatus && map.Automapper)
                    {
                        annotations.Add("(AUTOMAPPER)");
                    }

                    cmdUpdateName.Bind("@leaderboard_hash", map.hash);
                    cmdUpdateName.Bind("@annotations", string.Join(" ", annotations));
                    numUpdated += cmdUpdateName.ExecuteNonQuery();
                    if (numUpdated > 0 && numUpdated % 500 == 0)
                    {
                        await Task.Yield();
                    }
                }

                logger.DebugLog($"Updated SynthDB song markers for {numUpdated} map(s)");
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Failed to update SynthDB song markers: {e.Message}");
            }

            if (cacheChanged && !await db.Save())
            {
                logger.ErrorLog("Failed to save API map status cache");
            }
        }

        private List<MapTimestamp> GetLocalMapTimestamps()
        {
            logger.DebugLog("Getting map timestamps...");

            var mapTimestamps = new List<MapTimestamp>();

            try
            {
                var mapPaths = GetCustomMapPaths();
                foreach (var mapPath in mapPaths)
                {
                    var mapMetadata = db.GetFromPath(mapPath);
                    if (mapMetadata == null)
                    {
                        logger.DebugLog($"No local map metadata for {mapPath}; skipping");
                        continue;
                    }

                    if (FileUtils.TryGetDateModifiedUtc(mapPath, logger, out var dateModifiedUtc))
                    {
                        var mapHash = mapMetadata.hash;
                        mapTimestamps.Add(new MapTimestamp
                        {
                            hash = mapHash,
                            modified_time = (long)((dateModifiedUtc - DateTime.UnixEpoch).TotalSeconds),
                            modified_time_formatted = dateModifiedUtc.ToString(),
                        });
                    }
                }
            }
            catch (Exception e)
            {
                logger.ErrorLog("Getting map timestamps failed: " + e.Message);
                return new List<MapTimestamp>();
            }

            return mapTimestamps;
        }
    }
}