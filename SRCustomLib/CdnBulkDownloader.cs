using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using SRTimestampLib;

// Avoid annoying warnings in Unity
#nullable enable

namespace SRCustomLib
{
    /// <summary>
    /// Downloads every selected object from the public Synthriderz CDN listing. Files keep
    /// the bucket layout: beatmaps/{mapId}/{fileName}.
    /// </summary>
    public sealed class CdnBulkDownloader
    {
        private readonly CdnCatalog _catalog;
        private readonly ISRLogHandler _logger;
        private readonly ICdnMapStatusProvider? _statusProvider;

        public CdnBulkDownloader(
            CdnCatalog catalog,
            ISRLogHandler logger,
            ICdnMapStatusProvider? statusProvider = null)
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
            IReadOnlyList<CdnBeatmapFile> allFiles = await _catalog.ListBeatmapFilesAsync(
                _logger,
                cancellationToken);
            List<CdnBeatmapFile> filtered = allFiles
                .Where(file => file.MapId > 0)
                .Where(file => !options.StartId.HasValue || file.MapId >= options.StartId.Value)
                .Where(file => !options.EndId.HasValue || file.MapId <= options.EndId.Value)
                .ToList();
            bool statusFailure = false;
            if (_statusProvider != null)
            {
                int[] mapIds = filtered
                    .Select(file => file.MapId)
                    .Distinct()
                    .OrderBy(id => id)
                    .ToArray();
                IReadOnlyDictionary<int, CdnMapStatus> statuses =
                    await _statusProvider.GetStatusesAsync(mapIds, cancellationToken);
                int unknown = mapIds.Count(id =>
                    !statuses.TryGetValue(id, out CdnMapStatus? status) ||
                    status.Publication == CdnMapPublication.Unknown);
                if (unknown > 0)
                {
                    statusFailure = true;
                    _logger.ErrorLog(
                        $"{unknown:N0} CDN map(s) could not be classified; they were skipped.");
                }
                filtered = filtered
                    .Where(file => statuses.TryGetValue(file.MapId, out CdnMapStatus? status) &&
                        status.Publication != CdnMapPublication.Unknown &&
                        CdnPublicationFilter.ShouldInclude(
                            status,
                            options.IncludeDrafts,
                            options.IncludeUnpublished))
                    .ToList();
            }
            List<CdnBeatmapFile> selected = SelectFiles(filtered, options.LatestVersionOnly);
            int mapsFound = filtered.Select(file => file.MapId).Distinct().Count();
            int mapsSelected = selected.Select(file => file.MapId).Distinct().Count();

            if (options.DryRun)
            {
                _logger.DebugLog(
                    $"CDN dry run: {mapsSelected:N0} map(s), {selected.Count:N0} file(s), " +
                    $"{FormatBytes(selected.Sum(file => file.Size))}.");
                return new CdnDownloadResult(
                    !statusFailure,
                    mapsFound,
                    filtered.Count,
                    mapsSelected,
                    selected.Count,
                    selected.Sum(file => file.Size),
                    0,
                    0,
                    0,
                    0);
            }

            Directory.CreateDirectory(outputRoot);
            int processed = 0;
            int downloaded = 0;
            int skipped = 0;
            int failed = 0;
            long bytesDownloaded = 0;
            var progressTimer = Stopwatch.StartNew();
            var progressLogger = _logger as ISRProgressLogHandler;
            if (Console.IsOutputRedirected)
            {
                progressLogger = null;
            }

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
                    $"{downloadedNow:N0} downloaded | {skippedNow:N0} skipped | " +
                    $"{failedNow:N0} failed | {FormatBytes(bytesNow)}";
                if (progressLogger != null)
                {
                    progressLogger.ProgressLog(
                        $"Downloading CDN archives: {processedNow:N0}/{selected.Count:N0} file(s)",
                        0);
                    progressLogger.ProgressLog(status, 1);
                }
                else
                {
                    _logger.DebugLog(
                        $"Downloading CDN archives: {processedNow:N0}/{selected.Count:N0} file(s); {status}");
                }

                progressTimer.Restart();
            }

            if (progressLogger != null)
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
                        CdnFileDownloadResult fileResult = await DownloadFileAsync(
                            file,
                            outputRoot,
                            options,
                            token);
                        switch (fileResult.Outcome)
                        {
                            case CdnFileDownloadOutcome.Downloaded:
                                Interlocked.Increment(ref downloaded);
                                Interlocked.Add(ref bytesDownloaded, fileResult.Bytes);
                                break;
                            case CdnFileDownloadOutcome.Skipped:
                                Interlocked.Increment(ref skipped);
                                break;
                            case CdnFileDownloadOutcome.Failed:
                                Interlocked.Increment(ref failed);
                                break;
                        }

