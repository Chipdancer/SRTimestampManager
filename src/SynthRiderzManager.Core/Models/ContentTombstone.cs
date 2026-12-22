using System;

namespace SynthRiderzManager.Core.Models
{
    /// <summary>
    /// Confirmed removal of an entire site content item. Tombstones suppress automatic
    /// checks until an explicit recheck clears them.
    /// </summary>
    public class ContentTombstone
    {
        public ContentType ContentType { get; set; }
        public int ContentId { get; set; }
        public DateTime RemovedAtUtc { get; set; }
        public bool DoNotCheck { get; set; } = true;
    }
}
