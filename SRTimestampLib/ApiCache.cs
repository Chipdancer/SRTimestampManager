using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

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
                await Save(force: true);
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
                long dirtyVersion;
                string? json;
                lock (_sync)
                {
                    if (!force && !_isDirty)
                    {
                        return true;
                    }
                    dirtyVersion = _dirtyVersion;
                    json = JsonConvert.SerializeObject(this, Formatting.Indented);
                }

                if (json == null || !await JsonStateFile.WriteJsonAsync(json, _path, _logger))
                {
                    return false;
                }

                lock (_sync)
                {
                    if (_dirtyVersion == dirtyVersion)
                    {
                        _isDirty = false;
                    }
                }
                return true;
            }
            finally
            {
                _saveGate.Release();
            }
        }

        private void ApplyLoadedCache(ApiCache loaded)
        {
            confirmedMissingApiMapIds = new(loaded.confirmedMissingApiMapIds ?? new HashSet<int>());
            confirmedAvailableApiMapIds = new(
                loaded.confirmedAvailableApiMapIds ?? new HashSet<int>());
            songMarkersByFileName = new(
                loaded.songMarkersByFileName ?? new Dictionary<string, List<string>>(),
                StringComparer.OrdinalIgnoreCase);
            LastFetchTimestampSec = loaded.LastFetchTimestampSec;
        }

        private bool TryMigrateLegacyCache()
        {
            if (!_allowLegacyMigration)
            {
                return false;
            }

            string legacyPath = Path.Combine(
                FileUtils.GetPersistentFolder(),
                LEGACY_DATABASE_NAME);
            if (!File.Exists(legacyPath))
            {
                return false;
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
                long lastFetch = legacy.Value<long?>("LastFetchTimestampSec") ?? 0;

                if (missing.Count == 0 && available.Count == 0 &&
                    markers.Count == 0 && lastFetch == 0)
                {
                    return false;
                }

                lock (_sync)
                {
                    confirmedMissingApiMapIds = missing;
                    confirmedAvailableApiMapIds = available;
                    songMarkersByFileName = new(markers, StringComparer.OrdinalIgnoreCase);
                    LastFetchTimestampSec = lastFetch;
                    MarkDirty();
                }
                _logger.DebugLog("Migrated API cache from the legacy local database.");
                return true;
            }
            catch (Exception e)
            {
                _logger.ErrorLog($"Failed to migrate API cache from legacy database: {e.Message}");
                return false;
            }
        }

        private void MarkDirty()
        {
            _isDirty = true;
            _dirtyVersion++;
        }
    }
}
