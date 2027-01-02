using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;

// Avoid annoying warnings in Unity
#nullable enable

namespace SynthRiderzManager.Content
{
    /// <summary>
    /// Downloads every selected object from the public Synthriderz CDN listing. Files keep
    /// the bucket layout for the selected content type.
    /// </summary>
    public sealed class CdnBulkDownloader
    {
        private static readonly System.Text.RegularExpressions.Regex ContentHashSuffixRegex = new(
            @"-[0-9a-f]{32}\.synth$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase |
            System.Text.RegularExpressions.RegexOptions.Compiled);

        private readonly CdnCatalog _catalog;
        private readonly ILogHandler _logger;
        private readonly ICdnStatusProvider? _statusProvider;

        public CdnBulkDownloader(
            CdnCatalog catalog,
            ILogHandler logger,
            ICdnStatusProvider? statusProvider = null)
        {
            _catalog = catalog;
            _logger = logger;
            _statusProvider = statusProvider;
        }

        public async Task<CdnDownloadResult> DownloadAsync(
            CdnDownloadOptions options,
            CancellationToken cancellationToken = default)
        {
            ValidateOptions(options);
            string outputRoot = Path.GetFullPath(options.OutputDirectory);
            IReadOnlyList<CdnContentFile> allFiles = await _catalog.ListContentFilesAsync(
                options.ContentType,
                _logger,
                cancellationToken);
            List<CdnContentFile> filtered = allFiles
                .Where(file => file.ContentId > 0)
                .Where(file => !options.StartId.HasValue || file.ContentId >= options.StartId.Value)
                .Where(file => !options.EndId.HasValue || file.ContentId <= options.EndId.Value)
                .ToList();
            bool statusFailure = false;
            if (_statusProvider != null)
            {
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
                if (unknown > 0)
                {
                    statusFailure = true;
                    _logger.ErrorLog(
                        $"{Pluralize.Count(unknown, $"CDN {options.ContentType.ToString().ToLowerInvariant()} item")} " +
                        "could not be classified; they were skipped.");
                }
                filtered = filtered
                    .Where(file => statuses.TryGetValue(file.ContentId, out CdnContentStatus? status) &&
                        status.Publication != CdnPublication.Unknown &&
                        CdnPublicationFilter.ShouldInclude(
                            status,
                            options.IncludeDrafts,
                            options.IncludeUnpublished))
                    .ToList();
            }
            List<CdnContentFile> selected = SelectFiles(
                filtered,
                options.LatestVersionOnly,
                options.ContentType);
            int itemsFound = filtered.Select(file => file.ContentId).Distinct().Count();
            int itemsSelected = selected.Select(file => file.ContentId).Distinct().Count();

            if (options.DryRun)
            {
                _logger.DebugLog(
                    $"CDN dry run: {Pluralize.Count(itemsSelected, "item")}, {Pluralize.Count(selected.Count, "file")}, " +
                    $"{FormatBytes(selected.Sum(file => file.Size))}.");
                return new CdnDownloadResult(
                    !statusFailure,
                    itemsFound,
                    filtered.Count,
                    itemsSelected,
                    selected.Count,
                    selected.Sum(file => file.Size),
                    0,
                    0,
                    0,
                    0);
            }

            Directory.CreateDirectory(outputRoot);
            int processed = 0;
            var processedItems = new ConcurrentDictionary<int, byte>();
            int downloaded = 0;
            int skipped = 0;
            int failed = 0;
            long bytesDownloaded = 0;
            var progressTimer = Stopwatch.StartNew();
            string typeLabel = ContentTypeCatalog.Get(options.ContentType).DisplayNameLower + "s";
            var progress = new ProgressReporter(
                _logger,
                liveProgress: !Console.IsOutputRedirected,
                infoWhenNotLive: true);

            void ReportProgress(bool force = false)
            {
                int processedNow = Volatile.Read(ref processed);
                if (!force &&
                    processedNow < selected.Count &&
                    progressTimer.Elapsed < TimeSpan.FromSeconds(1) &&
                    processedNow % 100 != 0)
                {
                    return;
                }

                int downloadedNow = Volatile.Read(ref downloaded);
                int skippedNow = Volatile.Read(ref skipped);
                int failedNow = Volatile.Read(ref failed);
                long bytesNow = Volatile.Read(ref bytesDownloaded);
                string status =
                    $"{NumberFormatter.FormatCount(downloadedNow)} downloaded | {NumberFormatter.FormatCount(skippedNow)} skipped | " +
                    $"{NumberFormatter.FormatCount(failedNow)} failed | {FormatBytes(bytesNow)}";
                string progressMessage = BuildProgressMessage(
                    options.ContentType,
                    processedItems.Count,
                    itemsSelected,
                    processedNow,
                    selected.Count);
                if (progress.IsLive)
                {
                    progress.Status(progressMessage);
                    progress.Detail(status);
                }
                else
                {
                    _logger.DebugLog($"{progressMessage}; {status}");
                }

                progressTimer.Restart();
            }

            string progressTitle = $"Downloading CDN {typeLabel}...";
            progress.Start(progressTitle);
            if (!progress.IsLive)
            {
                progress.Info(progressTitle);
            }
            if (progress.IsLive)
            {
                ReportProgress(force: true);
            }

            try
            {
                await Parallel.ForEachAsync(
                    selected,
                    new ParallelOptions
                    {
                        MaxDegreeOfParallelism = options.MaxConcurrentDownloads,
                        CancellationToken = cancellationToken,
                    },
                    async (file, token) =>
                    {
                        CancellationContext.SetItem(DescribeFile(file));
                        CdnFileDownloadResult fileResult = await DownloadFileAsync(
                            file,
                            outputRoot,
                            options,
                            token);
                        processedItems.TryAdd(file.ContentId, 0);
                        switch (fileResult.Outcome)
                        {
                            case CdnFileDownloadOutcome.Downloaded:
                                Interlocked.Increment(ref downloaded);
                                Interlocked.Add(ref bytesDownloaded, fileResult.Bytes);
                                progress.Event(
                                    fileResult.Replaced
                                        ? $"Replaced incomplete CDN file {DescribeFile(file)}."
                                        : $"Downloaded {DescribeFile(file)}.");
                                break;
                            case CdnFileDownloadOutcome.Skipped:
                                Interlocked.Increment(ref skipped);
                                progress.Event(
                                    fileResult.Renamed
                                        ? $"Renamed {DescribeFile(file)}."
                                        : $"Already downloaded {DescribeFile(file)}.");
                                break;
                            case CdnFileDownloadOutcome.Failed:
                                Interlocked.Increment(ref failed);
                                break;
                        }

                        Interlocked.Increment(ref processed);
                        if (progress.IsLive)
                        {
                            ReportProgress();
                        }
                    });
            }
            finally
            {
                if (progress.IsLive)
                {
                    ReportProgress(force: true);
                }
                progress.Close();
            }

            if (ContentTypeCatalog.Get(options.ContentType).UsesArchiveLayout)
            {
                int duplicatesRemoved = RemoveIdenticalDuplicateFiles(outputRoot, selected);
                if (duplicatesRemoved > 0)
                {
                    _logger.DebugLog(
                        $"Removed {Pluralize.Count(duplicatesRemoved, "identical duplicate CDN map file")} from the mirror.");
                }
            }

            int failedCount = Volatile.Read(ref failed);
            return new CdnDownloadResult(
                failedCount == 0 && !statusFailure,
                itemsFound,
                filtered.Count,
                itemsSelected,
                selected.Count,
                selected.Sum(file => file.Size),
                Volatile.Read(ref downloaded),
                Volatile.Read(ref skipped),
                failedCount,
                Volatile.Read(ref bytesDownloaded));
        }

