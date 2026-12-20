using System;
using SRTimestampLib.Models;

namespace SRTimestampLib
{
    /// <summary>
    /// Chooses the strongest available timestamp and records every source that was
    /// considered. A weaker source never replaces a stronger one.
    /// </summary>
    public static class TimestampSelector
    {
        public static TimestampState FromContentItem(ContentItem item, DateTime fetchedAtUtc)
        {
            var state = new TimestampState
            {
                SitePublishedAtUtc = ContentMetadataSnapshot.ParseTimestamp(item.published_at),
                SiteUpdatedAtUtc = ContentMetadataSnapshot.ParseTimestamp(item.updated_at),
                SiteCreatedAtUtc = ContentMetadataSnapshot.ParseTimestamp(item.created_at),
                SiteUploadedAtUtc = ContentMetadataSnapshot.ParseTimestamp(item.uploaded_at),
                SiteMetadataFetchedAtUtc = fetchedAtUtc,
                LastTimestampCheckUtc = fetchedAtUtc,
            };
            ApplySiteTimestamp(state);
            return state;
        }

        public static DateTime? Select(
            TimestampState state,
            DateTime? localMappingUtc = null,
            DateTime? synthDbTimestampUtc = null,
            ArchiveTimestampInfo? archive = null,
            int contentId = 0,
            bool preferCdnLastModified = false)
        {
            if (archive != null)
            {
                state.ArchiveMetadataPresent = archive.MetadataPresent;
                state.ArchiveMetadataEncrypted = archive.MetadataEncrypted;
                state.ArchiveMetadataRejected = archive.MetadataRejected;
                state.ArchiveMetadataMatchesApiUploadedAt = archive.MatchesApiUploadedAt;
                state.ArchiveMetadataDeltaSeconds = archive.DeltaSeconds;
                state.ArchiveMetadataSource = archive.Source;
                state.ArchiveMetadataField = archive.Field;
                state.ArchiveTrackDataTimestampUtc = archive.TrackDataTimestampUtc;
                state.ArchiveTrackDataEntry = archive.TrackDataEntry;
                state.ArchiveMetadataTimestampUtc = archive.MetadataTimestampUtc ??
                    (string.Equals(
                        archive.Source,
                        TimestampSources.SynthriderzMetaUploadedAt,
                        StringComparison.OrdinalIgnoreCase)
                        ? archive.TimestampUtc
                        : null);
                if (archive.TimestampUtc.HasValue &&
                    (archive.MetadataRejected ||
                     (!archive.MetadataPresent &&
                      string.Equals(
                          archive.Source,
                          TimestampSources.ArchiveFallbackLatest,
                          StringComparison.OrdinalIgnoreCase))))
                {
                    state.ArchiveFallbackTimestampUtc = archive.TimestampUtc;
                    state.ArchiveFallbackSource = archive.Source;
                    state.ArchiveFallbackEntry = archive.Entry;
                    state.ArchiveFallbackComputedAtUtc = archive.ComputedAtUtc;
                }
            }

            if (state.SitePublishedAtUtc.HasValue)
            {
                return Set(state, state.SitePublishedAtUtc, TimestampSources.SitePublishedAt);
            }
            if (state.SiteUpdatedAtUtc.HasValue)
            {
                return Set(state, state.SiteUpdatedAtUtc, TimestampSources.SiteUpdatedAt);
            }
            if (state.SiteCreatedAtUtc.HasValue)
            {
                return Set(state, state.SiteCreatedAtUtc, TimestampSources.SiteCreatedAt);
            }
            if (state.SiteUploadedAtUtc.HasValue)
            {
                return Set(state, state.SiteUploadedAtUtc, TimestampSources.SiteUploadedAt);
            }

            if (archive?.TrackDataTimestampUtc is DateTime trackDataTimestamp)
            {
                return Set(state, trackDataTimestamp, TimestampSources.ArchiveTrackDataMtime);
            }

            if (preferCdnLastModified && state.CdnLastModifiedUtc.HasValue)
            {
                return Set(state, state.CdnLastModifiedUtc, TimestampSources.CdnLastModified);
            }

            if (archive?.MetadataRejected == true && archive.TimestampUtc.HasValue)
            {
                if (state.CdnLastModifiedUtc.HasValue &&
                    state.CdnLastModifiedUtc.Value < archive.TimestampUtc.Value)
                {
                    return Set(state, state.CdnLastModifiedUtc, TimestampSources.CdnLastModified);
                }
                return Set(state, archive.TimestampUtc, TimestampSources.ArchiveFallbackLatest);
            }

            if (localMappingUtc.HasValue)
            {
                state.LocalMappingTimestampUtc = localMappingUtc;
                return Set(state, localMappingUtc, TimestampSources.LocalMapping);
            }

            if (archive?.TimestampUtc != null &&
                string.Equals(archive.Source, TimestampSources.SynthriderzMetaUploadedAt, StringComparison.OrdinalIgnoreCase))
            {
                if (state.CdnLastModifiedUtc.HasValue &&
                    state.CdnLastModifiedUtc.Value < archive.TimestampUtc.Value)
                {
                    return Set(state, state.CdnLastModifiedUtc, TimestampSources.CdnLastModified);
                }
                return Set(state, archive.TimestampUtc, TimestampSources.SynthriderzMetaUploadedAt);
            }

            if (archive?.TimestampUtc != null &&
                (!archive.MetadataPresent || archive.MetadataRejected) &&
                string.Equals(
                    archive.Source,
                    TimestampSources.ArchiveFallbackLatest,
                    StringComparison.OrdinalIgnoreCase))
            {
                state.ArchiveFallbackTimestampUtc = archive.TimestampUtc;
                state.ArchiveFallbackSource = archive.Source;
                state.ArchiveFallbackEntry = archive.Entry;
                state.ArchiveFallbackComputedAtUtc = archive.ComputedAtUtc;
                if (state.CdnLastModifiedUtc.HasValue &&
                    state.CdnLastModifiedUtc.Value < archive.TimestampUtc.Value)
                {
                    return Set(state, state.CdnLastModifiedUtc, TimestampSources.CdnLastModified);
                }
                return Set(state, archive.TimestampUtc, TimestampSources.ArchiveFallbackLatest);
            }

            if (state.CdnLastModifiedUtc.HasValue)
            {
                return Set(state, state.CdnLastModifiedUtc, TimestampSources.CdnLastModified);
            }

            if (synthDbTimestampUtc.HasValue)
            {
                return Set(state, synthDbTimestampUtc, TimestampSources.SynthDbDateCreated);
            }

            if (contentId > 0)
            {
                state.DesiredTimestampSource = TimestampSources.IdFallback;
                state.State = TimestampStates.Tracked;
            }
            else
            {
                state.DesiredTimestampSource = TimestampSources.None;
                state.State = TimestampStates.Tracked;
            }
            return null;
        }

        private static DateTime? Set(TimestampState state, DateTime? value, string source)
        {
            if (!value.HasValue)
            {
                return null;
            }
            state.DesiredTimestampUtc = value;
            state.DesiredTimestampSource = source;
            return value;
        }

        private static void ApplySiteTimestamp(TimestampState state)
        {
            if (state.SitePublishedAtUtc.HasValue)
            {
                state.DesiredTimestampUtc = state.SitePublishedAtUtc;
                state.DesiredTimestampSource = TimestampSources.SitePublishedAt;
            }
            else if (state.SiteUpdatedAtUtc.HasValue)
            {
                state.DesiredTimestampUtc = state.SiteUpdatedAtUtc;
                state.DesiredTimestampSource = TimestampSources.SiteUpdatedAt;
            }
            else if (state.SiteCreatedAtUtc.HasValue)
            {
                state.DesiredTimestampUtc = state.SiteCreatedAtUtc;
                state.DesiredTimestampSource = TimestampSources.SiteCreatedAt;
            }
            else if (state.SiteUploadedAtUtc.HasValue)
            {
                state.DesiredTimestampUtc = state.SiteUploadedAtUtc;
                state.DesiredTimestampSource = TimestampSources.SiteUploadedAt;
            }
        }
    }
}
