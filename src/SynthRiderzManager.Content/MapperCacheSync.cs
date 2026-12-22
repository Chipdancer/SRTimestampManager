using System;
using System.Threading;
using System.Threading.Tasks;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;

// Avoid annoying warnings in Unity
#nullable enable

namespace SynthRiderzManager.Content
{
    /// <summary>
    /// Refreshes the local mapper cache from the paged Synthriderz mapper collection.
    /// </summary>
    public static class MapperCacheSync
    {
        public const int DefaultPageSize = 100;

        public static async Task<int> RefreshAsync(
            ILogHandler logger,
            LocalDatabase database,
            ContentApiSource? source = null,
            int pageSize = DefaultPageSize,
            CancellationToken cancellationToken = default,
            bool saveLocalDatabase = true)
        {
            source ??= new ContentApiSource();
            int recorded = 0;
            int total = -1;
            for (int page = 1; ; page++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ContentPage<MapperItem>? pageData = await source.GetMapperPageAsync(
                    pageSize,
                    page,
                    logger,
                    cancellationToken);
                if (pageData == null)
                {
                    return -1;
                }

                if (total < 0)
                {
                    total = pageData.total;
                }
                foreach (MapperItem mapper in pageData.data)
                {
                    if (database.RecordMapperObservation(mapper, DateTime.UtcNow))
                    {
                        recorded++;
                    }
                }

                logger.DebugLog(
                    total > 0
                        ? $"Mappers: {Math.Min(recorded, total)}/{total}"
                        : $"Mappers: {recorded}");
                bool lastPage = pageData.data.Count == 0 ||
                    (total > 0 && recorded >= total) ||
                    (pageData.pagecount > 0 && page >= pageData.pagecount);
                if (lastPage)
                {
                    break;
                }
            }

            bool saved = saveLocalDatabase
                ? await database.Save()
                : await database.SaveApiCache();
            if (!saved)
            {
                logger.ErrorLog("Failed to save the mapper cache.");
                return -1;
            }
            return recorded;
        }
    }
}
