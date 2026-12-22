using System;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

// Avoid annoying warnings in Unity
#nullable enable

namespace SynthRiderzManager.Core.Models
{
    /// <summary>
    /// One site version of one content item. Votes attach here, not to a local file hash.
    /// </summary>
    public sealed class VoteIdentity
    {
        public string VoteIdentityId { get; set; } = "";
        public string ContentKey { get; set; } = "";

        [JsonConverter(typeof(StringEnumConverter))]
        public ContentType ContentType { get; set; }

        public int SiteId { get; set; }
        public int SiteVersion { get; set; }
        public string? SiteHash { get; set; }
        public string? SiteUpdatedAtUtc { get; set; }
        public DateTime FirstSeenAtUtc { get; set; }
        public DateTime LastSeenAtUtc { get; set; }
        public bool IsCurrent { get; set; }
    }

    /// <summary>
    /// One day of public vote values for a vote identity.
    /// </summary>
    public sealed class VoteHistoryBucket
    {
        public string ContentKey { get; set; } = "";
        public string VoteIdentityId { get; set; } = "";
        public DateTime BucketStartUtc { get; set; }
        public int UpvoteCount { get; set; }
        public int DownvoteCount { get; set; }
        public int VoteDiff { get; set; }
        public int DownloadCount { get; set; }
        public double? Rating { get; set; }
        public string? Score { get; set; }
        public DateTime PreviousCheckedAtUtc { get; set; }
        public DateTime ObservedAtUtc { get; set; }
        public DateTime LastObservedAtUtc { get; set; }
    }

    public static class VoteIdentityKey
    {
        public static string Create(
            string contentKey,
            int siteVersion,
            string? siteHash,
            string? siteUpdatedAtUtc)
        {
            string identity = string.Join(
                "|",
                contentKey,
                siteVersion.ToString(),
                siteHash ?? "",
                siteUpdatedAtUtc ?? "");
            return Convert.ToHexString(
                    SHA256.HashData(Encoding.UTF8.GetBytes(identity)))
                .ToLowerInvariant();
        }

        public static DateTime GetBucketStartUtc(DateTime observedAtUtc) =>
            DateTime.SpecifyKind(observedAtUtc.Date, DateTimeKind.Utc);
    }
}
