using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace SynthRiderzManager.Core
{
    /// <summary>
    /// Writes one timestamped log per process and prunes old logs from the local
    /// application-data folder. A session writes through <see cref="ConsoleOutput"/>,
    /// so redirected output and normal console output share the same file.
    /// </summary>
    public static class FileLogWriter
    {
        public const int MaxLogFiles = 10;
        public static readonly TimeSpan MaxLogAge = TimeSpan.FromDays(30);

        private static readonly object Sync = new();
        private static readonly AsyncLocal<int> SuppressionDepth = new();
        private static StreamWriter? _writer;
        private static string? _path;

        public static string? CurrentPath
        {
            get
            {
                lock (Sync)
                {
                    return _path;
                }
            }
        }

        public static bool IsActive
        {
            get
            {
                lock (Sync)
                {
                    return _writer != null;
                }
            }
        }

        /// <summary>
        /// Starts a new log file. Returns an empty string when logging is unavailable.
        /// </summary>
        public static string Start(string? folder = null, DateTime? timestamp = null)
        {
            lock (Sync)
            {
                StopCore();
                try
                {
                    string logFolder = folder ?? FileUtils.GetLogFolder();
                    Directory.CreateDirectory(logFolder);
                    DateTime startedAt = timestamp ?? DateTime.Now;
                    string path = BuildPath(logFolder, startedAt);
                    var stream = new FileStream(
                        path,
                        FileMode.CreateNew,
                        FileAccess.Write,
                        FileShare.Read);
                    _writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
                    {
                        AutoFlush = true,
                    };
                    _path = path;
                    PruneCore(logFolder, DateTime.UtcNow);
                    return path;
                }
                catch (Exception e) when (
                    e is IOException ||
                    e is UnauthorizedAccessException ||
                    e is ArgumentException ||
                    e is NotSupportedException)
                {
                    StopCore();
                    return "";
                }
            }
        }

        public static void Stop()
        {
            lock (Sync)
            {
                StopCore();
            }
        }

        /// <summary>
        /// Writes raw console output. Progress renderers suppress their cursor drawing
        /// and write their semantic status through <see cref="WriteLine"/> instead.
        /// </summary>
        public static void Write(string? text)
        {
            if (string.IsNullOrEmpty(text) || SuppressionDepth.Value > 0)
            {
                return;
            }

            lock (Sync)
            {
                try
                {
                    _writer?.Write(text);
                }
                catch (IOException)
                {
                    StopCore();
                }
            }
        }

        public static void WriteLine(string? message)
        {
            if (SuppressionDepth.Value > 0)
            {
                return;
            }

            lock (Sync)
            {
                try
                {
                    _writer?.WriteLine(message ?? "");
                }
                catch (IOException)
                {
                    StopCore();
                }
            }
        }

        public static IDisposable Suppress()
        {
            SuppressionDepth.Value++;
            return new SuppressionScope();
        }

        internal static int Prune(string folder, DateTime utcNow)
        {
            lock (Sync)
            {
                return PruneCore(folder, utcNow);
            }
        }

        private static string BuildPath(string folder, DateTime timestamp)
        {
            string baseName = $"srm-{timestamp:yyyy-MM-dd_HHmmss}";
            string path = Path.Combine(folder, baseName + ".log");
            int suffix = 1;
            while (File.Exists(path))
            {
                path = Path.Combine(folder, $"{baseName}-{suffix}.log");
                suffix++;
            }

            return path;
        }

        private static int PruneCore(string folder, DateTime utcNow)
        {
            if (!Directory.Exists(folder))
            {
                return 0;
            }

            FileInfo[] files = Directory
                .EnumerateFiles(folder, "srm-*.log")
                .Select(path => new FileInfo(path))
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .ToArray();
            int removed = 0;
            int kept = 0;
            foreach (FileInfo file in files)
            {
                bool withinCount = kept < MaxLogFiles;
                bool withinAge = utcNow - file.LastWriteTimeUtc <= MaxLogAge;
                if (withinCount && withinAge)
                {
                    kept++;
                    continue;
                }

                try
                {
                    file.Delete();
                    removed++;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                }
            }

            return removed;
        }

        private static void StopCore()
        {
            _writer?.Dispose();
            _writer = null;
            _path = null;
        }

        private sealed class SuppressionScope : IDisposable
        {
            private bool _disposed;

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                SuppressionDepth.Value--;
            }
        }
    }
}
