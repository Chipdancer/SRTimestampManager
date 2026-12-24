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

        public ApiContentArchiver(
            ContentApiSource? contentApiSource,
            ILogHandler logger)
        {
            _contentApiSource = contentApiSource ?? new ContentApiSource();
            _logger = logger;
        }

        public async Task<CdnDownloadResult> ArchiveAsync(
            ContentType contentType,
            CdnDownloadOptions options,
            CancellationToken cancellationToken = default)
        {
            if (contentType is ContentType.Map or ContentType.Stage)
            {
                throw new ArgumentException(
                    "Maps and stages use the CDN object listing.",
                    nameof(contentType));
            }

            List<ContentItem>? items = await _contentApiSource.GetItemsAsync<ContentItem>(
                contentType,
                _logger,
                cancellationToken,
                options.TimeoutSeconds);
            if (items == null)
            {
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

            if (options.DryRun)
            {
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
            long bytesDownloaded = 0;
            foreach (ContentItem item in selected)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Uri? downloadUri = GetDownloadUri(contentType, item);
                if (downloadUri == null)
                {
                    _logger.ErrorLog($"No download URL for {contentType} {item.id}");
                    failed++;
                    continue;
                }

                string? sourceName = item.filename_original ?? item.filename;
                string? fileName;
                if (string.IsNullOrWhiteSpace(sourceName) &&
                    contentType == ContentType.Playlist &&
                    !string.IsNullOrWhiteSpace(item.name))
                {
                    fileName = ContentDownloadManager.GetSafePlaylistFileName(item.name, item.id);
                }
                else
                {
                    fileName = ContentDownloadManager.GetSafeContentFileName(
                        contentType,
                        sourceName,
                        item.id);
                }

                if (fileName == null &&
                    contentType == ContentType.Playlist &&
                    !string.IsNullOrWhiteSpace(item.name))
                {
                    fileName = ContentDownloadManager.GetSafePlaylistFileName(item.name, item.id);
                }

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
                        _logger.ErrorLog($"Failed to move {contentType} {item.id} into {finalPath}");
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
    }
}
