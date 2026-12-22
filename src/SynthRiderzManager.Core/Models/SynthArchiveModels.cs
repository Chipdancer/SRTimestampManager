using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SynthRiderzManager.Core.Models
{
    public sealed class SynthriderzMetadata
    {
        public int Id { get; set; } = -1;
        public string? Hash { get; set; }
        public DateTime? UploadedAtUtc { get; set; }
        public DateTime? PublishedAtUtc { get; set; }
        public DateTime? CreatedAtUtc { get; set; }
        public DateTime? UpdatedAtUtc { get; set; }
        public string? TimestampField { get; set; }

        [JsonExtensionData]
        public Dictionary<string, JToken>? AdditionalData { get; set; }
    }

    public sealed class BeatmapMetadata
    {
        public string? Name { get; set; }
        public string? Artist { get; set; }
        public string? Mapper { get; set; }
        public string? Duration { get; set; }
        public string? Bpm { get; set; }
        public string? Difficulties { get; set; }
        public string? Mode { get; set; }
        public string? Cover { get; set; }
        public string? Audio { get; set; }
        public string? Notes { get; set; }
        public string? Obstacles { get; set; }
        public string? Events { get; set; }
        public string? Preview { get; set; }
        public string? Tags { get; set; }
        public string? Version { get; set; }
        public DateTime? DateUtc { get; set; }
        public string? DateField { get; set; }
        public DateTime? ModifiedTimeUtc { get; set; }

        [JsonExtensionData]
        public Dictionary<string, JToken>? AdditionalData { get; set; }
    }

    public sealed class SynthArchiveEntryInfo
    {
        public string Name { get; set; } = "";
        public long Length { get; set; }
        public long CompressedLength { get; set; }
        public DateTime? EntryTimestampUtc { get; set; }
        public bool Encrypted { get; set; }
        public string? EncryptionMethod { get; set; }
        public bool Readable { get; set; }
        public string? JsonDateField { get; set; }
        public DateTime? JsonDateUtc { get; set; }
    }

    public sealed class SynthArchiveInfo
    {
        public List<SynthArchiveEntryInfo> Entries { get; set; } = new();
        public SynthriderzMetadata? SynthriderzMetadata { get; set; }
        public BeatmapMetadata? BeatmapMetadata { get; set; }
        public bool MetadataPresent { get; set; }
        public bool MetadataEncrypted { get; set; }
        public DateTime? MetadataTimestampUtc { get; set; }
        public string? MetadataTimestampField { get; set; }
        public DateTime? NewestOtherTimestampUtc { get; set; }
        public string? NewestOtherTimestampEntry { get; set; }
        public string? NewestOtherTimestampField { get; set; }
        public DateTime? TrackDataTimestampUtc { get; set; }
        public string? TrackDataEntry { get; set; }
        public DateTime? FallbackTimestampUtc { get; set; }
        public string? FallbackSource { get; set; }
        public string? FallbackEntry { get; set; }
        public string? FallbackField { get; set; }
        public DateTime ComputedAtUtc { get; set; }
        public bool PasswordSupplied { get; set; }
    }

    public sealed class ArchiveTimestampInfo
    {
        public DateTime? TimestampUtc { get; set; }
        public DateTime? MetadataTimestampUtc { get; set; }
        public string Source { get; set; } = TimestampSources.None;
        public string? Field { get; set; }
        public string? Entry { get; set; }
        public bool MetadataPresent { get; set; }
        public bool MetadataEncrypted { get; set; }
        public bool MetadataRejected { get; set; }
        public DateTime? OtherTimestampUtc { get; set; }
        public string? OtherTimestampEntry { get; set; }
        public string? OtherTimestampField { get; set; }
        public DateTime? TrackDataTimestampUtc { get; set; }
        public string? TrackDataEntry { get; set; }
        public bool? MatchesApiUploadedAt { get; set; }
        public double? DeltaSeconds { get; set; }
        public DateTime ComputedAtUtc { get; set; }
    }
}