        private int RemoveIdenticalDuplicateFiles(
            string outputRoot,
            IReadOnlyList<CdnContentFile> selected)
        {
            int removed = 0;
            if (selected.Count > 0)
            {
                _logger.DebugLog(
                    $"Checking for identical duplicate CDN maps in {outputRoot}.");
            }

            foreach (int contentId in selected.Select(file => file.ContentId).Distinct())
            {
                string contentDirectory = Path.Combine(
                    outputRoot,
                    CdnContentPaths.GetBucketPrefix(ContentType.Map)
                        .Replace('/', Path.DirectorySeparatorChar),
                    contentId.ToString(CultureInfo.InvariantCulture));
                if (!Directory.Exists(contentDirectory))
                {
                    continue;
                }

                string[] paths;
                try
                {
                    paths = Directory.GetFiles(
                        contentDirectory,
                        "*.synth",
                        SearchOption.TopDirectoryOnly);
                }
                catch (Exception e)
                {
                    _logger.ErrorLog(
                        $"Failed to scan {PathDisplay.Relative(contentDirectory, outputRoot)} " +
                        $"for duplicate CDN maps: {e.Message}");
                    continue;
                }

                List<string> ordered = paths
                    .OrderBy(path => HasContentHashSuffix(path) ? 1 : 0)
                    .ThenBy(path => Path.GetFileName(path).Length)
                    .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                for (int i = 0; i < ordered.Count; i++)
                {
                    string keepPath = ordered[i];
                    if (!File.Exists(keepPath))
                    {
                        continue;
                    }

                    for (int j = i + 1; j < ordered.Count; j++)
                    {
                        string duplicatePath = ordered[j];
                        if (!File.Exists(duplicatePath))
                        {
                            continue;
                        }

                        bool identical;
                        try
                        {
                            identical = FilesAreIdentical(keepPath, duplicatePath);
                        }
                        catch (Exception e)
                        {
                            _logger.ErrorLog(
                                $"Failed to compare duplicate CDN maps " +
                                $"{PathDisplay.Relative(keepPath, outputRoot)} and " +
                                $"{PathDisplay.Relative(duplicatePath, outputRoot)}: {e.Message}");
                            continue;
                        }

                        if (!identical)
                        {
                            continue;
                        }

                        try
                        {
                            File.Delete(duplicatePath);
                        }
                        catch (Exception e)
                        {
                            _logger.ErrorLog(
                                $"Failed to remove identical duplicate CDN map " +
                                $"{PathDisplay.Relative(duplicatePath, outputRoot)}: {e.Message}");
                            continue;
                        }

                        _logger.DebugLog(
                            $"Removed identical duplicate CDN map " +
                            $"{PathDisplay.Relative(duplicatePath, outputRoot)}; " +
                            $"kept {PathDisplay.Relative(keepPath, outputRoot)}.");
                        removed++;
                    }
                }
            }

            return removed;
        }

