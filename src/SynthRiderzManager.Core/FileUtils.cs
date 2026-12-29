using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SynthRiderzManager.Core.Models;
using Newtonsoft.Json;
#if !UNITY_6000_2_OR_NEWER
using MemoryPack;
#endif

// Avoid annoying warnings in Unity
#nullable enable

namespace SynthRiderzManager.Core
{
    public static class FileUtils
    {
        // Hardcoded expected path for Android builds, but let the editor (and other console apps) try to figure it out
#if UNITY_ANDROID && !UNITY_EDITOR
        public readonly static string SynthCustomContentDir = "/sdcard/SynthRidersUC/";
#else
        internal static IReadOnlyList<string> GetDefaultSynthCustomContentDirCandidates()
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                return new[]
                {
                    @"C:\Program Files (x86)\Steam\steamapps\common\SynthRiders\SynthRidersUC",
                    @"C:\Program Files\Steam\steamapps\common\SynthRiders\SynthRidersUC",
                };
            }

            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                return new[]
                {
                    Path.Combine(
                        home,
                        "Library",
                        "Application Support",
                        "Steam",
                        "steamapps",
                        "common",
                        "SynthRiders",
                        "SynthRidersUC"),
                };
            }

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                string[] steamRoots =
                {
                    Path.Combine(home, ".steam", "steam"),
                    Path.Combine(home, ".steam", "root"),
                    Path.Combine(home, ".local", "share", "Steam"),
                    Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam"),
                    Path.Combine(home, "snap", "steam", "common", ".local", "share", "Steam"),
                };
                return steamRoots
                    .Select(root => Path.Combine(
                        root,
                        "steamapps",
                        "common",
                        "SynthRiders",
                        "SynthRidersUC"))
                    .ToArray();
            }

            return new[] { "/sdcard/SynthRidersUC" };
        }

        private static string GetDefaultSynthCustomContentDir()
        {
            IReadOnlyList<string> candidates = GetDefaultSynthCustomContentDirCandidates();
            return candidates.FirstOrDefault(Directory.Exists) ?? candidates[0];
        }

        public static string OverrideSynthCustomContentDir = "";

        public static string OverridePersistentFolder = "";

        public static string OverrideLogFolder = "";

        public static string SynthCustomContentDir
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(OverrideSynthCustomContentDir))
                {
                    return OverrideSynthCustomContentDir;
                }

                string? environmentOverride = Environment.GetEnvironmentVariable("SYNTHRIDERS_UC");
                return !string.IsNullOrWhiteSpace(environmentOverride)
                    ? environmentOverride
                    : GetDefaultSynthCustomContentDir();
            }
        }
