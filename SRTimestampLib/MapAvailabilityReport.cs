using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Newtonsoft.Json.Linq;
using SRTimestampLib.Models;

#nullable enable

namespace SRTimestampLib
{
    public sealed class MapAvailabilityEntry
    {
        public int? SiteId { get; init; }
        public string FilePath { get; init; } = "";

        public string FileName => Path.GetFileName(FilePath);
    }

    /// <summary>
    /// Scans the current CustomSongs folder and separates maps that still carry Z site
    /// metadata but are now missing from the site from local maps that never had site
    /// metadata or site status.
    /// </summary>
    public sealed class MapAvailabilityReport
    {
        private const string MetadataFileName = "synthriderz.meta.json";
        private const long MaxMetadataEntryBytes = 1 * 1024 * 1024;

        public int ScannedFiles { get; private set; }
        public List<MapAvailabilityEntry> ZRemoved { get; } = new();
        public List<MapAvailabilityEntry> NeverOnSite { get; } = new();

        public static MapAvailabilityReport Scan(
            string customSongsDirectory,
            LocalDatabase database)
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
                MapZMetadata? cached = FindCachedMap(database, fullPath, siteId, hash);
                bool wasOnSite = cached?.HasApiStatus == true ||
                    (siteId.HasValue && database.IsApiMapConfirmedAvailable(siteId.Value));
                bool isRemoved = siteId.HasValue &&
                    (database.IsApiMapConfirmedMissing(siteId.Value) ||
                     database.IsContentRemoved(ContentType.Map, siteId.Value));

                if (hasZMetadata && isRemoved)
                {
                    report.ZRemoved.Add(new MapAvailabilityEntry
                    {
                        SiteId = siteId,
                        FilePath = fullPath,
                    });
                }
                else if (!hasZMetadata && !wasOnSite)
                {
                    report.NeverOnSite.Add(new MapAvailabilityEntry
                    {
                        SiteId = siteId,
                        FilePath = fullPath,
                    });
                }
            }
            return report;
        }

        private static MapZMetadata? FindCachedMap(
            LocalDatabase database,
            string filePath,
            int? siteId,
            string? hash)
        {
            MapZMetadata? cached = database.GetFromPath(filePath);
            if (cached != null || !siteId.HasValue)
            {
                return cached;
            }

            List<MapZMetadata> versions = database.GetLocalMapsByIdCopy(siteId.Value);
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
