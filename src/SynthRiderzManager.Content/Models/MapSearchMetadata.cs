using System;
using System.Collections.Generic;
using System.Linq;
using SynthRiderzManager.Core.Models;
#if !UNITY_6000_2_OR_NEWER
using MemoryPack;
#endif

// Avoid annoying warnings in Unity
#nullable enable

namespace SynthRiderzManager.Content.Models
{
    /// <summary>
    /// Information about a custom map, used for search/filter
    /// </summary>
#if UNITY_6000_2_OR_NEWER
    [Serializable]
#else
    [MemoryPackable]
#endif
    public partial class MapSearchMetadata
    {
        public string? FileName { get; set; }
        public string? DownloadedPath { get; set; }
        public string? Hash { get; set; }

        public string? MapName { get; set; }
        public string? SongArtist { get; set; }
        public string? Duration { get; set; }
        public string? Mapper { get; set; }
        public bool BeatSaberConvert { get; set; }
        public bool Automapper { get; set; }
        public long PublishedAtTimestampSec { get; set; }
        public List<string>? SupportedDifficulties { get; set; }

        public static MapSearchMetadata Merge(MapSearchMetadata existing, MapSearchMetadata incoming)
        {
            incoming.FileName = string.IsNullOrWhiteSpace(incoming.FileName)
                ? existing.FileName
                : incoming.FileName;
            incoming.DownloadedPath = string.IsNullOrWhiteSpace(incoming.DownloadedPath)
                ? existing.DownloadedPath
                : incoming.DownloadedPath;
            incoming.Hash = string.IsNullOrWhiteSpace(incoming.Hash)
                ? existing.Hash
                : incoming.Hash;
            incoming.MapName = string.IsNullOrWhiteSpace(incoming.MapName)
                ? existing.MapName
                : incoming.MapName;
            incoming.SongArtist = string.IsNullOrWhiteSpace(incoming.SongArtist)
                ? existing.SongArtist
                : incoming.SongArtist;
            incoming.Duration = string.IsNullOrWhiteSpace(incoming.Duration)
                ? existing.Duration
                : incoming.Duration;
            incoming.Mapper = string.IsNullOrWhiteSpace(incoming.Mapper)
                ? existing.Mapper
                : incoming.Mapper;
            incoming.BeatSaberConvert |= existing.BeatSaberConvert;
            incoming.Automapper |= existing.Automapper;
            if (incoming.PublishedAtTimestampSec <= 0)
            {
                incoming.PublishedAtTimestampSec = existing.PublishedAtTimestampSec;
            }
            if (incoming.SupportedDifficulties == null || incoming.SupportedDifficulties.Count == 0)
            {
                incoming.SupportedDifficulties = existing.SupportedDifficulties;
            }
            return incoming;
        }

        public static MapSearchMetadata FromMapItem(MapItem mapItem)
        {
            DateTime publishedAtTime = mapItem.GetPublishedAtUtc() ?? DateTime.UnixEpoch;
            return new MapSearchMetadata
            {
                FileName = mapItem.filename,
                Hash = mapItem.hash,
                MapName = mapItem.title,
                Mapper = mapItem.mapper,
                Duration = mapItem.duration,
                SongArtist = mapItem.artist,
                BeatSaberConvert = mapItem.beat_saber_convert,
                Automapper = mapItem.automapper,
                PublishedAtTimestampSec = (long)(publishedAtTime - DateTime.UnixEpoch).TotalSeconds,
                SupportedDifficulties = (mapItem.difficulties ?? Array.Empty<string>()).Where(diff => !string.IsNullOrEmpty(diff)).ToList(),
            };
        }
    }
}
