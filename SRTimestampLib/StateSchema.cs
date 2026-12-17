// Avoid annoying warnings in Unity
#nullable enable

namespace SRTimestampLib
{
    /// <summary>
    /// Version stamps for the JSON state files. Older files are upgraded in place when
    /// they are loaded; absent fields take their normal defaults.
    /// </summary>
    public static class StateSchema
    {
        /// <summary>1: schema stamp. 2: mapper history and per-file timestamp state.</summary>
        public const int CurrentVersion = 2;

        public static int Migrate(int storedVersion) =>
            storedVersion < CurrentVersion ? CurrentVersion : storedVersion;

        public static bool NeedsMigration(int storedVersion) =>
            storedVersion < CurrentVersion;
    }
}
