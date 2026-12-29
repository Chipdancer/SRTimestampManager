using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SynthRiderzManager.Core;
using SynthRiderzManager.Core.Models;

// Avoid annoying warnings in Unity
#nullable enable

namespace SynthRiderzManager.Content
{
    public sealed record CdnBackfillOptions(
        string LibraryRoot,
        string MirrorRoot,
        ContentType? ContentType = null,
        bool DryRun = false,
        bool Overwrite = false,
        IReadOnlyList<ContentType>? ContentTypes = null);

    public sealed record CdnBackfillItem(
        ContentType ContentType,
        int ContentId,
        string SourcePath,
        string TargetPath,
        long Size);

    public sealed record CdnBackfillSkip(string SourcePath, string Reason);

    public sealed record CdnBackfillResult(
        bool Success,
        int Scanned,
        int Identified,
        int AlreadyPresent,
        int Copied,
        int Failed,
        long BytesCopied,
        IReadOnlyList<CdnBackfillItem> Missing,
        IReadOnlyList<CdnBackfillSkip> Skipped);

    /// <summary>
    /// Copies assets from a live Synth Riders library into a CDN-shaped mirror. Existing
    /// mirror files are left alone; only missing files are added.
    /// </summary>
    public sealed class CdnMirrorBackfiller
    {
        private const string MetadataFileName = "synthriderz.meta.json";
        private const long MaxMetadataEntryBytes = 1 * 1024 * 1024;
        private static readonly char[] InvalidFileNameChars = "<>:\"/\\|?*".ToCharArray();
        private static readonly ContentType[] DefaultContentTypes =
        {
            ContentType.Map,
            ContentType.Stage,
            ContentType.Avatar,
            ContentType.Playlist,
        };

        private sealed record LocalAssetCandidate(
            ContentType ContentType,
            int ContentId,
            string SourcePath,
            ContentMetadataSnapshot? Metadata);

        private readonly ILogHandler _logger;

        public CdnMirrorBackfiller(ILogHandler logger)
        {
            _logger = logger;
        }

        public async Task<CdnBackfillResult> BackfillAsync(
            CdnBackfillOptions options,
            CancellationToken cancellationToken = default)
        {
            string libraryRoot = ContentRootResolver.Resolve(options.LibraryRoot);
            if (!Directory.Exists(libraryRoot))
            {
                throw new DirectoryNotFoundException(
                    $"Library directory does not exist: {libraryRoot}");
            }

            string mirrorRoot = Path.GetFullPath(
                ContentRootResolver.Normalize(options.MirrorRoot));
            if (File.Exists(mirrorRoot))
            {
                throw new IOException($"Mirror path is a file: {mirrorRoot}");
            }

            if (string.Equals(
                    Path.GetFullPath(libraryRoot).TrimEnd(Path.DirectorySeparatorChar),
                    mirrorRoot.TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "The library and mirror directories must be different.");
            }

            foreach (string contentDirectory in ContentTypeCatalog.GetLibraryDirectoryCandidates(libraryRoot))
            {
                if (Directory.Exists(contentDirectory) &&
                    FileUtils.IsPathInside(contentDirectory, mirrorRoot))
                {
                    throw new InvalidOperationException(
                        "The mirror directory must be outside the library content folders.");
                }
            }

            var database = new LocalDatabase(_logger);
            string previousOverride = FileUtils.OverrideSynthCustomContentDir;
            FileUtils.OverrideSynthCustomContentDir = libraryRoot;
            var progress = new ProgressReporter(
                _logger,
                liveProgress: !Console.IsOutputRedirected);
            progress.Start("Scanning library...");
            try
            {
                progress.Status("Loading local library database...");
                await LoadDatabaseAsync(database, cancellationToken);
                return await ScanAndCopyAsync(
                    options,
                    libraryRoot,
                    mirrorRoot,
                    database,
                    progress,
                    cancellationToken);
            }
            finally
            {
                FileUtils.OverrideSynthCustomContentDir = previousOverride;
                progress.Close();
            }
        }