#endif

        public static string TorrentCacheDirectory
        {
            // Take advantage of the custom dir being present, and add our own
            get
            {
                var cacheDir = Path.Combine(SynthCustomContentDir, "SongDlCache");
                Directory.CreateDirectory(cacheDir);
                return cacheDir;
            }
        }

        public static string CachedTorrentFile => Path.Combine(TorrentCacheDirectory, "cached.torrent");

        public static string TorrentDownloadDirectory
        {
            // Take advantage of the custom dir being present, and add our own
            get
            {
                var cacheDir = Path.Combine(SynthCustomContentDir, "SongDl");
                Directory.CreateDirectory(cacheDir);
                return cacheDir;
            }
        }

        public static string CustomSongsPath =>
            ContentTypeCatalog.GetLibraryDirectory(ContentType.Map, SynthCustomContentDir);
        public static string CustomStagesPath =>
            ContentTypeCatalog.GetLibraryDirectory(ContentType.Stage, SynthCustomContentDir);
        public static string CustomPlaylistsPath =>
            ContentTypeCatalog.GetLibraryDirectory(ContentType.Playlist, SynthCustomContentDir);
        public static string CustomAvatarsPath =>
            ContentTypeCatalog.GetLibraryDirectory(ContentType.Avatar, SynthCustomContentDir);

        public static string GetContentDirectory(ContentType type) =>
            ContentTypeCatalog.GetLibraryDirectory(type, SynthCustomContentDir);

        public static string SynthDBPath => Path.GetFullPath(Path.Join(SynthCustomContentDir, "SynthDB"));

        public static string TempPath
        {
#if UNITY_2021_3_OR_NEWER
            get { return UnityEngine.Application.temporaryCachePath; }
#else
            get { return GetTempFolder(); }
#endif
        }

        /// <summary>
        /// Scratch space for downloads. It stays on the local machine, unlike the
        /// roaming API cache, because downloaded archives can be large.
        /// </summary>
        public static string GetTempFolder()
        {
            string root;
            if (!string.IsNullOrWhiteSpace(OverridePersistentFolder))
            {
                root = Path.Combine(OverridePersistentFolder, "Temp");
            }
            else
            {
                root = Path.Combine(GetLocalAppDataFolder(), "SynthRiderzManager", "Temp");
            }

            Directory.CreateDirectory(root);
            return root;
        }

        /// <summary>
        /// Roaming per-user application data: %APPDATA% on Windows, the XDG config
        /// folder on Linux, and the platform equivalent on macOS.
        /// </summary>
        public static string GetAppDataFolder()
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrWhiteSpace(appData))
            {
                appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            }
            if (string.IsNullOrWhiteSpace(appData))
            {
                appData = Path.GetTempPath();
            }

            return appData;
        }

        /// <summary>
        /// Local per-user application data: %LOCALAPPDATA% on Windows, the XDG data
        /// folder on Linux, and the platform equivalent on macOS.
        /// </summary>
        public static string GetLocalAppDataFolder()
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData))
            {
                localAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            }
            if (string.IsNullOrWhiteSpace(localAppData))
            {
                localAppData = Path.GetTempPath();
            }

            return localAppData;
        }

        /// <summary>
        /// Shared manager state. Desktop uses the per-user roaming application-data
        /// folder so one cache can serve every Synth Riders installation.
        /// </summary>
        public static string GetPersistentFolder()
        {
            if (!string.IsNullOrWhiteSpace(OverridePersistentFolder))
            {
                Directory.CreateDirectory(OverridePersistentFolder);
                return OverridePersistentFolder;
            }

#if UNITY_2021_3_OR_NEWER
            return UnityEngine.Application.persistentDataPath;
#else
            string managerRoot = Path.Combine(GetAppDataFolder(), "SynthRiderzManager");
            Directory.CreateDirectory(managerRoot);
            return managerRoot;
#endif
        }

        /// <summary>
        /// Rolling timestamped logs live beside the local cache, not the roaming cache.
        /// </summary>
        public static string GetLogFolder()
        {
            if (!string.IsNullOrWhiteSpace(OverrideLogFolder))
            {
                Directory.CreateDirectory(OverrideLogFolder);
                return OverrideLogFolder;
            }

            string logRoot = Path.Combine(
                GetLocalAppDataFolder(),
                "SynthRiderzManager",
                "Logs");
            Directory.CreateDirectory(logRoot);
            return logRoot;
        }

        /// <summary>
        /// Shared cache for API responses that apply to every Synth Riders installation.
        /// </summary>
        public static string GetApiCachePath() =>
            Path.Combine(GetPersistentFolder(), "api-cache.sqlite");

        /// <summary>
        /// Per-installation manager folder. Library databases and other files tied to one
        /// Synth Riders installation live beside that installation.
        /// </summary>
        public static string GetLocalManagerFolder() =>
            GetLocalManagerFolderOrNull() ?? GetPersistentFolder();

        /// <summary>
        /// Returns the per-installation manager folder only when a content root is known.
        /// Callers use null to mean "this process has no library scope".
        /// </summary>
        public static string? GetLocalManagerFolderOrNull()
        {
            string contentDirectory = SynthCustomContentDir;
            if (string.IsNullOrWhiteSpace(contentDirectory) ||
                !Directory.Exists(contentDirectory))
            {
                return null;
            }

            return GetLocalManagerFolder(contentDirectory);
        }

        public static string GetLocalManagerFolder(string contentDirectory)
        {
            string managerRoot = Path.Combine(contentDirectory, "SynthRiderzManager");
            Directory.CreateDirectory(managerRoot);
            return managerRoot;
        }

        /// <summary>
        /// Local map database for the selected Synth Riders content directory.
        /// </summary>
        public static string GetLocalDatabasePath() =>
            Path.Combine(GetLocalManagerFolder(), "library.sqlite");

        /// <summary>
        /// Returns true when <paramref name="path"/> resolves inside <paramref name="root"/>.
        /// Symbolic links are resolved first, so a link inside the root cannot point outside it.
        /// </summary>
        public static bool IsPathInside(string root, string path)
        {
            if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            string realRoot = ResolvePath(root);
            string realPath = ResolvePath(path);
            string relative = Path.GetRelativePath(realRoot, realPath);
            return !Path.IsPathRooted(relative) &&
                   !string.Equals(relative, "..", StringComparison.Ordinal) &&
                   !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        }

        private static string ResolvePath(string path)
        {
            string fullPath = Path.GetFullPath(path);
            string? root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrEmpty(root))
            {
                return fullPath;
            }

            string current = root;
            string remainder = fullPath.Substring(root.Length);
            foreach (string part in remainder.Split(
                new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                StringSplitOptions.RemoveEmptyEntries))
            {
                string candidate = Path.Combine(current, part);
                try
                {
                    FileSystemInfo info = Directory.Exists(candidate)
                        ? new DirectoryInfo(candidate)
                        : new FileInfo(candidate);
                    FileSystemInfo? target = info.ResolveLinkTarget(returnFinalTarget: true);
                    if (target != null)
                    {
                        candidate = target.FullName;
                    }
                }
                catch (IOException)
                {
                    // A broken link cannot be resolved; keep the literal path.
                }
                catch (UnauthorizedAccessException)
                {
                }

                current = candidate;
            }

            return Path.GetFullPath(current);
        }

        /// Attempts to move a file, overwriting if dstPath already exists.
        /// Uses an atomic rename when possible and a same-directory temp file otherwise.
        /// Returns true if the destination contains the source contents, false if it failed.
        public static bool MoveFileOverwrite(string srcPath, string destPath, ILogHandler logger)
        {
            if (string.IsNullOrWhiteSpace(srcPath) || string.IsNullOrWhiteSpace(destPath))
            {
                logger.ErrorLog("Cannot move a file with an empty source or destination path.");
                return false;
            }

            string? tempPath = null;
            try
            {
                string source = Path.GetFullPath(srcPath);
                string destination = Path.GetFullPath(destPath);
                if (!File.Exists(source))
                {
                    logger.ErrorLog($"Cannot move missing file {srcPath}.");
                    return false;
                }

                if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                string? destinationDirectory = Path.GetDirectoryName(destination);
                if (string.IsNullOrEmpty(destinationDirectory))
                {
                    logger.ErrorLog($"Cannot move {srcPath} to a destination without a directory.");
                    return false;
                }

                Directory.CreateDirectory(destinationDirectory);

                try
                {
                    File.Move(source, destination, overwrite: true);
                    return true;
                }
                catch (IOException)
                {
                    // Cross-volume moves and some platforms do not support rename-overwrite.
                }

                tempPath = Path.Combine(
                    destinationDirectory,
                    $".{Path.GetFileName(destination)}.{Guid.NewGuid():N}.tmp");
                CopyFileDurable(source, tempPath);

                if (File.Exists(destination))
                {
                    try
                    {
                        File.Replace(tempPath, destination, destinationBackupFileName: null, ignoreMetadataErrors: true);
                    }
                    catch (PlatformNotSupportedException)
                    {
                        File.Copy(tempPath, destination, overwrite: true);
                        File.Delete(tempPath);
                    }
                }
                else
                {
                    File.Move(tempPath, destination);
                }

                tempPath = null;

                try
                {
                    File.Delete(source);
                }
                catch (System.Exception e)
                {
                    // The destination is already correct; leaving the source is safer than
                    // reporting a failed move that would cause a retry to overwrite it.
                    logger.ErrorLog($"Moved {srcPath} to {destPath}, but could not remove the source: {e.Message}");
                }

                return true;
            }
            catch (System.Exception e)
            {
                logger.ErrorLog($"Failed to move {srcPath} to {destPath}! {e.Message}");
                return false;
            }
            finally
            {
                if (tempPath != null)
                {
                    try
                    {
                        if (File.Exists(tempPath))
                        {
                            File.Delete(tempPath);
                        }
                    }
                    catch
                    {
                        // Best-effort cleanup; the temp file is harmless.
                    }
                }
            }
        }

        private static void CopyFileDurable(string sourcePath, string destinationPath)
        {
            using var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var destination = new FileStream(
                destinationPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None);
            source.CopyTo(destination);
            destination.Flush(flushToDisk: true);
        }

        /// <summary>
        /// Copies a file through a same-directory temp file and flushes it before replacing
        /// the destination, so an interrupted copy does not leave a truncated backup.
        /// </summary>
        public static bool TryCopyFileDurable(string sourcePath, string destinationPath, ILogHandler logger)
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || string.IsNullOrWhiteSpace(destinationPath))
            {
                logger.ErrorLog("Cannot copy a file with an empty source or destination path.");
                return false;
            }

            string? tempPath = null;
            try
            {
                string source = Path.GetFullPath(sourcePath);
                string destination = Path.GetFullPath(destinationPath);
                if (!File.Exists(source))
                {
                    logger.ErrorLog($"Cannot copy missing file {sourcePath}.");
                    return false;
                }

                string? destinationDirectory = Path.GetDirectoryName(destination);
                if (string.IsNullOrEmpty(destinationDirectory))
                {
                    logger.ErrorLog($"Cannot copy {sourcePath} to a destination without a directory.");
                    return false;
                }

                Directory.CreateDirectory(destinationDirectory);
                tempPath = Path.Combine(
                    destinationDirectory,
                    $".{Path.GetFileName(destination)}.{Guid.NewGuid():N}.tmp");
                CopyFileDurable(source, tempPath);

                if (File.Exists(destination))
                {
                    try
                    {
                        File.Replace(tempPath, destination, destinationBackupFileName: null, ignoreMetadataErrors: true);
                    }
                    catch (PlatformNotSupportedException)
                    {
                        File.Copy(tempPath, destination, overwrite: true);
                        File.Delete(tempPath);
                    }
                }
                else
                {
                    File.Move(tempPath, destination);
                }

                tempPath = null;
                return true;
            }
            catch (System.Exception e)
            {
                logger.ErrorLog($"Failed to copy {sourcePath} to {destinationPath}: {e.Message}");
                return false;
            }
            finally
            {
                if (tempPath != null)
                {
                    try
                    {
                        if (File.Exists(tempPath))
                        {
                            File.Delete(tempPath);
                        }
                    }
                    catch
                    {
                        // Best-effort cleanup; the temp file is harmless.
                    }
                }
            }
        }

        /// <summary>
        /// Moves a corrupt file into a CORRUPT subdirectory next to it so it is not retried
        /// forever and is not silently deleted.
        /// </summary>
        public static string? QuarantineFile(string filePath, string reason, ILogHandler logger)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return null;
            }

            try
            {
                string source = Path.GetFullPath(filePath);
                string? directory = Path.GetDirectoryName(source);
                if (string.IsNullOrEmpty(directory))
                {
                    logger.ErrorLog($"Cannot quarantine {filePath}: it has no parent directory.");
                    return null;
                }

                string quarantineDirectory = Path.Combine(directory, "CORRUPT");
                Directory.CreateDirectory(quarantineDirectory);
                string destination = Path.Combine(quarantineDirectory, Path.GetFileName(source));
                if (File.Exists(destination))
                {
                    destination = Path.Combine(
                        quarantineDirectory,
                        $"{Path.GetFileNameWithoutExtension(source)}-{Guid.NewGuid():N}{Path.GetExtension(source)}");
                }

                File.Move(source, destination);
                logger.ErrorLog($"Quarantined {Path.GetFileName(source)} in {quarantineDirectory}: {reason}");
                return destination;
            }
            catch (System.Exception e)
            {
                logger.ErrorLog($"Failed to quarantine {filePath}: {e.Message}");
                return null;
            }
        }

        public static async Task<bool> WriteToFile(byte[] bytes, string filePath, ILogHandler logger)
        {
            try
            {
                using (FileStream fs = new FileStream(filePath, FileMode.Create, FileAccess.ReadWrite))
                {
                    await fs.WriteAsync(bytes);
                    return true;
                }
            }
            catch (System.Exception e)
            {
                logger.ErrorLog($"Failed to write to {filePath}: {e.Message}");
                return false;
            }
        }

        public static async Task<bool> WriteToFileJson<T>(T? value, string filePath, ILogHandler logger)
        {
            try
            {
                var json = JsonConvert.SerializeObject(value, Formatting.Indented);
                return await WriteToFile(json, filePath, logger);
            }
            catch (Exception ex)
            {
                logger.ErrorLog($"Failed to write to {filePath}: {ex.Message}");
                return false;
            }
        }

        public static async Task<bool> WriteToFile(string contents, string filePath, ILogHandler logger)
        {
            return await WriteToFile(Encoding.UTF8.GetBytes(contents), filePath, logger);
        }

