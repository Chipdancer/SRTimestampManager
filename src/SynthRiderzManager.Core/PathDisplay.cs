using System;
using System.IO;
using System.Runtime.InteropServices;

namespace SynthRiderzManager.Core
{
    /// <summary>
    /// Formats paths relative to the content root so console output stays scannable.
    /// </summary>
    public static class PathDisplay
    {
        public static string AppDataLabel => GetFolderLabel(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "%APPDATA%",
            "~/.config");

        public static string LocalAppDataLabel => GetFolderLabel(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "%LOCALAPPDATA%",
            "~/.local/share");

        public static string Abbreviate(string path, string? contentRoot = null)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return path;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(path);
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException)
            {
                return path;
            }

            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string localAppData = Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData);
            if (TryReplacePrefix(fullPath, appData, AppDataLabel, out string abbreviated) ||
                TryReplacePrefix(
                    fullPath,
                    contentRoot ?? FileUtils.SynthCustomContentDir,
                    "<Content Root>",
                    out abbreviated) ||
                TryReplacePrefix(fullPath, localAppData, LocalAppDataLabel, out abbreviated))
            {
                return abbreviated;
            }

            return path;
        }

        private static string GetFolderLabel(
            string path,
            string windowsLabel,
            string fallback)
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                return windowsLabel;
            }

            if (string.IsNullOrWhiteSpace(path))
            {
                return fallback;
            }

            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(home))
            {
                try
                {
                    string relative = Path.GetRelativePath(home, path);
                    if (relative == ".")
                    {
                        return "~";
                    }
                    if (relative != ".." &&
                        !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    {
                        return "~" + Path.DirectorySeparatorChar + relative;
                    }
                }
                catch (Exception e) when (e is ArgumentException || e is NotSupportedException)
                {
                }
            }

            return path;
        }

        private static bool TryReplacePrefix(
            string fullPath,
            string? root,
            string label,
            out string abbreviated)
        {
            abbreviated = "";
            if (string.IsNullOrWhiteSpace(root))
            {
                return false;
            }

            try
            {
                string fullRoot = Path.GetFullPath(root);
                string relative = Path.GetRelativePath(fullRoot, fullPath);
                if (relative == ".." ||
                    relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                {
                    return false;
                }

                abbreviated = relative == "."
                    ? label
                    : label + Path.DirectorySeparatorChar + relative;
                return true;
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException)
            {
                return false;
            }
        }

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
