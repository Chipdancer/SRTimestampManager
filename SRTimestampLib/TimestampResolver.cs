using System;
using SRTimestampLib.Models;

namespace SRTimestampLib
{
    /// <summary>
    /// Resolves a file timestamp once and pins it in the shared API cache. Every later
    /// check uses the pinned value instead of recalculating from data that may have changed
    /// or disappeared.
    /// </summary>
    public static class TimestampResolver
    {
        public static DateTime? Resolve(
            LocalDatabase? database,
            ContentType contentType,
            int contentId,
            string? hash,
            string? fileName,
            TimestampState state,
            DateTime? localMappingUtc = null,
            DateTime? synthDbTimestampUtc = null,
            ArchiveTimestampInfo? archive = null,
            bool preferCdnLastModified = false)
        {
            if (database != null)
            {
                ResolvedTimestampRecord? existing = database.GetResolvedTimestamp(
                    contentType,
                    contentId,
                    hash,
                    fileName);
                if (existing != null)
                {
                    Pin(state, existing);
                    return existing.TimestampUtc;
                }
            }

            DateTime? selected = TimestampSelector.Select(
                state,
                localMappingUtc: localMappingUtc,
                synthDbTimestampUtc: synthDbTimestampUtc,
                archive: archive,
                contentId: contentId,
                preferCdnLastModified: preferCdnLastModified);
            if (!selected.HasValue)
            {
                return null;
            }

            ResolvedTimestampRecord? record = ResolvedTimestampRecord.Create(
                contentType,
                contentId,
                hash,
                fileName,
                selected.Value,
                state.DesiredTimestampSource,
                DateTime.UtcNow);
            if (record != null)
            {
                database?.RecordResolvedTimestamp(record);
                Pin(state, record);
            }
            return selected;
        }

        private static void Pin(TimestampState state, ResolvedTimestampRecord record)
        {
            state.DesiredTimestampUtc = record.TimestampUtc;
            state.DesiredTimestampSource = record.Source;
            state.ResolvedTimestampUtc = record.TimestampUtc;
            state.ResolvedTimestampSource = record.Source;
            state.ResolvedTimestampAtUtc = record.ResolvedAtUtc;
        }
    }
}
