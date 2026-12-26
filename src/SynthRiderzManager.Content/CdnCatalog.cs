using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;

// Avoid annoying warnings in Unity
#nullable enable

namespace SynthRiderzManager.Content
{
    /// <summary>
    /// Reads the public object listing for the Synthriderz CDN. The bucket is
    /// S3-compatible, so the listing is paginated with continuation tokens.
    /// </summary>
    public sealed class CdnCatalog
    {
        public const string DefaultBaseUrl = "https://cdn.synthriderz.com/synthriderz";

        private const int DefaultPageSize = 1000;
        private static readonly char[] InvalidFileNameChars = "<>:\"/\\|?*".ToCharArray();
        private static readonly XNamespace S3Namespace = "http://s3.amazonaws.com/doc/2006-03-01/";

        private static readonly IReadOnlyDictionary<ContentType, CdnContentSpec> ContentSpecs =
            new Dictionary<ContentType, CdnContentSpec>
            {
                [ContentType.Map] = new(
                    "beatmaps",
                    new[] { ".synth" }),
                [ContentType.Stage] = new(
                    "models/stages",
                    new[] { ".stage", ".stagequest", ".spinstage", ".spinstagequest", ".stagedroid" }),
                [ContentType.Avatar] = new(
                    "models/avatars",
                    new[] { ".vrm", ".avatar", ".avtr" }),
                [ContentType.Playlist] = new(
                    "playlists",
                    new[] { ".playlist" }),
            };

        public CdnCatalog(string? baseUrl = null, string? localMirrorRoot = null)
        {
            BaseUrl = (string.IsNullOrWhiteSpace(baseUrl) ? DefaultBaseUrl : baseUrl)
                .TrimEnd('/');
            LocalRoot = string.IsNullOrWhiteSpace(localMirrorRoot)
                ? null
                : Path.GetFullPath(localMirrorRoot);
        }

        public static CdnCatalog ForLocalMirror(string localMirrorRoot) =>
            new(localMirrorRoot: localMirrorRoot);

        public string BaseUrl { get; }

        public string? LocalRoot { get; }

        public bool IsLocalMirror => LocalRoot != null;

        public Task<IReadOnlyList<CdnContentFile>> ListBeatmapFilesAsync(
            ILogHandler logger,
            CancellationToken cancellationToken,
            int timeoutSec = 60,
            int pageSize = DefaultPageSize) =>
            ListContentFilesAsync(
                ContentType.Map,
                logger,
                cancellationToken,
                timeoutSec,
                pageSize);

        public async Task<IReadOnlyList<CdnContentFile>> ListContentFilesAsync(
            ContentType contentType,
            ILogHandler logger,
            CancellationToken cancellationToken,
            int timeoutSec = 60,
            int pageSize = DefaultPageSize)
        {
            if (pageSize < 1 || pageSize > 1000)
            {
                throw new ArgumentOutOfRangeException(nameof(pageSize), "Page size must be 1-1000.");
            }

            if (LocalRoot != null)
            {
                return ListLocalContentFiles(contentType, logger, cancellationToken);
            }

            CdnContentSpec spec = GetSpec(contentType);
            var files = new List<CdnContentFile>();
            string? continuationToken = null;
            int page = 0;
            var totalTimer = Stopwatch.StartNew();
            var progressTimer = Stopwatch.StartNew();
            var progressLogger = logger as IProgressLogHandler;
            if (Console.IsOutputRedirected)
            {
                progressLogger = null;
            }

            void ReportProgress(bool force = false)
            {
                if (!force && progressTimer.Elapsed < TimeSpan.FromSeconds(1))
                {
                    return;
                }

                string status =
                    $"Listing CDN {spec.Prefix}: page {NumberFormatter.FormatCount(page)}, {Pluralize.Count(files.Count, "file")}";
                if (progressLogger != null)
                {
                    progressLogger.ProgressLog(status, 0);
                }
                else
                {
                    logger.DebugLog($"{status} ({progressTimer.Elapsed.TotalSeconds:F1}s).");
                }

                progressTimer.Restart();
            }

            try
            {
                do
                {
                    Uri requestUri = BuildListUri(spec.Prefix, continuationToken, pageSize);
                    string? xml = await HttpUtils.Instance.GetStringAsync(
                        requestUri,
                        timeoutSec,
                        logger,
                        cancellationToken);
                    if (string.IsNullOrWhiteSpace(xml))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        throw new InvalidOperationException($"CDN listing failed for {requestUri}");
                    }

                    XDocument document;
                    try
                    {
                        document = XDocument.Parse(xml);
                    }
                    catch (Exception e)
                    {
                        throw new InvalidOperationException(
                            $"CDN listing returned invalid XML for {requestUri}: {e.Message}",
                            e);
                    }

                    page++;
                    foreach (XElement entry in document.Descendants(S3Namespace + "Contents"))
                    {
                        CdnContentFile? file = ParseFile(entry, contentType, spec, logger);
                        if (file == null)
                        {
                            continue;
                        }

                        files.Add(file);
                    }

                    ReportProgress();
                    bool truncated = string.Equals(
                        document.Root?.Element(S3Namespace + "IsTruncated")?.Value,
                        "true",
                        StringComparison.OrdinalIgnoreCase);
                    continuationToken = truncated
                        ? document.Root?.Element(S3Namespace + "NextContinuationToken")?.Value
                        : null;
                    if (truncated && string.IsNullOrWhiteSpace(continuationToken))
                    {
                        throw new InvalidOperationException(
                            "CDN listing is truncated but has no continuation token.");
                    }
                }
                while (!string.IsNullOrWhiteSpace(continuationToken));

                string summary =
                    $"CDN {spec.Prefix} listing complete: {Pluralize.Count(files.Count, "file")} " +
                    $"across {Pluralize.Count(page, "page")} in {totalTimer.Elapsed.TotalSeconds:F1}s.";
                if (progressLogger != null)
                {
                    progressLogger.ProgressLog(summary, 0);
                }
                else
                {
                    logger.DebugLog(summary);
                }
            }
            finally
            {
                progressLogger?.CompleteProgressLog();
            }

