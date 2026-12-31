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
        IReadOnlyList<ContentFileRename> Renames,
        int Removed = 0);

    /// <summary>
    /// Matches managed content files by hash so a user rename keeps the existing record.
    /// Files that do not match a record stay unmanaged; files are never renamed. Exact
    /// byte-identical stage duplicates with the same ID and platform are removed unless
    /// this is a dry run.
    /// </summary>
    public static class ContentFileReconciler
    {
        public static void LogSummary(
            ILogHandler logger,
            ContentFileReconcileResult reconciliation)
        {
            string message =
                $"Content Reconciliation: {reconciliation.Renamed} renamed, " +
                $"{reconciliation.Unmanaged} unmanaged, " +
                $"{reconciliation.Duplicates} duplicate, " +
                $"{reconciliation.Removed} removed.";
            if (logger is IInfoLogHandler info)
            {
                info.InfoLog(message);
            }
            else
            {
                logger.DebugLog(message);
            }
        }

        public static async Task<ContentFileReconcileResult> ReconcileAsync(
            LocalDatabase database,
            ContentType contentType,
            string directory,
            ILogHandler logger,
            CancellationToken cancellationToken = default,
            bool dryRun = false)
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
                logger.ErrorLog($"Failed to scan {PathDisplay.Abbreviate(fullDirectory)}: {e.Message}");
                return new ContentFileReconcileResult(0, 0, 0, 0, 0, 0, Array.Empty<ContentFileRename>());
            }

            var progress = new ProgressReporter(logger);
            var progressTimer = Stopwatch.StartNew();
            string typeLabel = contentType.ToString().ToLowerInvariant();
            if (progress.IsLive)
            {
                progress.Status($"Reconciling {typeLabel} files...");
                progress.Detail("Scanned 0 files");
            }

            void ReportProgress()
            {
                if (!progress.IsLive ||
                    progressTimer.Elapsed < TimeSpan.FromSeconds(1))
                {
                    return;
                }

                progress.Status($"Reconciling {typeLabel} files...");
                progress.Detail($"Scanned {NumberFormatter.FormatCount(scanned)} files");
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
                            $"file {PathDisplay.Abbreviate(fullPath)}: {e.Message}");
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
                                    $"Failed to hash {PathDisplay.Abbreviate(fullPath)}; leaving the record unchanged.");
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
                            $"Failed to hash {PathDisplay.Abbreviate(fullPath)}; leaving the file unmanaged.");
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
                        if (ContentTypeCatalog.Get(contentType).UsesStageLayout &&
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
                            $"Duplicate {contentType.ToString().ToLowerInvariant()} file {PathDisplay.Abbreviate(fullPath)} " +
                            $"registered under content ID {source.ContentId}.");
                        continue;
                    }

                    if (ContentTypeCatalog.Get(contentType).UsesStageLayout)
                    {
                        string fileName = Path.GetFileName(fullPath);
                        ContentMetadataSnapshot? stageMatch =
                            FindStageMetadata(database, fileName, hashes.sha256);
                        bool fromApiCache = stageMatch != null;
                        stageMatch ??= CreateStageMetadataFromFileName(fileName, seenAtUtc);
                        if (stageMatch != null)
                        {
                            if (!fromApiCache)
                            {
                                database.RecordContentMetadata(stageMatch);
                            }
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
                                $"Recognized stage file {PathDisplay.Abbreviate(fullPath)} as stage {stageMatch.SiteId} " +
                                (fromApiCache
                                    ? "from the API cache."
                                    : "from its embedded stage ID."));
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
                            $"Recovered {contentType.ToString().ToLowerInvariant()} file {PathDisplay.Abbreviate(fullPath)} " +
                            $"from the API cache hash for content ID {apiHashMatch.SiteId}.");
                        continue;
                    }

                    unmanaged++;
                    logger.DebugLog(
                        $"Unmanaged {contentType.ToString().ToLowerInvariant()} file {PathDisplay.Abbreviate(fullPath)}; " +
                        "no content record matches its hash.");
                }
            }
            finally
            {
                progress.Close();
            }

            int removed = ContentTypeCatalog.Get(contentType).UsesStageLayout && !dryRun
                ? RemoveIdenticalStageDuplicates(
                    database,
                    fullDirectory,
                    logger,
                    cancellationToken)
                : 0;

            return new ContentFileReconcileResult(
                scanned,
                matched,
                renamed,
                updated,
                unmanaged,
                duplicates,
                renames,
                removed);
        }

        private static int RemoveIdenticalStageDuplicates(
            LocalDatabase database,
            string directory,
            ILogHandler logger,
            CancellationToken cancellationToken)
        {
            List<string> paths;
            try
            {
                paths = Directory
                    .EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                    .Where(path => ContentFileExtensions.IsAllowed(
                        ContentType.Stage,
                        Path.GetFileName(path)))
                    .ToList();
            }
            catch (Exception e)
            {
                logger.ErrorLog($"Failed to scan {directory} for duplicate stages: {e.Message}");
                return 0;
            }

            int removed = 0;
            foreach (var group in paths
                         .Select(path => new
                         {
                             Path = path,
                             Identity = ParseStageIdentity(Path.GetFileName(path)),
                         })
                         .Where(entry => entry.Identity.HasValue)
                         .GroupBy(entry => entry.Identity!.Value))
            {
                List<string> ordered = group
                    .Select(entry => entry.Path)
                    .OrderBy(path => database.GetContentFileByPath(path) == null ? 1 : 0)
                    .ThenBy(path => IsCanonicalStageFileName(
                        Path.GetFileName(path),
                        group.Key.Id) ? 0 : 1)
                    .ThenBy(path => database.GetContentFileByPath(path)?.IsPrimary == true ? 0 : 1)
                    .ThenBy(path => Path.GetFileName(path).Length)
                    .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                string keepPath = ordered[0];
                for (int i = 1; i < ordered.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string duplicatePath = ordered[i];
                    if (!File.Exists(duplicatePath))
                    {
                        continue;
                    }

                    bool identical;
                    try
                    {
                        identical = FileUtils.FilesAreIdentical(keepPath, duplicatePath);
                    }
                    catch (Exception e)
                    {
                        logger.ErrorLog(
                            $"Failed to compare duplicate stages " +
                            $"{Path.GetFileName(keepPath)} and " +
                            $"{Path.GetFileName(duplicatePath)}: {e.Message}");
                        continue;
                    }
                    if (!identical)
                    {
                        continue;
                    }

                    ContentFileRecord? duplicateRecord =
                        database.GetContentFileByPath(duplicatePath);
                    if (duplicateRecord?.IsPrimary == true)
                    {
                        ContentFileRecord? keepRecord =
                            database.GetContentFileByPath(keepPath);
                        if (keepRecord != null)
                        {
                            keepRecord.IsPrimary = true;
                            database.RecordContentFile(keepRecord);
                        }
                    }

                    try
                    {
                        File.Delete(duplicatePath);
                    }
                    catch (Exception e)
                    {
                        logger.ErrorLog(
                            $"Failed to remove identical duplicate stage " +
                            $"{Path.GetFileName(duplicatePath)}: {e.Message}");
                        continue;
                    }

                    database.RemoveContentFileByPath(duplicatePath);
                    removed++;
                    logger.DebugLog(
                        $"Removed identical duplicate stage file " +
                        $"{Path.GetFileName(duplicatePath)}; kept " +
                        $"{Path.GetFileName(keepPath)}.");
                }
            }

            return removed;
        }

        private static (int Id, string Platform)? ParseStageIdentity(string fileName)
        {
            Match idMatch = Regex.Match(fileName, @"\(#(?<id>\d+)\)");
            if (!idMatch.Success)
            {
                idMatch = Regex.Match(fileName, @"^(?<id>\d+)-");
            }
            if (!idMatch.Success ||
                !int.TryParse(idMatch.Groups["id"].Value, out int id) ||
                id <= 0)
            {
                return null;
            }

            StageFileParts parts = StageFileIdentity.Parse(fileName, 0);
            return (id, parts.Platform);
        }

        private static bool IsCanonicalStageFileName(string fileName, int stageId) =>
            fileName.StartsWith($"{stageId}-", StringComparison.OrdinalIgnoreCase);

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
            if (!idMatch.Success)
            {
                idMatch = Regex.Match(fileName, @"^(?<id>\d+)-");
            }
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

        private static ContentMetadataSnapshot? CreateStageMetadataFromFileName(
            string fileName,
            DateTime fetchedAtUtc)
        {
            if (!TryParseEmbeddedStageIdentity(fileName, out int stageId, out string? name, out string? creator))
            {
                return null;
            }

            StageFileParts parts = StageFileIdentity.Parse(fileName, 0);
            StageTemplateVersion template = StageFileIdentity.InferFromFile(
                fileName,
                uploadedAtUtc: null,
                out string templateSource);
            return new ContentMetadataSnapshot
            {
                ContentKey = DownloadPolicy.FormatContentKey(ContentType.Stage, stageId),
                ContentType = ContentType.Stage,
                SiteId = stageId,
                Name = name,
                Username = creator,
                StageVersion = parts.Version > 0 ? parts.Version : null,
                StagePlatform = parts.Platform,
                StageVariant = parts.Variant,
                StageTemplateVersion = template,
                StageTemplateSource = templateSource,
                FetchedAtUtc = fetchedAtUtc,
            };
        }

        private static bool TryParseEmbeddedStageIdentity(
            string fileName,
            out int stageId,
            out string? name,
            out string? creator)
        {
            stageId = 0;
            name = null;
            creator = null;
            Match match = Regex.Match(fileName, @"\(#(?<id>\d+)\)");
            if (!match.Success)
            {
                Match canonical = Regex.Match(fileName, @"^(?<id>\d+)-");
                return canonical.Success &&
                    int.TryParse(canonical.Groups["id"].Value, out stageId) &&
                    stageId > 0;
            }
            if (!int.TryParse(match.Groups["id"].Value, out stageId) ||
                stageId <= 0)
            {
                return false;
            }

            string before = fileName[..match.Index].Trim();
            string after = fileName[(match.Index + match.Length)..].Trim();
            Match creatorBefore = Regex.Match(
                before,
                @"^(?<name>.+?)\s+by\s+(?<creator>[^()]+)$",
                RegexOptions.IgnoreCase);
            if (creatorBefore.Success)
            {
                name = creatorBefore.Groups["name"].Value.Trim();
                creator = creatorBefore.Groups["creator"].Value.Trim();
            }
            else
            {
                name = before.Length > 0 ? before : null;
                Match creatorAfter = Regex.Match(
                    after,
                    @"^by\s+(?<creator>[^()]+)",
                    RegexOptions.IgnoreCase);
                if (creatorAfter.Success)
                {
                    creator = creatorAfter.Groups["creator"].Value.Trim();
                }
            }

            if (!string.IsNullOrWhiteSpace(name))
            {
                name = Regex.Replace(name, @"\s+", " ").Trim();
                name = Regex.Replace(
                    name,
                    @"\s+(?:\(v\d+\)|v\d+)$",
                    "",
                    RegexOptions.IgnoreCase).Trim();
            }
            return true;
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
