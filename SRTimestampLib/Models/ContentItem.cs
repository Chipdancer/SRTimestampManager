using System;
using System.Globalization;

// Avoid annoying warnings in Unity
#nullable enable

namespace SRTimestampLib.Models
{
    /// <summary>
    /// Fields shared by every Synthriderz content record. Map-specific fields stay on
    /// <see cref="MapItem"/>.
    /// </summary>
    public class ContentItem
    {
        public int id { get; set; }
        public bool published { get; set; }
        public string? hash { get; set; }
        public string? download_url { get; set; }
        public string? published_at { get; set; }
        public string? created_at { get; set; }
        public string? updated_at { get; set; }
        public string? uploaded_at { get; set; }
        public string? filename { get; set; }
        public User? user { get; set; }

        public DateTime? GetPublishedAtUtc()
        {
            // Example: 2023-01-20T04:54:13.807Z, given in UTC
            DateTime publishedAtUtc;
            if (DateTime.TryParse(published_at, out publishedAtUtc))
            {
                return publishedAtUtc;
            }

            return null;
        }

        public DateTime? GetBestAvailableTimestampUtc() =>
            GetTimestampUtc(published_at) ??
            GetTimestampUtc(updated_at) ??
            GetTimestampUtc(created_at) ??
            GetTimestampUtc(uploaded_at);

        protected static DateTime? GetTimestampUtc(string? timestamp)
        {
            if (!DateTimeOffset.TryParse(timestamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
            {
                return null;
            }

            return parsed.UtcDateTime;
        }
    }
}
