using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using Newtonsoft.Json;

// Avoid annoying warnings in Unity
#nullable enable

namespace SRTimestampLib
{
    /// <summary>
    /// Holds a process-wide lock for tools that share the local database, SynthDB, mapping file,
    /// missing-ID cache, and temp directory.
    /// </summary>
    public sealed class InstallLock : IDisposable
    {
        // Keep the legacy name so old and new executables still exclude each other.
        private const string LockFileName = "SRTimestampManager.lock";
        private const string InfoSuffix = ".info";

        private readonly FileStream _stream;
        private bool _disposed;

        private InstallLock(string lockPath, string infoPath, FileStream stream)
        {
            LockPath = lockPath;
            InfoPath = infoPath;
            _stream = stream;
        }

        public string LockPath { get; }

        public string InfoPath { get; }

        /// <summary>
        /// Returns null when another process holds the lock.
        /// </summary>
        public static InstallLock? AcquireOrNull(ISRLogHandler logger, string? lockPath = null) =>
            TryAcquire(logger, out InstallLock? installLock, lockPath) ? installLock : null;

        /// <summary>
        /// Tries to acquire the default install lock. Returns false when another process holds it.
        /// </summary>
        public static bool TryAcquire(
            ISRLogHandler logger,
            out InstallLock? installLock,
            string? lockPath = null)
        {
            installLock = null;
            string path = string.IsNullOrWhiteSpace(lockPath)
                ? Path.Combine(FileUtils.GetPersistentFolder(), LockFileName)
                : Path.GetFullPath(lockPath);

            try
            {
                string? directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                // FileShare.None makes the operating system reject a second holder. Metadata is
                // written to a separate info file so waiting processes can report the holder.
                var stream = new FileStream(
                    path,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None);

                try
                {
                    string infoPath = GetInfoPath(path);
                    WriteLockInfo(infoPath);
                    installLock = new InstallLock(path, infoPath, stream);
                    return true;
                }
                catch
                {
                    stream.Dispose();
                    throw;
                }
            }
            catch (IOException)
            {
                LogHeldLock(logger, path);
                return false;
            }
            catch (UnauthorizedAccessException e)
            {
                logger.ErrorLog($"Unable to access the install lock at '{path}': {e.Message}");
                return false;
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Unable to acquire the install lock at '{path}': {e.Message}");
                return false;
            }
        }

        private static string GetInfoPath(string lockPath) => lockPath + InfoSuffix;

        private static void WriteLockInfo(string infoPath)
        {
            var info = new LockInfo
            {
                Pid = Process.GetCurrentProcess().Id,
                ProcessName = GetProcessName(),
                StartedUtc = GetProcessStartTimeUtc(),
                AcquiredUtc = DateTime.UtcNow,
                MachineName = Environment.MachineName,
                UserName = Environment.UserName,
            };

            string json = JsonConvert.SerializeObject(info, Formatting.Indented);
            File.WriteAllText(infoPath, json, Encoding.UTF8);
        }

        private static void LogHeldLock(ISRLogHandler logger, string path)
        {
            LockInfo? info = TryReadLockInfo(GetInfoPath(path));
            if (info == null)
            {
                logger.ErrorLog(
                    "Another SynthRiderzManager instance is already running. " +
                    "Close it and try again.");
                return;
            }

            logger.ErrorLog(
                $"Another SynthRiderzManager instance is already running " +
                $"(PID {info.Pid}, {info.ProcessName}, started {info.StartedUtc:O}). " +
                "Close it and try again. The lock is released automatically when that process exits.");
        }

        private static LockInfo? TryReadLockInfo(string infoPath)
        {
            try
            {
                string json = File.ReadAllText(infoPath);
                return JsonConvert.DeserializeObject<LockInfo>(json);
            }
            catch
            {
                return null;
            }
        }

        private static string GetProcessName()
        {
            try
            {
                return Process.GetCurrentProcess().ProcessName;
            }
            catch
            {
                return "unknown";
            }
        }

        private static DateTime GetProcessStartTimeUtc()
        {
            try
            {
                return Process.GetCurrentProcess().StartTime.ToUniversalTime();
            }
            catch
            {
                return DateTime.UtcNow;
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _stream.Dispose();

            // Do not delete the lock file. Deleting it after releasing the stream races with a
            // new holder and could let a third process acquire a separate lock file.
        }

        private sealed class LockInfo
        {
            public int Pid { get; set; }
            public string ProcessName { get; set; } = "";
            public DateTime StartedUtc { get; set; }
            public DateTime AcquiredUtc { get; set; }
            public string MachineName { get; set; } = "";
            public string UserName { get; set; } = "";
        }
    }
}
