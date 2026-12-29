using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;

// Avoid annoying warnings in Unity
#nullable enable

namespace SynthRiderzManager.Content
{
    /// <summary>
    /// Builds Synthriderz collection and item URLs and reads their paged responses. Maps,
    /// stages, avatars, and playlists share the same envelope and differ only by endpoint.
    /// </summary>
    public readonly record struct ContentItemResult<T>(
        bool Success,
        bool NotFound,
        T? Item,
        HttpStatusCode? StatusCode)
        where T : class;

    public sealed class ContentApiSource
    {
        public const string DefaultBaseUrl = "https://synthriderz.com";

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

        public Uri GetMapperCollectionUri() => new($"{BaseUrl}/api/beatmappers");

        public static string GetEndpointSegment(ContentType type) =>
            ContentTypeCatalog.Get(type).ApiSegment;

        public static bool UsesPagedEnvelope(ContentType type) =>
            ContentTypeCatalog.Get(type).ApiUsesPagedEnvelope;

        public async Task<List<T>?> GetItemsAsync<T>(
            ContentType type,
            ILogHandler logger,
            CancellationToken cancellationToken,
            int timeoutSec = 3)
            where T : class
        {
            if (UsesPagedEnvelope(type))
            {
                throw new ArgumentException($"{type} uses a paged envelope", nameof(type));
            }

            var requestUri = ContentTypeCatalog.Get(type).ApiUsesJoinFiles
                ? new Uri($"{GetCollectionUrl(type)}?join=files&join=files.file")
                : GetCollectionUri(type);
            string? rawItems = await HttpUtils.Instance.GetStringAsync(
                requestUri,
                timeoutSec,
                logger,
                cancellationToken);
            if (string.IsNullOrEmpty(rawItems))
            {
                logger.ErrorLog($"Failed to get {type} items at {requestUri}");
                return null;
            }

            try
            {
                return JsonConvert.DeserializeObject<List<T>>(rawItems);
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Failed to deserialize {type} items: {e.Message}");
                return null;
            }
        }

        public async Task<List<ContentItem>?> GetContentItemsAsync(
            ContentType type,
            ILogHandler logger,
            CancellationToken cancellationToken,
            int timeoutSec = 3)
        {
            return type switch
            {
                ContentType.Stage => (await GetItemsAsync<StageItem>(
                    type, logger, cancellationToken, timeoutSec))?.Cast<ContentItem>().ToList(),
                ContentType.Avatar => (await GetItemsAsync<AvatarItem>(
                    type, logger, cancellationToken, timeoutSec))?.Cast<ContentItem>().ToList(),
                ContentType.Playlist => (await GetItemsAsync<PlaylistItem>(
                    type, logger, cancellationToken, timeoutSec))?.Cast<ContentItem>().ToList(),
                _ => throw new ArgumentException("Maps use the paged map download path", nameof(type)),
            };
        }

        public Task<ContentItemResult<T>> GetItemAsync<T>(
            ContentType type,
            int id,
            ILogHandler logger,
            CancellationToken cancellationToken,
            int timeoutSec = 3)
            where T : class
        {
            if (id <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(id));
            }

            return GetItemAsync<T>(
                GetItemUri(type, id),
                $"{type} {id}",
                logger,
                cancellationToken,
                timeoutSec);
        }

        public static async Task<ContentItemResult<T>> GetItemAsync<T>(
            Uri requestUri,
            string label,
            ILogHandler logger,
            CancellationToken cancellationToken,
            int timeoutSec = 3)
            where T : class
        {
            using var response = await HttpUtils.Instance.GetAsync(
                requestUri,
                timeoutSec,
                logger,
                cancellationToken);
            if (response == null)
            {
                return new ContentItemResult<T>(false, false, null, null);
            }

            if (response.StatusCode == HttpStatusCode.NotFound ||
                response.StatusCode == HttpStatusCode.Gone)
            {
                return new ContentItemResult<T>(false, true, null, response.StatusCode);
            }

            if (!response.IsSuccessStatusCode)
            {
                logger.ErrorLog($"Failed to get {label}: HTTP {(int)response.StatusCode}");
                return new ContentItemResult<T>(false, false, null, response.StatusCode);
            }

            try
            {
                string rawItem = await response.Content.ReadAsStringAsync(cancellationToken);
                T? item = JsonConvert.DeserializeObject<T>(rawItem);
                return item == null
                    ? new ContentItemResult<T>(false, false, null, response.StatusCode)
                    : new ContentItemResult<T>(true, false, item, response.StatusCode);
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Failed to deserialize {label}: {e.Message}");
                return new ContentItemResult<T>(false, false, null, response.StatusCode);
            }
        }

        public async Task<ContentPage<MapperItem>?> GetMapperPageAsync(
            int pageSize,
            int pageIndex,
            ILogHandler logger,
            CancellationToken cancellationToken,
            int timeoutSec = 3)
        {
            if (pageSize <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(pageSize));
            }
            if (pageIndex <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(pageIndex));
            }

            var requestUri = new Uri(
                $"{GetMapperCollectionUri()}?limit={pageSize}&page={pageIndex}");
            string? rawPage = await HttpUtils.Instance.GetStringAsync(
                requestUri,
                timeoutSec,
                logger,
                cancellationToken);
            if (string.IsNullOrEmpty(rawPage))
            {
                logger.ErrorLog($"Failed to get mapper page {pageIndex} at {requestUri}");
                return null;
            }

            try
            {
                return JsonConvert.DeserializeObject<ContentPage<MapperItem>>(rawPage);
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Failed to deserialize mapper page: {e.Message}");
                return null;
            }
        }

        public async Task<ContentPage<T>?> GetPageAsync<T>(
            ContentType type,
            int pageSize,
            int pageIndex,
            string sort,
            JObject? searchFilter,
            ILogHandler logger,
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
            if (!UsesPagedEnvelope(type))
            {
                throw new ArgumentException($"{type} does not use a paged envelope", nameof(type));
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
