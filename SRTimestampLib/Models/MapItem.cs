// Avoid annoying warnings in Unity
#nullable enable

namespace SRTimestampLib.Models
{
    public class MapItem : ContentItem
    {
        public string? title { get; set; }
        public bool beat_saber_convert { get; set; }
        public bool automapper { get; set; }
        public string[]? difficulties { get; set; }
        public string? mapper { get; set; }
        public string? duration { get; set; }
        public string? artist { get; set; }
    }
}
