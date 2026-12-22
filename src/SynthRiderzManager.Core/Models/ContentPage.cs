using System.Collections.Generic;
using System.Runtime.Serialization;

namespace SynthRiderzManager.Core.Models
{
    /// <summary>
    /// One page of Synthriderz content metadata. The API uses the same paging fields for
    /// maps, stages, avatars, and playlists.
    /// </summary>
    public class ContentPage<T> where T : class
    {
        public int count = -1;
        public int total = -1;
        public int page = -1;
        public int pagecount = -1;
        public List<T> data = new();

        [OnDeserialized]
        internal void EnsureDataIsNotNull(StreamingContext context) =>
            data ??= new List<T>();
    }
}