            return files;
        }

        public bool TryGetLocalPath(string key, out string path)
        {
            path = string.Empty;
            if (LocalRoot == null || string.IsNullOrWhiteSpace(key))
            {
                return false;
            }

            try
            {
                string candidate = Path.GetFullPath(Path.Combine(
                    LocalRoot,
                    key.Replace('/', Path.DirectorySeparatorChar)));
                if (!FileUtils.IsPathInside(LocalRoot, candidate))
                {
                    return false;
                }

                path = candidate;
                return true;
            }
            catch (Exception e) when (
                e is ArgumentException ||
                e is NotSupportedException ||
                e is PathTooLongException)
            {
                return false;
            }
        }

        public Uri GetObjectUri(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                throw new ArgumentException("Object key is required.", nameof(key));
            }

            string escapedKey = string.Join(
                "/",
                key.Split('/').Select(Uri.EscapeDataString));
            return new Uri($"{BaseUrl}/{escapedKey}");
        }

        private IReadOnlyList<CdnContentFile> ListLocalContentFiles(
            ContentType contentType,
            ILogHandler logger,
            CancellationToken cancellationToken)
        {
            CdnContentSpec spec = GetSpec(contentType);
            string directory = Path.Combine(
                LocalRoot!,
                spec.Prefix.Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(directory))
            {
                logger.DebugLog($"Local mirror {spec.Prefix} directory is missing: {directory}");
                return Array.Empty<CdnContentFile>();
            }

            var files = new List<CdnContentFile>();
            var progressLogger = logger as IProgressLogHandler;
            var progressTimer = Stopwatch.StartNew();
            int idCount = 0;
            int idIndex = 0;
            if (progressLogger != null)
            {
                ProgressLog(
                    $"Scanning local mirror {spec.Prefix}...",
                    "Enumerating content directories",
                    force: true);
            }

            void ProgressLog(string message, string detail, bool force)
            {
                if (progressLogger == null ||
                    (!force && progressTimer.Elapsed < TimeSpan.FromSeconds(1)))
                {
                    return;
                }

                progressLogger.ProgressLog(message, 0);
                progressLogger.ProgressLog(detail, 1);
                progressTimer.Restart();
            }

            try
            {
                string[] idDirectories = Directory.GetDirectories(directory);
                idCount = idDirectories.Length;
                ProgressLog(
                    $"Scanning local mirror {spec.Prefix}...",
                    $"0/{NumberFormatter.FormatCount(idCount)} content directories",
                    force: true);
                foreach (string idDirectory in idDirectories)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    idIndex++;
                    string idText = Path.GetFileName(idDirectory);
                    if (!int.TryParse(
                            idText,
                            NumberStyles.None,
                            CultureInfo.InvariantCulture,
                            out int contentId) ||
                        contentId <= 0)
                    {
                        logger.DebugLog($"Skipping unrecognized local mirror directory '{idText}'.");
                        continue;
                    }

                    foreach (string path in Directory.EnumerateFiles(idDirectory))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        string fileName = Path.GetFileName(path);
                        if (!IsAllowedLocalFile(contentType, fileName))
                        {
                            logger.DebugLog($"Skipping unrecognized local mirror file '{path}'.");
                            continue;
                        }

                        var info = new FileInfo(path);
                        files.Add(new CdnContentFile(
                            contentType,
                            contentId,
                            $"{spec.Prefix}/{contentId.ToString(CultureInfo.InvariantCulture)}/{fileName}",
                            fileName,
                            info.Length,
                            null,
                            new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero)));
                    }

                    ProgressLog(
                        $"Scanning local mirror {spec.Prefix}...",
                        $"{NumberFormatter.FormatCount(idIndex)}/{NumberFormatter.FormatCount(idCount)} content directories, " +
                        $"{Pluralize.Count(files.Count, "file")}",
                        force: false);
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                logger.ErrorLog($"Failed to scan local mirror {directory}: {e.Message}");
            }
            finally
            {
                progressLogger?.CompleteProgressLog();
            }

            logger.DebugLog(
                $"Local mirror {spec.Prefix} listing complete: " +
                $"{Pluralize.Count(files.Count, "file")}.");
            return files;
        }

        private static bool IsAllowedLocalFile(ContentType contentType, string fileName) =>
            contentType == ContentType.Map
                ? fileName.EndsWith(".synth", StringComparison.OrdinalIgnoreCase)
                : ContentFileExtensions.IsAllowed(contentType, fileName);

        private static CdnContentSpec GetSpec(ContentType contentType) =>
            ContentSpecs.TryGetValue(contentType, out CdnContentSpec? spec)
                ? spec
                : throw new ArgumentOutOfRangeException(
                    nameof(contentType),
                    contentType,
                    "Unsupported CDN content type");

        private Uri BuildListUri(string prefix, string? continuationToken, int pageSize)
        {
            string url = $"{BaseUrl}/?list-type=2&prefix={Uri.EscapeDataString(prefix + "/")}" +
                $"&max-keys={pageSize.ToString(CultureInfo.InvariantCulture)}";
            if (!string.IsNullOrWhiteSpace(continuationToken))
            {
                url += "&continuation-token=" + Uri.EscapeDataString(continuationToken);
            }

            return new Uri(url);
        }

        private static CdnContentFile? ParseFile(
            XElement entry,
            ContentType contentType,
            CdnContentSpec spec,
            ILogHandler logger)
        {
            string? key = entry.Element(S3Namespace + "Key")?.Value;
            if (string.IsNullOrWhiteSpace(key))
            {
                return null;
            }

            string[] prefixSegments = spec.Prefix.Split('/');
            string[] segments = key.Split('/');
            if (segments.Length != prefixSegments.Length + 2)
            {
                logger.DebugLog($"Skipping unrecognized CDN key '{key}'.");
                return null;
            }

            for (int index = 0; index < prefixSegments.Length; index++)
            {
                if (!string.Equals(segments[index], prefixSegments[index], StringComparison.Ordinal))
                {
                    logger.DebugLog($"Skipping unrecognized CDN key '{key}'.");
                    return null;
                }
            }

            if (!int.TryParse(
                    segments[prefixSegments.Length],
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out int contentId) ||
                contentId <= 0)
            {
                logger.DebugLog($"Skipping unrecognized CDN key '{key}'.");
                return null;
            }

            string fileName = segments[^1];
            if (!spec.Extensions.Any(extension =>
                    string.Equals(Path.GetExtension(fileName), extension, StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            if (!string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal) ||
                fileName.IndexOfAny(InvalidFileNameChars) >= 0 ||
                fileName.Any(char.IsControl) ||
                fileName.EndsWith(' ') ||
                fileName.EndsWith('.') ||
                fileName is "." or "..")
            {
                logger.ErrorLog($"Skipping unsafe CDN filename '{key}'.");
                return null;
            }

            _ = long.TryParse(
                entry.Element(S3Namespace + "Size")?.Value,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out long size);
            string? etag = entry.Element(S3Namespace + "ETag")?.Value?.Trim('"');
            _ = DateTimeOffset.TryParse(
                entry.Element(S3Namespace + "LastModified")?.Value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTimeOffset lastModified);
            return new CdnContentFile(
                contentType,
                contentId,
                key,
                fileName,
                size,
                etag,
                lastModified);
        }

        private sealed record CdnContentSpec(string Prefix, string[] Extensions);
    }
}
