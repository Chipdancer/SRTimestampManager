using System;
using System.Collections.Concurrent;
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
    public sealed record CdnRepositoryOptions(
        string CustomSongsRoot,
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

    public sealed record CdnRepositoryResult(
        bool Success,
        int ItemsFound,
        int MapsResolved,
        int MapsPublished,
        int MapsDraft,
        int MapsUnpublished,
        int MapsRemoved,
        int MapsUnknown,
        int FilesFound,
        int FilesMissing,
        int FilesReused,
        int FilesMoved,
        int FilesCopied,
        int Downloaded,
        int Failed,
        long BytesPlanned,
        long BytesDownloaded,
        IReadOnlyList<int>? RemovedMapIds = null,
        IReadOnlyList<string>? MissingFiles = null,
        int FilesIgnored = 0,
        IReadOnlyList<CdnInstallPlanItem>? Changes = null,
        IReadOnlyList<CdnInstallSkip>? Ignored = null);

    /// <summary>
    /// Places CDN archives into the live Synth Riders library. The API decides whether a
    /// map is published, an unpublished draft, unpublished, or removed; existing files are
    /// moved or copied instead of downloaded again.
    /// </summary>
    public sealed class CdnRepositoryInstaller
    {
        private static readonly string[] SearchFolders =
        {
            ArchiveFolders.OldDrafts,
            ArchiveFolders.OldVersions,
            ArchiveFolders.Unpublished,
            ArchiveFolders.Removed,
            ArchiveFolders.Private,
        };

        private readonly CdnCatalog _catalog;
        private readonly ICdnStatusProvider _statusProvider;
        private readonly CustomFileManager _files;
        private readonly ILogHandler _logger;
        private readonly CdnBulkDownloader _downloader;
        private readonly List<CdnInstallSkip> _ignoredCandidates = new();
        private int _metadataRepairedReuseCount;
        private readonly HashSet<string> _claimedLocalPaths = new(StringComparer.OrdinalIgnoreCase);
        private Dictionary<int, List<string>>? _renamableFilesById;

        public CdnRepositoryInstaller(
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

        public async Task<CdnRepositoryResult> InstallAsync(
            CdnRepositoryOptions options,
            CancellationToken cancellationToken = default)
        {
            ValidateOptions(options);
            string root = Path.GetFullPath(options.CustomSongsRoot);
            _ignoredCandidates.Clear();
            _metadataRepairedReuseCount = 0;
            _claimedLocalPaths.Clear();
            _renamableFilesById = null;
            if (options.DryRun)
            {
                await _files.db.LoadExistingIfPresent();
            }
            else
            {
                await _files.db.Load();
            }
            _files.db.ResetDuplicateHashCounters();

            IReadOnlyList<CdnContentFile> allFiles = await _catalog.ListBeatmapFilesAsync(
                _logger,
                cancellationToken);
            foreach (CdnContentFile file in allFiles)
            {
                _files.db.RecordCdnMetadata(
                    file.ContentType,
                    file.ContentId,
                    file.LastModifiedUtc,
                    file.ETag,
                    file.Size,
                    file.FileName);
            }

            List<CdnContentFile> filtered = allFiles
                .Where(file => file.MapId > 0)
                .Where(file => !options.StartId.HasValue || file.MapId >= options.StartId.Value)
                .Where(file => !options.EndId.HasValue || file.MapId <= options.EndId.Value)
                .ToList();
            int[] mapIds = filtered.Select(file => file.MapId).Distinct().OrderBy(id => id).ToArray();
            IReadOnlyDictionary<int, CdnContentStatus> statuses =
                await _statusProvider.GetStatusesAsync(ContentType.Map, mapIds, cancellationToken);

            int mapsPublished = 0;
            int mapsDraft = 0;
            int mapsUnpublished = 0;
            int mapsRemoved = 0;
            int mapsUnknown = 0;
            var removedMapIds = new List<int>();
            foreach (int mapId in mapIds)
            {
                if (!statuses.TryGetValue(mapId, out CdnContentStatus? status))
                {
                    mapsUnknown++;
                    continue;
                }

                bool included = ShouldInclude(status, options);
                switch (status.Publication)
                {
                    case CdnPublication.Published:
                        mapsPublished++;
                        if (included)
                        {
                            MarkAvailable(mapId);
                        }
                        break;
                    case CdnPublication.Draft:
                        mapsDraft++;
                        if (included)
                        {
                            MarkAvailable(mapId);
                        }
                        break;
                    case CdnPublication.Unpublished:
                        mapsUnpublished++;
                        if (included)
                        {
                            MarkAvailable(mapId);
                        }
                        break;
                    case CdnPublication.Removed:
                        mapsRemoved++;
                        removedMapIds.Add(mapId);
                        if (included)
                        {
                            _files.db.SetApiMapAvailability(mapId, isAvailable: false);
                            _files.db.MarkContentRemoved(ContentType.Map, mapId, DateTime.UtcNow);
                        }
                        break;
                    default:
                        mapsUnknown++;
                        break;
                }
            }

            var actions = new List<InstallAction>();
            int filesFound = 0;
            var progressLogger = _logger as IProgressLogHandler;
            var progressTimer = Stopwatch.StartNew();
            int checkedFiles = 0;
            if (progressLogger != null)
            {
                progressLogger.ProgressLog("Planning map install...", 0);
                progressLogger.ProgressLog(
                    $"Checked 0/{NumberFormatter.FormatCount(filtered.Count)} map files",
                    1);
            }

            void ReportPlanProgress(bool force)
            {
                if (progressLogger == null ||
                    (!force && progressTimer.Elapsed < TimeSpan.FromSeconds(1)))
                {
                    return;
                }

                progressLogger.ProgressLog("Planning map install...", 0);
                progressLogger.ProgressLog(
                    $"Checked {NumberFormatter.FormatCount(checkedFiles)}/" +
                    $"{NumberFormatter.FormatCount(filtered.Count)} map files",
                    1);
                progressTimer.Restart();
            }

            foreach (IGrouping<int, CdnContentFile> group in filtered
                         .GroupBy(file => file.MapId)
                         .OrderBy(group => group.Key))
            {
                if (!statuses.TryGetValue(group.Key, out CdnContentStatus? status) ||
                    status.Publication == CdnPublication.Unknown ||
                    !ShouldInclude(status, options))
                {
                    continue;
                }

                List<CdnContentFile> files = group
                    .OrderBy(file => file.VersionNumber)
                    .ThenBy(file => file.FileName, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                CdnContentStatus effectiveStatus = WithCachedMap(status);
                CdnContentFile current = SelectCurrentFile(effectiveStatus.Map, files);
                if (options.LatestVersionOnly)
                {
                    files = new List<CdnContentFile> { current };
                }
                else
                {
                    int incompatible = effectiveStatus.Map != null
                        ? files.RemoveAll(file =>
                            !CdnMapIdentity.IsSameMap(effectiveStatus.Map, file.FileName))
                        : RemoveDifferentSongFiles(files, current);
                    if (incompatible > 0)
                    {
                        _logger.DebugLog(
                            $"Ignored {Pluralize.Count(incompatible, "map file")} under ID " +
                            $"{group.Key} whose filename belongs to a different map.");
                    }
                }

                filesFound += files.Count;
                foreach (CdnContentFile file in files)
                {
                    string folder = GetTargetFolder(effectiveStatus, file, current);
                    string targetPath = GetTargetPath(root, folder, file.FileName);
                    bool isCurrent = string.Equals(file.Key, current.Key, StringComparison.Ordinal);
                    bool isApiCurrent = IsApiCurrentFile(effectiveStatus.Map, file);
                    string? existingPath = await FindExistingCopyAsync(
                        root,
                        file,
                        targetPath,
                        options,
                        effectiveStatus,
                        isCurrent,
                        cancellationToken);
                    bool needsUnpublishedCopy =
                        effectiveStatus.Publication == CdnPublication.Unpublished &&
                        string.Equals(folder, ArchiveFolders.Active, StringComparison.OrdinalIgnoreCase) &&
                        isCurrent;
                    actions.Add(new InstallAction(
                        file,
                        status,
                        folder,
                        targetPath,
                        existingPath,
                        needsUnpublishedCopy,
                        IsCurrent: isCurrent,
                        IsApiCurrent: isApiCurrent));
                    checkedFiles++;
                    ReportPlanProgress(force: false);
                }
            }

            progressLogger?.ProgressLog(
                $"Checked {NumberFormatter.FormatCount(checkedFiles)} map files.",
                0);
            progressLogger?.CompleteProgressLog();

            actions = actions
                .GroupBy(
                    action => (action.TargetPath, action.ExistingPath),
                    new InstallActionPathComparer())
                .Select(group => group
                    .OrderByDescending(action => action.ExistingPath != null)
                    .ThenByDescending(action => action.IsCurrent)
                    .First())
                .OrderBy(action => action.File.MapId)
                // Move archived versions before registering the active version. Otherwise
                // TryAddMap sees two active copies with the same hash and drops the active one.
                .ThenBy(action => action.IsCurrent ? 1 : 0)
                .ThenBy(action => action.File.VersionNumber)
                .ThenBy(action => action.File.FileName, StringComparer.OrdinalIgnoreCase)
                .ToList();
            int ignoredFiles = _ignoredCandidates
                .Select(skip => skip.Path)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
            int filesMissing = actions.Count(action => action.ExistingPath == null);
            long bytesPlanned = actions
                .Where(action => action.ExistingPath == null)
                .Sum(action => action.File.Size);
            int filesReused = actions.Count(action =>
                action.ExistingPath != null &&
                PathsEqual(action.ExistingPath, action.TargetPath));
            List<string> missingFiles = actions
                .Where(action => action.ExistingPath == null)
                .Select(action => action.File.FileName)
                .ToList();
            if (ignoredFiles > 0)
            {
                _logger.DebugLog(
                    $"Kept {Pluralize.Count(ignoredFiles, "existing file")} whose size or ETag " +
                    "does not match the CDN.");
            }

            IReadOnlyList<CdnInstallPlanItem> changes = BuildPlan(root, actions);
            if (options.DryRun)
            {
                return new CdnRepositoryResult(
                    mapsUnknown == 0,
                    mapIds.Length,
                    mapIds.Length - mapsUnknown,
                    mapsPublished,
                    mapsDraft,
                    mapsUnpublished,
                    mapsRemoved,
                    mapsUnknown,
                    filesFound,
                    filesMissing,
                    filesReused,
                    0,
                    0,
                    0,
                    0,
                    bytesPlanned,
                    0,
                    RemovedMapIds: removedMapIds,
                    MissingFiles: missingFiles,
                    FilesIgnored: _ignoredCandidates.Count,
                    Changes: changes,
                    Ignored: _ignoredCandidates);
            }

            Directory.CreateDirectory(root);
            var downloadOptions = new CdnDownloadOptions(
                root,
                DryRun: false,
                Overwrite: options.Overwrite,
                LatestVersionOnly: options.LatestVersionOnly,
                StartId: options.StartId,
                EndId: options.EndId,
                MaxConcurrentDownloads: options.MaxConcurrentDownloads,
                TimeoutSeconds: options.TimeoutSeconds,
                VerifyEtag: options.VerifyEtag);
            var downloadResults = new ConcurrentDictionary<string, CdnFileDownloadResult>(
                StringComparer.Ordinal);
            List<InstallAction> downloadActions = actions
                .Where(action => action.ExistingPath == null)
                .ToList();
            int completedDownloads = 0;
            if (progressLogger != null)
            {
                progressLogger.ProgressLog("Installing map files...", 0);
                progressLogger.ProgressLog(
                    $"Processed 0/{NumberFormatter.FormatCount(downloadActions.Count)} files",
                    1);
            }

            await Parallel.ForEachAsync(
                downloadActions,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = options.MaxConcurrentDownloads,
                    CancellationToken = cancellationToken,
                },
                async (action, token) =>
                {
                    CdnFileDownloadResult result = await _downloader.DownloadFileToPathAsync(
                        action.File,
                        action.TargetPath,
                        root,
                        downloadOptions,
                        token);
                    downloadResults[action.File.Key] = result;
                    int completed = Interlocked.Increment(ref completedDownloads);
                    if (progressLogger != null &&
                        (completed == downloadActions.Count || completed % 10 == 0))
                    {
                        progressLogger.ProgressLog("Installing map files...", 0);
                        progressLogger.ProgressLog(
                            $"Processed {NumberFormatter.FormatCount(completed)}/" +
                            $"{NumberFormatter.FormatCount(downloadActions.Count)} files",
                            1);
                    }
                });

            if (progressLogger != null)
            {
                progressLogger.ProgressLog(
                    $"Processed {NumberFormatter.FormatCount(completedDownloads)} map files.",
                    0);
                progressLogger.CompleteProgressLog();
            }

            int filesMoved = 0;
            int filesCopied = 0;
            int downloaded = 0;
            int failed = 0;
            long bytesDownloaded = 0;
            foreach (InstallAction action in actions)
            {
                if (action.ExistingPath == null)
                {
                    if (!downloadResults.TryGetValue(action.File.Key, out CdnFileDownloadResult result) ||
                        result.Outcome == CdnFileDownloadOutcome.Failed)
                    {
                        failed++;
                        continue;
                    }

                    if (result.Outcome == CdnFileDownloadOutcome.Skipped)
                    {
                        filesReused++;
                    }
                    else
                    {
                        downloaded++;
                        bytesDownloaded += result.Bytes;
                    }
                }
                else if (PathsEqual(action.ExistingPath, action.TargetPath))
                {
                    // Already in the right folder.
                }
                else
                {
                    bool copyOnly = ArchiveFolders.IsCopyOnly(action.TargetFolder);
                    if (!PlaceExisting(action.ExistingPath, action.TargetPath, copyOnly))
                    {
                        failed++;
                        continue;
                    }

                    if (copyOnly)
                    {
                        filesCopied++;
                    }
                    else
                    {
                        filesMoved++;
                    }
                }

                await RegisterPlacedFileAsync(
                    action.TargetPath,
                    action.ExistingPath,
                    action,
                    cancellationToken);

                if (action.NeedsUnpublishedCopy)
                {
                    string copyPath = GetTargetPath(
                        root,
                        ArchiveFolders.Unpublished,
                        action.File.FileName);
                    CopyOutcome copyOutcome = await EnsureCopyAsync(
                        action.TargetPath,
                        copyPath,
                        action,
                        options,
                        cancellationToken);
                    if (copyOutcome == CopyOutcome.Copied)
                    {
                        filesCopied++;
                    }
                    else if (copyOutcome == CopyOutcome.Failed)
                    {
                        failed++;
                    }
                }
            }

            if (_metadataRepairedReuseCount > 0)
            {
                _logger.DebugLog(
                    $"Reused {Pluralize.Count(_metadataRepairedReuseCount, "metadata-repaired CDN file")} " +
                    "with a different size.");
            }

            int sharedHashCopies = _files.db.SameIdDuplicateHashSkipped;
            int sharedHashConflicts = _files.db.CrossIdDuplicateHashConflicts;
            if (sharedHashCopies > 0 || sharedHashConflicts > 0)
            {
                _logger.DebugLog(
                    $"Shared hashes: {Pluralize.Count(sharedHashCopies, "same-ID copy", "same-ID copies")} " +
                    $"kept out of the index, {Pluralize.Count(sharedHashConflicts, "multi-ID pair")} indexed.");
            }

            if (!await _files.db.Save(true))
            {
                _logger.ErrorLog("Failed to save the local database after the CDN install.");
                failed++;
            }

            return new CdnRepositoryResult(
                failed == 0 && mapsUnknown == 0,
                mapIds.Length,
                mapIds.Length - mapsUnknown,
                mapsPublished,
                mapsDraft,
                mapsUnpublished,
                mapsRemoved,
                mapsUnknown,
                filesFound,
                filesMissing,
                filesReused,
                filesMoved,
                filesCopied,
                downloaded,
                failed,
                bytesPlanned,
                bytesDownloaded,
                RemovedMapIds: removedMapIds,
                MissingFiles: missingFiles,
                FilesIgnored: ignoredFiles,
                Changes: changes,
                Ignored: _ignoredCandidates
                    .GroupBy(skip => skip.Path, StringComparer.OrdinalIgnoreCase)
                    .Select(group => group.First())
                    .ToList());
        }

        private static IReadOnlyList<CdnInstallPlanItem> BuildPlan(
            string root,
            IReadOnlyList<InstallAction> actions)
        {
            var changes = new List<CdnInstallPlanItem>();
            foreach (InstallAction action in actions)
            {
                if (action.ExistingPath == null)
                {
                    bool replace = File.Exists(action.TargetPath);
                    changes.Add(new CdnInstallPlanItem(
                        action.TargetPath,
                        replace ? "replace" : "download",
                        Detail: replace ? "existing file differs from the CDN" : null));
                }
                else if (!PathsEqual(action.ExistingPath, action.TargetPath))
                {
                    changes.Add(new CdnInstallPlanItem(
                        action.TargetPath,
                        ArchiveFolders.IsCopyOnly(action.TargetFolder) ? "copy" : "move",
                        SourcePath: action.ExistingPath));
                }

                if (action.NeedsUnpublishedCopy)
                {
                    string copyPath = GetTargetPath(
                        root,
                        ArchiveFolders.Unpublished,
                        action.File.FileName);
                    if (!File.Exists(copyPath) ||
                        new FileInfo(copyPath).Length != action.File.Size)
                    {
                        changes.Add(new CdnInstallPlanItem(
                            copyPath,
                            "copy",
                            SourcePath: action.TargetPath));
                    }
                }
            }

            return changes;
        }

        private static bool ShouldInclude(
            CdnContentStatus status,
            CdnRepositoryOptions options) =>
            CdnPublicationFilter.ShouldInclude(
                status,
                options.IncludeDrafts,
                options.IncludeUnpublished);

        private void MarkAvailable(int mapId)
        {
            _files.db.SetApiMapAvailability(mapId, isAvailable: true);
            _files.db.ClearContentTombstone(ContentType.Map, mapId);
        }

        private static int RemoveDifferentSongFiles(
            List<CdnContentFile> files,
            CdnContentFile current)
        {
            string currentSong = CdnMapIdentity.Parse(current.FileName).SongKey;
            return files.RemoveAll(file =>
                !string.Equals(
                    CdnMapIdentity.Parse(file.FileName).SongKey,
                    currentSong,
                    StringComparison.Ordinal));
        }

        private CdnContentStatus WithCachedMap(CdnContentStatus status)
        {
            if (status.Map != null)
            {
                return status;
            }

            ContentMetadataSnapshot? cached = _files.db.GetContentMetadata(
                DownloadPolicy.FormatContentKey(ContentType.Map, status.MapId));
            return cached is not { Published: true, IsDraft: false } ||
                   string.IsNullOrWhiteSpace(cached.Filename)
                ? status
                : status with { Item = cached.ToMapItem() };
        }

        private static CdnContentFile SelectCurrentFile(
            MapItem? map,
            IReadOnlyList<CdnContentFile> files)
        {
            string? apiFileName = string.IsNullOrWhiteSpace(map?.filename)
                ? null
                : Path.GetFileName(map!.filename);
            CdnContentFile? match = apiFileName == null
                ? null
                : files.FirstOrDefault(file =>
                    string.Equals(file.FileName, apiFileName, StringComparison.OrdinalIgnoreCase));
            if (match != null)
            {
                return match;
            }

            List<CdnContentFile> family = files
                .GroupBy(
                    file => CdnMapIdentity.Parse(file.FileName).SongKey,
                    StringComparer.Ordinal)
                .OrderByDescending(group => group.Count())
                .ThenByDescending(group => group.Max(file => file.LastModifiedUtc))
                .First()
                .ToList();
            List<CdnContentFile> published = family
                .Where(file => !IsDraftFileName(file.FileName))
                .ToList();
            return (published.Count > 0 ? published : family)
                .OrderByDescending(file => file.VersionNumber)
                .ThenByDescending(file => file.LastModifiedUtc)
                .ThenBy(file => file.FileName, StringComparer.OrdinalIgnoreCase)
                .First();
        }

        private static bool IsDraftFileName(string fileName) =>
            Path.GetFileName(fileName).StartsWith("DRAFT-", StringComparison.OrdinalIgnoreCase);

        private string GetTargetFolder(
            CdnContentStatus status,
            CdnContentFile file,
            CdnContentFile current)
        {
            bool isCurrent = string.Equals(file.Key, current.Key, StringComparison.Ordinal);
            switch (status.Publication)
            {
                case CdnPublication.Draft:
                    if (IsDraftFile(status.MapId, file.FileName))
                    {
                        return isCurrent ? ArchiveFolders.Active : ArchiveFolders.OldDrafts;
                    }
                    return isCurrent ? ArchiveFolders.Active : ArchiveFolders.OldVersions;
                case CdnPublication.Unpublished:
                case CdnPublication.Published:
                    if (IsDraftFile(status.MapId, file.FileName))
                    {
                        return ArchiveFolders.OldDrafts;
                    }
                    return isCurrent ? ArchiveFolders.Active : ArchiveFolders.OldVersions;
                case CdnPublication.Removed:
                    return IsDraftFile(status.MapId, file.FileName)
                        ? ArchiveFolders.OldDrafts
                        : ArchiveFolders.Removed;
                default:
                    throw new InvalidOperationException(
                        $"Cannot choose a folder for unknown map {status.MapId}.");
            }
        }

        private bool IsDraftFile(int mapId, string fileName) =>
            fileName.StartsWith("DRAFT-", StringComparison.OrdinalIgnoreCase) ||
            _files.db.GetLocalMapsByIdCopy(mapId).Any(map =>
                map.IsDraft &&
                string.Equals(
                    Path.GetFileName(map.FilePath),
                    fileName,
                    StringComparison.OrdinalIgnoreCase));

        private static bool IsApiCurrentFile(MapItem? map, CdnContentFile file) =>
            !string.IsNullOrWhiteSpace(map?.filename) &&
            string.Equals(
                Path.GetFileName(map!.filename),
                file.FileName,
                StringComparison.OrdinalIgnoreCase);

        private static string GetTargetPath(string root, string folder, string fileName) =>
            string.Equals(folder, ArchiveFolders.Active, StringComparison.OrdinalIgnoreCase)
                ? Path.Combine(root, fileName)
                : Path.Combine(root, folder, fileName);

        private async Task<string?> FindExistingCopyAsync(
            string root,
            CdnContentFile file,
            string targetPath,
            CdnRepositoryOptions options,
            CdnContentStatus status,
            bool isCurrent,
            CancellationToken cancellationToken)
        {
            var candidates = new List<string> { targetPath };
            candidates.Add(GetTargetPath(root, ArchiveFolders.Active, file.FileName));
            foreach (string folder in SearchFolders)
            {
                candidates.Add(GetTargetPath(root, folder, file.FileName));
            }

            string? fallback = null;
            foreach (string candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!File.Exists(candidate))
                {
                    continue;
                }

                fallback ??= candidate;
                long length = new FileInfo(candidate).Length;
                if (file.Size > 0 && length != file.Size)
                {
                    // srm repairs stale synthriderz.meta.json in place, which changes the
                    // zip size. Reuse that file when its metadata already matches the API.
                    if (!options.Overwrite &&
                        !options.VerifyEtag &&
                        isCurrent &&
                        await LocalMetadataMatchesApiAsync(candidate, status.Map, cancellationToken))
                    {
                        _metadataRepairedReuseCount++;
                        return candidate;
                    }

                    _ignoredCandidates.Add(new CdnInstallSkip(
                        candidate,
                        "size differs from the CDN"));
                    continue;
                }

                if (!await ExistingCopyMatchesAsync(
                        candidate,
                        file,
                        options,
                        cancellationToken))
                {
                    _ignoredCandidates.Add(new CdnInstallSkip(
                        candidate,
                        "content differs from the CDN"));
                    continue;
                }

                return candidate;
            }

            string? renamed = await FindRenamableLocalCopyAsync(
                root,
                file,
                options,
                status,
                isCurrent,
                cancellationToken);
            if (renamed != null || options.Overwrite)
            {
                return renamed;
            }

            // Without --overwrite an existing file is kept even when its bytes differ.
            // srm timestamp repair changes .synth archives, so a size difference alone
            // does not mean the library copy is wrong.
            return fallback;
        }

        private sealed class InstallActionPathComparer : IEqualityComparer<(string TargetPath, string? ExistingPath)>
        {
            public bool Equals(
                (string TargetPath, string? ExistingPath) x,
                (string TargetPath, string? ExistingPath) y) =>
                StringComparer.OrdinalIgnoreCase.Equals(x.TargetPath, y.TargetPath) &&
                StringComparer.OrdinalIgnoreCase.Equals(x.ExistingPath, y.ExistingPath);

            public int GetHashCode((string TargetPath, string? ExistingPath) obj) =>
                HashCode.Combine(
                    StringComparer.OrdinalIgnoreCase.GetHashCode(obj.TargetPath),
                    obj.ExistingPath == null
                        ? 0
                        : StringComparer.OrdinalIgnoreCase.GetHashCode(obj.ExistingPath));
        }

        private async Task<bool> ExistingCopyMatchesAsync(
            string path,
            CdnContentFile file,
            CdnRepositoryOptions options,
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
                !await CdnBulkDownloader.VerifyEtagAsync(
                    path,
                    file.ETag,
                    cancellationToken))
            {
                return false;
            }

            if (!options.Overwrite ||
                !_catalog.TryGetLocalPath(file.Key, out string sourcePath) ||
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

        private async Task<string?> FindRenamableLocalCopyAsync(
            string root,
            CdnContentFile file,
            CdnRepositoryOptions options,
            CdnContentStatus status,
            bool isCurrent,
            CancellationToken cancellationToken)
        {
            if (!isCurrent)
            {
                return null;
            }

            _renamableFilesById ??= await BuildRenamableFilesByIdAsync(root, cancellationToken);
            if (!_renamableFilesById.TryGetValue(file.MapId, out List<string>? candidates))
            {
                return null;
            }

            foreach (string candidate in candidates)
            {
                if (_claimedLocalPaths.Contains(candidate) || !File.Exists(candidate))
                {
                    continue;
                }

                long length = new FileInfo(candidate).Length;
                bool sizeMatches = file.Size <= 0 || length == file.Size;
                if (!sizeMatches &&
                    !await LocalMetadataMatchesApiAsync(candidate, status.Map, cancellationToken))
                {
                    continue;
                }

                if (!await ExistingCopyMatchesAsync(
                        candidate,
                        file,
                        options,
                        cancellationToken))
                {
                    continue;
                }

                _claimedLocalPaths.Add(candidate);
                _logger.DebugLog(
                    $"Renaming local map '{candidate}' to CDN filename '{file.FileName}'.");
                return candidate;
            }

            return null;
        }

        private async Task<Dictionary<int, List<string>>> BuildRenamableFilesByIdAsync(
            string root,
            CancellationToken cancellationToken)
        {
            var result = new Dictionary<int, List<string>>();
            try
            {
                foreach (string path in Directory.EnumerateFiles(
                             root,
                             "*.synth",
                             SearchOption.TopDirectoryOnly))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (TryGetLeadingMapId(Path.GetFileName(path), out _))
                    {
                        continue;
                    }

                    MapMetadata? metadata = await CustomFileManager.ParseLocalMap(
                        path,
                        _logger,
                        apiMap: null);
                    if (metadata == null || metadata.id <= 0)
                    {
                        continue;
                    }

                    if (!result.TryGetValue(metadata.id, out List<string>? paths))
                    {
                        paths = new List<string>();
                        result[metadata.id] = paths;
                    }
                    paths.Add(path);
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                _logger.DebugLog($"Could not scan for renamable local maps: {e.Message}");
            }

            return result;
        }

        private static bool TryGetLeadingMapId(string fileName, out int id)
        {
            string name = Path.GetFileNameWithoutExtension(fileName);
            if (name.StartsWith("DRAFT-", StringComparison.OrdinalIgnoreCase))
            {
                name = name["DRAFT-".Length..];
            }

            int separator = name.IndexOf('-');
            string idText = separator >= 0 ? name[..separator] : name;
            return int.TryParse(idText, out id) && id > 0;
        }

        private async Task<bool> LocalMetadataMatchesApiAsync(
            string path,
            MapItem? apiMap,
            CancellationToken cancellationToken)
        {
            if (apiMap == null || apiMap.id <= 0 || string.IsNullOrWhiteSpace(apiMap.hash))
            {
                return false;
            }

            MapMetadata? metadata = await CustomFileManager.ParseLocalMap(
                path,
                _logger,
                apiMap: null);
            return metadata != null &&
                metadata.id == apiMap.id &&
                string.Equals(metadata.hash, apiMap.hash, StringComparison.OrdinalIgnoreCase);
        }

        private bool PlaceExisting(string sourcePath, string targetPath, bool copyOnly)
        {
            try
            {
                string? targetDirectory = Path.GetDirectoryName(targetPath);
                if (string.IsNullOrEmpty(targetDirectory))
                {
                    _logger.ErrorLog($"CDN target has no directory: {targetPath}");
                    return false;
                }

                Directory.CreateDirectory(targetDirectory);
                if (copyOnly)
                {
                    return CopyThroughTemp(sourcePath, targetPath);
                }

                if (!FileUtils.MoveFileOverwrite(sourcePath, targetPath, _logger))
                {
                    _logger.ErrorLog($"Failed to move {sourcePath} to {targetPath}");
                    return false;
                }

                return true;
            }
            catch (Exception e)
            {
                _logger.ErrorLog($"Failed to place {sourcePath} at {targetPath}: {e.Message}");
                return false;
            }
        }

        private bool CopyThroughTemp(string sourcePath, string targetPath)
        {
            string? targetDirectory = Path.GetDirectoryName(targetPath);
            if (string.IsNullOrEmpty(targetDirectory))
            {
                return false;
            }

            string tempPath = Path.Combine(targetDirectory, $".srm-cdn-{Guid.NewGuid():N}.copy");
            try
            {
                Directory.CreateDirectory(targetDirectory);
                File.Copy(sourcePath, tempPath, overwrite: true);
                File.SetLastWriteTimeUtc(tempPath, File.GetLastWriteTimeUtc(sourcePath));
                File.Move(tempPath, targetPath, overwrite: true);
                return true;
            }
            catch (Exception e)
            {
                _logger.ErrorLog($"Failed to copy {sourcePath} to {targetPath}: {e.Message}");
                if (File.Exists(tempPath))
                {
                    FileUtils.DeleteFile(tempPath, _logger);
                }
                return false;
            }
        }

        private async Task<CopyOutcome> EnsureCopyAsync(
            string sourcePath,
            string copyPath,
            InstallAction action,
            CdnRepositoryOptions options,
            CancellationToken cancellationToken)
        {
            if (File.Exists(copyPath))
            {
                long length = new FileInfo(copyPath).Length;
                bool sizeMatches = action.File.Size <= 0 || length == action.File.Size;
                bool etagMatches = !options.VerifyEtag ||
                    await CdnBulkDownloader.VerifyEtagAsync(
                        copyPath,
                        action.File.ETag,
                        cancellationToken);
                if (sizeMatches && etagMatches)
                {
                    await RegisterCopyOnlyAsync(copyPath, sourcePath, action);
                    return CopyOutcome.AlreadyPresent;
                }
            }

            if (!CopyThroughTemp(sourcePath, copyPath))
            {
                return CopyOutcome.Failed;
            }

            await RegisterCopyOnlyAsync(copyPath, sourcePath, action);
            return CopyOutcome.Copied;
        }

        private async Task RegisterPlacedFileAsync(
            string path,
            string? previousPath,
            InstallAction action,
            CancellationToken cancellationToken)
        {
            string folder = MapVersionHelper.GetArchiveFolder(path);
            if (ArchiveFolders.IsCopyOnly(folder))
            {
                await RegisterCopyOnlyAsync(path, previousPath, action);
                return;
            }

            MapMetadata? existing = previousPath == null
                ? null
                : _files.db.GetFromPath(previousPath);
            if (existing != null && !PathsEqual(previousPath, path))
            {
                existing.FilePath = path;
                existing.ArchiveFolder = folder;
                existing.IsArchived = !string.Equals(
                    folder,
                    ArchiveFolders.Active,
                    StringComparison.OrdinalIgnoreCase);
                existing.VersionNumber = MapVersionHelper.GetVersionNumber(path);
                if (!_files.db.ReplaceMapByPath(previousPath!, existing))
                {
                    _files.db.RemoveMapByPath(previousPath!);
                    existing = null;
                }
            }

            if (existing == null && _files.db.GetFromPath(path) == null)
            {
                MapItem? mapForMetadata = action.IsApiCurrent ? action.Status.Map : null;
                string? metadataHash = mapForMetadata?.hash;
                if (string.IsNullOrWhiteSpace(metadataHash))
                {
                    metadataHash = await FileUtils.ComputeSha256HexAsync(path, cancellationToken);
                }
                if (string.IsNullOrWhiteSpace(metadataHash) ||
                    !await CustomFileManager.EnsureMapMetadataAsync(
                        path,
                        action.File.MapId,
                        metadataHash,
                        _logger))
                {
                    _logger.ErrorLog($"Failed to register installed CDN file {path}");
                    return;
                }

                if (!await _files.AddLocalMap(path, mapForMetadata))
                {
                    _logger.ErrorLog($"Failed to register installed CDN file {path}");
                    return;
                }
            }

            MapMetadata? metadata = _files.db.GetFromPath(path);
            if (metadata != null && action.Status.Map != null)
            {
                _files.db.SetApiMapStatus(
                    path,
                    action.Status.Map.published,
                    action.Status.Map.beat_saber_convert,
                    action.Status.Map.automapper,
                    action.Status.Map.is_draft);
            }

            RecordVersion(path, folder, metadata);
            ApplyTimestamp(path, action);
        }

        private async Task RegisterCopyOnlyAsync(
            string copyPath,
            string? sourcePath,
            InstallAction action)
        {
            MapMetadata? source = sourcePath == null
                ? null
                : _files.db.GetFromPath(sourcePath);
            source ??= await CustomFileManager.ParseLocalMap(
                copyPath,
                _logger,
                action.IsApiCurrent ? action.Status.Map : null);
            if (source == null)
            {
                _logger.ErrorLog($"Failed to parse copied CDN file {copyPath}");
                return;
            }

            string folder = MapVersionHelper.GetArchiveFolder(copyPath);
            int version = MapVersionHelper.GetVersionNumber(copyPath);
            string contentKey = DownloadPolicy.FormatContentKey(ContentType.Map, source.id);
            DateTime now = DateTime.UtcNow;
            _files.db.RecordMapVersion(new MapVersionRecord
            {
                VersionId = $"{contentKey}:{source.hash}:v{version}:{folder}",
                ContentKey = contentKey,
                SiteId = source.id,
                Hash = source.hash,
                VersionNumber = version,
                FilePath = Path.GetFullPath(copyPath),
                FileName = Path.GetFileName(copyPath),
                FolderState = folder,
                IsActive = false,
                FirstSeenAtUtc = now,
                LastSeenAtUtc = now,
                StateChangedAtUtc = now,
            }, $"copied to {folder}");

            if (sourcePath != null && File.Exists(sourcePath))
            {
                FileUtils.TrySetDateModifiedUtcIfDifferent(
                    copyPath,
                    File.GetLastWriteTimeUtc(sourcePath),
                    _logger);
            }

            ApplyTimestamp(copyPath, action);
        }

        private void RecordVersion(string path, string folder, MapMetadata? metadata)
        {
            if (metadata == null)
            {
                return;
            }

            int version = MapVersionHelper.GetVersionNumber(path);
            string contentKey = DownloadPolicy.FormatContentKey(ContentType.Map, metadata.id);
            DateTime now = DateTime.UtcNow;
            _files.db.RecordMapVersion(new MapVersionRecord
            {
                VersionId = $"{contentKey}:{metadata.hash}:v{version}",
                ContentKey = contentKey,
                SiteId = metadata.id,
                Hash = metadata.hash,
                VersionNumber = version,
                FilePath = Path.GetFullPath(path),
                FileName = Path.GetFileName(path),
                FolderState = folder,
                IsActive = string.Equals(
                    folder,
                    ArchiveFolders.Active,
                    StringComparison.OrdinalIgnoreCase),
                FirstSeenAtUtc = now,
                LastSeenAtUtc = now,
                StateChangedAtUtc = now,
            }, $"installed from CDN in {folder}");
        }

        private void ApplyTimestamp(string path, InstallAction action)
        {
            MapItem? timestampMap = action.IsApiCurrent ? action.Status.Map : null;
            TimestampState state = timestampMap != null
                ? TimestampSelector.FromContentItem(timestampMap, DateTime.UtcNow)
                : new TimestampState();
            DateTime? cdnLastModifiedUtc = action.File.LastModifiedUtc == default
                ? null
                : action.File.LastModifiedUtc.UtcDateTime;
            state.CdnLastModifiedUtc = cdnLastModifiedUtc;
            try
            {
                SynthArchiveInfo archiveInfo = SynthArchiveReader.Read(path);
                ArchiveTimestampInfo archiveTimestamp = SynthArchiveReader.SelectTimestamp(
                    archiveInfo,
                    state.SiteUploadedAtUtc,
                    removedFromSite: action.Status.Publication == CdnPublication.Removed);
                DateTime? timestamp = TimestampResolver.Resolve(
                    _files.db,
                    ContentType.Map,
                    action.Status.MapId,
                    archiveInfo.SynthriderzMetadata?.Hash ?? action.Status.Map?.hash,
                    path,
                    state,
                    archive: archiveTimestamp,
                    preferCdnLastModified: cdnLastModifiedUtc.HasValue);

                if (timestamp.HasValue &&
                    FileUtils.TrySetDateModifiedUtcIfDifferent(
                        path,
                        timestamp.Value,
                        _logger))
                {
                    state.FilesystemTimestampUtc = timestamp;
                    state.FilesystemTimestampSetAtUtc = DateTime.UtcNow;
                    state.State = TimestampStates.Applied;
                }
                else
                {
                    state.State = timestamp.HasValue
                        ? TimestampStates.Failed
                        : TimestampStates.Tracked;
                }
            }
            catch (Exception e) when (
                e is IOException ||
                e is InvalidDataException ||
                e is UnauthorizedAccessException)
            {
                _logger.ErrorLog($"Failed to read timestamps from {path}: {e.Message}");
                state.State = TimestampStates.Failed;
            }

            MapMetadata? metadata = _files.db.GetFromPath(path);
            if (metadata == null)
            {
                return;
            }

            metadata.Timestamp = state;
            metadata.VersionNumber = MapVersionHelper.GetVersionNumber(path);
            metadata.ArchiveFolder = MapVersionHelper.GetArchiveFolder(path);
            metadata.IsArchived = !string.Equals(
                metadata.ArchiveFolder,
                ArchiveFolders.Active,
                StringComparison.OrdinalIgnoreCase);
            metadata.IsSynthriderzDistributed = SynthriderzDistributionDetector.IsSynthriderzDistributed(
                path,
                metadata.id,
                metadata.hash);
            metadata.PublicationStatusUnknown = action.Status.Map == null &&
                !metadata.HasApiStatus &&
                metadata.IsSynthriderzDistributed;
        }

        private static bool PathsEqual(string? first, string? second) =>
            first != null &&
            second != null &&
            string.Equals(
                Path.GetFullPath(first),
                Path.GetFullPath(second),
                StringComparison.OrdinalIgnoreCase);

        private static void ValidateOptions(CdnRepositoryOptions options)
        {
            if (string.IsNullOrWhiteSpace(options.CustomSongsRoot))
            {
                throw new ArgumentException(
                    "A CustomSongs directory is required.",
                    nameof(options));
            }

            if (options.MaxConcurrentDownloads < 1 || options.MaxConcurrentDownloads > 16)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(options),
                    "Max concurrent downloads must be 1-16.");
            }

            if (options.TimeoutSeconds < 10 || options.TimeoutSeconds > 3600)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(options),
                    "Timeout must be 10-3600 seconds.");
            }

            if (options.StartId is <= 0 || options.EndId is <= 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(options),
                    "Start and end IDs must be positive.");
            }

            if (options.StartId.HasValue &&
                options.EndId.HasValue &&
                options.EndId.Value < options.StartId.Value)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(options),
                    "End ID must be greater than or equal to the start ID.");
            }
        }

        private enum CopyOutcome
        {
            AlreadyPresent,
            Copied,
            Failed,
        }

        private sealed record InstallAction(
            CdnContentFile File,
            CdnContentStatus Status,
            string TargetFolder,
            string TargetPath,
            string? ExistingPath,
            bool NeedsUnpublishedCopy,
            bool IsCurrent,
            bool IsApiCurrent);
    }
}
