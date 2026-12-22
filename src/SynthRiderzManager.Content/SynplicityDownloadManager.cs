using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;

// Avoid annoying warnings in Unity
#nullable enable

namespace SynthRiderzManager.Content
{
    /// <summary>
    /// Handles custom map downloading via Synplicity API.
    /// It's mostly compatible with the Z format, so subclassing instead of making a whole new class.
    /// </summary>
    public class SynplicityDownloadManager : SynthriderzDownloadManager
    {
        private static readonly ContentApiSource SynApiSource =
            new("https://api.synplicity.live");

        private readonly ContentApiSource _contentApiSource;
        private readonly string _mapPageUrl;

        public SynplicityDownloadManager(
            ILogHandler logger,
            CustomFileManager customFileManager,
            string? mapPageUrl = null,
            ContentApiSource? contentApiSource = null)
            : base(logger, customFileManager, contentApiSource ?? SynApiSource)
        {
            _contentApiSource = contentApiSource ?? SynApiSource;
            _mapPageUrl = string.IsNullOrWhiteSpace(mapPageUrl)
                ? _contentApiSource.GetCollectionUrl(ContentType.Map)
                : mapPageUrl;
        }

        public override string GetDownloadUrl(MapItem map)
        {
            return _contentApiSource.BaseUrl + "/" + map.download_url;
        }

        public override string GetDownloadUrl(int id) =>
            $"{_contentApiSource.GetCollectionUrl(ContentType.Map)}/{id}/download";

        public override string MapPageUrl => _mapPageUrl;

        /// <summary>
        /// Gets a single page of map metadata, with the given filters
        /// </summary>
        /// <param name="pageSize"></param>
        /// <param name="pageIndex"></param>
        /// <param name="sinceTime"></param>
        /// <param name="includedDifficulties"></param>
        /// <param name="cancellationToken"></param>
        /// <returns></returns>
        public override async Task<MapPage?> GetMapPage(
            int pageSize,
            int pageIndex,
            DateTimeOffset sinceTime,
            List<string>? includedDifficulties,
            CancellationToken cancellationToken = default,
            bool applyMapFilters = true)
        {
            var apiEndpoint = MapPageUrl;
            var sort = "published_at,DESC";

            string sinceTimeIso8601 = sinceTime.ToString("s", System.Globalization.CultureInfo.InvariantCulture);
            // string difficultiesArray = string.Join(",", includedDifficulties.Select(diff => diff.ToLowerInvariant()));
            // string difficultiesParam = includedDifficulties.Count > 0 ? $"&difficulties={difficultiesArray}" : "";
            string difficultiesParam = "";
            if (includedDifficulties != null && includedDifficulties.Count > 0)
            {
                difficultiesParam = "&difficulties=" + string.Join(",", includedDifficulties.Select(diff => diff.ToLowerInvariant()));
                // foreach (var diff in includedDifficulties)
                // {
                //     difficultiesParam += $"&difficulties={diff.ToLowerInvariant()}";
                // }
            }

            string request = $"{apiEndpoint}?sort={sort}&limit={pageSize}&page={pageIndex}&date_after={sinceTimeIso8601}{difficultiesParam}";
            var requestUri = new Uri(request);
            string? rawPage = await HttpUtils.Instance.GetStringAsync(requestUri, GET_PAGE_TIMEOUT_SEC, logger, cancellationToken);
            if (string.IsNullOrEmpty(rawPage))
            {
                logger.ErrorLog($"Failed to get map page {pageIndex}, url {requestUri}");
                return null;
            }

            logger.DebugLog("Deserializing page...");
            try
            {
                MapPage? page = JsonConvert.DeserializeObject<MapPage>(rawPage);
                return page;
            }
            catch (System.Exception e)
            {
                logger.ErrorLog($"Failed to deserialize map page: {e.Message}");
                return null;
            }
        }
    }
}
