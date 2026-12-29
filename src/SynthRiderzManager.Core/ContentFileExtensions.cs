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
        public static IReadOnlyList<string> For(ContentType type) =>
            ContentTypeCatalog.Get(type).FileExtensions;

        public static bool IsAllowed(ContentType type, string fileName) =>
            ContentTypeCatalog.Get(type).FileExtensions.Any(extension =>
                fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase));

        public static bool IsAllowedPath(ContentType type, string filePath) =>
            IsAllowed(type, Path.GetFileName(filePath));
    }
}