        private static async Task LoadDatabaseAsync(
            LocalDatabase database,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await database.LoadApiCacheExisting(logMessages: false);
            string databasePath = Path.Combine(
                FileUtils.SynthCustomContentDir,
                "SynthRiderzManager",
                "library.sqlite");
            if (File.Exists(databasePath))
            {
                await database.LoadExisting(logMessages: false, loadApiCache: false);
            }
        }

        private async Task<CdnBackfillResult> ScanAndCopyAsync(
            CdnBackfillOptions options,
            string libraryRoot,
            string mirrorRoot,
            LocalDatabase database,
            ProgressReporter progress,
            CancellationToken cancellationToken)
        {
            var candidates = new List<LocalAssetCandidate>();
            var skipped = new List<CdnBackfillSkip>();
            int scanned = 0;
            foreach (ContentType contentType in GetContentTypes(options))
            {
                progress.Status($"Scanning {contentType.ToString().ToLowerInvariant()} content...");
                foreach (string path in EnumerateContentFiles(contentType, libraryRoot))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    scanned++;
                    if (scanned % 100 == 0)
                    {
                        progress.Detail(
                            $"{NumberFormatter.FormatCount(scanned)} files scanned | " +
                            $"{NumberFormatter.FormatCount(candidates.Count)} identified");
                    }
                    if (!TryResolveContentId(contentType, path, database, out int contentId))
                    {
                        skipped.Add(new CdnBackfillSkip(path, "missing a Z ID"));
                        continue;
                    }

                    candidates.Add(new LocalAssetCandidate(
                        contentType,
                        contentId,
                        path,
                        database.GetContentMetadata(
                            DownloadPolicy.FormatContentKey(contentType, contentId))));
                }
            }

            var localFileCounts = candidates
                .GroupBy(candidate => (candidate.ContentType, candidate.ContentId))
                .ToDictionary(group => group.Key, group => group.Count());
            var items = new List<CdnBackfillItem>();
            progress.Status("Preparing CDN mirror...");
            int prepared = 0;
            foreach (LocalAssetCandidate candidate in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                prepared++;
                if (prepared % 100 == 0 || prepared == candidates.Count)
                {
                    progress.Detail(
                        $"{NumberFormatter.FormatCount(prepared)}/{NumberFormatter.FormatCount(candidates.Count)} " +
                        "local assets prepared");
                }
                bool onlyLocalFileForId =
                    localFileCounts[(candidate.ContentType, candidate.ContentId)] == 1;
                string? fileName = GetPreferredFileName(
                    candidate.ContentType,
                    candidate.ContentId,
                    candidate.SourcePath,
                    candidate.Metadata,
                    onlyLocalFileForId);
                if (fileName == null)
                {
                    skipped.Add(new CdnBackfillSkip(
                        candidate.SourcePath,
                        "unsafe filename"));
                    continue;
                }

                string targetPath = Path.GetFullPath(Path.Combine(
                    mirrorRoot,
                    CdnContentPaths.GetBucketPrefix(candidate.ContentType)
                        .Replace('/', Path.DirectorySeparatorChar),
                    candidate.ContentId.ToString(),
                    fileName));
                if (!FileUtils.IsPathInside(mirrorRoot, targetPath))
                {
                    skipped.Add(new CdnBackfillSkip(
                        candidate.SourcePath,
                        "target outside mirror"));
                    _logger.ErrorLog(
                        $"Refusing {candidate.ContentType.ToString().ToLowerInvariant()} path outside the mirror: {fileName}");
                    continue;
                }

                long size;
                try
                {
                    size = new FileInfo(candidate.SourcePath).Length;
                }
                catch (Exception e) when (
                    e is IOException ||
                    e is UnauthorizedAccessException)
                {
                    skipped.Add(new CdnBackfillSkip(candidate.SourcePath, "read failed"));
                    _logger.ErrorLog(
                        $"Failed to read {PathDisplay.Relative(candidate.SourcePath, libraryRoot)}: {e.Message}");
                    continue;
                }

                items.Add(new CdnBackfillItem(
                    candidate.ContentType,
                    candidate.ContentId,
                    Path.GetFullPath(candidate.SourcePath),
                    targetPath,
                    size));
            }

