namespace SynthRiderzManager.Core.Models
{
    public sealed class PlaylistItem : ContentItem
    {
        public string? auto_playlist_id { get; set; }
        public bool ranked { get; set; }
        public bool is_favorites { get; set; }
        public string? sort_key { get; set; }
        public bool sort_desc { get; set; }
        public int num_maps { get; set; }
        public int duration { get; set; }
        public int num_easy { get; set; }
        public int num_normal { get; set; }
        public int num_hard { get; set; }
        public int num_expert { get; set; }
        public int num_master { get; set; }
        public int num_custom { get; set; }
        public string? gradientTop { get; set; }
        public string? gradientDown { get; set; }
        public string? colorTitle { get; set; }
        public string? colorTexture { get; set; }
        public int texture { get; set; }
        public int icon { get; set; }
    }
}
