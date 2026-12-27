using SynthRiderzManager.Core.Models;

namespace SynthRiderzManager.Core
{
    public enum MapArchiveState
    {
        Active,
        Draft,
        Removed,
        Unpublished,
        NeverOnSite,
        Superseded,
        Unconfirmed,
    }

    public sealed record ArchiveDestination(string Folder, bool MoveOnly, string Reason)
    {
        public static ArchiveDestination None { get; } =
            new(ArchiveFolders.Active, false, "No archive destination");

        public static ArchiveDestination DuplicateOfPublished { get; } =
            new(
                ArchiveFolders.Active,
                false,
                "Unpublished map matches a published beatmap by title, artist, and mapper");
    }

    public static class MapArchiveClassifier
    {
        public static ArchiveDestination Classify(bool isDraft, MapArchiveState state)
        {
            if (isDraft)
            {
                return new ArchiveDestination(
                    ArchiveFolders.OldDrafts,
                    true,
                    "Draft files are move-only and always go to OLD_DRAFTS");
            }

            return state switch
            {
                MapArchiveState.Removed => new ArchiveDestination(
                    ArchiveFolders.Removed,
                    false,
                    "The API confirms the map ID is gone; keep a copy in CustomSongs"),
                MapArchiveState.Unpublished => new ArchiveDestination(
                    ArchiveFolders.Unpublished,
                    false,
                    "The map ID exists but is not published"),
                MapArchiveState.NeverOnSite => new ArchiveDestination(
                    ArchiveFolders.Private,
                    false,
                    "The map ID was never available on the site"),
                MapArchiveState.Superseded => new ArchiveDestination(
                    ArchiveFolders.OldVersions,
                    true,
                    "A newer published version is retained"),
                _ => ArchiveDestination.None,
            };
        }
    }
}
