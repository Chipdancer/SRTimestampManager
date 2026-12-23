using System;
using System.Collections.Generic;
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
        long BytesDownloaded);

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
            if (options.ContentType == ContentType.Map)
            {
                throw new ArgumentException("Maps use CdnRepositoryInstaller.", nameof(options));
            }

            string targetDirectory = Path.GetFullPath(options.TargetDirectory);
            await _files.db.Load();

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
            int itemsFound = filtered.Select(file => file.ContentId).Distinct().Count();
            int itemsSelected = selected.Select(file => file.ContentId).Distinct().Count();
            long bytesPlanned = selected
                .Where(file => !File.Exists(Path.Combine(targetDirectory, file.FileName)))
                .Sum(file => file.Size);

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
                    bytesPlanned,
                    0);
            }

            Directory.CreateDirectory(targetDirectory);
            ContentFileReconcileResult reconciliation =
                await ContentFileReconciler.ReconcileAsync(
                    _files.db,
                    options.ContentType,
                    targetDirectory,
                    _logger,
                    cancellationToken);
            if (reconciliation.Renamed > 0 ||
                reconciliation.Unmanaged > 0 ||
                reconciliation.Duplicates > 0)
            {
                _logger.DebugLog(
                    $"Content reconciliation: {reconciliation.Renamed} renamed, " +
                    $"{reconciliation.Unmanaged} unmanaged, {reconciliation.Duplicates} duplicate.");
            }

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
                ContentTarget target = ResolveContentTarget(
                    file,
                    status,
                    targetDirectory,
                    selectedCounts[file.ContentId]);
                targetPaths[index] = target.Path;
                forceOverwrite[index] = target.Overwrite;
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
                    results[entry.Index] = await _downloader.DownloadFileToPathAsync(
                        entry.File,
                        targetPaths[entry.Index],
                        targetDirectory,
                        downloadOptions,
                        token,
                        etagVerifier: VerifyEtagWithCacheAsync,
                        forceOverwrite: forceOverwrite[entry.Index]);
                });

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

            if (!await _files.db.Save(true))
            {
                _logger.ErrorLog("Failed to save the local database after the CDN content install.");
                failed++;
            }

            if (contentRecords.Count > 0)
            {
                _files.UpdateSynthDbContentTimestamps(contentRecords, cancellationToken);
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
                bytesPlanned,
                bytesDownloaded);
        }

        private ContentTarget ResolveContentTarget(
            CdnContentFile file,
            CdnContentStatus? status,
            string targetDirectory,
            int selectedFilesForContent)
        {
            string remotePath = Path.GetFullPath(Path.Combine(targetDirectory, file.FileName));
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

            return new ContentTarget(remotePath, false);
        }

        private readonly record struct ContentTarget(string Path, bool Overwrite);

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
                Timestamp = timestampState,
            };
            _files.db.RecordContentFile(record);
            _files.db.ClearContentTombstone(file.ContentType, file.ContentId);
            return record;
        }
    }
}
