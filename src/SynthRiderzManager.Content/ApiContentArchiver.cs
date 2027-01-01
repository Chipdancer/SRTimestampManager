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
    /// <summary>
    /// Builds an archive tree for content that the public CDN does not expose as a
    /// listable bucket. The Synthriderz API supplies the item list and download routes.
    /// </summary>
    public sealed class ApiContentArchiver
    {
        private readonly ContentApiSource _contentApiSource;
        private readonly ILogHandler _logger;
        private readonly LocalDatabase? _database;

        public ApiContentArchiver(
            ContentApiSource? contentApiSource,
            ILogHandler logger,
            LocalDatabase? database = null)
        {
            _contentApiSource = contentApiSource ?? new ContentApiSource();
            _logger = logger;
            _database = database;
        }

        public async Task<CdnDownloadResult> ArchiveAsync(
            ContentType contentType,
            CdnDownloadOptions options,
            CancellationToken cancellationToken = default)
        {
            if (ContentTypeCatalog.Get(contentType).UsesCdnListing)
            {
                throw new ArgumentException(
                    "Maps and stages use the CDN object listing.",
                    nameof(contentType));
            }

            string typeLabel = contentType.ToString().ToLowerInvariant();
            var progress = new ProgressReporter(
                _logger,
                liveProgress: !Console.IsOutputRedirected);
            progress.Start($"Listing {typeLabel} content from the Synthriderz API...");
            try
            {
                List<ContentItem>? items = await _contentApiSource.GetItemsAsync<ContentItem>(
                    contentType,
                    _logger,
                    cancellationToken,
                    options.TimeoutSeconds);
                if (items == null)
                {
                    progress.Status($"Failed to list {typeLabel} content.");
                    return new CdnDownloadResult(false, 0, 0, 0, 0, 0, 0, 0, 1, 0);
                }

                List<ContentItem> found = items
                    .Where(item => item.id > 0)
                    .Where(item => !options.StartId.HasValue || item.id >= options.StartId.Value)
                    .Where(item => !options.EndId.HasValue || item.id <= options.EndId.Value)
                    .ToList();
                List<ContentItem> selected = found
                    .Where(item => options.IncludeDrafts || item.Status != ContentStatus.Draft)
                    .Where(item => options.IncludeUnpublished || item.Status != ContentStatus.Unpublished)
                    .Where(item => item.Status != ContentStatus.Unknown)
                    .OrderBy(item => item.id)
                    .ToList();

                progress.Status(
                    $"Found {NumberFormatter.FormatCount(found.Count)} {typeLabel} records; " +
                    $"{NumberFormatter.FormatCount(selected.Count)} selected.");
                DateTime fetchedAtUtc = DateTime.UtcNow;
                foreach (ContentItem item in found.Where(item => item.id > 0))
                {
                    _database?.RecordContentMetadata(
                        ContentMetadataSnapshot.FromContentItem(item, contentType, fetchedAtUtc));
                }

                if (options.DryRun)
                {
                    progress.Status(
                        $"Dry run: {NumberFormatter.FormatCount(selected.Count)} {typeLabel} items selected.");
                    return new CdnDownloadResult(
                        true,
                        found.Select(item => item.id).Distinct().Count(),
                        found.Count,
                        selected.Count,
                        selected.Count,
                        0,
                        0,
                        0,
                        0,
                        0);
                }

                string outputRoot = Path.GetFullPath(options.OutputDirectory);
                Directory.CreateDirectory(outputRoot);
                int downloaded = 0;
                int skipped = 0;
                int failed = 0;
                int processed = 0;
                long bytesDownloaded = 0;
                foreach (ContentItem item in selected)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    processed++;
                    progress.Status($"Downloading {DescribeItem(contentType, item)}...");
                    progress.Detail(
                        $"{NumberFormatter.FormatCount(processed)}/{NumberFormatter.FormatCount(selected.Count)} | " +
                        $"{NumberFormatter.FormatCount(downloaded)} downloaded | " +
                        $"{NumberFormatter.FormatCount(skipped)} skipped | " +
                        $"{NumberFormatter.FormatCount(failed)} failed");
                    Uri? downloadUri = GetDownloadUri(contentType, item);
                    if (downloadUri == null)
                    {
                        _logger.ErrorLog($"No download URL for {contentType} {item.id}");
                        failed++;
                        continue;
                    }

                    string? sourceName = item.filename_original ?? item.filename;
                    string normalizedSource = ContentFileNameBuilder.NormalizeSourceFileName(sourceName);
                    string extension = Path.GetExtension(normalizedSource);
                    if (extension.Length > 0 &&
                        !ContentFileExtensions.IsAllowed(contentType, "file" + extension))
                    {
                        normalizedSource = "";
                    }
                    string? fileName = ContentDownloadManager.GetSafeContentFileName(
                        contentType,
                        ContentFileNameBuilder.Build(contentType, item, normalizedSource),
                        item.id);

                    if (fileName == null)
                    {
                        _logger.ErrorLog($"Refusing unsafe {contentType} filename for {item.id}");
                        failed++;
                        continue;
                    }

                    string directory = Path.Combine(
                        outputRoot,
                        CdnContentPaths.GetBucketPrefix(contentType)
                            .Replace('/', Path.DirectorySeparatorChar),
                        item.id.ToString());
                    string finalPath = Path.GetFullPath(Path.Combine(directory, fileName));
                    if (!FileUtils.IsPathInside(outputRoot, finalPath))
                    {
                        _logger.ErrorLog($"Refusing {contentType} path outside {outputRoot}: {fileName}");
                        failed++;
                        continue;
                    }

                    if (!options.Overwrite && File.Exists(finalPath))
                    {
                        skipped++;
                        continue;
                    }

                    Directory.CreateDirectory(directory);
                    string tempPath = Path.Combine(
                        directory,
                        $".srm-cdn-{Guid.NewGuid():N}.partial");
                    try
                    {
                        var result = await HttpUtils.Instance.DownloadToFileAsync(
                            downloadUri,
                            tempPath,
                            options.TimeoutSeconds,
                            _logger,
                            cancellationToken);
                        if (!result.Success || !File.Exists(tempPath))
                        {
                            _logger.ErrorLog(
                                $"Failed to download {contentType} {item.id} from {downloadUri}");
                            failed++;
                            continue;
                        }

                        if (!FileUtils.MoveFileOverwrite(tempPath, finalPath, _logger))
                        {
                            _logger.ErrorLog($"Failed to move {contentType} {item.id} into {PathDisplay.Abbreviate(finalPath)}");
                            failed++;
                            continue;
                        }

                        DateTime? timestamp = item.GetBestAvailableTimestampUtc();
                        if (timestamp.HasValue)
                        {
                            FileUtils.TrySetDateModifiedUtcIfDifferent(
                                finalPath,
                                timestamp.Value,
                                _logger);
                        }

                        (string? sha256, _) =
                            await FileUtils.ComputeFileHashesAsync(finalPath, cancellationToken);
                        RecordFirstDownload(contentType, item, fileName, sha256);
                        downloaded++;
                        bytesDownloaded += new FileInfo(finalPath).Length;
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception e)
                    {
                        _logger.ErrorLog($"Failed to save {contentType} {item.id}: {e.Message}");
                        failed++;
                    }
                    finally
                    {
                        if (File.Exists(tempPath))
                        {
                            FileUtils.DeleteFile(tempPath, _logger);
                        }
                    }
                }

                progress.Status(
                    $"Archived {typeLabel} content: {NumberFormatter.FormatCount(downloaded)} downloaded, " +
                    $"{NumberFormatter.FormatCount(skipped)} skipped, " +
                    $"{NumberFormatter.FormatCount(failed)} failed.");
                return new CdnDownloadResult(
                    failed == 0,
                    found.Select(item => item.id).Distinct().Count(),
                    found.Count,
                    selected.Count,
                    selected.Count,
                    0,
                    downloaded,
                    skipped,
                    failed,
                    bytesDownloaded);
            }
            finally
            {
                progress.Close();
            }
        }

        private void RecordFirstDownload(
            ContentType contentType,
            ContentItem item,
            string fileName,
            string? sha256)
        {
            if (_database == null)
            {
                return;
            }

            ContentMetadataSnapshot? metadata = _database.GetContentMetadata(
                DownloadPolicy.FormatContentKey(contentType, item.id));
            if (metadata == null)
            {
                return;
            }

            ContentMetadataSnapshot update = metadata.Clone();
            update.NormalizedFilename = fileName;
            update.DownloadOrigin ??= "api";
            update.FirstDownloadSha256 ??= sha256;
            update.FirstDownloadedAtUtc ??= DateTime.UtcNow;
            _database.RecordContentMetadata(update);
        }

        private Uri? GetDownloadUri(ContentType contentType, ContentItem item)
        {
            string? downloadUrl = item.download_url;
            if (string.IsNullOrWhiteSpace(downloadUrl))
            {
                downloadUrl = $"{_contentApiSource.GetCollectionUrl(contentType)}/{item.id}/download";
            }

            if (Uri.TryCreate(downloadUrl, UriKind.Absolute, out Uri? absolute) &&
                (absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps))
            {
                return absolute;
            }

            return new Uri(_contentApiSource.BaseUrl + "/" + downloadUrl.TrimStart('/'));
        }

        internal static string DescribeItem(ContentType contentType, ContentItem item)
        {
            string typeLabel = contentType.ToString().ToLowerInvariant();
            string? name = CleanLabel(item.name);
            if (name == null)
            {
                name = CleanLabel(Path.GetFileNameWithoutExtension(
                    item.filename_original ?? item.filename ?? ""));
            }
            string? creator = CleanLabel(item.user?.username);
            string label = $"{typeLabel} {item.id}";
            if (!string.IsNullOrWhiteSpace(name))
            {
                label += $": {name}";
            }
            if (!string.IsNullOrWhiteSpace(creator))
            {
                label += $" | by {creator}";
            }
            return label;
        }

        private static string? CleanLabel(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }
            string trimmed = value.Trim();
            return trimmed.Equals("undefined", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("null", StringComparison.OrdinalIgnoreCase)
                ? null
                : trimmed;
        }
    }
}
