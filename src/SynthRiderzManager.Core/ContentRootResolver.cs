using System;
using System.IO;
using System.Linq;
using SynthRiderzManager.Core.Models;

namespace SynthRiderzManager.Core
{
    /// <summary>
    /// Accepts either a SynthRidersUC content root, a parent that contains one, or a
    /// CustomSongs directory, and returns the folder that directly contains CustomSongs.
    /// </summary>
    public static class ContentRootResolver
    {
        public static bool LooksLikeDirectory(string arg)
        {
            if (string.IsNullOrWhiteSpace(arg))
            {
                return false;
            }

            string cleaned = Normalize(arg);
            return Directory.Exists(cleaned) ||
                cleaned == "." ||
                cleaned == ".." ||
                cleaned.StartsWith("~", StringComparison.Ordinal) ||
                cleaned.Contains(Path.DirectorySeparatorChar) ||
                cleaned.Contains(Path.AltDirectorySeparatorChar) ||
                cleaned.Contains('\\');
        }

        public static string Normalize(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("A content directory is required.", nameof(path));
            }

            string cleaned = path.Trim();
            if (cleaned.Length >= 2 && cleaned[0] == '"' && cleaned[^1] == '"')
            {
                cleaned = cleaned[1..^1].Trim();
            }
            return cleaned.TrimEnd('"');
        }

        public static string Resolve(string path)
        {
            string fullPath = Path.GetFullPath(Normalize(path));
            if (HasCustomSongs(fullPath))
            {
                return fullPath;
            }

            string child = Path.Combine(fullPath, "SynthRidersUC");
            if (Directory.Exists(child) && HasCustomSongs(child))
            {
                return child;
            }

            if (Directory.Exists(fullPath))
            {
                string? nested = Directory
                    .EnumerateDirectories(fullPath)
                    .FirstOrDefault(directory =>
                        string.Equals(
                            Path.GetFileName(directory),
                            "SynthRidersUC",
                            StringComparison.OrdinalIgnoreCase) &&
                        HasCustomSongs(directory));
                if (nested != null)
                {
                    return nested;
                }
            }

            if (Directory.Exists(child))
            {
                return child;
            }

            if (string.Equals(
                    Path.GetFileName(fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
                    ContentTypeCatalog.Get(ContentType.Map).LibraryDirectory,
                    StringComparison.OrdinalIgnoreCase))
            {
                string? parent = Path.GetDirectoryName(fullPath);
                if (parent != null && HasCustomSongs(parent))
                {
                    return parent;
                }
            }

            return fullPath;
        }

        private static bool HasCustomSongs(string rootPath) =>
            Directory.Exists(Path.Combine(
                rootPath,
                ContentTypeCatalog.Get(ContentType.Map).LibraryDirectory));
    }
}
