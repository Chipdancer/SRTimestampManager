using System.Collections.Generic;

namespace SynthRiderzManager.Core.Models
{
    public sealed class SynthDbMetadataChange
    {
        public string SynthDbColumn { get; init; } = "";
        public string ApiField { get; init; } = "";
        public string? SynthDbValue { get; init; }
        public string? ApiValue { get; init; }
        public bool Preferred { get; init; }
    }

    public sealed class SynthDbMetadataReview
    {
        public ContentType ContentType { get; init; }
        public int ContentId { get; init; }
        public string FileName { get; init; } = "";
        public string? FilePath { get; init; }
        public List<SynthDbMetadataChange> Changes { get; init; } = new();

        public bool HasChanges => Changes.Count > 0;
    }
}
