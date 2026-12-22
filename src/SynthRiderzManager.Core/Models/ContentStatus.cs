namespace SynthRiderzManager.Core.Models
{
    /// <summary>
    /// Collapsed status for a site content item. Removed is stored separately as a
    /// tombstone so a transient API failure can never create it.
    /// </summary>
    public enum ContentStatus
    {
        Unknown,
        Published,
        Unpublished,
        Draft,
        Removed,
    }
}
