using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;

// Avoid annoying warnings in Unity
#nullable enable

namespace SynthRiderzManager.Content
{
    public sealed record CdnContentInstallOptions(
        ContentType ContentType,
        string TargetDirectory,
        bool DryRun = false,
        bool Overwrite = false,
        bool LatestVersionOnly = true,
        bool IncludeDrafts = false,
        bool IncludeUnpublished = false,
        int? StartId = null,
        int? EndId = null,
        int MaxConcurrentDownloads = 4,
        int TimeoutSeconds = 120,
        bool VerifyEtag = false);

    public sealed record CdnContentInstallResult(
        bool Success,
        int ItemsFound,
        int ItemsSelected,
        int FilesFound,
        int FilesSelected,
        int Downloaded,
        int Skipped,
        int Failed,
        int Unknown,
        long BytesPlanned,
        long BytesDownloaded,
        IReadOnlyList<CdnInstallPlanItem>? Changes = null,
        IReadOnlyList<CdnInstallSkip>? Ignored = null,
        int StageLayoutSkipped = 0);

    /// <summary>
    /// Installs non-map CDN content into the live content folders. Stage archives keep
    /// their platform variants; avatars and playlists normally have one file per version.
    /// </summary>
    public sealed class CdnContentInstaller
    {
        private readonly CdnCatalog _catalog;
        private readonly ICdnStatusProvider _statusProvider;
        private readonly CustomFileManager _files;
        private readonly ILogHandler _logger;
        private readonly CdnBulkDownloader _downloader;

        public CdnContentInstaller(
            CdnCatalog catalog,
            ICdnStatusProvider statusProvider,
            CustomFileManager files,
            ILogHandler logger)
        {
            _catalog = catalog;
            _statusProvider = statusProvider;
            _files = files;
            _logger = logger;
            _downloader = new CdnBulkDownloader(catalog, logger);
        }

