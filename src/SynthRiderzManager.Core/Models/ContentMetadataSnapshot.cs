using System;
using System.Globalization;
using Newtonsoft.Json;
using SynthRiderzManager.Core;

namespace SynthRiderzManager.Core.Models
{
    /// <summary>
    /// The latest site metadata observed for one content item. Shared across installations.
    /// </summary>
    public sealed class ContentMetadataSnapshot
    {
        public string ContentKey { get; set; } = "";
        public ContentType ContentType { get; set; }
        public int SiteId { get; set; }
        public int SiteVersion { get; set; }
        public string? SiteHash { get; set; }
        public bool Published { get; set; }
        public bool IsDraft { get; set; }
        public bool BeatSaberConvert { get; set; }
        public bool Automapper { get; set; }
        public string? Title { get; set; }
        public string? Name { get; set; }
        public string? Artist { get; set; }
        public string? Mapper { get; set; }
        public string? Duration { get; set; }
        public string? Difficulties { get; set; }
        public string? Filename { get; set; }
        public string? FilenameOriginal { get; set; }
        public string? Description { get; set; }
        public string? YoutubeUrl { get; set; }
        public string? CoverUrl { get; set; }
        public int CoverVersion { get; set; }
        public int DownloadCount { get; set; }
        public int UpvoteCount { get; set; }
        public int DownvoteCount { get; set; }
        public int VoteDiff { get; set; }
        public string? Score { get; set; }
        public string? Rating { get; set; }
        public int UserId { get; set; }
        public string? Username { get; set; }
        public DateTime? PublishedAtUtc { get; set; }
        public DateTime? UpdatedAtUtc { get; set; }
        public DateTime? CreatedAtUtc { get; set; }
        public DateTime? UploadedAtUtc { get; set; }
        public DateTime? CdnLastModifiedUtc { get; set; }
        public DateTime? CdnNewestLastModifiedUtc { get; set; }
        public string? CdnETag { get; set; }
        public long? CdnSize { get; set; }
        public string? CdnFileName { get; set; }
        public string? NormalizedFilename { get; set; }
        public string? DownloadOrigin { get; set; }
        public string? FirstDownloadSha256 { get; set; }
        public DateTime? FirstDownloadedAtUtc { get; set; }
        public StageTemplateVersion StageTemplateVersion { get; set; }
        public string? StageTemplateSource { get; set; }
        public int? StageVersion { get; set; }
        public string? StagePlatform { get; set; }
        public string? StageVariant { get; set; }
        public DateTime FetchedAtUtc { get; set; }
        public string? MetadataJson { get; set; }

        public ContentMetadataSnapshot Clone() =>
            (ContentMetadataSnapshot)MemberwiseClone();

        public MapItem ToMapItem() => new()
        {
            id = SiteId,
            version = SiteVersion,
            hash = SiteHash,
            filename = Filename,
            filename_original = FilenameOriginal,
            title = Title,
            name = Name,
            artist = Artist,
            mapper = Mapper,
            duration = Duration,
            difficulties = string.IsNullOrWhiteSpace(Difficulties)
                ? null
                : Difficulties.Split(',', StringSplitOptions.RemoveEmptyEntries),
            description = Description,
            youtube_url = YoutubeUrl,
            cover_url = CoverUrl,
            cover_version = CoverVersion,
            download_count = DownloadCount,
            upvote_count = UpvoteCount,
            downvote_count = DownvoteCount,
            vote_diff = VoteDiff,
            score = Score,
            rating = Rating,
            user = UserId > 0
                ? new User { id = UserId, username = Username }
                : null,
            published = Published,
            is_draft = IsDraft,
            beat_saber_convert = BeatSaberConvert,
            automapper = Automapper,
            published_at = PublishedAtUtc?.ToString("O"),
            updated_at = UpdatedAtUtc?.ToString("O"),
            created_at = CreatedAtUtc?.ToString("O"),
            uploaded_at = UploadedAtUtc?.ToString("O"),
        };

        public static ContentMetadataSnapshot FromContentItem(
            ContentItem item,
            ContentType type,
            DateTime fetchedAtUtc)
        {
            if (item == null)
            {
                throw new ArgumentNullException(nameof(item));
            }

            string sourceName = item.filename_original ?? item.filename ?? "";
            StageFileParts stageParts = StageFileIdentity.Parse(sourceName, item.version);
            StageTemplateVersion stageTemplate = StageTemplateVersion.Unknown;
            string? stageTemplateSource = null;
            if (item is StageItem stage)
            {
                stageTemplate = StageFileIdentity.ResolveTemplate(
                    stage.legacy,
                    sourceName,
                    ParseTimestamp(stage.published_at) ??
                        ParseTimestamp(stage.created_at),
                    isCurrentApiFile: true,
                    out string source);
                stageTemplateSource = source;
            }

            return new ContentMetadataSnapshot
            {
                ContentKey = DownloadPolicy.FormatContentKey(type, item.id),
                ContentType = type,
                SiteId = item.id,
                SiteVersion = item.version,
                SiteHash = item.hash,
                Published = item.published,
                IsDraft = item.is_draft,
                BeatSaberConvert = item is MapItem map && map.beat_saber_convert,
                Automapper = item is MapItem automapperMap && automapperMap.automapper,
                Title = (item as MapItem)?.title,
                Name = item.name,
                Artist = (item as MapItem)?.artist,
                Mapper = (item as MapItem)?.mapper,
                Duration = (item as MapItem)?.duration,
                Difficulties = item is MapItem difficultyMap
                    ? string.Join(",", difficultyMap.difficulties ?? Array.Empty<string>())
                    : null,
                Filename = item.filename,
                FilenameOriginal = item.filename_original,
                NormalizedFilename = type == ContentType.Map
                    ? item.filename
                    : ContentFileNameBuilder.Build(type, item, sourceName),
                DownloadOrigin = "api",
                Description = item.description,
                YoutubeUrl = item.youtube_url,
                CoverUrl = item.cover_url,
                CoverVersion = item.cover_version,
                DownloadCount = item.download_count,
                UpvoteCount = item.upvote_count,
                DownvoteCount = item.downvote_count,
                VoteDiff = item.vote_diff,
                Score = item.score,
                Rating = item.rating,
                UserId = item.user?.id ?? 0,
                Username = item.user?.username,
                PublishedAtUtc = ParseTimestamp(item.published_at),
                UpdatedAtUtc = ParseTimestamp(item.updated_at),
                CreatedAtUtc = ParseTimestamp(item.created_at),
                UploadedAtUtc = ParseTimestamp(item.uploaded_at),
                StageVersion = item is StageItem ? item.version : null,
                StagePlatform = item is StageItem ? stageParts.Platform : null,
                StageVariant = item is StageItem ? stageParts.Variant : null,
                StageTemplateVersion = stageTemplate,
                StageTemplateSource = stageTemplateSource,
                FetchedAtUtc = fetchedAtUtc,
                MetadataJson = JsonConvert.SerializeObject(item, Formatting.None),
            };
        }

        public static DateTime? ParseTimestamp(string? value)
        {
            if (!DateTimeOffset.TryParse(
                    value,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var parsed))
            {
                return null;
            }

            return parsed.UtcDateTime;
        }
    }
}
