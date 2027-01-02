using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Newtonsoft.Json.Linq;
using SynthRiderzManager.Core.Models;

#nullable enable

namespace SynthRiderzManager.Core
{
    public sealed class MapAvailabilityEntry
    {
        public int? SiteId { get; init; }
        public int? ReplacementSiteId { get; init; }
        public string? ReplacementFileName { get; init; }
        public string FilePath { get; init; } = "";

        public string FileName => Path.GetFileName(FilePath);
    }

    /// <summary>
    /// Scans the current CustomSongs folder and separates removed maps, removed drafts,
    /// unpublished beatmaps, previously published maps with unconfirmed availability,
    /// unpublished drafts, drafts that should be archived, private drafts, and maps that
    /// never had a site presence.
    /// </summary>
    public sealed class MapAvailabilityReport
    {
        private const string MetadataFileName = "synthriderz.meta.json";
        private const long MaxMetadataEntryBytes = 1 * 1024 * 1024;

        public int ScannedFiles { get; private set; }
        public List<MapAvailabilityEntry> Republished { get; } = new();
        public List<MapAvailabilityEntry> Removed { get; } = new();
        public List<MapAvailabilityEntry> RemovedDrafts { get; } = new();
        public List<MapAvailabilityEntry> Unpublished { get; } = new();
        public List<MapAvailabilityEntry> Unconfirmed { get; } = new();
        public List<MapAvailabilityEntry> Unknown { get; } = new();
        public List<MapAvailabilityEntry> DraftsWithPublishedVersion { get; } = new();
        public List<MapAvailabilityEntry> UnpublishedDrafts { get; } = new();
        public List<MapAvailabilityEntry> PrivateDrafts { get; } = new();
        public List<MapAvailabilityEntry> NeverOnSite { get; } = new();

