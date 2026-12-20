using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using SRTimestampLib;

// Avoid annoying warnings in Unity
#nullable enable

namespace SRCustomLib
{
    /// <summary>
    /// Reads the public object listing for the Synthriderz CDN. The bucket is
    /// S3-compatible, so the listing is paginated with continuation tokens.
    /// </summary>
    public sealed class CdnCatalog
    {
        public const string DefaultBaseUrl = "https://cdn.synthriderz.com/synthriderz";

        private const string BeatmapPrefix = "beatmaps/";
        private const int DefaultPageSize = 1000;
        private static readonly char[] InvalidFileNameChars = "<>:\"/\\|?*".ToCharArray();
        private static readonly XNamespace S3Namespace = "http://s3.amazonaws.com/doc/2006-03-01/";

        public CdnCatalog(string? baseUrl = null)
        {
            BaseUrl = (string.IsNullOrWhiteSpace(baseUrl) ? DefaultBaseUrl : baseUrl)
                .TrimEnd('/');
        }

        public string BaseUrl { get; }

        public async Task<IReadOnlyList<CdnBeatmapFile>> ListBeatmapFilesAsync(
            ISRLogHandler logger,
            CancellationToken cancellationToken,
            int timeoutSec = 60,
            int pageSize = DefaultPageSize)
        {
            if (pageSize < 1 || pageSize > 1000)
            {
                throw new ArgumentOutOfRangeException(nameof(pageSize), "Page size must be 1-1000.");
            }

            var files = new List<CdnBeatmapFile>();
            string? continuationToken = null;
            int page = 0;
            do
            {
                Uri requestUri = BuildListUri(continuationToken, pageSize);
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
                int pageFiles = 0;
                foreach (XElement entry in document.Descendants(S3Namespace + "Contents"))
                {
                    CdnBeatmapFile? file = ParseFile(entry, logger);
                    if (file == null)
                    {
                        continue;
                    }

                    files.Add(file);
                    pageFiles++;
                }

                logger.DebugLog(
                    $"CDN listing page {page}: {pageFiles} beatmap file(s), {files.Count} total.");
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

            return files;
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

        private Uri BuildListUri(string? continuationToken, int pageSize)
        {
            string url = $"{BaseUrl}/?list-type=2&prefix={Uri.EscapeDataString(BeatmapPrefix)}" +
                $"&max-keys={pageSize.ToString(CultureInfo.InvariantCulture)}";
            if (!string.IsNullOrWhiteSpace(continuationToken))
            {
                url += "&continuation-token=" + Uri.EscapeDataString(continuationToken);
            }

            return new Uri(url);
        }

        private static CdnBeatmapFile? ParseFile(XElement entry, ISRLogHandler logger)
        {
            string? key = entry.Element(S3Namespace + "Key")?.Value;
            if (string.IsNullOrWhiteSpace(key))
            {
                return null;
            }

            string[] segments = key.Split('/');
            if (segments.Length != 3 ||
                !string.Equals(segments[0], "beatmaps", StringComparison.Ordinal) ||
                !int.TryParse(segments[1], NumberStyles.None, CultureInfo.InvariantCulture, out int mapId) ||
                mapId <= 0)
            {
                logger.DebugLog($"Skipping unrecognized CDN key '{key}'.");
                return null;
            }

            string fileName = segments[2];
            if (!string.Equals(Path.GetExtension(fileName), ".synth", StringComparison.OrdinalIgnoreCase))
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
            return new CdnBeatmapFile(mapId, key, fileName, size, etag, lastModified);
        }
    }
}
