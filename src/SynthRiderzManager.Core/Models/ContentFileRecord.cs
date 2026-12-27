using System;

namespace SynthRiderzManager.Core.Models
{
    /// <summary>
    /// A local file that belongs to a site content item. Maps keep their richer
    /// MapMetadata records; this record covers stages, avatars, and playlists.
    /// </summary>
    public class ContentFileRecord
    {
        public string ContentKey { get; set; } = "";
        public string VoteIdentityId { get; set; } = "";
        public string FileRole { get; set; } = "";
        public ContentType ContentType { get; set; }
        public int ContentId { get; set; }
        public string FilePath { get; set; } = "";
        public string Sha256 { get; set; } = "";
        public string Md5 { get; set; } = "";
        public long Length { get; set; }
        public long LastWriteTimeUtcTicks { get; set; }
        public string Status { get; set; } = "installed";
        public bool IsPrimary { get; set; }
        public DateTime FirstSeenAtUtc { get; set; }
        public DateTime LastSeenAtUtc { get; set; }
        public string? NormalizedFilename { get; set; }
        public string? FirstSha256 { get; set; }
        public DateTime? FirstDownloadedAtUtc { get; set; }
        public StageTemplateVersion StageTemplateVersion { get; set; }
        public string? StageTemplateSource { get; set; }
        public int? StageVersion { get; set; }
        public string? StagePlatform { get; set; }
        public string? StageVariant { get; set; }
        public TimestampState? Timestamp { get; set; }
    }
}
