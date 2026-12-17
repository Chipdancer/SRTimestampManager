using System;

// Avoid annoying warnings in Unity
#nullable enable

namespace SRTimestampLib.Models
{
    /// <summary>
    /// Per-file timestamp values. Capability belongs to the storage root, not the file.
    /// </summary>
    public sealed class TimestampState
    {
        public DateTime? DesiredTimestampUtc { get; set; }
        public DateTime? FilesystemTimestampUtc { get; set; }
        public DateTime? FilesystemTimestampSetAtUtc { get; set; }
        public DateTime? SynthDbTimestampUtc { get; set; }
        public DateTime? SynthDbTimestampAppliedAtUtc { get; set; }
        public string State { get; set; } = TimestampStates.Unknown;
        public DateTime? LastTimestampCheckUtc { get; set; }
    }

    public static class TimestampStates
    {
        public const string Pending = "pending";
        public const string Applied = "applied";
        public const string Failed = "failed";
        public const string Stale = "stale";
        public const string SynthDbOnly = "synthdb_only";
        public const string Unknown = "unknown";
    }
}
