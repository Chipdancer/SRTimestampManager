using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using SynthRiderzManager.Core.Models;

namespace SynthRiderzManager.Core
{
    public static class MapVersionHelper
    {
        private static readonly Regex VersionRegex = new(
            @"(?:^|[-_])v(?<version>\d+)(?:[-_.]|$)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static int? GetFileVersion(string fileNameOrPath)
        {
            Match match = VersionRegex.Match(Path.GetFileName(fileNameOrPath));
            return match.Success && int.TryParse(match.Groups["version"].Value, out int version)
                ? version
                : null;
        }

        public static int GetVersionNumber(string fileNameOrPath) =>
            GetFileVersion(fileNameOrPath) ?? 1;

        public static bool HasVersionSuffix(string fileNameOrPath) =>
            GetFileVersion(fileNameOrPath).HasValue;

        public static string GetVersionTag(string fileNameOrPath) =>
            HasVersionSuffix(fileNameOrPath)
                ? $"V{GetVersionNumber(fileNameOrPath)}"
                : "";

        public static IReadOnlyList<int> FindDuplicateVersions(IEnumerable<string> fileNames) =>
            fileNames
                .GroupBy(GetVersionNumber)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key)
                .OrderBy(version => version)
                .ToList();

        public static int NextFreeVersion(IEnumerable<string> existingFileNames)
        {
            int maximum = existingFileNames.Select(GetVersionNumber).DefaultIfEmpty(0).Max();
            return Math.Max(1, maximum + 1);
        }

        public static string CreateVersionedFileName(string fileName, int version)
        {
            string directory = Path.GetDirectoryName(fileName) ?? "";
            string name = Path.GetFileNameWithoutExtension(fileName);
            string extension = Path.GetExtension(fileName);
            string draftPrefix = "";
            if (name.StartsWith("DRAFT-", StringComparison.OrdinalIgnoreCase))
            {
                draftPrefix = "DRAFT-";
                name = name.Substring(draftPrefix.Length);
            }

            int separator = name.IndexOf('-');
            if (separator < 0)
            {
                return fileName;
            }

            string id = name.Substring(0, separator);
            string remainder = name.Substring(separator + 1);
            Match existing = VersionRegex.Match(remainder);
            if (existing.Success)
            {
                remainder = VersionRegex.Replace(remainder, "-", 1).TrimStart('-');
            }

            string versioned = $"{draftPrefix}{id}-v{version}-{remainder}{extension}";
            return string.IsNullOrEmpty(directory) ? versioned : Path.Combine(directory, versioned);
        }

        public static string GetArchiveFolder(string filePath)
        {
            string? folder = Path.GetFileName(Path.GetDirectoryName(filePath));
            return ArchiveFolders.All.FirstOrDefault(candidate =>
                       string.Equals(candidate, folder, StringComparison.OrdinalIgnoreCase))
                   ?? ArchiveFolders.Active;
        }

        public static bool IsArchivePath(string filePath) =>
            !string.Equals(GetArchiveFolder(filePath), ArchiveFolders.Active, StringComparison.OrdinalIgnoreCase);
    }

    public static class SynthriderzDistributionDetector
    {
        public static bool IsSynthriderzDistributed(string filePath, int mapId, string? hash)
        {
            if (mapId > 0 && !string.IsNullOrWhiteSpace(hash))
            {
                return true;
            }

            string fileName = Path.GetFileName(filePath);
            if (mapId > 0 && fileName.StartsWith($"{mapId}-", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            try
            {
                using var archive = System.IO.Compression.ZipFile.OpenRead(filePath);
                return archive.Entries.Any(entry =>
                    string.Equals(entry.Name, "synthriderz.meta.json", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(entry.Name, "synthriderz.meta.bin", StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
