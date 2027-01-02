using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;

// Avoid annoying warnings in Unity
#nullable enable

namespace SynthRiderzManager.Content
{
    public enum CdnPublication
    {
        Published,
        Draft,
        Unpublished,
        Removed,
        Unknown,
    }

    public sealed record CdnContentStatus(
        int ContentId,
        CdnPublication Publication,
        ContentItem? Item)
    {
        public int MapId => ContentId;
        public MapItem? Map => Item as MapItem;
    }

    public interface ICdnStatusProvider
    {
        Task<IReadOnlyDictionary<int, CdnContentStatus>> GetStatusesAsync(
            ContentType contentType,
            IReadOnlyCollection<int> contentIds,
            CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Treats every item in a local mirror as published. Local mirror installs should not
    /// need the Synthriderz API, so filename and version rules choose the files to place.
    /// </summary>
    public sealed class LocalCdnStatusProvider : ICdnStatusProvider
    {
        public Task<IReadOnlyDictionary<int, CdnContentStatus>> GetStatusesAsync(
            ContentType contentType,
            IReadOnlyCollection<int> contentIds,
            CancellationToken cancellationToken = default)
        {
            IReadOnlyDictionary<int, CdnContentStatus> statuses = contentIds
                .Where(id => id > 0)
                .Distinct()
                .ToDictionary(
                    id => id,
                    id => new CdnContentStatus(id, CdnPublication.Published, null));
            return Task.FromResult(statuses);
        }
    }

    /// <summary>
    /// Resolves CDN content IDs against the live Synthriderz API. Maps use the
    /// availability cache and item endpoint; stages, avatars, and playlists use their
    /// bare-array item endpoints. A 404/410 is a removed item.
    /// </summary>
    public sealed class CdnStatusProvider : ICdnStatusProvider
    {
        private const int ParallelLookupLimit = 10;

        private readonly SynthriderzDownloadManager _downloadManager;
        private readonly ContentApiSource _contentApiSource;
        private readonly ILogHandler _logger;

        public CdnStatusProvider(
            SynthriderzDownloadManager downloadManager,
            ContentApiSource? contentApiSource = null,
            ILogHandler? logger = null)
        {
            _downloadManager = downloadManager;
            _contentApiSource = contentApiSource ?? new ContentApiSource();
            _logger = logger ?? new ConsoleLogHandler();
        }

        public async Task<IReadOnlyDictionary<int, CdnContentStatus>> GetStatusesAsync(
            ContentType contentType,
            IReadOnlyCollection<int> contentIds,
            CancellationToken cancellationToken = default)
        {
            int[] ids = contentIds.Where(id => id > 0).Distinct().OrderBy(id => id).ToArray();
            if (ids.Length == 0)
            {
                return new Dictionary<int, CdnContentStatus>();
            }

            if (ContentTypeCatalog.Get(contentType).UsesArchiveLayout)
            {
                return await GetMapStatusesAsync(ids, cancellationToken);
            }

            string typeLabel = ContentTypeCatalog.Get(contentType).DisplayNameLower;
            string title = $"Checking SynthRiderz {typeLabel} status...";
            using var progress = new ProgressReporter(
                _logger,
                liveProgress: !Console.IsOutputRedirected,
                infoWhenNotLive: true);
            progress.Start(title);
            if (!progress.IsLive)
            {
                progress.Info(title);
            }

            try
            {
                IReadOnlyDictionary<int, CdnContentStatus> statuses =
                    await GetContentStatusesAsync(
                        contentType,
                        typeLabel,
                        ids,
                        progress,
                        cancellationToken);
                progress.Complete(
                    $"Checked SynthRiderz {typeLabel} status for " +
                    $"{NumberFormatter.FormatCount(ids.Length)} {Pluralize.Word(ids.Length, "item")}.");
                return statuses;
            }
            finally
            {
                progress.Close();
            }
        }

        private async Task<IReadOnlyDictionary<int, CdnContentStatus>> GetMapStatusesAsync(
            IReadOnlyCollection<int> ids,
            CancellationToken cancellationToken)
        {
            var statuses = new Dictionary<int, CdnContentStatus>();
            int? latestPublishedId =
                await _downloadManager.GetLatestPublishedBeatmapId(cancellationToken);
            Dictionary<int, bool?> availability =
                await _downloadManager.GetMapAvailability(ids, cancellationToken, latestPublishedId);
            foreach (int id in ids)
            {
                if (!availability.TryGetValue(id, out bool? available))
                {
                    statuses[id] = new CdnContentStatus(id, CdnPublication.Unknown, null);
                    continue;
                }
                if (available == false)
                {
                    statuses[id] = new CdnContentStatus(id, CdnPublication.Removed, null);
                    continue;
                }
                if (available != true)
                {
                    statuses[id] = new CdnContentStatus(id, CdnPublication.Unknown, null);
                    continue;
                }

                MapItem? map = await _downloadManager.GetMapById(id, cancellationToken);
                statuses[id] = map == null
                    ? new CdnContentStatus(id, CdnPublication.Unknown, null)
                    : new CdnContentStatus(id, ToPublication(map), map);
            }

            return statuses;
        }

        private async Task<IReadOnlyDictionary<int, CdnContentStatus>> GetContentStatusesAsync(
            ContentType contentType,
            string typeLabel,
            IReadOnlyCollection<int> ids,
            ProgressReporter progress,
            CancellationToken cancellationToken)
        {
            var statuses = new Dictionary<int, CdnContentStatus>();
            int[] idArray = ids.ToArray();
            int completed = 0;
            progress.Status($"Checking SynthRiderz {typeLabel} status: 0/{idArray.Length}...");
            for (int offset = 0; offset < idArray.Length; offset += ParallelLookupLimit)
            {
                int[] batch = idArray.Skip(offset).Take(ParallelLookupLimit).ToArray();
                var results = await Task.WhenAll(batch.Select(async id =>
                    (Id: id, Result: await GetContentItemAsync(contentType, id, cancellationToken))));
                foreach (var (id, result) in results)
                {
                    if (result.NotFound)
                    {
                        statuses[id] = new CdnContentStatus(id, CdnPublication.Removed, null);
                    }
                    else if (!result.Success || result.Item == null)
                    {
                        statuses[id] = new CdnContentStatus(id, CdnPublication.Unknown, null);
                    }
                    else
                    {
                        statuses[id] = new CdnContentStatus(
                            id,
                            ToPublication(result.Item),
                            result.Item);
                    }
                }

                completed += results.Length;
                progress.Status(
                    $"Checking SynthRiderz {typeLabel} status: " +
                    $"{NumberFormatter.FormatCount(completed)}/{NumberFormatter.FormatCount(idArray.Length)}...");
                progress.Detail(
                    $"{NumberFormatter.FormatCount(statuses.Count)} status records resolved");
            }

            return statuses;
        }

        private async Task<(bool NotFound, bool Success, ContentItem? Item)> GetContentItemAsync(
            ContentType contentType,
            int id,
            CancellationToken cancellationToken)
        {
            if (contentType == ContentType.Stage)
            {
                var stage = await _contentApiSource.GetItemAsync<StageItem>(
                    contentType,
                    id,
                    _logger,
                    cancellationToken);
                return (stage.NotFound, stage.Success, stage.Item);
            }

            var item = await _contentApiSource.GetItemAsync<ContentItem>(
                contentType,
                id,
                _logger,
                cancellationToken);
            return (item.NotFound, item.Success, item.Item);
        }

        private static CdnPublication ToPublication(ContentItem item) =>
            item.is_draft
                ? CdnPublication.Draft
                : item.published
                    ? CdnPublication.Published
                    : CdnPublication.Unpublished;
    }
}
