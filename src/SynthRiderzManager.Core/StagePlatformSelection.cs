using System;

namespace SynthRiderzManager.Core
{
    /// <summary>
    /// Stage platforms selected for API downloads. PC uses .stage/.spinstage; Quest uses
    /// .stagedroid for current templates and .stagequest/.spinstagequest for legacy ones.
    /// </summary>
    [Flags]
    public enum StagePlatformSelection
    {
        None = 0,
        Pc = 1,
        Quest = 2,
        Both = Pc | Quest,
    }

    public static class StagePlatformSelections
    {
        public static bool TryParse(string? value, out StagePlatformSelection selection)
        {
            switch (value?.Trim().ToLowerInvariant())
            {
                case "none":
                    selection = StagePlatformSelection.None;
                    return true;
                case "pc":
                case "stage":
                    selection = StagePlatformSelection.Pc;
                    return true;
                case "quest":
                case "android":
                case "stagedroid":
                case "pico":
                case "steamframe":
                case "steam frame":
                    selection = StagePlatformSelection.Quest;
                    return true;
                case "both":
                case "all":
                    selection = StagePlatformSelection.Both;
                    return true;
                default:
                    selection = StagePlatformSelection.None;
                    return false;
            }
        }

        public static bool IncludesPc(this StagePlatformSelection selection) =>
            (selection & StagePlatformSelection.Pc) != 0;

        public static bool IncludesQuest(this StagePlatformSelection selection) =>
            (selection & StagePlatformSelection.Quest) != 0;

        public static string Format(StagePlatformSelection? selection) => selection switch
        {
            null => "not set",
            StagePlatformSelection.None => "none",
            StagePlatformSelection.Pc => "pc",
            StagePlatformSelection.Quest => "quest",
            StagePlatformSelection.Both => "all",
            _ => selection.Value.ToString().ToLowerInvariant(),
        };
    }
}
