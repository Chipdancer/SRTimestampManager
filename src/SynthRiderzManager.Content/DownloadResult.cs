namespace SynthRiderzManager.Content
{
    public record DownloadResult(
        bool Success,
        int NewMapsFound,
        int NewMapsDownloaded = 0,
        int NewMapsFailed = 0)
    {
        public static DownloadResult failure = new(false, 0);
        public bool Success { get; } = Success;
        public int NewMapsFound { get; } = NewMapsFound;
        public int NewMapsDownloaded { get; } = NewMapsDownloaded;
        public int NewMapsFailed { get; } = NewMapsFailed;
    }
}
