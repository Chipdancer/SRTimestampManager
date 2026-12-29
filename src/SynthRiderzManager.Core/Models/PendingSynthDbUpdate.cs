using System;

namespace SynthRiderzManager.Core.Models
{
    /// <summary>
    /// A SynthDB write that could not run while the game was open. Entries persist in
    /// <c>library.sqlite</c> and are retried by a later download or fix run.
    /// </summary>
    public sealed class PendingSynthDbUpdate
    {
        public string FilePath { get; set; } = "";
        public ContentType ContentType { get; set; } = ContentType.Map;
        public string ContentKey { get; set; } = "";
        public int SiteId { get; set; }
        public string Hash { get; set; } = "";
        public bool NeedsInsert { get; set; }
        public bool NeedsMarker { get; set; }
        public bool NeedsTimestamp { get; set; }
        public DateTime QueuedAtUtc { get; set; }
    }
}
