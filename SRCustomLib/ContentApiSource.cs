using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SRTimestampLib;
using SRTimestampLib.Models;

// Avoid annoying warnings in Unity
#nullable enable

namespace SRCustomLib
{
    /// <summary>
    /// Builds Synthriderz collection and item URLs and reads their paged responses. Maps,
    /// stages, avatars, and playlists share the same envelope and differ only by endpoint.
    /// </summary>
    public sealed class ContentApiSource
    {
        public const string DefaultBaseUrl = "https://synthriderz.com";

        private static readonly IReadOnlyDictionary<ContentType, string> EndpointSegments =
            new Dictionary<ContentType, string>
            {
                [ContentType.Map] = "beatmaps",
                [ContentType.Stage] = "stages",
                [ContentType.Avatar] = "avatars",
                [ContentType.Playlist] = "playlists",
            };

        public ContentApiSource(string? baseUrl = null)
        {
            BaseUrl = (string.IsNullOrWhiteSpace(baseUrl) ? DefaultBaseUrl : baseUrl)
                .TrimEnd('/');
        }

        public string BaseUrl { get; }

        public string GetCollectionUrl(ContentType type) =>
            $"{BaseUrl}/api/{GetEndpointSegment(type)}";

        public Uri GetCollectionUri(ContentType type) =>
            new(GetCollectionUrl(type));

        public Uri GetItemUri(ContentType type, int id) =>
            new($"{GetCollectionUrl(type)}/{id}");

        public static string GetEndpointSegment(ContentType type) =>
            EndpointSegments.TryGetValue(type, out var segment)
                ? segment
                : throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown content type");

        public async Task<ContentPage<T>?> GetPageAsync<T>(
            ContentType type,
            int pageSize,
            int pageIndex,
            string sort,
            JObject? searchFilter,
            ISRLogHandler logger,
            CancellationToken cancellationToken,
            int timeoutSec = 3)
            where T : class
        {
            if (pageSize <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(pageSize));
            }
            if (pageIndex <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(pageIndex));
            }

            string query =
                $"sort={Uri.EscapeDataString(sort)}&limit={pageSize}&page={pageIndex}";
            if (searchFilter != null)
            {
                query += $"&s={searchFilter.ToString(Formatting.None)}";
            }

            var requestUri = new Uri($"{GetCollectionUrl(type)}?{query}");
            string? rawPage = await HttpUtils.Instance.GetStringAsync(
                requestUri,
                timeoutSec,
                logger,
                cancellationToken);
            if (string.IsNullOrEmpty(rawPage))
            {
                logger.ErrorLog($"Failed to get {type} page {pageIndex} at {requestUri}");
                return null;
            }

            try
            {
                return JsonConvert.DeserializeObject<ContentPage<T>>(rawPage);
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Failed to deserialize {type} page: {e.Message}");
                return null;
            }
        }
    }
}
