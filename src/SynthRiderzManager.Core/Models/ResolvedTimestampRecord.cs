using System;
using System.IO;

namespace SynthRiderzManager.Core.Models
{
    /// <summary>
    /// The first timestamp ever chosen for a specific content file. The record is written
    /// once and never replaced, so later API or archive changes cannot move the file again.
    /// </summary>
    public sealed class ResolvedTimestampRecord
    {
        public string TimestampKey { get; set; } = "";
        public string ContentKey { get; set; } = "";
        public ContentType ContentType { get; set; }
        public int SiteId { get; set; }
        public string? Hash { get; set; }
        public string? FileName { get; set; }
        public DateTime TimestampUtc { get; set; }
        public string Source { get; set; } = TimestampSources.None;
        public DateTime ResolvedAtUtc { get; set; }

        public static string? CreateKey(
            ContentType contentType,
            int siteId,
            string? hash,
            string? fileName)
        {
            string contentKey = siteId > 0
                ? DownloadPolicy.FormatContentKey(contentType, siteId)
                : $"{contentType.ToString().ToLowerInvariant()}:unknown";
            var identity = new List<string>();
            if (!string.IsNullOrWhiteSpace(hash))
            {
                identity.Add("hash:" + hash.Trim().ToLowerInvariant());
            }
            if (!string.IsNullOrWhiteSpace(fileName))
            {
                identity.Add("file:" + Path.GetFileName(fileName).ToLowerInvariant());
            }
            return identity.Count == 0 ? null : $"{contentKey}|{string.Join("|", identity)}";
        }

        public static ResolvedTimestampRecord? Create(
            ContentType contentType,
            int siteId,
            string? hash,
            string? fileName,
            DateTime timestampUtc,
            string source,
            DateTime resolvedAtUtc)
        {
            string? key = CreateKey(contentType, siteId, hash, fileName);
            if (key == null)
            {
                return null;
            }

            return new ResolvedTimestampRecord
            {
                TimestampKey = key,
                ContentKey = siteId > 0
                    ? DownloadPolicy.FormatContentKey(contentType, siteId)
                    : $"{contentType.ToString().ToLowerInvariant()}:unknown",
                ContentType = contentType,
                SiteId = siteId,
                Hash = string.IsNullOrWhiteSpace(hash) ? null : hash.Trim(),
                FileName = string.IsNullOrWhiteSpace(fileName) ? null : Path.GetFileName(fileName),
                TimestampUtc = timestampUtc,
                Source = source,
                ResolvedAtUtc = resolvedAtUtc,
            };
        }
    }
}
