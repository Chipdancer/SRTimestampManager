using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SynthRiderzManager.Core.Models;

namespace SynthRiderzManager.Core
{
    public sealed record ContentFileRename(
        ContentType ContentType,
        int ContentId,
        string OldPath,
        string NewPath);

    public sealed record ContentFileReconcileResult(
        int Scanned,
        int Matched,
        int Renamed,
        int Updated,
        int Unmanaged,
        int Duplicates,
        IReadOnlyList<ContentFileRename> Renames);

    /// <summary>
    /// Matches managed content files by hash so a user rename keeps the existing record.
    /// Files that do not match a record stay unmanaged; this never deletes or renames them.
    /// </summary>
    public static class ContentFileReconciler
    {
        public static async Task<ContentFileReconcileResult> ReconcileAsync(
            LocalDatabase database,
            ContentType contentType,
            string directory,
            ILogHandler logger,
            CancellationToken cancellationToken = default)
        {
            if (!Directory.Exists(directory))
            {
                return new ContentFileReconcileResult(0, 0, 0, 0, 0, 0, Array.Empty<ContentFileRename>());
            }

            int scanned = 0;
            int matched = 0;
            int renamed = 0;
            int updated = 0;
            int unmanaged = 0;
            int duplicates = 0;
            var renames = new List<ContentFileRename>();
            string fullDirectory = Path.GetFullPath(directory);

            IEnumerable<string> paths;
            try
            {
                paths = Directory.EnumerateFiles(
                    fullDirectory,
                    "*",
                    SearchOption.AllDirectories);
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Failed to scan {fullDirectory}: {e.Message}");
                return new ContentFileReconcileResult(0, 0, 0, 0, 0, 0, Array.Empty<ContentFileRename>());
            }

            var progressLogger = logger as IProgressLogHandler;
            var progressTimer = Stopwatch.StartNew();
            string typeLabel = contentType.ToString().ToLowerInvariant();
            if (progressLogger != null)
            {
                progressLogger.ProgressLog($"Reconciling {typeLabel} files...", 0);
                progressLogger.ProgressLog("Scanned 0 files", 1);
            }

            void ReportProgress()
            {
                if (progressLogger == null ||
                    progressTimer.Elapsed < TimeSpan.FromSeconds(1))
                {
                    return;
                }

                progressLogger.ProgressLog($"Reconciling {typeLabel} files...", 0);
                progressLogger.ProgressLog(
                    $"Scanned {NumberFormatter.FormatCount(scanned)} files",
                    1);
                progressTimer.Restart();
            }

            try
            {
                foreach (string path in paths)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!ContentFileExtensions.IsAllowed(contentType, Path.GetFileName(path)))
                    {
                        continue;
                    }

                    string fullPath = Path.GetFullPath(path);
                    if (!FileUtils.IsPathInside(fullDirectory, fullPath))
                    {
                        continue;
                    }

                    scanned++;
                    ReportProgress();
                    FileInfo info;
                    try
                    {
                        info = new FileInfo(fullPath);
                    }
                    catch (Exception e)
                    {
                        logger.DebugLog(
                            $"Skipping unreadable {contentType.ToString().ToLowerInvariant()} " +
                            $"file {fullPath}: {e.Message}");
                        continue;
                    }

                    DateTime seenAtUtc = DateTime.UtcNow;
                    ContentFileRecord? record = database.GetContentFileByPath(fullPath);
                    if (record != null)
                    {
                        bool fingerprintMatches =
                            !string.IsNullOrWhiteSpace(record.Sha256) &&
                            record.Length == info.Length &&
                            record.LastWriteTimeUtcTicks == info.LastWriteTimeUtc.Ticks;
                        if (!fingerprintMatches)
                        {
                            (string? sha256, string? md5) =
                                await FileUtils.ComputeFileHashesAsync(fullPath, cancellationToken);
                            if (string.IsNullOrWhiteSpace(sha256) || string.IsNullOrWhiteSpace(md5))
                            {
                                logger.ErrorLog(
                                    $"Failed to hash {fullPath}; leaving the record unchanged.");
                                continue;
                            }

                            database.UpdateContentFileFingerprint(
                                fullPath,
                                sha256,
                                md5,
                                info.Length,
                                info.LastWriteTimeUtc.Ticks,
                                seenAtUtc);
                            updated++;
                        }
                        else
                        {
                            database.MoveContentFilePath(
                                fullPath,
                                fullPath,
                                info.Length,
                                info.LastWriteTimeUtc.Ticks,
                                seenAtUtc);
                        }

                        matched++;
                        continue;
                    }

                    (string? sha256, string? md5) hashes =
                        await FileUtils.ComputeFileHashesAsync(fullPath, cancellationToken);
                    if (string.IsNullOrWhiteSpace(hashes.sha256) ||
                        string.IsNullOrWhiteSpace(hashes.md5))
                    {
                        logger.ErrorLog(
                            $"Failed to hash {fullPath}; leaving the file unmanaged.");
                        unmanaged++;
                        continue;
                    }

                    ContentFileRecord? match = database.FindContentFileByHash(
                        contentType,
                        hashes.sha256,
                        hashes.md5,
                        info.Length,
                        currentPath: fullPath,
                        requireMissingPath: true);
                    if (match != null)
                    {
                        string oldPath = match.FilePath;
                        database.MoveContentFilePath(
                            oldPath,
                            fullPath,
                            info.Length,
                            info.LastWriteTimeUtc.Ticks,
                            seenAtUtc);
                        matched++;
                        renamed++;
                        renames.Add(new ContentFileRename(
                            contentType,
                            match.ContentId,
                            oldPath,
                            fullPath));
                        logger.DebugLog(
                            $"Matched renamed {contentType.ToString().ToLowerInvariant()} " +
                            $"{match.ContentId}: " +
                            $"{Path.GetFileName(oldPath)} -> {Path.GetFileName(fullPath)}");
                        if (contentType == ContentType.Stage &&
                            logger is IWarningLogHandler warnings)
                        {
                            warnings.WarningLog(
                                $"StagesCache.file_name for stage {match.ContentId} may still " +
                                $"reference {Path.GetFileName(oldPath)}; SRM left the row unchanged.");
                        }
                        continue;
                    }

                    List<ContentFileRecord> duplicateMatches = database.GetContentFilesByHashCopy(
                        contentType,
                        hashes.sha256,
                        hashes.md5,
                        info.Length);
                    if (duplicateMatches.Count > 0)
                    {
                        ContentFileRecord source = duplicateMatches
                            .OrderByDescending(file => file.IsPrimary)
                            .ThenBy(file => file.FirstSeenAtUtc)
                            .First();
                        database.RecordContentFile(new ContentFileRecord
                        {
                            ContentKey = source.ContentKey,
                            VoteIdentityId = source.VoteIdentityId,
                            FileRole = source.FileRole,
                            ContentType = contentType,
                            ContentId = source.ContentId,
                            FilePath = fullPath,
                            Sha256 = hashes.sha256,
                            Md5 = hashes.md5,
                            Length = info.Length,
                            LastWriteTimeUtcTicks = info.LastWriteTimeUtc.Ticks,
                            Status = source.Status,
                            IsPrimary = false,
                            FirstSeenAtUtc = seenAtUtc,
                            LastSeenAtUtc = seenAtUtc,
                            NormalizedFilename = Path.GetFileName(fullPath),
                            FirstSha256 = source.FirstSha256 ?? hashes.sha256,
                            FirstDownloadedAtUtc = source.FirstDownloadedAtUtc,
                            StageVersion = source.StageVersion,
                            StagePlatform = source.StagePlatform,
                            StageVariant = source.StageVariant,
                            StageTemplateVersion = source.StageTemplateVersion,
                            StageTemplateSource = source.StageTemplateSource,
                        });
                        matched++;
                        duplicates++;
                        logger.DebugLog(
                            $"Duplicate {contentType.ToString().ToLowerInvariant()} file {fullPath} " +
                            $"registered under content ID {source.ContentId}.");
                        continue;
                    }

                    if (contentType == ContentType.Stage)
                    {
                        ContentMetadataSnapshot? stageMatch =
                            FindStageMetadata(database, Path.GetFileName(fullPath), hashes.sha256);
                        if (stageMatch != null)
                        {
                            RecordRecoveredContentFile(
                                database,
                                contentType,
                                stageMatch,
                                fullPath,
                                hashes.sha256,
                                hashes.md5,
                                info,
                                seenAtUtc);
                            matched++;
                            logger.DebugLog(
                                $"Recognized stage file {fullPath} as stage {stageMatch.SiteId} " +
                                "from the API cache.");
                            continue;
                        }
                    }

                    ContentMetadataSnapshot? apiHashMatch = database
                        .GetContentMetadataCopy()
                        .FirstOrDefault(snapshot =>
                            snapshot.ContentType == contentType &&
                            snapshot.SiteId > 0 &&
                            !string.IsNullOrWhiteSpace(snapshot.FirstDownloadSha256) &&
                            string.Equals(
                                snapshot.FirstDownloadSha256,
                                hashes.sha256,
                                StringComparison.OrdinalIgnoreCase));
                    if (apiHashMatch != null)
                    {
                        bool isPrimary = database
                            .GetContentFilesCopy(contentType, apiHashMatch.SiteId)
                            .Count == 0;
                        StageFileParts stageParts = StageFileIdentity.Parse(
                            Path.GetFileName(fullPath),
                            apiHashMatch.StageVersion ?? 0);
                        database.RecordContentFile(new ContentFileRecord
                        {
                            ContentKey = apiHashMatch.ContentKey,
                            FileRole = contentType.ToString().ToLowerInvariant(),
                            ContentType = contentType,
                            ContentId = apiHashMatch.SiteId,
                            FilePath = fullPath,
                            Sha256 = hashes.sha256,
                            Md5 = hashes.md5,
                            Length = info.Length,
                            LastWriteTimeUtcTicks = info.LastWriteTimeUtc.Ticks,
                            Status = "installed",
                            IsPrimary = isPrimary,
                            FirstSeenAtUtc = seenAtUtc,
                            LastSeenAtUtc = seenAtUtc,
                            NormalizedFilename = Path.GetFileName(fullPath),
                            FirstSha256 = hashes.sha256,
                            FirstDownloadedAtUtc = apiHashMatch.FirstDownloadedAtUtc,
                            StageVersion = stageParts.Version,
                            StagePlatform = stageParts.Platform,
                            StageVariant = stageParts.Variant,
                            StageTemplateVersion = apiHashMatch.StageTemplateVersion,
                            StageTemplateSource = apiHashMatch.StageTemplateSource,
                        });
                        matched++;
                        logger.DebugLog(
                            $"Recovered {contentType.ToString().ToLowerInvariant()} file {fullPath} " +
                            $"from the API cache hash for content ID {apiHashMatch.SiteId}.");
                        continue;
                    }

                    unmanaged++;
                    logger.DebugLog(
                        $"Unmanaged {contentType.ToString().ToLowerInvariant()} file {fullPath}; " +
                        "no content record matches its hash.");
                }
            }
            finally
            {
                progressLogger?.CompleteProgressLog();
            }

