using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using SynthRiderzManager.Content.Models;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;

// Avoid annoying warnings in Unity
#nullable enable

namespace SynthRiderzManager.Content
{
    /// <summary>
    /// Handles retrieving the latest metadata for maps
    /// </summary>
    public class MapSearchMetadataRepo
    {
        private const string DEFAULT_MAP_METADATA_URL_Z = "https://synthriderz.com/api/beatmaps";
        private const string DEFAULT_MAP_METADATA_URL_SYN = "https://api.synplicity.live/beatmaps";

#if UNITY_6000_2_OR_NEWER
        private const string METADATA_CACHE_FILE = "map_metadata_v2.json";
#else
        private const string METADATA_CACHE_FILE = "map_metadata_v2.memorypack";
#endif

        private readonly ILogHandler _logger;
        private readonly string _mapMetadataUrlZ;
        private readonly string _mapMetadataUrlSyn;
        private readonly bool _useSynthriderz;
        private readonly bool _useSynplicity;

        private CachedMapSearchMetadata _cachedMapSearchMetadata = new();

        private bool _hasInitialized;
        private bool _isDirty;

        private static string CachePath => Path.Combine(FileUtils.GetPersistentFolder(), METADATA_CACHE_FILE);

        public MapSearchMetadataRepo(
            ILogHandler logger,
            string? mapMetadataUrlZ = null,
            string? mapMetadataUrlSyn = null,
            bool useSynthriderz = true,
            bool useSynplicity = false)
        {
            _logger = logger;
            _mapMetadataUrlZ = string.IsNullOrWhiteSpace(mapMetadataUrlZ)
                ? DEFAULT_MAP_METADATA_URL_Z
                : mapMetadataUrlZ.TrimEnd('/');
            _mapMetadataUrlSyn = string.IsNullOrWhiteSpace(mapMetadataUrlSyn)
                ? DEFAULT_MAP_METADATA_URL_SYN
                : mapMetadataUrlSyn.TrimEnd('/');
            _useSynthriderz = useSynthriderz;
            _useSynplicity = useSynplicity;
        }

        /// <summary>
        /// Adds the metadata to the cache, optionally overwriting an existing entry
        /// </summary>
        /// <param name="metadata"></param>
        /// <param name="overwriteExisting"></param>
        public void AddToCache(MapSearchMetadata metadata, bool overwriteExisting = false)
        {
            var trimmedName = metadata.FileName?.Trim();
            if (string.IsNullOrWhiteSpace(trimmedName))
            {
                return;
            }

            string? existingKey = FindCachedKey(trimmedName);
            if (existingKey == null)
            {
                _cachedMapSearchMetadata.MetadataByFileName[trimmedName] = metadata;
                _isDirty = true;
                return;
            }

            MapSearchMetadata existing = _cachedMapSearchMetadata.MetadataByFileName[existingKey];
            MapSearchMetadata merged = MapSearchMetadata.Merge(existing, overwriteExisting ? metadata : existing);
            if (!overwriteExisting)
            {
                merged = MapSearchMetadata.Merge(metadata, merged);
            }
            _cachedMapSearchMetadata.MetadataByFileName[existingKey] = merged;
            _isDirty = true;
        }

        private string? FindCachedKey(string fileName)
        {
            if (_cachedMapSearchMetadata.MetadataByFileName.ContainsKey(fileName))
            {
                return fileName;
            }
            foreach (string key in _cachedMapSearchMetadata.MetadataByFileName.Keys)
            {
                if (string.Equals(key, fileName, StringComparison.OrdinalIgnoreCase))
                {
                    return key;
                }
            }
            return null;
        }

        private MapSearchMetadata? FindCached(string fileName) =>
            FindCachedKey(fileName) is string key
                ? _cachedMapSearchMetadata.MetadataByFileName[key]
                : null;

