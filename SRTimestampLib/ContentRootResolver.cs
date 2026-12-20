using System;
using System.IO;
using System.Linq;

namespace SRTimestampLib
{
    /// <summary>
    /// Accepts either a SynthRidersUC content root, a parent that contains one, or a
    /// CustomSongs directory, and returns the folder that directly contains CustomSongs.
    /// </summary>
    public static class ContentRootResolver
    {
        public static string Resolve(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("A content directory is required.", nameof(path));
            }

            string fullPath = Path.GetFullPath(path);
            if (HasCustomSongs(fullPath))
            {
                return fullPath;
            }

            string child = Path.Combine(fullPath, "SynthRidersUC");
            if (HasCustomSongs(child))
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

            if (string.Equals(
                    Path.GetFileName(fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
                    "CustomSongs",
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
            Directory.Exists(Path.Combine(rootPath, "CustomSongs"));
    }
}