        public async Task<CdnContentInstallResult> InstallAsync(
            CdnContentInstallOptions options,
            CancellationToken cancellationToken = default)
        {
            if (ContentTypeCatalog.Get(options.ContentType).UsesArchiveLayout)
            {
                throw new ArgumentException("Maps use CdnRepositoryInstaller.", nameof(options));
            }

            string targetDirectory = Path.GetFullPath(options.TargetDirectory);
            if (options.DryRun)
            {
                await _files.db.LoadExistingIfPresent();
            }
            else
            {
                await _files.db.Load();
            }

            IReadOnlyList<CdnContentFile> allFiles = await _catalog.ListContentFilesAsync(
                options.ContentType,
                _logger,
                cancellationToken);
            List<CdnContentFile> filtered = allFiles
                .Where(file => file.ContentId > 0)
                .Where(file => !options.StartId.HasValue || file.ContentId >= options.StartId.Value)
                .Where(file => !options.EndId.HasValue || file.ContentId <= options.EndId.Value)
                .ToList();
            int[] contentIds = filtered
                .Select(file => file.ContentId)
                .Distinct()
                .OrderBy(id => id)
                .ToArray();
            IReadOnlyDictionary<int, CdnContentStatus> statuses =
                await _statusProvider.GetStatusesAsync(
                    options.ContentType,
                    contentIds,
                    cancellationToken);
            int unknown = contentIds.Count(id =>
                !statuses.TryGetValue(id, out CdnContentStatus? status) ||
                status.Publication == CdnPublication.Unknown);
            filtered = filtered
                .Where(file => statuses.TryGetValue(file.ContentId, out CdnContentStatus? status) &&
                    status.Publication != CdnPublication.Unknown &&
                    CdnPublicationFilter.ShouldInclude(
                        status,
                        options.IncludeDrafts,
                        options.IncludeUnpublished))
                .ToList();

            List<CdnContentFile> selected = CdnBulkDownloader.SelectFiles(
                filtered,
                options.LatestVersionOnly,
                options.ContentType);
            int stageLayoutSkipped = 0;
            if (ContentTypeCatalog.Get(options.ContentType).UsesStageLayout)
            {
                Dictionary<int, string[]> stageFilesById = filtered
                    .GroupBy(file => file.ContentId)
                    .ToDictionary(
                        group => group.Key,
                        group => group.Select(file => file.FileName).ToArray());
                selected = selected
                    .Where(file =>
                    {
                        bool apiLegacy =
                            statuses.TryGetValue(file.ContentId, out CdnContentStatus? status) &&
                            status.Item is StageItem { legacy: true };
                        if (StageVariantPolicy.IsAllowed(
                                targetDirectory,
                                file.FileName,
                                stageFilesById[file.ContentId],
                                apiLegacy))
                        {
                            return true;
                        }

                        stageLayoutSkipped++;
                        return false;
                    })
                    .ToList();
                if (stageLayoutSkipped > 0 && _logger is IWarningLogHandler layoutWarnings)
                {
                    layoutWarnings.WarningLog(
                        $"Skipped {Pluralize.Count(stageLayoutSkipped, "stage file")} that does not " +
                        "match the target layout. SynthRidersUC uses .stage for PC and .stagedroid " +
                        "for Quest; .spinstage, .stagequest, and .spinstagequest are legacy.");
                }
            }

            int selectedBeforeNameDeduplication = selected.Count;
            selected = selected
                .GroupBy(
                    file => BuildTargetName(
                        file,
                        statuses.TryGetValue(file.ContentId, out CdnContentStatus? status)
                            ? status
                            : null),
                    StringComparer.OrdinalIgnoreCase)
                .Select(group => group
                    .OrderByDescending(file => file.LastModifiedUtc)
                    .ThenByDescending(file => file.VersionNumber)
                    .First())
                .OrderBy(file => file.ContentId)
                .ThenBy(file => file.FileName, StringComparer.OrdinalIgnoreCase)
                .ToList();
            int duplicateTargetNames = selectedBeforeNameDeduplication - selected.Count;
            if (duplicateTargetNames > 0 && _logger is IWarningLogHandler warnings)
            {
                warnings.WarningLog(
                    $"Skipped {Pluralize.Count(duplicateTargetNames, "file")} with a duplicate " +
                    "target filename; only one file can occupy each library path.");
            }

            int itemsFound = filtered.Select(file => file.ContentId).Distinct().Count();
            int itemsSelected = selected.Select(file => file.ContentId).Distinct().Count();
            if (!options.DryRun)
            {
                Directory.CreateDirectory(targetDirectory);
            }

            ContentFileReconcileResult reconciliation =
                await ContentFileReconciler.ReconcileAsync(
                    _files.db,
                    options.ContentType,
                    targetDirectory,
                    _logger,
                    cancellationToken,
                    options.DryRun);
            if (reconciliation.Renamed > 0 ||
                reconciliation.Unmanaged > 0 ||
                reconciliation.Duplicates > 0 ||
                reconciliation.Removed > 0)
            {
                _logger.DebugLog(
                    $"Content reconciliation: {reconciliation.Renamed} renamed, " +
                    $"{reconciliation.Unmanaged} unmanaged, " +
                    $"{reconciliation.Duplicates} duplicate, " +
                    $"{reconciliation.Removed} removed.");
            }

            ContentInstallPlan plan = await BuildPlanAsync(
                selected,
                statuses,
                targetDirectory,
                options,
                cancellationToken);

            if (options.DryRun)
            {
                return new CdnContentInstallResult(
                    unknown == 0,
                    itemsFound,
                    itemsSelected,
                    filtered.Count,
                    selected.Count,
                    0,
                    0,
                    0,
                    unknown,
                    plan.Bytes,
                    0,
                    Changes: plan.Changes,
                    StageLayoutSkipped: stageLayoutSkipped);
            }

            var changedPaths = new HashSet<string>(
                plan.Changes.Select(change => change.Path),
                StringComparer.OrdinalIgnoreCase);
            var downloadOptions = new CdnDownloadOptions(
                targetDirectory,
                DryRun: false,
                Overwrite: options.Overwrite,
                LatestVersionOnly: options.LatestVersionOnly,
                StartId: options.StartId,
                EndId: options.EndId,
                MaxConcurrentDownloads: options.MaxConcurrentDownloads,
                TimeoutSeconds: options.TimeoutSeconds,
                VerifyEtag: options.VerifyEtag,
                ContentType: options.ContentType);
            var results = new CdnFileDownloadResult[selected.Count];
            var targetPaths = new string[selected.Count];
            var forceOverwrite = new bool[selected.Count];
            Dictionary<int, int> selectedCounts = selected
                .GroupBy(file => file.ContentId)
                .ToDictionary(group => group.Key, group => group.Count());
            for (int index = 0; index < selected.Count; index++)
            {
                CdnContentFile file = selected[index];
                statuses.TryGetValue(file.ContentId, out CdnContentStatus? status);
                ContentTarget target = await ResolveContentTargetAsync(
                    file,
                    status,
                    targetDirectory,
                    selectedCounts[file.ContentId],
                    options,
                    cancellationToken);
                targetPaths[index] = target.Path;
                forceOverwrite[index] = target.Overwrite;
            }

            var installProgress = _logger as IProgressLogHandler;
            string installTypeLabel = options.ContentType.ToString().ToLowerInvariant();
            int processedFiles = 0;
            if (installProgress != null)
            {
                installProgress.ProgressLog($"Installing {installTypeLabel} files...", 0);
                installProgress.ProgressLog(
                    $"Processed 0/{NumberFormatter.FormatCount(selected.Count)} files",
                    1);
            }

            void ReportInstallProgress()
            {
                int completed = Interlocked.Increment(ref processedFiles);
                if (installProgress != null &&
                    (completed == selected.Count || completed % 10 == 0))
                {
                    installProgress.ProgressLog($"Installing {installTypeLabel} files...", 0);
                    installProgress.ProgressLog(
                        $"Processed {NumberFormatter.FormatCount(completed)}/" +
                        $"{NumberFormatter.FormatCount(selected.Count)} files",
                        1);
                }
            }

            await Parallel.ForEachAsync(
                selected.Select((file, index) => (File: file, Index: index)),
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = options.MaxConcurrentDownloads,
                    CancellationToken = cancellationToken,
                },
                async (entry, token) =>
                {
                    if (!changedPaths.Contains(targetPaths[entry.Index]))
                    {
                        results[entry.Index] = new CdnFileDownloadResult(
                            CdnFileDownloadOutcome.Skipped,
                            0);
                        ReportInstallProgress();
                        return;
                    }

                    results[entry.Index] = await _downloader.DownloadFileToPathAsync(
                        entry.File,
                        targetPaths[entry.Index],
                        targetDirectory,
                        downloadOptions,
                        token,
                        etagVerifier: VerifyEtagWithCacheAsync,
                        forceOverwrite: forceOverwrite[entry.Index]);
                    ReportInstallProgress();
                });

