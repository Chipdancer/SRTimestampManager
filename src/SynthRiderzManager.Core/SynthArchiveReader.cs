using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SynthRiderzManager.Core.Models;

namespace SynthRiderzManager.Core
{
    /// <summary>
    /// Reads the ZIP container used by `.synth` files. The container mtime is never read.
    /// Encrypted entries are reported as unavailable unless a caller supplies a password.
    /// </summary>
    public static class SynthArchiveReader
    {
        private const long MaxMetadataEntryBytes = 1024 * 1024;

        public static SynthArchiveInfo Read(
            string filePath,
            string? password = null,
            Func<string, bool>? contentFilter = null)
        {
            password ??= SynthPasswordStore.Current;
            var info = new SynthArchiveInfo
            {
                ComputedAtUtc = DateTime.UtcNow,
                PasswordSupplied = !string.IsNullOrEmpty(password),
            };

            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);

            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name))
                {
                    continue;
                }

                var entryInfo = new SynthArchiveEntryInfo
                {
                    Name = entry.FullName,
                    Length = entry.Length,
                    CompressedLength = entry.CompressedLength,
                    EntryTimestampUtc = entry.LastWriteTime.UtcDateTime,
                };

                bool encrypted = false;
                string? encryptionMethod = null;
                if (entry.Length <= MaxMetadataEntryBytes &&
                    (contentFilter == null || contentFilter(entry.FullName)) &&
                    TryReadEntry(filePath, entry, password, out string? text, out encrypted, out encryptionMethod))
                {
                    entryInfo.Readable = true;
                    entryInfo.EncryptionMethod = encryptionMethod;
                    if (encrypted)
                    {
                        entryInfo.Encrypted = true;
                    }
                    if (text != null && IsJsonEntry(entry.Name))
                    {
                        TryApplyJsonEntry(entry, text, info, entryInfo);
                    }
                }
                else
                {
                    entryInfo.Encrypted = encrypted;
                    entryInfo.EncryptionMethod = encryptionMethod;
                }

                info.Entries.Add(entryInfo);
            }

            if (info.SynthriderzMetadata != null)
            {
                info.MetadataPresent = true;
                info.MetadataTimestampUtc = SelectMetadataTimestamp(info.SynthriderzMetadata);
                info.MetadataTimestampField = info.SynthriderzMetadata.TimestampField;
            }
            else if (info.Entries.Any(entry =>
                         string.Equals(
                             Path.GetFileName(entry.Name),
                             "synthriderz.meta.json",
                             StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(
                             Path.GetFileName(entry.Name),
                             "synthriderz.meta.bin",
                             StringComparison.OrdinalIgnoreCase)))
            {
                info.MetadataPresent = true;
                info.MetadataEncrypted = true;
            }

            (DateTime? newestOtherTimestamp, string? newestOtherEntry, string? newestOtherField) =
                FindNewestOtherTimestamp(info.Entries);
            info.NewestOtherTimestampUtc = newestOtherTimestamp;
            info.NewestOtherTimestampEntry = newestOtherEntry;
            info.NewestOtherTimestampField = newestOtherField;
            (DateTime? trackDataTimestamp, string? trackDataEntry) =
                FindNewestTrackDataTimestamp(info.Entries);
            info.TrackDataTimestampUtc = trackDataTimestamp;
            info.TrackDataEntry = trackDataEntry;

            if (!info.MetadataPresent)
            {
                if (info.NewestOtherTimestampUtc.HasValue)
                {
                    info.FallbackTimestampUtc = info.NewestOtherTimestampUtc;
                    info.FallbackSource = TimestampSources.ArchiveFallbackLatest;
                    info.FallbackEntry = info.NewestOtherTimestampEntry;
                    info.FallbackField = info.NewestOtherTimestampField;
                }
                else if (info.BeatmapMetadata?.ModifiedTimeUtc is DateTime beatmapModified)
                {
                    info.FallbackTimestampUtc = beatmapModified;
                    info.FallbackSource = TimestampSources.ArchiveFallbackLatest;
                    info.FallbackEntry = "beatmap.meta.bin";
                    info.FallbackField = info.BeatmapMetadata.DateField ?? "ModifiedTime";
                }

                var fallback = info.Entries
                    .Where(entry => entry.EntryTimestampUtc.HasValue)
                    .Where(entry => !string.Equals(
                        Path.GetFileName(entry.Name),
                        "synthriderz.meta.json",
                        StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(entry => entry.EntryTimestampUtc)
                    .FirstOrDefault();
                if (info.FallbackTimestampUtc == null && fallback != null)
                {
                    info.FallbackTimestampUtc = fallback.EntryTimestampUtc;
                    info.FallbackSource = TimestampSources.ArchiveFallbackLatest;
                    info.FallbackEntry = fallback.Name;
                }
            }

            return info;
        }

        private static (DateTime? TimestampUtc, string? Entry) FindNewestTrackDataTimestamp(
            IEnumerable<SynthArchiveEntryInfo> entries)
        {
            SynthArchiveEntryInfo? newest = entries
                .Where(entry => string.Equals(
                    Path.GetFileName(entry.Name),
                    "track.data.json",
                    StringComparison.OrdinalIgnoreCase))
                .Where(entry => entry.EntryTimestampUtc.HasValue)
                .OrderByDescending(entry => entry.EntryTimestampUtc)
                .FirstOrDefault();
            return newest == null
                ? (null, null)
                : (newest.EntryTimestampUtc, newest.Name);
        }

        private static (DateTime? TimestampUtc, string? Entry, string? Field) FindNewestOtherTimestamp(
            IEnumerable<SynthArchiveEntryInfo> entries)
        {
            List<SynthArchiveEntryInfo> candidates = entries
                .Where(entry => IsJsonEntry(entry.Name) && !IsSynthriderzMetadata(entry.Name))
                .ToList();
            SynthArchiveEntryInfo? newest = candidates
                .Where(entry => entry.JsonDateUtc.HasValue)
                .OrderByDescending(entry => entry.JsonDateUtc)
                .FirstOrDefault();
            if (newest != null)
            {
                return (newest.JsonDateUtc, newest.Name, newest.JsonDateField);
            }

            newest = candidates
                .Where(entry => entry.EntryTimestampUtc.HasValue)
                .OrderByDescending(entry => entry.EntryTimestampUtc)
                .FirstOrDefault();
            return newest == null
                ? (null, null, null)
                : (newest.EntryTimestampUtc, newest.Name, "entry_mtime");
        }

        public static ArchiveTimestampInfo SelectTimestamp(
            SynthArchiveInfo archive,
            DateTime? apiUploadedAtUtc,
            TimeSpan? tolerance = null,
            bool removedFromSite = false,
            TimeSpan? removedMetadataTolerance = null)
        {
            var result = new ArchiveTimestampInfo
            {
                MetadataPresent = archive.MetadataPresent,
                MetadataEncrypted = archive.MetadataEncrypted,
                MetadataTimestampUtc = archive.MetadataTimestampUtc,
                OtherTimestampUtc = archive.NewestOtherTimestampUtc,
                OtherTimestampEntry = archive.NewestOtherTimestampEntry,
                OtherTimestampField = archive.NewestOtherTimestampField,
                TrackDataTimestampUtc = archive.TrackDataTimestampUtc,
                TrackDataEntry = archive.TrackDataEntry,
                ComputedAtUtc = archive.ComputedAtUtc,
            };

            if (archive.MetadataTimestampUtc.HasValue)
            {
                result.TimestampUtc = archive.MetadataTimestampUtc;
                result.Source = TimestampSources.SynthriderzMetaUploadedAt;
                result.Field = archive.MetadataTimestampField;
                if (apiUploadedAtUtc.HasValue)
                {
                    double delta = (archive.MetadataTimestampUtc.Value - apiUploadedAtUtc.Value).TotalSeconds;
                    result.DeltaSeconds = delta;
                    TimeSpan allowed = tolerance ?? TimeSpan.FromSeconds(60);
                    result.MatchesApiUploadedAt = Math.Abs(delta) <= allowed.TotalSeconds;
                    if (result.MatchesApiUploadedAt == false)
                    {
                        result.TimestampUtc = null;
                        result.Source = TimestampSources.None;
                    }
                    return result;
                }

                if (removedFromSite && archive.NewestOtherTimestampUtc.HasValue)
                {
                    double delta =
                        (archive.MetadataTimestampUtc.Value - archive.NewestOtherTimestampUtc.Value)
                        .TotalSeconds;
                    result.DeltaSeconds = delta;
                    TimeSpan allowed = removedMetadataTolerance ?? TimeSpan.FromDays(1);
                    if (Math.Abs(delta) > allowed.TotalSeconds)
                    {
                        result.MetadataRejected = true;
                        result.TimestampUtc = archive.NewestOtherTimestampUtc;
                        result.Source = TimestampSources.ArchiveFallbackLatest;
                        result.Field = archive.NewestOtherTimestampField;
                        result.Entry = archive.NewestOtherTimestampEntry;
                    }
                }
                return result;
            }

            if (archive.FallbackTimestampUtc.HasValue)
            {
                result.TimestampUtc = archive.FallbackTimestampUtc;
                result.Source = archive.FallbackSource ?? TimestampSources.ArchiveFallbackLatest;
                result.Field = archive.FallbackField;
                result.Entry = archive.FallbackEntry;
                return result;
            }

            return result;
        }

        private static bool TryReadEntry(
            string archivePath,
            ZipArchiveEntry entry,
            string? password,
            out string? text,
            out bool encrypted,
            out string? encryptionMethod)
        {
            text = null;
            encrypted = false;
            encryptionMethod = null;
            try
            {
                using var stream = entry.Open();
                using var reader = new StreamReader(stream);
                text = reader.ReadToEnd();
                return true;
            }
            catch (InvalidDataException)
            {
                encrypted = true;
            }
            catch (NotSupportedException)
            {
                encrypted = true;
            }
            catch (IOException)
            {
                encrypted = true;
            }

            if (string.IsNullOrEmpty(password) ||
                !SynthArchiveDecryptor.TryReadEntry(
                    archivePath,
                    entry.FullName,
                    password,
                    out byte[]? data,
                    out encryptionMethod) ||
                data == null)
            {
                return false;
            }

            text = DecodeText(data);
            return true;
        }

        private static string DecodeText(byte[] data)
        {
            if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE)
            {
                return System.Text.Encoding.Unicode.GetString(data, 2, data.Length - 2);
            }
            if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF)
            {
                return System.Text.Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);
            }
            if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF)
            {
                return System.Text.Encoding.UTF8.GetString(data, 3, data.Length - 3);
            }
            return System.Text.Encoding.UTF8.GetString(data);
        }

        private static bool IsJsonEntry(string name)
        {
            string extension = Path.GetExtension(name);
            return string.Equals(extension, ".json", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(extension, ".bin", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsMetadataEntry(string name) =>
            IsSynthriderzMetadata(name) || IsBeatmapMetadata(name);

        private static bool IsSynthriderzMetadata(string name)
        {
            string fileName = Path.GetFileName(name);
            return string.Equals(fileName, "synthriderz.meta.json", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fileName, "synthriderz.meta.bin", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsBeatmapMetadata(string name)
        {
            string fileName = Path.GetFileName(name);
            return string.Equals(fileName, "beatmap.meta.json", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fileName, "beatmap.meta.bin", StringComparison.OrdinalIgnoreCase);
        }

        private static void TryApplyJsonEntry(
            ZipArchiveEntry entry,
            string text,
            SynthArchiveInfo info,
            SynthArchiveEntryInfo entryInfo)
        {
            try
            {
                JObject json = JObject.Parse(text);
                if (IsSynthriderzMetadata(entry.Name))
                {
                    info.SynthriderzMetadata = new SynthriderzMetadata
                    {
                        Id = json.Value<int?>("id") ?? -1,
                        Hash = json.Value<string>("hash"),
                        UploadedAtUtc = FindDate(json, "uploaded_at", out string? uploadedField),
                        PublishedAtUtc = FindDate(json, "published_at", out _),
                        CreatedAtUtc = FindDate(json, "created_at", out _),
                        UpdatedAtUtc = FindDate(json, "updated_at", out _),
                        TimestampField = uploadedField,
                    };
                    if (info.SynthriderzMetadata.TimestampField == null)
                    {
                        foreach (string candidate in new[] { "date", "timestamp", "upload_date", "created" })
                        {
                            DateTime? value = FindDate(json, candidate, out string? field);
                            if (value.HasValue)
                            {
                                info.SynthriderzMetadata.TimestampField = field;
                                break;
                            }
                        }
                    }
                }
                else if (IsBeatmapMetadata(entry.Name))
                {
                    DateTime? modifiedTime = FindDate(json, "modifiedtime", out string? modifiedField) ??
                        FindDate(json, "modified_time", out modifiedField);
                    info.BeatmapMetadata = new BeatmapMetadata
                    {
                        Name = json.Value<string>("Name") ?? json.Value<string>("name"),
                        Artist = json.Value<string>("Artist") ?? json.Value<string>("artist"),
                        Mapper = json.Value<string>("Mapper") ?? json.Value<string>("mapper"),
                        Duration = json.Value<string>("Duration") ?? json.Value<string>("duration"),
                        Bpm = json.Value<string>("BPM") ?? json.Value<string>("bpm"),
                        Difficulties = json["Difficulties"]?.ToString(Formatting.None),
                        Mode = json.Value<string>("Mode") ?? json.Value<string>("mode"),
                        Cover = json.Value<string>("Cover") ?? json.Value<string>("cover"),
                        Audio = json.Value<string>("Audio") ?? json.Value<string>("audio"),
                        Notes = json.Value<string>("Notes") ?? json.Value<string>("notes"),
                        Obstacles = json.Value<string>("Obstacles") ?? json.Value<string>("obstacles"),
                        Events = json.Value<string>("Events") ?? json.Value<string>("events"),
                        Preview = json.Value<string>("Preview") ?? json.Value<string>("preview"),
                        Tags = json["Tags"]?.ToString(Formatting.None),
                        Version = json.Value<string>("Version") ?? json.Value<string>("version"),
                        DateUtc = FindDate(json, "date", out string? dateField) ?? modifiedTime,
                        DateField = dateField ?? modifiedField,
                        ModifiedTimeUtc = modifiedTime,
                    };
                }

                DateTime? jsonDate = FindDate(json, "date", out string? jsonField) ??
                    FindDate(json, "modifiedtime", out jsonField) ??
                    FindDate(json, "modified_time", out jsonField);
                if (jsonDate.HasValue)
                {
                    entryInfo.JsonDateUtc = jsonDate;
                    entryInfo.JsonDateField = jsonField;
                }
            }
            catch (JsonException)
            {
            }
        }

        private static DateTime? SelectMetadataTimestamp(SynthriderzMetadata metadata)
        {
            if (metadata.TimestampField != null)
            {
                return metadata.UploadedAtUtc ??
                    metadata.PublishedAtUtc ??
                    metadata.CreatedAtUtc ??
                    metadata.UpdatedAtUtc;
            }
            return null;
        }

        private static DateTime? FindDate(JObject json, string key, out string? field)
        {
            field = null;
            foreach (JProperty property in json.Properties())
            {
                if (!string.Equals(property.Name, key, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (property.Value.Type == JTokenType.Integer ||
                    property.Value.Type == JTokenType.Float)
                {
                    if (!long.TryParse(
                            property.Value.ToString(),
                            NumberStyles.Integer,
                            CultureInfo.InvariantCulture,
                            out long seconds))
                    {
                        continue;
                    }
                    if (seconds > 10_000_000_000)
                    {
                        seconds /= 1000;
                    }
                    if (seconds >= 946_684_800 && seconds <= 4_102_444_800)
                    {
                        field = property.Name;
                        return DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
                    }
                    continue;
                }

                if (property.Value.Type != JTokenType.String &&
                    property.Value.Type != JTokenType.Date)
                {
                    continue;
                }

                if (ContentMetadataSnapshot.ParseTimestamp(property.Value.ToString()) is DateTime parsed)
                {
                    field = property.Name;
                    return parsed;
                }
            }
            return null;
        }
    }
}
