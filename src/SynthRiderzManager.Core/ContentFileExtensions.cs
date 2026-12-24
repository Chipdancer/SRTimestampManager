using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SynthRiderzManager.Core.Models;

namespace SynthRiderzManager.Core
{
    /// <summary>
    /// File extensions that belong to the managed non-map content folders.
    /// </summary>
    public static class ContentFileExtensions
    {
        private static readonly IReadOnlyDictionary<ContentType, string[]> Allowed =
            new Dictionary<ContentType, string[]>
            {
                [ContentType.Stage] = new[] { ".stage", ".stagequest", ".spinstage", ".spinstagequest", ".stagedroid" },
                [ContentType.Avatar] = new[] { ".vrm", ".avatar", ".avtr" },
                [ContentType.Playlist] = new[] { ".playlist" },
            };

        public static IReadOnlyList<string> For(ContentType type) =>
            Allowed.TryGetValue(type, out string[]? extensions)
                ? extensions
                : Array.Empty<string>();

        public static bool IsAllowed(ContentType type, string fileName) =>
            Allowed.TryGetValue(type, out string[]? extensions) &&
            extensions.Any(extension =>
                fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase));

        public static bool IsAllowedPath(ContentType type, string filePath) =>
            IsAllowed(type, Path.GetFileName(filePath));
    }
}
