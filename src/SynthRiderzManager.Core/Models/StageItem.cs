using System.Collections.Generic;

namespace SynthRiderzManager.Core.Models
{
    public sealed class StageItem : ContentItem
    {
        public bool legacy { get; set; }
        public string? quest_filename_original { get; set; }
        public List<StageFileReference>? latest_files { get; set; }
    }

    public sealed class StageFileReference
    {
        public string? filename { get; set; }
        public string? download_url { get; set; }
        public string? hash { get; set; }
    }
}
