using System;
using System.IO;
using System.Linq;
using SynthRiderzManager.Core.Models;

namespace SynthRiderzManager.Core
{
    /// <summary>
    /// Default stage selection inferred from a content root. Android paths select Quest;
    /// every other local path selects PC. SynthRidersUC roots use the current template,
    /// while classic roots use the legacy template.
    /// </summary>
    public readonly record struct StageLibraryProfile(
        StagePlatformSelection Platforms,
        StageTemplateSelection Templates,
        StageContentLayout Layout)
    {
        public static StageLibraryProfile Infer(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return new StageLibraryProfile(
                    StagePlatformSelection.Pc,
                    StageTemplateSelection.Current,
                    StageContentLayout.Unknown);
            }

            StageContentLayout layout = StageVariantPolicy.DetectLayout(path);
            StageTemplateSelection templates = layout == StageContentLayout.Classic
                ? StageTemplateSelection.Legacy
                : StageTemplateSelection.Current;
            return new StageLibraryProfile(
                InferPlatform(path, layout),
                templates,
                layout);
        }

        public static StagePlatformSelection InferPlatform(
            string? path,
            StageContentLayout? layout = null)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return StagePlatformSelection.Pc;
            }

            string normalized = path
                .Replace('\\', '/')
                .TrimEnd('/')
                .ToLowerInvariant();
            if (LooksLikeAndroidPath(normalized))
            {
                return StagePlatformSelection.Quest;
            }

            StageContentLayout detected = layout ?? StageVariantPolicy.DetectLayout(path);
            if (detected != StageContentLayout.Unknown)
            {
                return StagePlatformSelection.Pc;
            }

            string stagesDirectory = Path.Combine(
                StageVariantPolicy.ResolveContentRoot(path),
                ContentTypeCatalog.Get(ContentType.Stage).LibraryDirectory);
            if (Directory.Exists(stagesDirectory))
            {
                string[] files = Directory.GetFiles(stagesDirectory);
                if (files.Any(file =>
                        string.Equals(Path.GetExtension(file), ".stagedroid", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(Path.GetExtension(file), ".stagequest", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(Path.GetExtension(file), ".spinstagequest", StringComparison.OrdinalIgnoreCase)))
                {
                    return StagePlatformSelection.Quest;
                }
            }

            return StagePlatformSelection.Pc;
        }

        private static bool LooksLikeAndroidPath(string normalized)
        {
            if ((normalized.StartsWith("/sdcard", StringComparison.Ordinal) &&
                    Directory.Exists("/sdcard")) ||
                normalized.Contains("/storage/emulated/", StringComparison.Ordinal) ||
                normalized.Contains("/storage/self/", StringComparison.Ordinal) ||
                normalized.Contains("/mnt/media_rw/", StringComparison.Ordinal) ||
                normalized.Contains("/data/media/", StringComparison.Ordinal) ||
                normalized.Contains("mtp:", StringComparison.Ordinal) ||
                normalized.Contains("internal storage", StringComparison.Ordinal))
            {
                return true;
            }

            bool mounted = normalized.Contains("/mnt/", StringComparison.Ordinal) ||
                normalized.Contains("/media/", StringComparison.Ordinal) ||
                normalized.Contains("/volumes/", StringComparison.Ordinal);
            return mounted &&
                normalized.Contains("synthriders", StringComparison.Ordinal) &&
                !normalized.Contains("steamapps", StringComparison.Ordinal) &&
                (normalized.Contains("android", StringComparison.Ordinal) ||
                 normalized.Contains("mtp", StringComparison.Ordinal) ||
                 normalized.Contains("internal storage", StringComparison.Ordinal));
        }
    }
}