            if (installProgress != null)
            {
                installProgress.ProgressLog(
                    $"Processed {NumberFormatter.FormatCount(processedFiles)} {installTypeLabel} files.",
                    0);
                installProgress.CompleteProgressLog();
            }

            int downloaded = 0;
            int skipped = 0;
            int failed = 0;
            long bytesDownloaded = 0;
            var contentRecords = new List<ContentFileRecord>();
            for (int index = 0; index < selected.Count; index++)
            {
                CdnContentFile file = selected[index];
                CdnFileDownloadResult result = results[index];
                if (result.Outcome == CdnFileDownloadOutcome.Failed)
                {
                    failed++;
                    continue;
                }

                if (result.Outcome == CdnFileDownloadOutcome.Skipped)
                {
                    skipped++;
                }
                else
                {
                    downloaded++;
                    bytesDownloaded += result.Bytes;
                }

                string targetPath = targetPaths[index];
                statuses.TryGetValue(file.ContentId, out CdnContentStatus? status);
                ContentFileRecord? record = await RegisterFileAsync(
                    targetPath,
                    file,
                    status,
                    cancellationToken);
                if (record != null)
                {
                    contentRecords.Add(record);
                }
            }

            if (contentRecords.Count > 0)
            {
                _files.UpdateSynthDbContentTimestamps(contentRecords, cancellationToken);
            }

