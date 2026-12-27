using System.Collections.Generic;

namespace SynthRiderzManager.Core.Models
{
    public sealed class StageItem : ContentItem
    {
        public bool legacy { get; set; }
        public string? quest_filename_original { get; set; }
        public List<StageFileReference>? files { get; set; }
        public List<StageFileReference>? latest_files { get; set; }
    }

    public sealed class StageFileReference
    {
        public int id { get; set; }
        public string? platform { get; set; }
        public string? mode { get; set; }
        public int version { get; set; }
        public string? created_at { get; set; }
        public string? type { get; set; }
        public string? filename { get; set; }
        public string? download_url { get; set; }
        public string? hash { get; set; }
        public StageStoredFile? file { get; set; }
    }

    public sealed class StageStoredFile
    {
        public int id { get; set; }
        public string? filename { get; set; }
        public string? filename_original { get; set; }
        public string? extension { get; set; }
        public long filesize { get; set; }
        public string? cdn_url { get; set; }
        public string? cdn_key { get; set; }
    }
}
