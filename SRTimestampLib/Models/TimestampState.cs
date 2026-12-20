using System;

// Avoid annoying warnings in Unity
#nullable enable

namespace SRTimestampLib.Models
{
    /// <summary>
    /// Per-file timestamp values and the provenance of each value. Capability belongs to
    /// the storage root, not the file.
    /// </summary>
    public sealed class TimestampState
    {
        public DateTime? DesiredTimestampUtc { get; set; }
        public string DesiredTimestampSource { get; set; } = TimestampSources.None;
        public DateTime? ResolvedTimestampUtc { get; set; }
        public string? ResolvedTimestampSource { get; set; }
        public DateTime? ResolvedTimestampAtUtc { get; set; }
        public DateTime? SitePublishedAtUtc { get; set; }
        public DateTime? SiteUpdatedAtUtc { get; set; }
        public DateTime? SiteCreatedAtUtc { get; set; }
        public DateTime? SiteUploadedAtUtc { get; set; }
        public DateTime? SiteMetadataFetchedAtUtc { get; set; }
        public DateTime? CdnLastModifiedUtc { get; set; }
        public DateTime? LocalMappingTimestampUtc { get; set; }
        public DateTime? ArchiveMetadataTimestampUtc { get; set; }
        public string? ArchiveMetadataSource { get; set; }
        public string? ArchiveMetadataField { get; set; }
        public bool ArchiveMetadataPresent { get; set; }
        public bool ArchiveMetadataRejected { get; set; }
        public bool? ArchiveMetadataMatchesApiUploadedAt { get; set; }
        public double? ArchiveMetadataDeltaSeconds { get; set; }
        public bool ArchiveMetadataEncrypted { get; set; }
        public DateTime? ArchiveTrackDataTimestampUtc { get; set; }
        public string? ArchiveTrackDataEntry { get; set; }
        public DateTime? ArchiveFallbackTimestampUtc { get; set; }
        public string? ArchiveFallbackSource { get; set; }
        public string? ArchiveFallbackEntry { get; set; }
        public DateTime? ArchiveFallbackComputedAtUtc { get; set; }
        public bool PublicationStatusUnknown { get; set; }
        public string? SynthDbTable { get; set; }
        public string? SynthDbColumn { get; set; }
        public string? SynthDbKey { get; set; }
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
        public const string Tracked = "tracked";
        public const string Unknown = "unknown";
    }

    public static class TimestampSources
    {
        public const string SitePublishedAt = "site_published_at";
        public const string SiteUpdatedAt = "site_updated_at";
        public const string SiteCreatedAt = "site_created_at";
        public const string SiteUploadedAt = "site_uploaded_at";
        public const string SynthriderzMetaUploadedAt = "synthriderz_meta_uploaded_at";
        public const string ArchiveTrackDataMtime = "archive_track_data_mtime";
        public const string LocalMapping = "local_mapping";
        public const string CdnLastModified = "cdn_last_modified";
        public const string SynthDbDateCreated = "synthdb_date_created";
        public const string ArchiveFallbackLatest = "archive_fallback_latest";
        public const string IdFallback = "id_fallback";
        public const string None = "none";
    }
}
