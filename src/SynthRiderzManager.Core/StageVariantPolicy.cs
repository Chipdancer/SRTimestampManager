using System;
using System.Collections.Generic;
using System.IO;
using SynthRiderzManager.Core.Models;

namespace SynthRiderzManager.Core
{
    public enum StageContentLayout
    {
        Unknown,
        Modern,
        Classic,
    }

    /// <summary>
    /// SynthRidersUC is the modern content root. It uses .stage for PC and .stagedroid
    /// for Quest. Legacy roots and legacy stage sets use .spinstage, .stagequest, and
    /// .spinstagequest.
    /// </summary>
    public static class StageVariantPolicy
    {
        public static StageContentLayout DetectLayout(string path)
        {
            string root = ResolveContentRoot(path);
            if (string.Equals(
                    Path.GetFileName(root),
                    "SynthRidersUC",
                    StringComparison.OrdinalIgnoreCase))
            {
                return StageContentLayout.Modern;
            }

            ContentTypeDescriptor avatars = ContentTypeCatalog.Get(ContentType.Avatar);
            bool hasModernAvatars = Directory.Exists(Path.Combine(root, avatars.LibraryDirectory));
            bool hasClassicAvatars = !string.IsNullOrWhiteSpace(avatars.AlternateLibraryDirectory) &&
                Directory.Exists(Path.Combine(root, avatars.AlternateLibraryDirectory));
            if (hasModernAvatars && !hasClassicAvatars)
            {
                return StageContentLayout.Modern;
            }

            return hasClassicAvatars && !hasModernAvatars
                ? StageContentLayout.Classic
                : StageContentLayout.Unknown;
        }

        public static string ResolveContentRoot(string path)
        {
            string fullPath = Path.GetFullPath(path)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string name = Path.GetFileName(fullPath);
            string stagesFolder = ContentTypeCatalog.Get(ContentType.Stage).LibraryDirectory;
            return string.Equals(name, stagesFolder, StringComparison.OrdinalIgnoreCase)
                ? Path.GetDirectoryName(fullPath) ?? fullPath
                : fullPath;
        }

        public static bool IsLegacyStageFile(string fileName)
        {
            string extension = Path.GetExtension(fileName);
            return string.Equals(extension, ".spinstage", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(extension, ".stagequest", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(extension, ".spinstagequest", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsLegacyPcSpinFile(string fileName) =>
            string.Equals(
                Path.GetExtension(fileName),
                ".spinstage",
                StringComparison.OrdinalIgnoreCase);

        public static bool IsCurrentQuestStageFile(string fileName) =>
            string.Equals(
                Path.GetExtension(fileName),
                ".stagedroid",
                StringComparison.OrdinalIgnoreCase);

        public static bool IsAllowed(
            string targetDirectory,
            string fileName,
            bool apiLegacy = false,
            bool allowLegacy = false) =>
            IsAllowed(
                targetDirectory,
                fileName,
                Array.Empty<string>(),
                apiLegacy,
                allowLegacy);

        public static bool IsAllowed(
            string targetDirectory,
            string fileName,
            IEnumerable<string> siblingFileNames,
            bool apiLegacy = false,
            bool allowLegacy = false)
        {
            StageContentLayout layout = DetectLayout(targetDirectory);
            if (layout == StageContentLayout.Classic)
            {
                return !IsCurrentQuestStageFile(fileName);
            }

            if (layout != StageContentLayout.Modern)
            {
                return true;
            }

            if (allowLegacy &&
                (IsLegacyStageFile(fileName) ||
                 string.Equals(
                     Path.GetExtension(fileName),
                     ".stage",
                     StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            if (apiLegacy || !string.Equals(
                    Path.GetExtension(fileName),
                    ".stage",
                    StringComparison.OrdinalIgnoreCase))
            {
                return IsCurrentQuestStageFile(fileName) && !apiLegacy;
            }

            int version = MapVersionHelper.GetVersionNumber(fileName);
            return !siblingFileNames.Any(sibling =>
                IsLegacyPcSpinFile(sibling) &&
                MapVersionHelper.GetVersionNumber(sibling) == version);
        }
    }
}