            if (!await _files.db.Save(true))
            {
                _logger.ErrorLog("Failed to save the local database after the CDN content install.");
                failed++;
            }

            return new CdnContentInstallResult(
                failed == 0 && unknown == 0,
                itemsFound,
                itemsSelected,
                filtered.Count,
                selected.Count,
                downloaded,
                skipped,
                failed,
                unknown,
                plan.Bytes,
                bytesDownloaded,
                Changes: plan.Changes,
                StageLayoutSkipped: stageLayoutSkipped);
        }

        private async Task<ContentInstallPlan> BuildPlanAsync(
            IReadOnlyList<CdnContentFile> selected,
            IReadOnlyDictionary<int, CdnContentStatus> statuses,
            string targetDirectory,
            CdnContentInstallOptions options,
            CancellationToken cancellationToken)
        {
            Dictionary<int, int> selectedCounts = selected
                .GroupBy(file => file.ContentId)
                .ToDictionary(group => group.Key, group => group.Count());
            var changes = new List<CdnInstallPlanItem>();
            long bytes = 0;
            var progressLogger = _logger as IProgressLogHandler;
            var progressTimer = Stopwatch.StartNew();
            string typeLabel = options.ContentType.ToString().ToLowerInvariant();
            int checkedFiles = 0;
            if (progressLogger != null)
            {
                progressLogger.ProgressLog($"Planning {typeLabel} install...", 0);
                progressLogger.ProgressLog(
                    $"Checked 0/{NumberFormatter.FormatCount(selected.Count)} files",
                    1);
            }

            void ReportProgress()
            {
                if (progressLogger == null ||
                    progressTimer.Elapsed < TimeSpan.FromSeconds(1))
                {
                    return;
                }

                progressLogger.ProgressLog($"Planning {typeLabel} install...", 0);
                progressLogger.ProgressLog(
                    $"Checked {NumberFormatter.FormatCount(checkedFiles)}/" +
                    $"{NumberFormatter.FormatCount(selected.Count)} files",
                    1);
                progressTimer.Restart();
            }

            try
            {
                foreach (CdnContentFile file in selected)
                {
                    statuses.TryGetValue(file.ContentId, out CdnContentStatus? status);
                    ContentTarget target = await ResolveContentTargetAsync(
                        file,
                        status,
                        targetDirectory,
                        selectedCounts[file.ContentId],
                        options,
                        cancellationToken);
                    checkedFiles++;
                    ReportProgress();
                    if (!File.Exists(target.Path))
                    {
                        changes.Add(new CdnInstallPlanItem(target.Path, "download"));
                        bytes += file.Size;
                        continue;
                    }

                    if (!await ExistingContentMatchesAsync(
                            target.Path,
                            file,
                            options,
                            cancellationToken))
                    {
                        changes.Add(new CdnInstallPlanItem(
                            target.Path,
                            "replace",
                            Detail: "existing file differs from the CDN"));
                        bytes += file.Size;
                    }
                }

                progressLogger?.ProgressLog(
                    $"Planned {NumberFormatter.FormatCount(checkedFiles)} files.",
                    0);
            }
            finally
            {
                progressLogger?.CompleteProgressLog();
            }

            return new ContentInstallPlan(changes, bytes);
        }

