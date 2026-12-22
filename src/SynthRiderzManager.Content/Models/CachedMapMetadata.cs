using System;
using System.Collections.Generic;
#if !UNITY_6000_2_OR_NEWER
using MemoryPack;
#endif

namespace SynthRiderzManager.Content.Models
{
    // Error in MemoryPack - https://github.com/Cysharp/MemoryPack/pull/380
#if UNITY_6000_2_OR_NEWER
    [Serializable]
#else
    [MemoryPackable]
#endif
    public partial class CachedMapSearchMetadata
    {
        public int SchemaVersion { get; set; }
        public Dictionary<string, MapSearchMetadata> MetadataByFileName { get; set; } = new();
    }
}
