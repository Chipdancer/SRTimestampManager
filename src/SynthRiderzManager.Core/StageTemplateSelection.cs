using System;

namespace SynthRiderzManager.Core
{
    /// <summary>
    /// Stage template releases selected for downloads. Current stages use the modern
    /// template; legacy stages use the original v1 template.
    /// </summary>
    [Flags]
    public enum StageTemplateSelection
    {
        None = 0,
        Legacy = 1,
        Current = 2,
        All = Legacy | Current,
    }

    public static class StageTemplateSelections
    {
        public static bool TryParse(string? value, out StageTemplateSelection selection)
        {
            switch (value?.Trim().ToLowerInvariant())
            {
                case "none":
                    selection = StageTemplateSelection.None;
                    return true;
                case "legacy":
                case "old":
                case "classic":
                case "v1":
                    selection = StageTemplateSelection.Legacy;
                    return true;
                case "current":
                case "modern":
                case "v2":
                    selection = StageTemplateSelection.Current;
                    return true;
                case "all":
                case "both":
                    selection = StageTemplateSelection.All;
                    return true;
                default:
                    selection = StageTemplateSelection.None;
                    return false;
            }
        }

        public static bool IncludesLegacy(this StageTemplateSelection selection) =>
            (selection & StageTemplateSelection.Legacy) != 0;

        public static bool IncludesCurrent(this StageTemplateSelection selection) =>
            (selection & StageTemplateSelection.Current) != 0;

        public static string Format(StageTemplateSelection? selection) => selection switch
        {
            null => "not set",
            StageTemplateSelection.None => "none",
            StageTemplateSelection.Legacy => "legacy",
            StageTemplateSelection.Current => "current",
            StageTemplateSelection.All => "all",
            _ => selection.Value.ToString().ToLowerInvariant(),
        };
    }
}