        private sealed record ContentInstallPlan(
            IReadOnlyList<CdnInstallPlanItem> Changes,
            long Bytes);

        private static string BuildTargetName(
            CdnContentFile file,
            CdnContentStatus? status) =>
            status?.Item != null
                ? ContentFileNameBuilder.Build(
                    file.ContentType,
                    status.Item,
                    file.FileName)
                : file.FileName;

        private async Task<ContentTarget> ResolveContentTargetAsync(
            CdnContentFile file,
            CdnContentStatus? status,
            string targetDirectory,
            int selectedFilesForContent,
            CdnContentInstallOptions options,
            CancellationToken cancellationToken)
        {
            string targetName = BuildTargetName(file, status);
            string remotePath = Path.GetFullPath(Path.Combine(targetDirectory, targetName));
            List<ContentFileRecord> sameContent = _files.db
                .GetContentFilesCopy(file.ContentType, file.ContentId)
                .Where(record => File.Exists(record.FilePath) &&
                    FileUtils.IsPathInside(targetDirectory, record.FilePath))
                .ToList();
            ContentFileRecord? exact = sameContent.FirstOrDefault(record =>
                string.Equals(record.FilePath, remotePath, StringComparison.OrdinalIgnoreCase));
            if (exact != null)
            {
                return new ContentTarget(remotePath, false);
            }

            if (file.ETag is { Length: 32 } &&
                file.ETag.All(Uri.IsHexDigit) &&
                file.Size > 0)
            {
                List<ContentFileRecord> md5Matches = _files.db
                    .GetContentFilesByHashCopy(file.ContentType, null, file.ETag, file.Size)
                    .Where(record => record.ContentId == file.ContentId &&
                        File.Exists(record.FilePath) &&
                        FileUtils.IsPathInside(targetDirectory, record.FilePath))
                    .ToList();
                if (md5Matches.Count > 0)
                {
                    ContentFileRecord match = md5Matches
                        .OrderByDescending(record => record.IsPrimary)
                        .ThenBy(record => record.FirstSeenAtUtc)
                        .First();
                    return new ContentTarget(match.FilePath, match.Length != file.Size);
                }
            }

            ContentItem? item = status?.Item;
            if (item != null)
            {
                string identity = VoteIdentityKey.Create(
                    DownloadPolicy.FormatContentKey(file.ContentType, file.ContentId),
                    item.version,
                    item.hash,
                    item.updated_at);
                List<ContentFileRecord> identityFiles = sameContent
                    .Where(record => record.VoteIdentityId == identity)
                    .ToList();
                List<ContentFileRecord> lengthMatches = identityFiles
                    .Where(record => record.Length == file.Size)
                    .ToList();
                if (lengthMatches.Count == 1)
                {
                    return new ContentTarget(lengthMatches[0].FilePath, false);
                }
                if (selectedFilesForContent == 1 &&
                    lengthMatches.Count == 0 &&
                    identityFiles.Count == 1)
                {
                    return new ContentTarget(identityFiles[0].FilePath, true);
                }
            }

            if (selectedFilesForContent == 1 && sameContent.Count == 1)
            {
                return new ContentTarget(
                    sameContent[0].FilePath,
                    item != null || sameContent[0].Length != file.Size);
            }

            string? hashMatch = await FindContentByHashAsync(
                targetDirectory,
                file,
                options,
                cancellationToken);
            return hashMatch != null
                ? new ContentTarget(hashMatch, false)
                : new ContentTarget(remotePath, false);
        }