                        Interlocked.Increment(ref processed);
                        if (progressLogger != null)
                        {
                            ReportProgress();
                        }
                    });
            }
            finally
            {
                if (progressLogger != null)
                {
                    ReportProgress(force: true);
                    progressLogger.CompleteProgressLog();
                }
            }

            int failedCount = Volatile.Read(ref failed);
            return new CdnDownloadResult(
                failedCount == 0 && !statusFailure,
                mapsFound,
                filtered.Count,
                mapsSelected,
                selected.Count,
                selected.Sum(file => file.Size),
                Volatile.Read(ref downloaded),
                Volatile.Read(ref skipped),
                failedCount,
                Volatile.Read(ref bytesDownloaded));
        }

        private async Task<CdnFileDownloadResult> DownloadFileAsync(
            CdnBeatmapFile file,
            string outputRoot,
            CdnDownloadOptions options,
            CancellationToken cancellationToken)
        {
            string mapDirectory = Path.Combine(
                outputRoot,
                "beatmaps",
                file.MapId.ToString(CultureInfo.InvariantCulture));
            return await DownloadFileToPathAsync(
                file,
                Path.Combine(mapDirectory, file.FileName),
                outputRoot,
                options,
                cancellationToken);
        }

        public async Task<CdnFileDownloadResult> DownloadFileToPathAsync(
            CdnBeatmapFile file,
            string destinationPath,
            string allowedRoot,
            CdnDownloadOptions options,
            CancellationToken cancellationToken)
        {
            string finalPath = Path.GetFullPath(destinationPath);
            if (!FileUtils.IsPathInside(allowedRoot, finalPath))
            {
                _logger.ErrorLog($"Refusing CDN path outside {allowedRoot}: {file.Key}");
                return new CdnFileDownloadResult(CdnFileDownloadOutcome.Failed, 0);
            }

            if (!options.Overwrite && File.Exists(finalPath))
            {
                long existingLength = new FileInfo(finalPath).Length;
                bool sizeMatches = file.Size <= 0 || existingLength == file.Size;
                bool etagMatches = !options.VerifyEtag ||
                    await VerifyEtagAsync(finalPath, file.ETag, cancellationToken);
                if (sizeMatches && etagMatches)
                {
                    _logger.DebugLog($"Already downloaded {file.Key}");
                    return new CdnFileDownloadResult(CdnFileDownloadOutcome.Skipped, 0);
                }

                _logger.DebugLog($"Replacing incomplete CDN file {file.Key}");
            }

            string? mapDirectory = Path.GetDirectoryName(finalPath);
            if (string.IsNullOrEmpty(mapDirectory))
            {
                _logger.ErrorLog($"CDN destination has no directory: {finalPath}");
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

                long length = new FileInfo(tempPath).Length;
                if (file.Size > 0 && length != file.Size)
                {
                    _logger.ErrorLog(
                        $"CDN file {file.Key} was {length} bytes; the listing said {file.Size}.");
                    FileUtils.DeleteFile(tempPath, _logger);
                    return new CdnFileDownloadResult(CdnFileDownloadOutcome.Failed, 0);
                }

                if (options.VerifyEtag &&
                    !await VerifyEtagAsync(tempPath, file.ETag, cancellationToken))
                {
                    _logger.ErrorLog($"CDN file {file.Key} did not match its ETag.");
                    FileUtils.DeleteFile(tempPath, _logger);
                    return new CdnFileDownloadResult(CdnFileDownloadOutcome.Failed, 0);
                }

                if (!FileUtils.MoveFileOverwrite(tempPath, finalPath, _logger))
                {
                    _logger.ErrorLog($"Failed to move CDN file into {finalPath}");
                    FileUtils.DeleteFile(tempPath, _logger);
                    return new CdnFileDownloadResult(CdnFileDownloadOutcome.Failed, 0);
                }

                return new CdnFileDownloadResult(CdnFileDownloadOutcome.Downloaded, length);
            }
            catch (OperationCanceledException)
            {
                FileUtils.DeleteFile(tempPath, _logger);
                throw;
            }
            catch (Exception e)
            {
                _logger.ErrorLog($"Failed to download CDN file {file.Key}: {e.Message}");
                FileUtils.DeleteFile(tempPath, _logger);
                return new CdnFileDownloadResult(CdnFileDownloadOutcome.Failed, 0);
            }
        }

        private static List<CdnBeatmapFile> SelectFiles(
            IEnumerable<CdnBeatmapFile> files,
            bool latestVersionOnly)
        {
            IEnumerable<CdnBeatmapFile> selected = latestVersionOnly
                ? files
                    .GroupBy(file => file.MapId)
                    .Select(group => group
                        .OrderByDescending(file => file.VersionNumber)
                        .ThenByDescending(file => file.LastModifiedUtc)
                        .ThenBy(file => file.FileName, StringComparer.OrdinalIgnoreCase)
                        .First())
                : files;
            return selected
                .OrderBy(file => file.MapId)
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
                ? $"{bytes:N0} B"
                : $"{value:N1} {units[unit]}";
        }

    }
}
