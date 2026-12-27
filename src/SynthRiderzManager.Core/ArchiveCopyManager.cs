using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using SynthRiderzManager.Core.Models;

namespace SynthRiderzManager.Core
{
    public sealed record ArchiveCopyRequest(
        int MapId,
        string SourcePath,
        ArchiveDestination Destination,
        string Hash = "");

    /// <summary>
    /// Maintains the copy-only backup folders. A map has at most one backup copy, and a
    /// reclassification removes the stale copy from the other folder.
    /// </summary>
    public sealed class ArchiveCopyManager
    {
        private readonly string _customSongsRoot;
        private readonly ILogHandler _logger;
        private readonly LocalDatabase? _database;

        public ArchiveCopyManager(
            string customSongsRoot,
            ILogHandler logger,
            LocalDatabase? database = null)
        {
            _customSongsRoot = customSongsRoot;
            _logger = logger;
            _database = database;
        }

        public bool DryRun { get; set; }

        /// <summary>
        /// Removes stale copy-only backups. Off by default: library files are never
        /// deleted unless the user explicitly asks for a purge.
        /// </summary>
        public bool Purge { get; set; }

        public void Reconcile(IEnumerable<ArchiveCopyRequest> requests)
        {
            var copiesById = ScanCopies();
            foreach (ArchiveCopyRequest request in requests)
            {
                if (request.MapId <= 0)
                {
                    continue;
                }

                copiesById.TryGetValue(request.MapId, out List<string>? copies);
                copies ??= new List<string>();

                if (string.IsNullOrWhiteSpace(request.SourcePath) ||
                    !ArchiveFolders.IsCopyOnly(request.Destination.Folder) ||
                    !File.Exists(request.SourcePath) ||
                    MapVersionHelper.IsArchivePath(request.SourcePath))
                {
                    if (Purge)
                    {
                        RemoveCopies(request.MapId, copies, reason: request.Destination.Reason);
                    }
                    else if (copies.Count > 0)
                    {
                        string locations = string.Join(
                            ", ",
                            copies.Select(copy => $"\"{DisplayPath(copy)}\""));
                        _logger.DebugLog(
                            $"Keeping backup copy for beatmap {request.MapId} at {locations}: " +
                            $"{request.Destination.Reason}. Pass --purge to remove it.");
                    }
                    continue;
                }

                string targetDirectory = Path.Combine(_customSongsRoot, request.Destination.Folder);
                string targetPath = Path.Combine(targetDirectory, Path.GetFileName(request.SourcePath));
                bool targetCurrent = File.Exists(targetPath) &&
                    FilesAreIdentical(request.SourcePath, targetPath);
                if (!targetCurrent)
                {
                    if (DryRun)
                    {
                        _logger.DebugLog(
                            request.Destination.Folder == ArchiveFolders.Unpublished
                                ? $"Dry run: would copy or update unpublished map {request.SourcePath}"
                                : $"Dry run: would copy or update private map {request.SourcePath}");
                    }
                    else if (!CopyThroughTemp(request.SourcePath, targetDirectory, targetPath))
                    {
                        continue;
                    }
                }

                RecordCopyVersion(request, targetPath);
                foreach (string stale in copies.Where(copy =>
                             !string.Equals(copy, targetPath, StringComparison.OrdinalIgnoreCase)))
                {
                    DeleteCopy(stale);
                }
            }
        }

        private Dictionary<int, List<string>> ScanCopies()
        {
            var copiesById = new Dictionary<int, List<string>>();
            foreach (string folder in new[] { ArchiveFolders.Unpublished, ArchiveFolders.Private })
            {
                string directory = Path.Combine(_customSongsRoot, folder);
                if (!Directory.Exists(directory))
                {
                    continue;
                }

                foreach (string path in Directory.GetFiles(directory, "*.synth"))
                {
                    int? id = GetMapIdFromFileName(path);
                    if (!id.HasValue)
                    {
                        continue;
                    }
                    if (!copiesById.TryGetValue(id.Value, out List<string>? copies))
                    {
                        copies = new List<string>();
                        copiesById[id.Value] = copies;
                    }
                    copies.Add(path);
                }
            }
            return copiesById;
        }

