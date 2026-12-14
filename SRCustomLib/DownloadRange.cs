namespace SRCustomLib
{
    /// <summary>
    /// Helpers for the inclusive beatmap ID range probed by <c>--all-beatmaps</c>.
    /// </summary>
    public static class DownloadRange
    {
        /// <summary>
        /// How far past the latest published ID the walk probes when no end ID is given.
        /// </summary>
        public const int DefaultAllBeatmapsSearchLimit = 100;

        /// <summary>
        /// Returns the requested end ID, or a 100-ID window past the latest published ID.
        /// A start at or beyond the latest published ID scans 100 past the start instead.
        /// </summary>
        public static int GetScanEndId(int startId, int? requestedEndId, int latestPublishedId)
        {
            if (requestedEndId.HasValue)
            {
                return requestedEndId.Value;
            }

            int referenceId = startId >= latestPublishedId ? startId : latestPublishedId;
            return referenceId + DefaultAllBeatmapsSearchLimit;
        }
    }
}