#if !UNITY_6000_2_OR_NEWER
        /// <summary>
        /// Writes a value to the given file path as a memory packed file
        /// </summary>
        /// <param name="value"></param>
        /// <param name="filePath"></param>
        /// <param name="logger"></param>
        /// <param name="cancellationToken"></param>
        /// <typeparam name="T"></typeparam>
        /// <returns>True if successful, false on exception</returns>
        public static async Task<bool> WriteToFileMemoryPacked<T>(T? value, string filePath, ILogHandler logger, CancellationToken cancellationToken = default)
        {
            try
            {
                using (FileStream fs = new FileStream(filePath, FileMode.Create, FileAccess.ReadWrite))
                {
                    await MemoryPackSerializer.SerializeAsync(fs, value, cancellationToken: cancellationToken);
                    return true;
                }
            }
            catch (System.Exception e)
            {
                logger.ErrorLog($"Failed to write to {filePath}: {e.Message}");
                return false;
            }
        }
#endif

        public static async Task<bool> AppendToFile(byte[] bytes, string filePath, ILogHandler logger)
        {
            try
            {
                using (FileStream fs = new FileStream(filePath, FileMode.Append, FileAccess.Write))
                {
                    await fs.WriteAsync(bytes);
                    return true;
                }
            }
            catch (System.Exception e)
            {
                logger.ErrorLog("Failed to append to file: " + e.Message);
                return false;
            }
        }

        public static async Task<bool> AppendToFile(string contents, string filePath, ILogHandler logger)
        {
            return await AppendToFile(Encoding.UTF8.GetBytes(contents), filePath, logger);
        }

