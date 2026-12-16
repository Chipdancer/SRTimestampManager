using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using SRTimestampLib.Models;

// Avoid annoying warnings in Unity
#nullable enable

namespace SRTimestampLib
{
    [Serializable]
    // TODO add locking/singleton, and/or tests
    public class LocalDatabase
    {
        [JsonIgnore]
        private bool _logVerbose = false;

        [JsonIgnore]
        private readonly string LOCAL_DATABASE_NAME = "SRQD_local.db";
        [JsonIgnore]
        private ISRLogHandler logger;

        [JsonProperty]
        private List<MapZMetadata> localMapMetadata = new();

        [JsonProperty]
        private Dictionary<string, List<string>> songMarkersByFileName =
            new(StringComparer.OrdinalIgnoreCase);

        [JsonProperty]
        private HashSet<int> confirmedMissingApiMapIds = new();

        [JsonProperty]
        private HashSet<int> confirmedAvailableApiMapIds = new();

        /// <summary>
        /// Keep track of the last full fetch we did, to allow incremental updates.
        /// </summary>
        [JsonProperty]
        public long LastFetchTimestampSec { get; private set; }

        public List<MapZMetadata> GetLocalMapsCopy()
        {
            lock (_sync)
            {
                return new List<MapZMetadata>(localMapMetadata);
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

        public bool SetSongMarkersForFileName(
            string fileName,
            IEnumerable<string> markers)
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

        public List<(MapZMetadata Existing, MapZMetadata Duplicate)> GetDuplicateHashConflictsCopy()
        {
            lock (_sync)
            {
                return new List<(MapZMetadata Existing, MapZMetadata Duplicate)>(_duplicateHashConflicts);
            }
        }

        /// Faster lookup of maps by path
        [JsonIgnore]
        private Dictionary<string, MapZMetadata> localMapPathLookup = new(StringComparer.OrdinalIgnoreCase);

        /// Faster lookup of maps by hash
        [JsonIgnore]
        private Dictionary<string, MapZMetadata> localMapHashLookup = new();

        /// Faster lookup of maps by beatmap ID
        [JsonIgnore]
        private Dictionary<int, List<MapZMetadata>> localMapIdLookup = new();

        [JsonIgnore]
        private bool _isDirty;

        [JsonIgnore]
        private long _dirtyVersion;

        [JsonIgnore]
        private readonly object _sync = new();

        [JsonIgnore]
        private readonly SemaphoreSlim _saveGate = new(1, 1);

        [JsonIgnore]
        private readonly string? _databasePath;

        [JsonIgnore]
        private readonly List<(MapZMetadata Existing, MapZMetadata Duplicate)> _duplicateHashConflicts = new();

        [JsonIgnore]
        private readonly HashSet<string> _duplicateHashConflictKeys = new(StringComparer.OrdinalIgnoreCase);

        [JsonIgnore]
        public readonly string Id;

        // public LocalDatabase() { }

        public LocalDatabase(ISRLogHandler logger, string? databasePath = null)
        {
            this.logger = logger;
            _databasePath = string.IsNullOrWhiteSpace(databasePath) ? null : Path.GetFullPath(databasePath);
            Id = Guid.NewGuid().ToString();
        }

        private void MarkDirty()
        {
            _isDirty = true;
            _dirtyVersion++;
        }

        /// Gets locally stored metadata based on file path.
        /// Returns null if not found
        public MapZMetadata? GetFromPath(string filePath)
        {
            lock (_sync)
            {
                return localMapPathLookup.TryGetValue(filePath, out var metadata) ? metadata : null;
            }
        }

        public List<MapZMetadata> GetLocalMapsByIdCopy(int id)
        {
            lock (_sync)
            {
                return localMapIdLookup.TryGetValue(id, out var maps)
                    ? new List<MapZMetadata>(maps)
                    : new List<MapZMetadata>();
            }
        }

        public bool SetApiMapStatus(
            string filePath,
            bool published,
            bool beatSaberConvert,
            bool automapper)
        {
            lock (_sync)
            {
                if (!localMapPathLookup.TryGetValue(filePath, out var mapMeta) ||
                    (mapMeta.HasApiStatus &&
                     mapMeta.Published == published &&
                     mapMeta.BeatSaberConvert == beatSaberConvert &&
                     mapMeta.Automapper == automapper))
                {
                    return false;
                }

                mapMeta.HasApiStatus = true;
                mapMeta.Published = published;
                mapMeta.BeatSaberConvert = beatSaberConvert;
                mapMeta.Automapper = automapper;
                MarkDirty();
                return true;
            }
        }

        public bool ReplaceMapByPath(string filePath, MapZMetadata replacement)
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

                if (localMapHashLookup.TryGetValue(replacement.hash, out var hashMap) &&
                    !ReferenceEquals(hashMap, existingMap))
                {
                    return false;
                }

                int metadataIndex = localMapMetadata.IndexOf(existingMap);
                localMapPathLookup.Remove(existingMap.FilePath);
                if (localMapHashLookup.TryGetValue(existingMap.hash, out hashMap) &&
                    ReferenceEquals(hashMap, existingMap))
                {
                    localMapHashLookup.Remove(existingMap.hash);
                }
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
                localMapHashLookup[replacement.hash] = replacement;
                if (!localMapIdLookup.TryGetValue(replacement.id, out var replacementMapsById))
                {
                    replacementMapsById = new List<MapZMetadata>();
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
                localMapHashLookup.Remove(mapMeta.hash);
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
        public MapZMetadata? GetFromHash(string hash)
        {
            lock (_sync)
            {
                return localMapHashLookup.TryGetValue(hash, out var metadata) ? metadata : null;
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
        public bool TryAddMap(MapZMetadata mapMeta, ISRLogHandler logger)
        {
            lock (_sync)
            {
                // Remove existing to replace with new
                if (localMapPathLookup.ContainsKey(mapMeta.FilePath))
                {
                    logger.DebugLog($"Map already exists at file path; skipping duplicate: '{mapMeta.FilePath}'");
                    return false;
                    // logger.DebugLog($"Removing map with existing path {mapMeta.FilePath}");
                    // localMapMetadata.Remove(localMapPathLookup[mapMeta.FilePath]);
                    // localMapPathLookup.Remove(mapMeta.FilePath);
                }

                if (localMapHashLookup.TryGetValue(mapMeta.hash, out var existingMap))
                {
                    if (existingMap.id == mapMeta.id &&
                        IsPathWithinDirectory(mapMeta.FilePath, FileUtils.CustomSongsPath) &&
                        !IsPathWithinDirectory(existingMap.FilePath, FileUtils.CustomSongsPath))
                    {
                        if (ReplaceMapByPath(existingMap.FilePath, mapMeta))
                        {
                            logger.DebugLog(
                                $"Replaced database path '{existingMap.FilePath}' with '{mapMeta.FilePath}' " +
                                $"for beatmap ID {mapMeta.id}.");
                            return true;
                        }
                    }

                    if (string.Equals(
                        Path.GetFileName(Path.GetDirectoryName(existingMap.FilePath)),
                        "OLD_VERSIONS",
                        StringComparison.OrdinalIgnoreCase))
                    {
                        if (ReplaceMapByPath(existingMap.FilePath, mapMeta))
                        {
                            logger.DebugLog(
                                $"Replaced archived database entry '{existingMap.FilePath}' with active file '{mapMeta.FilePath}' " +
                                $"for hash '{mapMeta.hash}'.");
                            return true;
                        }

                        logger.ErrorLog(
                            $"Failed to replace archived database entry '{existingMap.FilePath}' with active file '{mapMeta.FilePath}'.");
                        return false;
                    }

                    string conflictKey = $"{existingMap.FilePath}\0{mapMeta.FilePath}";
                    if (_duplicateHashConflictKeys.Add(conflictKey))
                    {
                        _duplicateHashConflicts.Add((existingMap, mapMeta));
                    }

                    string message =
                        $"Duplicate map hash '{mapMeta.hash}' was not indexed. " +
                        $"Existing entry: ID {existingMap.id}, '{existingMap.FilePath}'. " +
                        $"Skipped entry: ID {mapMeta.id}, '{mapMeta.FilePath}'.";
                    if (logger is ISRWarningLogHandler warningLogger)
                    {
                        warningLogger.WarningLog(message);
                    }
                    else
                    {
                        logger.DebugLog(message);
                    }
                    return false;
                    // logger.DebugLog($"Removing map with matching hash {mapMeta.hash}");
                    // localMapMetadata.Remove(localMapHashLookup[mapMeta.hash]);
                    // localMapHashLookup.Remove(mapMeta.hash);
                }

                if (_logVerbose)
                {
                    logger.DebugLog($"Adding map {Path.GetFileNameWithoutExtension(mapMeta.FilePath)}");
                }
                localMapPathLookup.Add(mapMeta.FilePath, mapMeta);
                localMapHashLookup.Add(mapMeta.hash, mapMeta);
                localMapMetadata.Add(mapMeta);
                if (!localMapIdLookup.TryGetValue(mapMeta.id, out var mapsById))
                {
                    mapsById = new List<MapZMetadata>();
                    localMapIdLookup.Add(mapMeta.id, mapsById);
                }
                mapsById.Add(mapMeta);

                MarkDirty();
                return true;
            }
        }

        private static bool IsPathWithinDirectory(string filePath, string directoryPath)
        {
            string fullDirectoryPath = Path.GetFullPath(directoryPath);
            if (!fullDirectoryPath.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal) &&
                !fullDirectoryPath.EndsWith(Path.AltDirectorySeparatorChar.ToString(), StringComparison.Ordinal))
            {
                fullDirectoryPath += Path.DirectorySeparatorChar;
            }

            return Path.GetFullPath(filePath).StartsWith(
                fullDirectoryPath,
                StringComparison.OrdinalIgnoreCase);
        }

        /// Remove maps that aren't in the list of hashes
        public void RemoveMissingHashes(HashSet<string> savedHashes)
        {
            lock (_sync)
            {
                var toRemove = new List<MapZMetadata>();
                foreach (var mapMeta in localMapMetadata)
                {
                    if (!savedHashes.Contains(mapMeta.hash))
                    {
                        // Not saved; remove from db
                        toRemove.Add(mapMeta);
                    }
                }

                foreach (var mapMeta in toRemove)
                {
                    if (_logVerbose)
                    {
                        logger.DebugLog($"db map not found in filesystem; removing {Path.GetFileName(mapMeta.FilePath)}");
                    }
                    RemoveMapByPath(mapMeta.FilePath);
                }
            }
        }

        /// Loads db state from file.
        /// Note: Not done implicitly upon creation!
        public async Task Load()
        {
            if (!File.Exists(GetDbPath()))
            {
                logger.DebugLog("DB doesn't exist; creating...");
                if (!await Save(true))
                {
                    logger.ErrorLog("Failed to create a new local database.");
                    return;
                }
            }

            await LoadExisting();
        }

        public async Task<bool> LoadExisting(bool logMessages = true)
        {
            await _saveGate.WaitAsync();
            try
            {
                string dbPath = GetDbPath();
                if (!File.Exists(dbPath))
                {
                    return false;
                }

                LocalDatabase? localDb = await ReadDatabaseFile(dbPath);
                if (localDb == null)
                {
                    string backupPath = GetBackupPath();
                    if (!File.Exists(backupPath))
                    {
                        logger.ErrorLog("Failed to load local database and no backup is available.");
                        return false;
                    }

                    logger.ErrorLog("Local database is unreadable; attempting backup recovery.");
                    localDb = await ReadDatabaseFile(backupPath);
                    if (localDb == null)
                    {
                        logger.ErrorLog("Failed to load local database backup.");
                        return false;
                    }

                    TryRestorePrimaryFromBackup(backupPath, dbPath);
                    logger.ErrorLog("Recovered local database from backup.");
                }

                lock (_sync)
                {
                    ApplyLoadedDatabase(localDb);
                    _isDirty = false;
                    _dirtyVersion = 0;
                }

                if (logMessages)
                {
                    logger.DebugLog("Loading database... DB loaded");
                }
                return true;
            }
            finally
            {
                _saveGate.Release();
            }
        }

        private async Task<LocalDatabase?> ReadDatabaseFile(string path)
        {
            LocalDatabase? localDb = await FileUtils.ReadFileJson<LocalDatabase>(path, logger);
            return localDb;
        }

        private void ApplyLoadedDatabase(LocalDatabase localDb)
        {
            this.localMapMetadata = localDb.localMapMetadata ?? new List<MapZMetadata>();
            this.songMarkersByFileName = new(
                localDb.songMarkersByFileName ?? new Dictionary<string, List<string>>(),
                StringComparer.OrdinalIgnoreCase);
            this.confirmedMissingApiMapIds = new(localDb.confirmedMissingApiMapIds ?? new HashSet<int>());
            this.confirmedAvailableApiMapIds = new(
                localDb.confirmedAvailableApiMapIds ?? new HashSet<int>());
            this.LastFetchTimestampSec = localDb.LastFetchTimestampSec;

            this.localMapPathLookup.Clear();
            this.localMapHashLookup.Clear();
            this.localMapIdLookup.Clear();
            foreach (var mapMeta in localMapMetadata)
            {
                localMapPathLookup[mapMeta.FilePath] = mapMeta;
                localMapHashLookup[mapMeta.hash] = mapMeta;
                if (!localMapIdLookup.TryGetValue(mapMeta.id, out var mapsById))
                {
                    mapsById = new List<MapZMetadata>();
                    localMapIdLookup.Add(mapMeta.id, mapsById);
                }
                mapsById.Add(mapMeta);
            }
        }

        private void TryRestorePrimaryFromBackup(string backupPath, string dbPath)
        {
            try
            {
                File.Copy(backupPath, dbPath, overwrite: true);
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Failed to restore database backup: {e.Message}");
            }
        }

        /// Saves db state to file
        /// Returns true if successful, false if not
        public async Task<bool> Save(bool force = false)
        {
            await _saveGate.WaitAsync();
            string? tempFile = null;
            try
            {
                string asJson;
                long dirtyVersion;
                int mapCount;
                lock (_sync)
                {
                    if (!force && !_isDirty)
                    {
                        if (_logVerbose)
                        {
                            logger.DebugLog("Skipping save (not dirty)");
                        }
                        return true;
                    }

                    asJson = JsonConvert.SerializeObject(this, Formatting.Indented);
                    dirtyVersion = _dirtyVersion;
                    mapCount = localMapMetadata.Count;
                }

                string dbPath = GetDbPath();
                string? dbDirectory = Path.GetDirectoryName(dbPath);
                if (!string.IsNullOrEmpty(dbDirectory))
                {
                    Directory.CreateDirectory(dbDirectory);
                }

                tempFile = GetTempFilePath(dbPath);
                logger.DebugLog($"Saving db {Id} ({mapCount} maps)");
                if (!await WriteToFileDurable(asJson, tempFile))
                {
                    logger.ErrorLog("Failed to write db to temp file");
                    return false;
                }

                if (!ReplaceDatabaseFile(tempFile, dbPath))
                {
                    return false;
                }
                tempFile = null;

                lock (_sync)
                {
                    if (_dirtyVersion == dirtyVersion)
                    {
                        _isDirty = false;
                    }
                }
                return true;
            }
            catch (Exception e)
            {
                logger.ErrorLog("Failed to save db: " + e.Message);
                return false;
            }
            finally
            {
                if (tempFile != null)
                {
                    TryDeleteFile(tempFile);
                }
                _saveGate.Release();
            }
        }

        private static async Task<bool> WriteToFileDurable(string contents, string filePath)
        {
            try
            {
                byte[] bytes = Encoding.UTF8.GetBytes(contents);
                using (var stream = new FileStream(
                           filePath,
                           FileMode.CreateNew,
                           FileAccess.Write,
                           FileShare.None))
                {
                    await stream.WriteAsync(bytes);
                    await stream.FlushAsync();
                    stream.Flush(flushToDisk: true);
                }
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private bool ReplaceDatabaseFile(string tempFile, string dbPath)
        {
            string backupPath = GetBackupPath();
            try
            {
                if (File.Exists(dbPath))
                {
                    File.Replace(tempFile, dbPath, backupPath, ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(tempFile, dbPath);
                    TryCreateBackup(dbPath, backupPath);
                }
                return true;
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Atomic database replace failed; falling back: {e.Message}");
            }

            try
            {
                if (File.Exists(dbPath))
                {
                    File.Copy(dbPath, backupPath, overwrite: true);
                    File.Delete(dbPath);
                }
                File.Move(tempFile, dbPath);
                return true;
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Failed to replace database: {e.Message}");
                return false;
            }
        }

        private void TryCreateBackup(string dbPath, string backupPath)
        {
            try
            {
                File.Copy(dbPath, backupPath, overwrite: true);
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Failed to create database backup: {e.Message}");
            }
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (IOException)
            {
            }
        }

        private static string GetTempFilePath(string dbPath)
        {
            string directory = Path.GetDirectoryName(dbPath) ?? ".";
            return Path.Combine(
                directory,
                $".{Path.GetFileName(dbPath)}.tmp-{Guid.NewGuid():N}");
        }

        private string GetBackupPath()
        {
            return GetDbPath() + ".bak";
        }

        private string GetDbPath()
        {
            return _databasePath ??
                   Path.Join(FileUtils.GetPersistentFolder(), LOCAL_DATABASE_NAME);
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
    }
}
