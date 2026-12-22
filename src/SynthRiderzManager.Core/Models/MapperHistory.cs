using System;

// Avoid annoying warnings in Unity
#nullable enable

namespace SynthRiderzManager.Core.Models
{
    /// <summary>
    /// One day of public mapper values. Identity is the site user ID.
    /// </summary>
    public sealed class MapperSnapshot
    {
        public int UserId { get; set; }
        public string? Username { get; set; }
        public int MapperId { get; set; }
        public int BeatmapCount { get; set; }
        public int PlayCount { get; set; }
        public int PlayCountDaily { get; set; }
        public int DownloadCount { get; set; }
        public int UpvoteCount { get; set; }
        public int DownvoteCount { get; set; }
        public int VoteDiff { get; set; }
        public double? Rating { get; set; }
        public string? Score { get; set; }
        public bool IsCurated { get; set; }
        public bool IsHot { get; set; }
        public DateTime? LastBeatmapAtUtc { get; set; }
        public DateTime? CuratedQualifiedAtUtc { get; set; }
        public DateTime BucketStartUtc { get; set; }
        public DateTime ObservedAtUtc { get; set; }
        public DateTime LastObservedAtUtc { get; set; }
    }
}
