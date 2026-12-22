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
        public TimestampState? Timestamp { get; set; }
    }
}