        private static bool HasContentHashSuffix(string path) =>
            ContentHashSuffixRegex.IsMatch(Path.GetFileName(path));

        private static bool FilesAreIdentical(string firstPath, string secondPath)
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

        internal static string BuildProgressMessage(
            ContentType contentType,
            int processedItems,
            int totalItems,
            int processedFiles,
            int totalFiles)
        {
            string typeLabel = ContentTypeCatalog.Get(contentType).DisplayNameLower + "s";
            string itemLabel = contentType switch
            {
                ContentType.Stage => Pluralize.Word(totalItems, "stage ID"),
                ContentType.Map => Pluralize.Word(totalItems, "map ID"),
                _ => Pluralize.Word(totalItems, "item"),
            };
            return $"Downloading CDN {typeLabel}: " +
                $"{NumberFormatter.FormatCount(processedItems)}/{NumberFormatter.FormatCount(totalItems)} {itemLabel} | " +
                $"{NumberFormatter.FormatCount(processedFiles)}/{NumberFormatter.FormatCount(totalFiles)} " +
                Pluralize.Word(totalFiles, "file");
        }

        internal static string DescribeFile(CdnContentFile file) =>
            $"{CdnContentPaths.GetBucketPrefix(file.ContentType)}/" +
            $"{file.ContentId.ToString(CultureInfo.InvariantCulture)}/{file.FileName}";

        private async Task<CdnFileDownloadResult> DownloadFileAsync(
            CdnContentFile file,
            string outputRoot,
            CdnDownloadOptions options,
            CancellationToken cancellationToken)
        {
            string contentDirectory = Path.Combine(
                outputRoot,
                CdnContentPaths.GetBucketPrefix(options.ContentType).Replace('/', Path.DirectorySeparatorChar),
                file.ContentId.ToString(CultureInfo.InvariantCulture));
            string destinationPath = Path.Combine(contentDirectory, file.FileName);
            bool renamed = MigrateLegacyFileName(file, contentDirectory, destinationPath);
            CdnFileDownloadResult result = await DownloadFileToPathAsync(
                file,
                destinationPath,
                outputRoot,
                options,
                cancellationToken);
            return renamed && result.Outcome == CdnFileDownloadOutcome.Skipped
                ? result with { Renamed = true }
                : result;
        }

