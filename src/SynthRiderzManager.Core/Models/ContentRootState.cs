using System;

// Avoid annoying warnings in Unity
#nullable enable

namespace SynthRiderzManager.Core.Models
{
    /// <summary>
    /// Capabilities of one content root. Timestamp support belongs to the storage target,
    /// not to individual files.
    /// </summary>
    public sealed class ContentRootState
    {
        public string RootPath { get; set; } = "";
        public string Layout { get; set; } = "unknown";
        public string? VolumeId { get; set; }
        public string? FilesystemType { get; set; }
        public string TimestampCapability { get; set; } = TimestampCapabilities.Unknown;
        public DateTime? TimestampProbeAtUtc { get; set; }
        public string? TimestampProbeResult { get; set; }
        public string SqliteJournalMode { get; set; } = "unknown";
        public bool AtomicRenameSupported { get; set; }
        public DateTime? AtomicRenameProbeAtUtc { get; set; }
    }

    public static class TimestampCapabilities
    {
        public const string Supported = "supported";
        public const string Unsupported = "unsupported";
        public const string Unknown = "unknown";
    }
}
