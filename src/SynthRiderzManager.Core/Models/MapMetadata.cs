using System;

namespace SynthRiderzManager.Core.Models
{
    [Serializable]
    public class MapMetadata
    {
        // In synthriderz.meta.json
        public int id = -1;
        // In synthriderz.meta.json
        public string hash = "";

        public string FilePath = "";
        public bool HasApiStatus;
        public bool Published;
        /// <summary>True once the site reported this map as published, even after it is removed.</summary>
        public bool WasEverPublished;
        public bool IsDraft;
        public bool BeatSaberConvert;
        public bool Automapper;
        public long ArchiveTimestampFileLength;
        public long ArchiveTimestampLastWriteUtcTicks;
        public long ArchiveTimestampUtcTicks;
        public bool HasCachedArchiveTimestamp;
        public TimestampState? Timestamp;
        public int VersionNumber = 1;
        public string? ArchiveFolder;
        public bool IsArchived;
        public bool IsSynthriderzDistributed;
        public bool PublicationStatusUnknown;

        public MapMetadata(int id, string hash, string filePath)
        {
            this.id = id;
            this.hash = hash;
            this.FilePath = filePath;
        }
    }
}