        private bool MigrateLegacyFileName(
            CdnContentFile file,
            string contentDirectory,
            string destinationPath)
        {
            string legacyName = Path.GetFileName(file.Key.Replace('\\', '/'));
            if (string.Equals(legacyName, file.FileName, StringComparison.Ordinal) ||
                File.Exists(destinationPath))
            {
                return false;
            }

            string legacyPath = Path.Combine(contentDirectory, legacyName);
            if (!File.Exists(legacyPath))
            {
                return false;
            }

            try
            {
                File.Move(legacyPath, destinationPath);
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                _logger.DebugLog($"Could not rename {PathDisplay.Abbreviate(legacyPath)}: {e.Message}");
                return false;
            }
        }

        public async Task<CdnFileDownloadResult> DownloadFileToPathAsync(
            CdnContentFile file,
            string destinationPath,
            string allowedRoot,
            CdnDownloadOptions options,
            CancellationToken cancellationToken,
            Func<string, string?, CancellationToken, Task<bool>>? etagVerifier = null,
            bool forceOverwrite = false)
        {
            Func<string, string?, CancellationToken, Task<bool>> verifyEtag =
                etagVerifier ?? VerifyEtagAsync;
            string finalPath = Path.GetFullPath(destinationPath);
            if (!FileUtils.IsPathInside(allowedRoot, finalPath))
            {
                _logger.ErrorLog($"Refusing CDN path outside {allowedRoot}: {file.Key}");
                return new CdnFileDownloadResult(CdnFileDownloadOutcome.Failed, 0);
            }

            bool replacingIncomplete = false;
            if (!forceOverwrite && !options.Overwrite && File.Exists(finalPath))
            {
                long existingLength = new FileInfo(finalPath).Length;
                bool sizeMatches = file.Size <= 0 || existingLength == file.Size;
                bool etagMatches = !options.VerifyEtag ||
                    await verifyEtag(finalPath, file.ETag, cancellationToken);
                if (sizeMatches && etagMatches)
                {
                    return new CdnFileDownloadResult(CdnFileDownloadOutcome.Skipped, 0);
                }

                replacingIncomplete = true;
            }

            string? mapDirectory = Path.GetDirectoryName(finalPath);
            if (string.IsNullOrEmpty(mapDirectory))
            {
                _logger.ErrorLog($"CDN destination has no directory: {PathDisplay.Abbreviate(finalPath)}");
                return new CdnFileDownloadResult(CdnFileDownloadOutcome.Failed, 0);
            }

            try
            {
                Directory.CreateDirectory(mapDirectory);
            }
            catch (Exception e)
            {
                _logger.ErrorLog($"Failed to create CDN directory {mapDirectory}: {e.Message}");
                return new CdnFileDownloadResult(CdnFileDownloadOutcome.Failed, 0);
            }

            string tempPath = Path.Combine(
                mapDirectory,
                $".srm-cdn-{Guid.NewGuid():N}.partial");
            try
            {
                if (_catalog.TryGetLocalPath(file.Key, out string localSource))
                {
                    if (!File.Exists(localSource))
                    {
                        _logger.ErrorLog(
                            $"Local mirror file is missing for {file.Key}: {localSource}");
                        return new CdnFileDownloadResult(CdnFileDownloadOutcome.Failed, 0);
                    }

                    File.Copy(localSource, tempPath, overwrite: true);
                    File.SetLastWriteTimeUtc(tempPath, File.GetLastWriteTimeUtc(localSource));
                }
                else
                {
                    var result = await HttpUtils.Instance.DownloadToFileAsync(
                        _catalog.GetObjectUri(file.Key),
                        tempPath,
                        options.TimeoutSeconds,
                        _logger,
                        cancellationToken);
                    if (!result.Success || !File.Exists(tempPath))
                    {
                        _logger.ErrorLog($"Failed to download CDN file {file.Key}");
                        FileUtils.DeleteFile(tempPath, _logger);
                        return new CdnFileDownloadResult(CdnFileDownloadOutcome.Failed, 0);
                    }
                }

                long length = new FileInfo(tempPath).Length;
                if (file.Size > 0 && length != file.Size)
                {
                    _logger.ErrorLog(
                        $"CDN file {file.Key} was {length} bytes; the listing said {file.Size}.");
                    FileUtils.DeleteFile(tempPath, _logger);
                    return new CdnFileDownloadResult(CdnFileDownloadOutcome.Failed, 0);
                }

                if (options.VerifyEtag &&
                    !await verifyEtag(tempPath, file.ETag, cancellationToken))
                {
                    _logger.ErrorLog($"CDN file {file.Key} did not match its ETag.");
                    FileUtils.DeleteFile(tempPath, _logger);
                    return new CdnFileDownloadResult(CdnFileDownloadOutcome.Failed, 0);
                }

                if (!FileUtils.MoveFileOverwrite(tempPath, finalPath, _logger))
                {
                    _logger.ErrorLog($"Failed to move CDN file into {PathDisplay.Abbreviate(finalPath)}");
                    FileUtils.DeleteFile(tempPath, _logger);
                    return new CdnFileDownloadResult(CdnFileDownloadOutcome.Failed, 0);
                }

                return new CdnFileDownloadResult(
                    CdnFileDownloadOutcome.Downloaded,
                    length,
                    Replaced: replacingIncomplete);
            }
            catch (OperationCanceledException)
            {
                FileUtils.DeleteFile(tempPath, _logger);
                throw;
            }
            catch (Exception e)
            {
                string action = _catalog.IsLocalMirror ? "copy" : "download";
                _logger.ErrorLog($"Failed to {action} CDN file {file.Key}: {e.Message}");
                FileUtils.DeleteFile(tempPath, _logger);
                return new CdnFileDownloadResult(CdnFileDownloadOutcome.Failed, 0);
            }
        }