        private async Task<string?> FindContentByHashAsync(
            string targetDirectory,
            CdnContentFile file,
            CdnContentInstallOptions options,
            CancellationToken cancellationToken)
        {
            if (!Directory.Exists(targetDirectory))
            {
                return null;
            }

            string? sourceHash = null;
            bool hasLocalSource =
                _catalog.TryGetLocalPath(file.Key, out string sourcePath) &&
                File.Exists(sourcePath);
            if (hasLocalSource)
            {
                sourceHash = await FileUtils.ComputeSha256HexAsync(
                    sourcePath,
                    cancellationToken);
                if (string.IsNullOrWhiteSpace(sourceHash))
                {
                    return null;
                }
            }
            else if (!options.VerifyEtag ||
                     file.ETag is not { Length: 32 } ||
                     !file.ETag.All(Uri.IsHexDigit))
            {
                return null;
            }

            foreach (string candidate in Directory.EnumerateFiles(
                         targetDirectory,
                         "*",
                         SearchOption.TopDirectoryOnly))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!ContentFileExtensions.IsAllowed(
                        file.ContentType,
                        Path.GetFileName(candidate)))
                {
                    continue;
                }

                if (file.Size > 0 && new FileInfo(candidate).Length != file.Size)
                {
                    continue;
                }

                if (hasLocalSource)
                {
                    string? candidateHash = await FileUtils.ComputeSha256HexAsync(
                        candidate,
                        cancellationToken);
                    if (string.Equals(
                            sourceHash,
                            candidateHash,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        return candidate;
                    }
                }
                else if (await VerifyEtagWithCacheAsync(
                             candidate,
                             file.ETag,
                             cancellationToken))
                {
                    return candidate;
                }
            }

