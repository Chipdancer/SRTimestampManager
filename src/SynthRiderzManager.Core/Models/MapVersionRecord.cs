using System;

namespace SynthRiderzManager.Core.Models
{
    public sealed class MapVersionRecord
    {
        public string VersionId { get; set; } = "";
        public string ContentKey { get; set; } = "";
        public int SiteId { get; set; }
        public string Hash { get; set; } = "";
        public int VersionNumber { get; set; }
        public string FilePath { get; set; } = "";
        public string FileName { get; set; } = "";
        public string FolderState { get; set; } = ArchiveFolders.Active;
        public bool IsActive { get; set; } = true;
        public DateTime FirstSeenAtUtc { get; set; }
        public DateTime LastSeenAtUtc { get; set; }
        public DateTime StateChangedAtUtc { get; set; }
        public string? ReplacedByPath { get; set; }
    }

    public sealed class MapVersionEvent
    {
        public string VersionId { get; set; } = "";
        public string FromState { get; set; } = "";
        public string ToState { get; set; } = "";
        public DateTime ChangedAtUtc { get; set; }
        public string? Reason { get; set; }
    }

    public static class ArchiveFolders
    {
        public const string Active = "active";
        public const string OldDrafts = "OLD_DRAFTS";
        public const string OldVersions = "OLD_VERSIONS";
        public const string Unpublished = "UNPUBLISHED";
        public const string Removed = "REMOVED";
        public const string Private = "PRIVATE";
        public const string Deleted = "deleted";

        public static readonly string[] All =
        {
            OldDrafts,
            OldVersions,
            Unpublished,
            Removed,
            Private,
        };

        public static bool IsMoveOnly(string folder) =>
            string.Equals(folder, OldDrafts, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(folder, OldVersions, StringComparison.OrdinalIgnoreCase);

        public static bool IsCopyOnly(string folder) =>
            string.Equals(folder, Unpublished, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(folder, Private, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(folder, Removed, StringComparison.OrdinalIgnoreCase);
    }
}
