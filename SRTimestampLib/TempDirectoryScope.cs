using System;
using System.IO;

// Avoid annoying warnings in Unity
#nullable enable

namespace SRTimestampLib
{
    /// <summary>
    /// Owns a unique temporary directory for one operation and removes it on dispose.
    /// </summary>
    public sealed class TempDirectoryScope : IDisposable
    {
        private readonly ISRLogHandler? _logger;

        public string Path { get; }

        public TempDirectoryScope(string prefix, ISRLogHandler? logger = null)
        {
            _logger = logger;
            Path = System.IO.Path.Join(
                FileUtils.TempPath,
                $"{prefix}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                {
                    Directory.Delete(Path, recursive: true);
                }
            }
            catch (Exception e)
            {
                _logger?.DebugLog($"Failed to remove temporary directory {Path}: {e.Message}");
            }
        }
    }
}