        public static List<int> GetCurrentMapIds(
            string customSongsDirectory,
            ProgressReporter? progress = null)
        {
            var ids = new List<int>();
            if (!Directory.Exists(customSongsDirectory))
            {
                return ids;
            }

            try
            {
                string[] files = Directory.GetFiles(customSongsDirectory, "*.synth");
                int scanned = 0;
                foreach (string filePath in files)
                {
                    scanned++;
                    if (progress != null &&
                        (scanned == 1 || scanned == files.Length || scanned % 100 == 0))
                    {
                        progress.Status("Scanning installed beatmaps...");
                        progress.Detail(
                            $"{NumberFormatter.FormatCount(scanned)}/" +
                            $"{NumberFormatter.FormatCount(files.Length)} files");
                    }

                    TryReadMetadata(filePath, out int? metadataId, out _, out _);
                    int? id = metadataId ?? GetIdFromFileName(filePath);
                    if (id.HasValue && id.Value > 0)
                    {
                        ids.Add(id.Value);
                    }
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            return ids;
        }

        public static MapAvailabilityReport Scan(
            string customSongsDirectory,
            LocalDatabase database,
            ProgressReporter? progress = null)
        {
            if (!Directory.Exists(customSongsDirectory))
            {
                throw new DirectoryNotFoundException(customSongsDirectory);
            }

            var report = new MapAvailabilityReport
            {
                ScannedFiles = 0
            };
            string[] files = Directory.GetFiles(customSongsDirectory, "*.synth");
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (string filePath in files)
            {
                report.ScannedFiles++;
                if (progress != null &&
                    (report.ScannedFiles == 1 ||
                     report.ScannedFiles == files.Length ||
                     report.ScannedFiles % 100 == 0))
                {
                    progress.Status("Scanning installed beatmaps...");
                    progress.Detail(
                        $"{NumberFormatter.FormatCount(report.ScannedFiles)}/" +
                        $"{NumberFormatter.FormatCount(files.Length)} files");
                }

                string fullPath = Path.GetFullPath(filePath);
                bool hasZMetadata = TryReadMetadata(
                    fullPath,
                    out int? metadataId,
                    out string? hash,
                    out bool canClassify);
                if (!canClassify)
                {
                    continue;
                }
                int? siteId = metadataId ?? GetIdFromFileName(fullPath);
                MapMetadata? cached = FindCachedMap(database, fullPath, siteId, hash);
                bool isDraft = IsDraftFileName(fullPath) || cached?.IsDraft == true;
                bool isMissing = siteId.HasValue &&
                    (database.IsApiMapConfirmedMissing(siteId.Value) ||
                     database.IsContentRemoved(ContentType.Map, siteId.Value));
                bool isAvailable = siteId.HasValue &&
                    database.IsApiMapConfirmedAvailable(siteId.Value);
                bool wasPublished = cached?.WasEverPublished == true || cached?.Published == true;
                bool hasZProperties = hasZMetadata ||
                    cached?.HasApiStatus == true ||
                    siteId.HasValue;
                bool isOnSite = isAvailable ||
                    (cached?.HasApiStatus == true && !isMissing);
                bool hasSiteHistory = hasZMetadata ||
                    cached?.HasApiStatus == true ||
                    isAvailable ||
                    wasPublished ||
                    (siteId.HasValue && database.IsContentRemoved(ContentType.Map, siteId.Value));
                ContentMetadataSnapshot? replacement = isMissing && hasSiteHistory
                    ? database.FindPublishedReplacementByHash(siteId ?? -1, hash)
                    : null;

                if (isDraft)
                {
                    if (!hasZProperties)
                    {
                        report.PrivateDrafts.Add(CreateEntry(siteId, fullPath));
                    }
                    else if (HasPublishedVersion(database, siteId, cached))
                    {
                        report.DraftsWithPublishedVersion.Add(CreateEntry(siteId, fullPath));
                    }
                    else if (isOnSite)
                    {
                        report.UnpublishedDrafts.Add(CreateEntry(siteId, fullPath));
                    }
                    else if (siteId.HasValue)
                    {
                        report.RemovedDrafts.Add(CreateEntry(siteId, fullPath));
                    }
                    else
                    {
                        report.UnpublishedDrafts.Add(CreateEntry(siteId, fullPath));
                    }
                }
                else if (isMissing && hasSiteHistory && replacement != null)
                {
                    report.Republished.Add(CreateEntry(siteId, fullPath, replacement));
                }
                else if (isMissing && hasSiteHistory)
                {
                    report.Removed.Add(CreateEntry(siteId, fullPath));
                }
                else if (cached?.HasApiStatus == true &&
                         !cached.Published &&
                         !isMissing)
                {
                    if (wasPublished && !isAvailable)
                    {
                        report.Unconfirmed.Add(CreateEntry(siteId, fullPath));
                    }
                    else
                    {
                        report.Unpublished.Add(CreateEntry(siteId, fullPath));
                    }
                }
                else if (!hasSiteHistory)
                {
                    report.NeverOnSite.Add(CreateEntry(siteId, fullPath));
                }
                else if (cached?.HasApiStatus != true && !isOnSite)
                {
                    report.Unknown.Add(CreateEntry(siteId, fullPath));
                }
            }
            return report;
        }

        private static MapAvailabilityEntry CreateEntry(
            int? siteId,
            string filePath,
            ContentMetadataSnapshot? replacement = null) =>
            new()
            {
                SiteId = siteId,
                ReplacementSiteId = replacement?.SiteId,
                ReplacementFileName = replacement?.Filename,
                FilePath = filePath,
            };

        private static bool IsDraftFileName(string filePath) =>
            Path.GetFileName(filePath).StartsWith("DRAFT-", StringComparison.OrdinalIgnoreCase);

        private static bool HasPublishedVersion(
            LocalDatabase database,
            int? siteId,
            MapMetadata? cached)
        {
            if (cached?.Published == true || cached?.WasEverPublished == true)
            {
                return true;
            }
            if (!siteId.HasValue)
            {
                return false;
            }

            return database.GetLocalMapsByIdCopy(siteId.Value).Any(map =>
                map.Published && !IsDraftFileName(map.FilePath));
        }

        private static MapMetadata? FindCachedMap(
            LocalDatabase database,
            string filePath,
            int? siteId,
            string? hash)
        {
            MapMetadata? cached = database.GetFromPath(filePath);
            if (cached != null || !siteId.HasValue)
            {
                return cached;
            }

            List<MapMetadata> versions = database.GetLocalMapsByIdCopy(siteId.Value);
            if (versions.Count == 0)
            {
                return null;
            }

            string fileName = Path.GetFileName(filePath);
            return versions.FirstOrDefault(candidate =>
                       !string.IsNullOrWhiteSpace(hash) &&
                       string.Equals(candidate.hash, hash, StringComparison.OrdinalIgnoreCase)) ??
                   versions.FirstOrDefault(candidate =>
                       string.Equals(
                           Path.GetFileName(candidate.FilePath),
                           fileName,
                           StringComparison.OrdinalIgnoreCase));
        }

        private static bool TryReadMetadata(
            string filePath,
            out int? id,
            out string? hash,
            out bool canClassify)
        {
            id = null;
            hash = null;
            canClassify = false;
            try
            {
                using ZipArchive archive = ZipFile.OpenRead(filePath);
                ZipArchiveEntry? metadataEntry = archive.Entries.FirstOrDefault(entry =>
                    string.Equals(
                        Path.GetFileName(entry.FullName),
                        MetadataFileName,
                        StringComparison.OrdinalIgnoreCase));
                if (metadataEntry == null)
                {
                    canClassify = true;
                    return false;
                }
                if (metadataEntry.Length > MaxMetadataEntryBytes)
                {
                    return false;
                }

                using var reader = new StreamReader(metadataEntry.Open());
                JObject metadata = JObject.Parse(reader.ReadToEnd());
                if (!int.TryParse(metadata["id"]?.ToString(), out int parsedId) || parsedId < 1)
                {
                    return false;
                }

                id = parsedId;
                hash = metadata["hash"]?.ToString()?.Trim();
                canClassify = true;
                return true;
            }
            catch (Exception e) when (
                e is IOException ||
                e is InvalidDataException ||
                e is UnauthorizedAccessException ||
                e is Newtonsoft.Json.JsonException)
            {
                return false;
            }
        }

        private static int? GetIdFromFileName(string filePath)
        {
            string name = Path.GetFileNameWithoutExtension(filePath);
            if (name.StartsWith("DRAFT-", StringComparison.OrdinalIgnoreCase))
            {
                name = name.Substring("DRAFT-".Length);
            }

            int separator = name.IndexOf('-');
            string idText = separator >= 0 ? name.Substring(0, separator) : name;
            return int.TryParse(idText, out int id) && id > 0 ? id : null;
        }
    }
}
