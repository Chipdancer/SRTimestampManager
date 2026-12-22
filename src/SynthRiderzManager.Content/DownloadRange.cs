namespace SynthRiderzManager.Content
{
    /// <summary>
    /// Helpers for the inclusive beatmap ID range probed by <c>--scan-all</c> and <c>--ids</c>.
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

    public static class IdRange
    {
        public static bool TryParse(string text, out int startId, out int? endId)
        {
            startId = 1;
            endId = null;
            string[] parts = text.Split('-', 2);
            if (parts.Length == 1)
            {
                if (!TryParseId(parts[0], out startId))
                {
                    return false;
                }
                endId = startId;
                return true;
            }

            if (parts[0].Length > 0 && !TryParseId(parts[0], out startId))
            {
                return false;
            }
            if (parts[1].Length > 0)
            {
                if (!TryParseId(parts[1], out int parsedEnd))
                {
                    return false;
                }
                endId = parsedEnd;
            }
            return startId >= 1 && (!endId.HasValue || endId.Value >= startId);
        }

        private static bool TryParseId(string text, out int value) =>
            int.TryParse(text, out value) && value > 0;
    }
}
