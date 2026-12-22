using System.Collections.Generic;

// Avoid annoying warnings in Unity
#nullable enable

namespace SynthRiderzManager.Core.Models
{
    public class MapItem : ContentItem
    {
        public MapItem Clone() => (MapItem)MemberwiseClone();

        public string? title { get; set; }
        public bool beat_saber_convert { get; set; }
        public bool automapper { get; set; }
        public string[]? difficulties { get; set; }
        public string? mapper { get; set; }
        public string? duration { get; set; }
        public string? bpm { get; set; }
        public string? artist { get; set; }
        public int play_count { get; set; }
        public int play_count_daily { get; set; }
        public bool @explicit { get; set; }
        public bool ost { get; set; }
        public bool production_mode { get; set; }
        public string? preview_url { get; set; }
        public string? video_url { get; set; }
        public List<User>? collaborators { get; set; }
    }
}
