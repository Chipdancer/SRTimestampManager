using System;
using System.Globalization;
using Newtonsoft.Json;

namespace SRTimestampLib.Models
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
        public DateTime FetchedAtUtc { get; set; }
        public string? MetadataJson { get; set; }

        public static ContentMetadataSnapshot FromContentItem(
            ContentItem item,
            ContentType type,
            DateTime fetchedAtUtc)
        {
            if (item == null)
            {
                throw new ArgumentNullException(nameof(item));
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
