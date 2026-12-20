using System;

namespace SRCustomLib
{
    /// <summary>
    /// One object listed in the Synthriderz CDN bucket.
    /// </summary>
    public sealed record CdnBeatmapFile(
        int MapId,
        string Key,
        string FileName,
        long Size,
        string? ETag,
        DateTimeOffset LastModifiedUtc)
    {
        public int VersionNumber => SRTimestampLib.MapVersionHelper.GetVersionNumber(FileName);
    }

    public sealed record CdnDownloadOptions(
        string OutputDirectory,
        bool DryRun = false,
        bool Overwrite = false,
        bool LatestVersionOnly = true,
        bool IncludeDrafts = false,
        bool IncludeUnpublished = false,
        int? StartId = null,
        int? EndId = null,
        int MaxConcurrentDownloads = 4,
        int TimeoutSeconds = 120,
        bool VerifyEtag = false);

    public static class CdnPublicationFilter
    {
        public static bool ShouldInclude(
            CdnMapStatus status,
            bool includeDrafts,
            bool includeUnpublished) =>
            status.Publication switch
            {
                CdnMapPublication.Published => true,
                CdnMapPublication.Removed => true,
                CdnMapPublication.Draft => includeDrafts,
                CdnMapPublication.Unpublished => includeUnpublished,
                _ => false,
            };
    }

    public readonly record struct CdnDownloadResult(
        bool Success,
        int MapsFound,
        int FilesFound,
        int MapsSelected,
        int FilesSelected,
        long BytesPlanned,
        int Downloaded,
        int Skipped,
        int Failed,
        long BytesDownloaded);

    public enum CdnFileDownloadOutcome
    {
        Downloaded,
        Skipped,
        Failed,
    }

    public readonly record struct CdnFileDownloadResult(
        CdnFileDownloadOutcome Outcome,
        long Bytes);
}
