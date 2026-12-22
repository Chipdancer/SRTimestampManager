using System;

namespace SynthRiderzManager.Core.Models
{
    /// <summary>
    /// A local, user-supplied replacement for selected API metadata fields. The original
    /// cached API value is kept, so clearing the override restores it.
    /// </summary>
    public sealed class ContentOverride
    {
        public string ContentKey { get; set; } = "";
        public ContentType ContentType { get; set; }
        public int SiteId { get; set; }
        public string? Title { get; set; }
        public string? Artist { get; set; }
        public string? Mapper { get; set; }
        public string? Name { get; set; }
        public string? Author { get; set; }
        public DateTime UpdatedAtUtc { get; set; }
    }
}