            return null;
        }

        private readonly record struct ContentTarget(string Path, bool Overwrite);

        private async Task<bool> ExistingContentMatchesAsync(
            string path,
            CdnContentFile file,
            CdnContentInstallOptions options,
            CancellationToken cancellationToken)
        {
            long length = new FileInfo(path).Length;
            if (file.Size > 0 && length != file.Size)
            {
                return false;
            }

            bool verifyEtag = options.VerifyEtag || options.Overwrite;
            if (verifyEtag &&
                file.ETag is { Length: 32 } &&
                file.ETag.All(Uri.IsHexDigit) &&
                !await VerifyEtagWithCacheAsync(path, file.ETag, cancellationToken))
            {
                return false;
            }

            if (!_catalog.TryGetLocalPath(file.Key, out string sourcePath) ||
                !File.Exists(sourcePath))
            {
                return true;
            }

            if (new FileInfo(sourcePath).Length != length)
            {
                return false;
            }

            string? sourceHash = await FileUtils.ComputeSha256HexAsync(
                sourcePath,
                cancellationToken);
            string? targetHash = await FileUtils.ComputeSha256HexAsync(path, cancellationToken);
            return string.IsNullOrWhiteSpace(sourceHash) ||
                string.IsNullOrWhiteSpace(targetHash) ||
                string.Equals(sourceHash, targetHash, StringComparison.OrdinalIgnoreCase);
        }

        private async Task<bool> VerifyEtagWithCacheAsync(
            string path,
            string? etag,
            CancellationToken cancellationToken)
        {
            if (etag is not { Length: 32 } || !etag.All(Uri.IsHexDigit))
            {
                return true;
            }

            string? cachedMd5 = _files.db.GetCachedContentFileMd5(path);
            if (cachedMd5 != null)
            {
                return string.Equals(cachedMd5, etag, StringComparison.OrdinalIgnoreCase);
            }

            return await CdnBulkDownloader.VerifyEtagAsync(path, etag, cancellationToken);
        }

        private async Task<ContentFileRecord?> RegisterFileAsync(
            string path,
            CdnContentFile file,
            CdnContentStatus? status,
            CancellationToken cancellationToken)
        {
            if (!File.Exists(path))
            {
                _logger.ErrorLog($"CDN content file is missing after install: {path}");
                return null;
            }

            ContentItem? item = status?.Item;
            TimestampState timestampState = item != null
                ? TimestampSelector.FromContentItem(item, DateTime.UtcNow)
                : new TimestampState();
            DateTime? selectedTimestamp = TimestampResolver.Resolve(
                _files.db,
                file.ContentType,
                file.ContentId,
                item?.hash,
                path,
                timestampState);
            if (selectedTimestamp.HasValue &&
                FileUtils.TrySetDateModifiedUtcIfDifferent(
                    path,
                    selectedTimestamp.Value,
                    _logger,
                    out _))
            {
                timestampState.FilesystemTimestampUtc = selectedTimestamp;
                timestampState.FilesystemTimestampSetAtUtc = DateTime.UtcNow;
                timestampState.State = TimestampStates.Applied;
            }
            else
            {
                timestampState.State = selectedTimestamp.HasValue
                    ? TimestampStates.Failed
                    : TimestampStates.Tracked;
            }

            (string? sha256, string? md5) = await FileUtils.ComputeFileHashesAsync(path);
            var info = new FileInfo(path);
            long length = info.Length;
            long lastWriteTimeUtcTicks = info.LastWriteTimeUtc.Ticks;
            var existingFiles = _files.db.GetContentFilesCopy(file.ContentType, file.ContentId)
                ?? new List<ContentFileRecord>();
            bool isPrimary = !existingFiles.Any(existing =>
                existing.IsPrimary &&
                !string.Equals(existing.FilePath, path, StringComparison.OrdinalIgnoreCase));
            var record = new ContentFileRecord
            {
                ContentKey = DownloadPolicy.FormatContentKey(file.ContentType, file.ContentId),
                VoteIdentityId = VoteIdentityKey.Create(
                    DownloadPolicy.FormatContentKey(file.ContentType, file.ContentId),
                    item?.version ?? 0,
                    item?.hash,
                    item?.updated_at),
                FileRole = file.ContentType.ToString().ToLowerInvariant(),
                ContentType = file.ContentType,
                ContentId = file.ContentId,
                FilePath = path,
                Sha256 = sha256 ?? "",
                Md5 = md5 ?? "",
                Length = length,
                LastWriteTimeUtcTicks = lastWriteTimeUtcTicks,
                Status = "installed",
                IsPrimary = isPrimary,
                FirstSeenAtUtc = DateTime.UtcNow,
                LastSeenAtUtc = DateTime.UtcNow,
                NormalizedFilename = Path.GetFileName(path),
                FirstSha256 = sha256,
                FirstDownloadedAtUtc = DateTime.UtcNow,
                Timestamp = timestampState,
            };
            if (ContentTypeCatalog.Get(file.ContentType).UsesStageLayout)
            {
                StageFileParts parts = StageFileIdentity.Parse(
                    file.FileName,
                    item?.version ?? file.VersionNumber);
                record.StageVersion = parts.Version;
                record.StagePlatform = parts.Platform;
                record.StageVariant = parts.Variant;
                bool? apiLegacy = item is StageItem stage ? stage.legacy : null;
                record.StageTemplateVersion = StageFileIdentity.ResolveTemplate(
                    apiLegacy,
                    file.FileName,
                    file.LastModifiedUtc.UtcDateTime,
                    isCurrentApiFile: false,
                    out string source);
                record.StageTemplateSource = source;
            }
            _files.db.RecordContentFile(record);
            if (item != null)
            {
                ContentMetadataSnapshot? metadata = _files.db.GetContentMetadata(
                    DownloadPolicy.FormatContentKey(file.ContentType, file.ContentId));
                if (metadata != null)
                {
                    ContentMetadataSnapshot update = metadata.Clone();
                    update.NormalizedFilename = Path.GetFileName(path);
                    update.DownloadOrigin ??= "cdn";
                    update.FirstDownloadSha256 ??= sha256;
                    update.FirstDownloadedAtUtc ??= DateTime.UtcNow;
                    _files.db.RecordContentMetadata(update);
                }
            }
            _files.db.ClearContentTombstone(file.ContentType, file.ContentId);
            return record;
        }
    }
}
