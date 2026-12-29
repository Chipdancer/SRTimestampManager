// Avoid annoying warnings in Unity
#nullable enable

namespace SynthRiderzManager.Core
{
    /// <summary>
    /// Version stamps for the JSON state files. Older files are upgraded in place when
    /// they are loaded; absent fields take their normal defaults.
    /// </summary>
    public static class StateSchema
    {
        /// <summary>
        /// 1: schema stamp. 2: mapper history and per-file timestamp state.
        /// 3: normalized SQLite tables instead of one JSON state row.
        /// 4: content metadata snapshots, timestamp provenance, and map version history.
        /// 5: full site metadata JSON in content_metadata.
        /// 6: cached MD5, length, and file modification time for content files.
        /// 7: immutable resolved timestamps and local API metadata overrides.
        /// 8: pending SynthDB writes deferred while the game was open.
        /// 9: pending SynthDB writes carry the content type, not just map files.
        /// </summary>
        public const int CurrentVersion = 9;

        public static int Migrate(int storedVersion) =>
            storedVersion < CurrentVersion ? CurrentVersion : storedVersion;

        public static bool NeedsMigration(int storedVersion) =>
            storedVersion < CurrentVersion;
    }
}