#if !UNITY_6000_2_OR_NEWER
        /// Reads file contents and parses into given type. Assumes memorypack input.
        /// Returns null on failure.
        public static async Task<T?> ReadFileMemoryPack<T>(string filePath, ILogHandler logger)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
            {
                return default(T);
            }

            try
            {
                using (Stream stream = new FileStream(filePath, FileMode.Open, FileAccess.Read))
                using (BufferedStream bufferedStream = new BufferedStream(stream))
                {
                    var contents = await MemoryPackSerializer.DeserializeAsync<T>(bufferedStream);
                    return contents;
                }
            }
            catch (System.Exception e)
            {
                logger.ErrorLog($"Failed to parse file {Path.GetFileNameWithoutExtension(filePath)}: {e.Message}");
            }

            return default(T);
        }
#endif

        /// Reads file contents and parses into given type. Assumes json input.
        /// Returns null on failure.
        public static async Task<T?> ReadFileJson<T>(string filePath, ILogHandler logger)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
            {
                return default(T);
            }

            try
            {
                using (Stream stream = new FileStream(filePath, FileMode.Open, FileAccess.Read))
                using (BufferedStream bufferedStream = new BufferedStream(stream))
                using (System.IO.StreamReader sr = new System.IO.StreamReader(bufferedStream))
                {
                    var metadata = JsonConvert.DeserializeObject<T>(await sr.ReadToEndAsync());
                    return metadata;
                }
            }
            catch (System.Exception e)
            {
                logger.ErrorLog($"Failed to parse file {Path.GetFileNameWithoutExtension(filePath)}: {e.Message}");
            }

            return default(T);
        }

        public static void EmptyDirectory(string dirPath)
        {
            var di = new DirectoryInfo(dirPath);
            foreach (var file in di.EnumerateFiles())
            {
                file.Delete();
            }
            foreach (var dir in di.EnumerateDirectories())
            {
                dir.Delete(true);
            }
        }

        /// Sets file times to the given dateModified time, assuming UTC time.
        /// Return true if updated, false if error
        public static bool TrySetDateModifiedUtc(string filePath, DateTime dateModifiedUtc, ILogHandler logger)
        {
            try
            {
                // Might as well set all of them
                File.SetLastWriteTimeUtc(filePath, dateModifiedUtc);
                File.SetLastAccessTimeUtc(filePath, dateModifiedUtc);
                File.SetCreationTimeUtc(filePath, dateModifiedUtc);

                return true;
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Failed to set file dates for {Path.GetFileName(filePath)}: {e.Message}");
                return false;
            }
        }

        /// <summary>
        /// Sets file times only when the date modified differs from the requested time.
        /// Returns true on success (including when no change was needed), false on error.
        /// <paramref name="changed"/> reports whether the file was actually written.
        /// </summary>
        public static bool TrySetDateModifiedUtcIfDifferent(
            string filePath,
            DateTime dateModifiedUtc,
            ILogHandler logger,
            out bool changed)
        {
            changed = false;
            if (!TryGetDateModifiedUtc(filePath, logger, out var currentDateModifiedUtc) ||
                currentDateModifiedUtc == dateModifiedUtc)
            {
                return currentDateModifiedUtc == dateModifiedUtc;
            }

            if (!TrySetDateModifiedUtc(filePath, dateModifiedUtc, logger))
            {
                return false;
            }

            changed = true;
            return true;
        }

        public static bool TrySetDateModifiedUtcIfDifferent(
            string filePath,
            DateTime dateModifiedUtc,
            ILogHandler logger) =>
            TrySetDateModifiedUtcIfDifferent(filePath, dateModifiedUtc, logger, out _);

        /// <summary>
        /// Tries to get the date modified of the given file
        /// </summary>
        /// <param name="filePath">Path to file</param>
        /// <param name="dateModifiedUtc">The date modified if this returns true, else DateTime.UnixEpoch</param>
        /// <param name="logger"></param>
        /// <returns>True if date was retrieved, false on failure (i.e. file not found)</returns>
        public static bool TryGetDateModifiedUtc(string filePath, ILogHandler logger, out DateTime dateModifiedUtc)
        {
            dateModifiedUtc = DateTime.UnixEpoch;

            if (!File.Exists(filePath))
            {
                logger.ErrorLog($"Failed to get file dates for {Path.GetFileName(filePath)}: file does not exist");
                return false;
            }

            try
            {
                dateModifiedUtc = File.GetLastWriteTimeUtc(filePath);
                return true;
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Failed to get file dates for {Path.GetFileName(filePath)}: {e.Message}");
                return false;
            }
        }

        public static async Task<string?> ComputeSha256HexAsync(
            string filePath,
            CancellationToken cancellationToken = default)
        {
            try
            {
                using var sha256 = SHA256.Create();
                await using var stream = File.OpenRead(filePath);
                byte[] digest = await sha256.ComputeHashAsync(stream, cancellationToken);
                return Convert.ToHexString(digest).ToLowerInvariant();
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static async Task<(string? Sha256, string? Md5)> ComputeFileHashesAsync(
            string filePath,
            CancellationToken cancellationToken = default)
        {
            try
            {
                using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
                await using var stream = File.OpenRead(filePath);
                byte[] buffer = new byte[81920];
                int bytesRead;
                while ((bytesRead = await stream.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    sha256.AppendData(buffer, 0, bytesRead);
                    md5.AppendData(buffer, 0, bytesRead);
                }

                return (
                    Convert.ToHexString(sha256.GetHashAndReset()).ToLowerInvariant(),
                    Convert.ToHexString(md5.GetHashAndReset()).ToLowerInvariant());
            }
            catch (Exception)
            {
                return (null, null);
            }
        }

        public static bool FilesAreIdentical(string firstPath, string secondPath)
        {
            var firstInfo = new FileInfo(firstPath);
            var secondInfo = new FileInfo(secondPath);
            if (firstInfo.Length != secondInfo.Length)
            {
                return false;
            }

            using var sha256 = SHA256.Create();
            using var firstStream = File.OpenRead(firstPath);
            byte[] firstHash = sha256.ComputeHash(firstStream);
            using var secondStream = File.OpenRead(secondPath);
            byte[] secondHash = sha256.ComputeHash(secondStream);
            return firstHash.SequenceEqual(secondHash);
        }

        public static bool DeleteFile(string filePath, ILogHandler logger)
        {
            try
            {
                File.Delete(filePath);
                return true;
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Failed to delete file at path {filePath}: {e.Message}");
                return false;
            }
        }
    }
}
