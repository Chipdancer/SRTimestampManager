using System;
using System.IO;

namespace SynthRiderzManager.Core
{
    /// <summary>
    /// Formats paths relative to the content root so console output stays scannable.
    /// </summary>
    public static class PathDisplay
    {
        public static string Relative(string path, string? root = null)
        {
            string? effectiveRoot = string.IsNullOrWhiteSpace(root)
                ? FileUtils.SynthCustomContentDir
                : root;
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(effectiveRoot))
            {
                return path;
            }

            try
            {
                string fullRoot = Path.GetFullPath(effectiveRoot);
                string relative = Path.GetRelativePath(fullRoot, Path.GetFullPath(path));
                return relative == ".." ||
                    relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                    ? path
                    : relative;
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException)
            {
                return path;
            }
        }
    }
}