            var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var missing = new List<CdnBackfillItem>();
            int alreadyPresent = 0;
            int checkedItems = 0;
            progress.Status("Checking existing mirror files...");
            foreach (CdnBackfillItem item in items
                         .OrderBy(item => item.ContentType)
                         .ThenBy(item => item.ContentId)
                         .ThenBy(item => item.SourcePath, StringComparer.OrdinalIgnoreCase))
            {
                cancellationToken.ThrowIfCancellationRequested();
                checkedItems++;
                if (checkedItems % 100 == 0 || checkedItems == items.Count)
                {
                    progress.Detail(
                        $"{NumberFormatter.FormatCount(checkedItems)}/{NumberFormatter.FormatCount(items.Count)} " +
                        $"mirror files checked | {NumberFormatter.FormatCount(missing.Count)} missing");
                }
                if (!seenTargets.Add(item.TargetPath))
                {
                    skipped.Add(new CdnBackfillSkip(
                        item.SourcePath,
                        "duplicate target"));
                    continue;
                }

                if (File.Exists(item.TargetPath))
                {
                    if (await FilesIdenticalAsync(
                            item.SourcePath,
                            item.TargetPath,
                            cancellationToken))
                    {
                        alreadyPresent++;
                        continue;
                    }

                    if (!options.Overwrite)
                    {
                        skipped.Add(new CdnBackfillSkip(
                            item.SourcePath,
                            "target exists with different content"));
                        continue;
                    }

                    missing.Add(item);
                    continue;
                }

                string? sameContent = await FindSameContentAsync(
                    item.SourcePath,
                    Path.GetDirectoryName(item.TargetPath),
                    cancellationToken);
                if (sameContent != null)
                {
                    alreadyPresent++;
                    skipped.Add(new CdnBackfillSkip(
                        item.SourcePath,
                        $"same content as {Path.GetFileName(sameContent)}"));
                    continue;
                }

                missing.Add(item);
            }

            if (options.DryRun)
            {
                progress.Status(
                    $"Backfill preview complete: {NumberFormatter.FormatCount(missing.Count)} assets missing.");
                return new CdnBackfillResult(
                    true,
                    scanned,
                    items.Count,
                    alreadyPresent,
                    0,
                    0,
                    missing.Sum(item => item.Size),
                    missing,
                    skipped);
            }

            int copied = 0;
            int failed = 0;
            int copiedItems = 0;
            long bytesCopied = 0;
            progress.Status("Copying CDN assets...");
            foreach (CdnBackfillItem item in missing)
            {
                cancellationToken.ThrowIfCancellationRequested();
                copiedItems++;
                if (copiedItems % 100 == 0 || copiedItems == missing.Count)
                {
                    progress.Detail(
                        $"{NumberFormatter.FormatCount(copiedItems)}/{NumberFormatter.FormatCount(missing.Count)} " +
                        $"assets copied | {NumberFormatter.FormatCount(copied)} copied | " +
                        $"{NumberFormatter.FormatCount(failed)} failed");
                }
                if (CopyAsset(item, options.Overwrite))
                {
                    copied++;
                    bytesCopied += item.Size;
                }
                else
                {
                    failed++;
                }
            }

            progress.Status(
                $"Backfill complete: {NumberFormatter.FormatCount(copied)} assets copied, " +
                $"{NumberFormatter.FormatCount(alreadyPresent)} already present, " +
                $"{NumberFormatter.FormatCount(failed)} failed.");
            return new CdnBackfillResult(
                failed == 0,
                scanned,
                items.Count,
                alreadyPresent,
                copied,
                failed,
                bytesCopied,
                missing,
                skipped);
        }

        private static async Task<bool> FilesIdenticalAsync(
            string firstPath,
            string secondPath,
            CancellationToken cancellationToken)
        {
            if (new FileInfo(firstPath).Length != new FileInfo(secondPath).Length)
            {
                return false;
            }

            string? firstHash = await FileUtils.ComputeSha256HexAsync(
                firstPath,
                cancellationToken);
            string? secondHash = await FileUtils.ComputeSha256HexAsync(
                secondPath,
                cancellationToken);
            return !string.IsNullOrWhiteSpace(firstHash) &&
                string.Equals(firstHash, secondHash, StringComparison.OrdinalIgnoreCase);
        }