            return new ContentFileReconcileResult(
                scanned,
                matched,
                renamed,
                updated,
                unmanaged,
                duplicates,
                renames);
        }

        private static ContentMetadataSnapshot? FindStageMetadata(
            LocalDatabase database,
            string fileName,
            string sha256)
        {
            List<ContentMetadataSnapshot> stages = database
                .GetContentMetadataCopy()
                .Where(snapshot =>
                    snapshot.ContentType == ContentType.Stage &&
                    snapshot.SiteId > 0)
                .ToList();
            if (stages.Count == 0)
            {
                return null;
            }

            ContentMetadataSnapshot? byHash = stages.FirstOrDefault(stage =>
                string.Equals(stage.SiteHash, sha256, StringComparison.OrdinalIgnoreCase) ||
                CachedStageFilesContainHash(stage.MetadataJson, sha256));
            if (byHash != null)
            {
                return byHash;
            }

            Match idMatch = Regex.Match(fileName, @"\(#(?<id>\d+)\)");
            if (idMatch.Success &&
                int.TryParse(idMatch.Groups["id"].Value, out int stageId))
            {
                ContentMetadataSnapshot? byId = stages
                    .FirstOrDefault(snapshot => snapshot.SiteId == stageId);
                if (byId != null)
                {
                    return byId;
                }
            }

            string stem = Path.GetFileNameWithoutExtension(fileName);
            foreach (ContentMetadataSnapshot stage in stages
                .Where(snapshot => !string.IsNullOrWhiteSpace(snapshot.Name))
                .OrderByDescending(snapshot => snapshot.Name!.Length))
            {
                string name = TrimContentExtension(stage.Name!);
                if (name.Length > 0 &&
                    stem.Contains(name, StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(stage.Username) &&
                    stem.Contains(
                        " by " + stage.Username,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return stage;
                }
            }

            return null;
        }

        private static bool CachedStageFilesContainHash(string? metadataJson, string sha256)
        {
            if (string.IsNullOrWhiteSpace(metadataJson))
            {
                return false;
            }

            try
            {
                JObject? metadata = JObject.Parse(metadataJson);
                if (metadata["latest_files"] is not JArray files)
                {
                    return false;
                }

                return files.Any(file =>
                    string.Equals(
                        file["hash"]?.Value<string>(),
                        sha256,
                        StringComparison.OrdinalIgnoreCase));
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private static string TrimContentExtension(string name)
        {
            foreach (string extension in new[]
                     {
                         ".stagedroid", ".spinstagequest", ".stagequest",
                         ".spinstage", ".stage",
                     })
            {
                if (name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                {
                    return name[..^extension.Length];
                }
            }

            return name;
        }

        private static void RecordRecoveredContentFile(
            LocalDatabase database,
            ContentType contentType,
            ContentMetadataSnapshot metadata,
            string fullPath,
            string sha256,
            string md5,
            FileInfo info,
            DateTime seenAtUtc)
        {
            bool isPrimary = database
                .GetContentFilesCopy(contentType, metadata.SiteId)
                .Count == 0;
            StageFileParts stageParts = StageFileIdentity.Parse(
                Path.GetFileName(fullPath),
                metadata.StageVersion ?? 0);
            database.RecordContentFile(new ContentFileRecord
            {
                ContentKey = metadata.ContentKey,
                FileRole = contentType.ToString().ToLowerInvariant(),
                ContentType = contentType,
                ContentId = metadata.SiteId,
                FilePath = fullPath,
                Sha256 = sha256,
                Md5 = md5,
                Length = info.Length,
                LastWriteTimeUtcTicks = info.LastWriteTimeUtc.Ticks,
                Status = "installed",
                IsPrimary = isPrimary,
                FirstSeenAtUtc = seenAtUtc,
                LastSeenAtUtc = seenAtUtc,
                NormalizedFilename = Path.GetFileName(fullPath),
                StageVersion = stageParts.Version,
                StagePlatform = stageParts.Platform,
                StageVariant = stageParts.Variant,
                StageTemplateVersion = metadata.StageTemplateVersion,
                StageTemplateSource = metadata.StageTemplateSource,
            });
        }
    }
}
