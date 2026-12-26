using System;
using SynthRiderzManager.Core.Models;

namespace SynthRiderzManager.Content
{
    /// <summary>
    /// One content object listed in the Synthriderz CDN bucket.
    /// </summary>
    public sealed record CdnContentFile(
        ContentType ContentType,
        int ContentId,
        string Key,
        string FileName,
        long Size,
        string? ETag,
        DateTimeOffset LastModifiedUtc)
    {
        public int MapId => ContentId;
        public int VersionNumber => SynthRiderzManager.Core.MapVersionHelper.GetVersionNumber(FileName);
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
        bool VerifyEtag = false,
        ContentType ContentType = ContentType.Map);

    public static class CdnPublicationFilter
    {
        public static bool ShouldInclude(
            CdnContentStatus status,
            bool includeDrafts,
            bool includeUnpublished) =>
            status.Publication switch
            {
                CdnPublication.Published => true,
                CdnPublication.Removed => true,
                CdnPublication.Draft => includeDrafts,
                CdnPublication.Unpublished => includeUnpublished,
                _ => false,
            };
    }

    public readonly record struct CdnDownloadResult(
        bool Success,
        int ItemsFound,
        int FilesFound,
        int ItemsSelected,
        int FilesSelected,
        long BytesPlanned,
        int Downloaded,
        int Skipped,
        int Failed,
        long BytesDownloaded);

    public static class CdnContentPaths
    {
        public static string GetBucketPrefix(ContentType contentType) => contentType switch
        {
            ContentType.Map => "beatmaps",
            ContentType.Stage => "models/stages",
            ContentType.Avatar => "models/avatars",
            ContentType.Playlist => "playlists",
            _ => throw new ArgumentOutOfRangeException(nameof(contentType), contentType, null),
        };
    }

    public enum CdnFileDownloadOutcome
    {
        Downloaded,
        Skipped,
        Failed,
    }

    public readonly record struct CdnFileDownloadResult(
        CdnFileDownloadOutcome Outcome,
        long Bytes);

    public sealed record CdnInstallPlanItem(
        string Path,
        string Action,
        string? SourcePath = null,
        string? Detail = null);

    public sealed record CdnInstallSkip(string Path, string Reason);
}