        private void RecordCopyVersion(ArchiveCopyRequest request, string targetPath)
        {
            if (_database == null || DryRun)
            {
                return;
            }

            string contentKey = DownloadPolicy.FormatContentKey(ContentType.Map, request.MapId);
            int version = MapVersionHelper.GetVersionNumber(request.SourcePath);
            string versionId = $"{contentKey}:{request.Hash}:v{version}:{request.Destination.Folder}";
            DateTime now = DateTime.UtcNow;
            _database.RecordMapVersion(new MapVersionRecord
            {
                VersionId = versionId,
                ContentKey = contentKey,
                SiteId = request.MapId,
                Hash = request.Hash,
                VersionNumber = version,
                FilePath = Path.GetFullPath(targetPath),
                FileName = Path.GetFileName(targetPath),
                FolderState = request.Destination.Folder,
                IsActive = false,
                FirstSeenAtUtc = now,
                LastSeenAtUtc = now,
                StateChangedAtUtc = now,
            }, $"copied to {request.Destination.Folder}");
        }

        private void RemoveCopies(int mapId, IEnumerable<string> copies, string reason)
        {
            var copyList = copies.ToList();
            foreach (string copy in copyList)
            {
                DeleteCopy(copy);
            }
            if (copyList.Count > 0)
            {
                string locations = string.Join(
                    ", ",
                    copyList.Select(copy => $"\"{DisplayPath(copy)}\""));
                _logger.DebugLog(
                    $"Removed copy-only backup for beatmap {mapId} at {locations}: {reason}");
            }
        }

        private string DisplayPath(string path) =>
            PathDisplay.Relative(path, Path.GetDirectoryName(Path.GetFullPath(_customSongsRoot)));

        private void DeleteCopy(string path)
        {
            if (!Purge)
            {
                _logger.DebugLog(
                    $"Keeping stale backup copy {DisplayPath(path)}; pass --purge to remove it.");
                return;
            }
            if (DryRun)
            {
                _logger.DebugLog(
                    $"Dry run: would remove stale backup copy {DisplayPath(path)}");
                return;
            }
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                    _logger.DebugLog($"Removed stale backup copy {DisplayPath(path)}");
                }
                _database?.MarkMapVersionDeleted(path, DateTime.UtcNow);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                _logger.ErrorLog(
                    $"Failed to remove stale backup copy {DisplayPath(path)}: {e.Message}");
            }
        }

        private bool CopyThroughTemp(string sourcePath, string targetDirectory, string targetPath)
        {
            string tempPath = Path.Combine(targetDirectory, $".{Guid.NewGuid():N}.tmp");
            try
            {
                Directory.CreateDirectory(targetDirectory);
                File.Copy(sourcePath, tempPath);
                File.Move(tempPath, targetPath, true);
                _logger.DebugLog($"Updated copy-only backup {DisplayPath(targetPath)}");
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                _logger.ErrorLog(
                    $"Failed to copy backup for {DisplayPath(sourcePath)}: {e.Message}");
                if (File.Exists(tempPath))
                {
                    FileUtils.DeleteFile(tempPath, _logger);
                }
                return false;
            }
        }

        private static bool FilesAreIdentical(string firstPath, string secondPath)
        {
            var first = new FileInfo(firstPath);
            var second = new FileInfo(secondPath);
            if (!first.Exists || !second.Exists || first.Length != second.Length)
            {
                return false;
            }

            using var firstStream = File.OpenRead(firstPath);
            using var secondStream = File.OpenRead(secondPath);
            byte[] firstHash = SHA256.HashData(firstStream);
            byte[] secondHash = SHA256.HashData(secondStream);
            return firstHash.SequenceEqual(secondHash);
        }

        private static int? GetMapIdFromFileName(string filePath)
        {
            string name = Path.GetFileNameWithoutExtension(filePath);
            if (name.StartsWith("DRAFT-", StringComparison.OrdinalIgnoreCase))
            {
                name = name.Substring("DRAFT-".Length);
            }

            int separator = name.IndexOf('-');
            string idText = separator < 0 ? name : name.Substring(0, separator);
            return int.TryParse(idText, out int id) && id > 0 ? id : null;
        }
    }
}
