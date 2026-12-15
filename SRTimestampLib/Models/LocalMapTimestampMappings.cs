using System;
using System.Collections.Generic;
using Newtonsoft.Json;

#if UNITY_2021_3_OR_NEWER
using UnityEngine;
#endif

namespace SRTimestampLib.Models
{
    /// <summary>
    /// All known map -> timestamp mappings that can be applied offline, without the Z site
    /// </summary>
    [Serializable]
    public class LocalMapTimestampMappings
    {
        public List<MapItem> MapTimestamps = new();

        [JsonIgnore]
        private Dictionary<string, DateTime> _hashToDateModifiedUtc = new(StringComparer.OrdinalIgnoreCase);

        [JsonIgnore]
        private Dictionary<string, DateTime> _filenameToDateModifiedUtc = new(StringComparer.OrdinalIgnoreCase);

        public void Add(MapItem mapTimestamp)
        {
            if (string.IsNullOrEmpty(mapTimestamp.hash))
                return;

            MapTimestamps.Add(mapTimestamp);
            AddLookup(mapTimestamp.hash, mapTimestamp.filename, mapTimestamp.GetPublishedAtUtc());
        }

        /// <summary>
        /// Adds an entry from the compact mapping format written by SRTimestampFileGen.
        /// </summary>
        public void Add(MapTimestamp mapTimestamp)
        {
            if (string.IsNullOrEmpty(mapTimestamp.hash))
                return;

            DateTime? dateModifiedUtc = null;
            if (mapTimestamp.modified_time > 0 &&
                mapTimestamp.modified_time <= DateTimeOffset.MaxValue.ToUnixTimeSeconds())
            {
                dateModifiedUtc = DateTime.UnixEpoch.AddSeconds(mapTimestamp.modified_time);
            }

            MapTimestamps.Add(new MapItem
            {
                hash = mapTimestamp.hash,
                filename = mapTimestamp.filename,
                published_at = dateModifiedUtc?.ToString("O"),
            });
            AddLookup(mapTimestamp.hash, mapTimestamp.filename, dateModifiedUtc);
        }

        private void AddLookup(string hash, string? filename, DateTime? dateModifiedUtc)
        {
            if (!dateModifiedUtc.HasValue)
                return;

            if (_hashToDateModifiedUtc.TryGetValue(hash, out var hashDateModified))
            {
                Debug.LogError($"Duplicate entry in file for hash {hash}. Times are {dateModifiedUtc.Value} and {hashDateModified}");
                return;
            }
            _hashToDateModifiedUtc.Add(hash, dateModifiedUtc.Value);

            if (string.IsNullOrEmpty(filename))
                return;

            if (_filenameToDateModifiedUtc.TryGetValue(filename, out var filenameDateModified))
            {
                Debug.LogError($"Duplicate entry in file for filename {filename}. Times are {dateModifiedUtc.Value} and {filenameDateModified}");
                return;
            }
            _filenameToDateModifiedUtc.Add(filename, dateModifiedUtc.Value);
        }

        public bool TryGetDateModified(string hash, out DateTime dateModified)
        {
            return _hashToDateModifiedUtc.TryGetValue(hash, out dateModified);
        }

        public bool TryGetPublishedAtForFilename(string filename, out DateTime dateModified)
        {
            return _filenameToDateModifiedUtc.TryGetValue(filename, out dateModified);
        }
    }
}
