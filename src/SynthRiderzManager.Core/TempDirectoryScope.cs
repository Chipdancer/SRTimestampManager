using System;
using System.IO;

// Avoid annoying warnings in Unity
#nullable enable

namespace SynthRiderzManager.Core
{
    /// <summary>
    /// Owns a unique temporary directory for one operation and removes it on dispose.
    /// </summary>
    public sealed class TempDirectoryScope : IDisposable
    {
        private readonly ILogHandler? _logger;
        private bool _announced;

        public string Path { get; }

        public TempDirectoryScope(string prefix, ILogHandler? logger = null)
        {
            _logger = logger;
            Path = System.IO.Path.Join(
                FileUtils.TempPath,
                $"{prefix}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public void Announce(ILogHandler? logger = null)
        {
            if (_announced)
            {
                return;
            }

            _announced = true;
            (logger ?? _logger)?.DebugLog(
                $"Temporary download directory: {PathDisplay.Abbreviate(Path)}");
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
                _logger?.DebugLog($"Failed to remove temporary directory {PathDisplay.Abbreviate(Path)}: {e.Message}");
            }
        }
    }
}
