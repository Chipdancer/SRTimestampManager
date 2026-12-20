using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SRTimestampLib.Models;

// Avoid annoying warnings in Unity
#nullable enable

namespace SRCustomLib
{
    public enum CdnMapPublication
    {
        Published,
        Draft,
        Unpublished,
        Removed,
        Unknown,
    }

    public sealed record CdnMapStatus(
        int MapId,
        CdnMapPublication Publication,
        MapItem? Map);

    public interface ICdnMapStatusProvider
    {
        Task<IReadOnlyDictionary<int, CdnMapStatus>> GetStatusesAsync(
            IReadOnlyCollection<int> mapIds,
            CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Resolves CDN map IDs against the live Synthriderz API. A 404/410 is a removed
    /// map; a visible unpublished or draft map is returned with its metadata.
    /// </summary>
    public sealed class CdnMapStatusProvider : ICdnMapStatusProvider
    {
        private readonly DownloadManagerZ _downloadManager;

        public CdnMapStatusProvider(DownloadManagerZ downloadManager)
        {
            _downloadManager = downloadManager;
        }

        public async Task<IReadOnlyDictionary<int, CdnMapStatus>> GetStatusesAsync(
            IReadOnlyCollection<int> mapIds,
            CancellationToken cancellationToken = default)
        {
            int[] ids = mapIds.Where(id => id > 0).Distinct().OrderBy(id => id).ToArray();
            var statuses = new Dictionary<int, CdnMapStatus>();
            if (ids.Length == 0)
            {
                return statuses;
            }

            Dictionary<int, bool?> availability =
                await _downloadManager.GetMapAvailability(ids, cancellationToken);
            foreach (int id in ids)
            {
                if (!availability.TryGetValue(id, out bool? available))
                {
                    statuses[id] = new CdnMapStatus(id, CdnMapPublication.Unknown, null);
                    continue;
                }
                if (available == false)
                {
                    statuses[id] = new CdnMapStatus(id, CdnMapPublication.Removed, null);
                    continue;
                }
                if (available != true)
                {
                    statuses[id] = new CdnMapStatus(id, CdnMapPublication.Unknown, null);
                    continue;
                }

                MapItem? map = await _downloadManager.GetMapById(id, cancellationToken);
                if (map == null)
                {
                    statuses[id] = new CdnMapStatus(id, CdnMapPublication.Unknown, null);
                    continue;
                }

                CdnMapPublication publication = map.is_draft
                    ? CdnMapPublication.Draft
                    : map.published
                        ? CdnMapPublication.Published
                        : CdnMapPublication.Unpublished;
                statuses[id] = new CdnMapStatus(id, publication, map);
            }

            return statuses;
        }
    }
}