        internal static List<CdnContentFile> SelectFiles(
            IEnumerable<CdnContentFile> files,
            bool latestVersionOnly,
            ContentType contentType)
        {
            IEnumerable<CdnContentFile> selected = latestVersionOnly
                ? files
                    .GroupBy(file => file.ContentId)
                    .SelectMany(group =>
                    {
                        int highestVersion = group.Max(file => file.VersionNumber);
                        IEnumerable<CdnContentFile> newest = group.Where(
                            file => file.VersionNumber == highestVersion);
                        return ContentTypeCatalog.Get(contentType).UsesArchiveLayout
                            ? newest
                                .OrderByDescending(file => file.LastModifiedUtc)
                                .ThenBy(file => file.FileName, StringComparer.OrdinalIgnoreCase)
                                .Take(1)
                            : newest;
                    })
                : files;
            return selected
                .OrderBy(file => file.ContentId)
                .ThenBy(file => file.VersionNumber)
                .ThenBy(file => file.FileName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public static async Task<bool> VerifyEtagAsync(
            string filePath,
            string? etag,
            CancellationToken cancellationToken)
        {
            if (etag is not { Length: 32 } || !etag.All(Uri.IsHexDigit))
            {
                return true;
            }

            using var md5 = MD5.Create();
            using var stream = File.OpenRead(filePath);
            byte[] digest = await md5.ComputeHashAsync(stream, cancellationToken);
            return string.Equals(
                Convert.ToHexString(digest),
                etag,
                StringComparison.OrdinalIgnoreCase);
        }

        private static void ValidateOptions(CdnDownloadOptions options)
        {
            if (string.IsNullOrWhiteSpace(options.OutputDirectory))
            {
                throw new ArgumentException("An output directory is required.", nameof(options));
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

        public static string FormatBytes(long bytes)
        {
            string[] units = { "B", "KiB", "MiB", "GiB", "TiB" };
            double value = bytes;
            int unit = 0;
            while (value >= 1024 && unit < units.Length - 1)
            {
                value /= 1024;
                unit++;
            }

            return unit == 0
                ? $"{NumberFormatter.FormatCount(bytes)} B"
                : $"{value:N1} {units[unit]}";
        }

    }
}