        /// <summary>
        /// Saves the current state of the cache so it can be loaded on a new run.
        /// </summary>
        public async Task PersistCache()
        {
            if (_isDirty)
            {
                _isDirty = false;
                _cachedMapSearchMetadata.SchemaVersion = StateSchema.Migrate(_cachedMapSearchMetadata.SchemaVersion);
                _logger.DebugLog("Persisting map metadata...");

#if UNITY_6000_2_OR_NEWER
                await FileUtils.WriteToFileJson(_cachedMapSearchMetadata, CachePath, _logger);
#else
                await FileUtils.WriteToFileMemoryPacked(_cachedMapSearchMetadata, CachePath, _logger);
#endif
            }
        }

        public async Task Initialize()
        {
            if (_hasInitialized)
            {
                return;
            }

            _logger.DebugLog("Loading map metadata...");

#if UNITY_6000_2_OR_NEWER
            _cachedMapSearchMetadata = await FileUtils.ReadFileJson<CachedMapSearchMetadata>(CachePath, _logger) ?? new();
#else
            _cachedMapSearchMetadata = await FileUtils.ReadFileMemoryPack<CachedMapSearchMetadata>(CachePath, _logger) ?? new();
#endif

            int storedVersion = _cachedMapSearchMetadata.SchemaVersion;
            _cachedMapSearchMetadata.SchemaVersion = StateSchema.Migrate(storedVersion);
            if (StateSchema.NeedsMigration(storedVersion))
            {
                _isDirty = true;
            }
            _hasInitialized = true;
        }

        /// <summary>
        /// Searches cache, then Z, then Syn, for metadata for the map with the given fileName
        /// </summary>
        /// <param name="fileName"></param>
        /// <param name="timeout"></param>
        /// <returns></returns>
        public async Task<MapSearchMetadata?> GetMetadataWithFallbacks(string fileName, TimeSpan timeout, CancellationToken cancellationToken)
        {
            // Check for PublishedAt being 0, in cases of local files having partial metadata
            MapSearchMetadata? cachedMetadata = FindCached(fileName);
            if (cachedMetadata != null && cachedMetadata.PublishedAtTimestampSec > 0)
            {
                return cachedMetadata;
            }

            MapSearchMetadata? metadata = null;
            var escapedFileName = Uri.EscapeDataString(fileName);

            // First, try for Z
            if (_useSynthriderz)
            {
                try
                {
                    string request = _mapMetadataUrlZ + "?s={\"filename\":\"" + escapedFileName + "\"}";
                    var requestUri = new Uri(request);
                    string? rawResult = await HttpUtils.Instance.GetStringAsync(requestUri, (int)timeout.TotalSeconds, _logger, cancellationToken);

                    MapPage? metadataList = string.IsNullOrEmpty(rawResult) ? null : JsonConvert.DeserializeObject<MapPage>(rawResult);
                    if (metadataList != null && metadataList.data.Count == 1)
                    {
                        metadata = MapSearchMetadata.FromMapItem(metadataList.data[0]);
                    }
                }
                catch (Exception e)
                {
                    _logger.ErrorLog($"Failed to get metadata from Z for map '{fileName}': {e.Message}");
                }
            }

            if (metadata == null && _useSynplicity)
            {
                try
                {
                    // Fallback on Syn, once that's up and functional
                    var request = $"{_mapMetadataUrlSyn}/{escapedFileName}";
                    var requestUri = new Uri(request);
                    var rawResult = await HttpUtils.Instance.GetStringAsync(requestUri, (int)timeout.TotalSeconds, _logger, cancellationToken);
                    metadata = string.IsNullOrEmpty(rawResult) ? null : JsonConvert.DeserializeObject<MapSearchMetadata>(rawResult);
                }
                catch (Exception e)
                {
                    _logger.ErrorLog($"Failed to get metadata from Syn for map '{fileName}': {e.Message}");
                }
            }

            // If we found metadata, cache it for later
            if (metadata != null)
            {
                AddToCache(metadata, true);
            }

            // If we didn't get full metadata but had cached metadata, use that since it might be partial
            return metadata ?? cachedMetadata;
        }
    }
}