        private static async Task<string?> FindSameContentAsync(
            string sourcePath,
            string? directory,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            {
                return null;
            }

            long length = new FileInfo(sourcePath).Length;
            string? sourceHash = await FileUtils.ComputeSha256HexAsync(
                sourcePath,
                cancellationToken);
            if (string.IsNullOrWhiteSpace(sourceHash))
            {
                return null;
            }

            foreach (string candidate in Directory.EnumerateFiles(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (new FileInfo(candidate).Length != length)
                {
                    continue;
                }

                string? candidateHash = await FileUtils.ComputeSha256HexAsync(
                    candidate,
                    cancellationToken);
                if (string.Equals(sourceHash, candidateHash, StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
            }

            return null;
        }

        private static IReadOnlyList<ContentType> GetContentTypes(CdnBackfillOptions options)
        {
            if (options.ContentTypes is { Count: > 0 })
            {
                return options.ContentTypes;
            }

            return options.ContentType.HasValue
                ? new[] { options.ContentType.Value }
                : DefaultContentTypes;
        }

        private IEnumerable<string> EnumerateContentFiles(
            ContentType contentType,
            string libraryRoot)
        {
            string directory = ContentTypeCatalog.GetLibraryDirectory(contentType, libraryRoot);
            if (!Directory.Exists(directory))
            {
                yield break;
            }

            string[] paths;
            try
            {
                paths = Directory.GetFiles(directory, "*", SearchOption.AllDirectories);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                _logger.ErrorLog($"Failed to scan {PathDisplay.Relative(directory, libraryRoot)}: {e.Message}");
                yield break;
            }

            foreach (string path in paths)
            {
                if (contentType == ContentType.Map)
                {
                    if (!path.EndsWith(".synth", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                }
                else if (!ContentFileExtensions.IsAllowed(contentType, Path.GetFileName(path)))
                {
                    continue;
                }

                yield return path;
            }
        }

        private static bool TryResolveContentId(
            ContentType contentType,
            string path,
            LocalDatabase database,
            out int contentId)
        {
            contentId = 0;
            string fullPath = Path.GetFullPath(path);
            if (contentType == ContentType.Map)
            {
                MapMetadata? local = database.GetFromPath(fullPath);
                if (local != null && local.id > 0)
                {
                    contentId = local.id;
                    return true;
                }

                if (TryReadMapMetadataId(fullPath, out int metadataId))
                {
                    contentId = metadataId;
                    return true;
                }
            }
            else
            {
                ContentFileRecord? record = database.GetContentFileByPath(fullPath);
                if (record != null && record.ContentId > 0)
                {
                    contentId = record.ContentId;
                    return true;
                }
            }

            contentId = GetLeadingId(Path.GetFileName(path));
            return contentId > 0;
        }

        private static bool TryReadMapMetadataId(string path, out int id)
        {
            id = 0;
            try
            {
                using var stream = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read);
                using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
                ZipArchiveEntry? entry = archive.Entries.FirstOrDefault(candidate =>
                    string.Equals(
                        candidate.FullName,
                        MetadataFileName,
                        StringComparison.OrdinalIgnoreCase));
                if (entry == null || entry.Length > MaxMetadataEntryBytes)
                {
                    return false;
                }

                using var reader = new StreamReader(entry.Open());
                JObject metadata = JObject.Parse(reader.ReadToEnd());
                return int.TryParse(metadata["id"]?.ToString(), out id) && id > 0;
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

        private static int GetLeadingId(string fileName)
        {
            string name = Path.GetFileNameWithoutExtension(fileName);
            if (name.StartsWith("DRAFT-", StringComparison.OrdinalIgnoreCase))
            {
                name = name["DRAFT-".Length..];
            }

            int separator = name.IndexOf('-');
            string idText = separator > 0 ? name[..separator] : name;
            return int.TryParse(idText, out int id) && id > 0 ? id : 0;
        }

        private static string? GetPreferredFileName(
            ContentType contentType,
            int contentId,
            string sourcePath,
            ContentMetadataSnapshot? metadata,
            bool onlyLocalFileForId)
        {
            string localName = Path.GetFileName(sourcePath);
            ContentTypeDescriptor descriptor = ContentTypeCatalog.Get(contentType);
            string? metadataName = descriptor.UsesArchiveLayout || descriptor.UsesStageLayout
                ? FirstNonEmpty(metadata?.CdnFileName, metadata?.Filename)
                : metadata == null
                    ? null
                    : ContentFileNameBuilder.Build(
                        contentType,
                        metadata,
                        metadata.FilenameOriginal ??
                            metadata.Filename ??
                            localName);

            string chosen = localName;
            if (descriptor.UsesArchiveLayout)
            {
                if (!LooksLikeMapName(localName, contentId) &&
                    !string.IsNullOrWhiteSpace(metadataName))
                {
                    chosen = metadataName!;
                }
            }
            else if (descriptor.UsesStageLayout)
            {
                if (metadata != null &&
                    (onlyLocalFileForId || ContainsWhitespace(localName)))
                {
                    chosen = ContentFileNameBuilder.Build(
                        contentType,
                        metadata,
                        metadata.FilenameOriginal ??
                            metadata.Filename ??
                            localName);
                }
            }
            else if (!string.IsNullOrWhiteSpace(metadataName))
            {
                chosen = metadataName!;
            }

            return SanitizeFileName(contentType, chosen, contentId, localName);
        }

        private static string? SanitizeFileName(
            ContentType contentType,
            string fileName,
            int contentId,
            string fallbackName)
        {
            if (ContentTypeCatalog.Get(contentType).UsesArchiveLayout)
            {
                return SanitizeMapFileName(fileName) ??
                       SanitizeMapFileName(fallbackName);
            }

            string? safe = ContentDownloadManager.GetSafeContentFileName(
                contentType,
                fileName,
                contentId);
            if (safe != null)
            {
                return safe;
            }

            string? fallback = ContentDownloadManager.GetSafeContentFileName(
                contentType,
                fallbackName,
                contentId);
            return fallback ?? ContentDownloadManager.GetSafeContentFileName(
                contentType,
                null,
                contentId);
        }

        private static string? SanitizeMapFileName(string fileName)
        {
            string name = Path.GetFileName(fileName);
            if (string.IsNullOrWhiteSpace(name) ||
                name is "." or ".." ||
                name.IndexOfAny(InvalidFileNameChars) >= 0 ||
                name.Any(char.IsControl) ||
                name.EndsWith(" ", StringComparison.Ordinal) ||
                name.EndsWith(".", StringComparison.Ordinal) ||
                !name.EndsWith(".synth", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return name;
        }

        private static bool LooksLikeMapName(string fileName, int contentId) =>
            fileName.StartsWith($"{contentId}-", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith($"DRAFT-{contentId}-", StringComparison.OrdinalIgnoreCase);

        private static bool ContainsWhitespace(string value) =>
            value.Any(char.IsWhiteSpace);

        private static string? FirstNonEmpty(params string?[] values) =>
            values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

        private bool CopyAsset(CdnBackfillItem item, bool overwrite)
        {
            string? directory = Path.GetDirectoryName(item.TargetPath);
            if (string.IsNullOrEmpty(directory))
            {
                _logger.ErrorLog($"Mirror target has no directory: {item.TargetPath}");
                return false;
            }

            string tempPath = Path.Combine(
                directory,
                $".srm-backfill-{Guid.NewGuid():N}.partial");
            try
            {
                Directory.CreateDirectory(directory);
                File.Copy(item.SourcePath, tempPath, overwrite: true);
                File.SetLastWriteTimeUtc(
                    tempPath,
                    File.GetLastWriteTimeUtc(item.SourcePath));
                File.Move(tempPath, item.TargetPath, overwrite);
                _logger.DebugLog(
                    $"Copied {item.SourcePath} to {item.TargetPath}");
                return true;
            }
            catch (Exception e) when (
                e is IOException ||
                e is UnauthorizedAccessException)
            {
                _logger.ErrorLog(
                    $"Failed to copy {item.SourcePath} to {item.TargetPath}: {e.Message}");
                return false;
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    FileUtils.DeleteFile(tempPath, _logger);
                }
            }
        }
    }
}
