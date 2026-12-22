using System;

// Avoid annoying warnings in Unity
#nullable enable

namespace SynthRiderzManager.Core.Models
{
    /// <summary>
    /// One row from the paged <c>/api/beatmappers</c> collection.
    /// </summary>
    public class MapperItem
    {
        public int id { get; set; }
        public int beatmap_count { get; set; }
        public int play_count { get; set; }
        public int play_count_daily { get; set; }
        public int download_count { get; set; }
        public int upvote_count { get; set; }
        public int downvote_count { get; set; }
        public int vote_diff { get; set; }
        public int vote_avg { get; set; }
        public int upvote_avg { get; set; }
        public int downvote_avg { get; set; }
        public int download_avg { get; set; }
        public string? score { get; set; }
        public string? rating { get; set; }
        public bool is_curated { get; set; }
        public bool is_hot { get; set; }
        public string? last_beatmap_at { get; set; }
        public string? curated_qualified_at { get; set; }
        public User? user { get; set; }
    }
}
